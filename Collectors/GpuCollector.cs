using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // GPU health, shown in the Hardware Errors section.
    //   Inventory : Win32_VideoController (model, driver version/date).
    //   TDR       : System log Display event 4101 (driver reset - freezes/artifacts).
    //   Driver crashes : Error/Critical events from GPU vendor providers
    //                    (nvlddmkm / amdkmdag / amdwddmg / igfxn / igfx*).
    //   Video HW errors : LiveKernelEvent 141 = files under C:\Windows\LiveKernelReports\WATCHDOG.
    // All raw facts/counts; no verdict. Level/HasWarning is a mild UI severity only.
    public class GpuCollector
    {
        private readonly ManagementScope _cimv2;   // for Win32_VideoController
        private readonly string _machineName;      // null = local
        private readonly bool _isLocal;
        private readonly int _days;

        private static readonly string[] VendorProviders =
            { "nvlddmkm", "amdkmdag", "amdwddmg", "igfxn", "igfxcuiservice", "igfx" };

        public GpuCollector(ManagementScope cimv2, string machineName, bool isLocal, int days)
        {
            _cimv2 = cimv2;
            _machineName = machineName;
            _isLocal = isLocal;
            _days = days;
        }

        public GpuInfo Collect()
        {
            var g = new GpuInfo { Adapters = new List<GpuAdapter>(), Days = _days };

            try { CollectAdapters(g); } catch (Exception ex) { Logger.Log("Gpu.Adapters: " + ex.Message); }
            try { g.TdrCount = CountEvents("Display", new int[] { 4101 }); } catch (Exception ex) { Logger.Log("Gpu.TDR: " + ex.Message); }
            try { g.DriverCrashes = CountVendorErrors(); } catch (Exception ex) { Logger.Log("Gpu.DriverCrashes: " + ex.Message); }
            try { g.VideoHwErrors = CountLiveKernelWatchdog(); } catch (Exception ex) { Logger.Log("Gpu.LiveKernel: " + ex.Message); }

            if (g.TdrCount < 0) g.TdrCount = 0;
            if (g.DriverCrashes < 0) g.DriverCrashes = 0;
            g.HasWarning = g.TdrCount > 0 || g.DriverCrashes > 0 || g.VideoHwErrors > 0;

            Logger.Log("GpuCollector: " + g.Adapters.Count + " adapter(s), TDR=" + g.TdrCount +
                " driverCrashes=" + g.DriverCrashes + " videoHwErr=" + g.VideoHwErrors);
            return g;
        }

        // ── Inventory ─────────────────────────────────────────────────────────
        private void CollectAdapters(GpuInfo g)
        {
            using (var q = new ManagementObjectSearcher(_cimv2, new ObjectQuery(
                "SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController")))
            foreach (ManagementObject o in q.Get())
            {
                string name = Str(o, "Name");
                if (string.IsNullOrEmpty(name)) continue;
                g.Adapters.Add(new GpuAdapter
                {
                    Name = name,
                    DriverVersion = Str(o, "DriverVersion"),
                    DriverDate = ParseDmtfDate(Str(o, "DriverDate"))
                });
            }
        }

        // ── Vendor GPU driver crashes (Error/Critical from any GPU driver provider) ──
        private int CountVendorErrors()
        {
            return _isLocal ? CountVendorErrorsLocal() : CountVendorErrorsWmi();
        }

        private int CountVendorErrorsLocal()
        {
            ulong ms = (ulong)((long)_days * 24 * 3600 * 1000);
            var provClauses = new List<string>();
            foreach (string p in VendorProviders) provClauses.Add("Provider[@Name='" + p + "']");
            string query = "*[System[(" + string.Join(" or ", provClauses.ToArray()) + ") " +
                           "and (Level=1 or Level=2) " +
                           "and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
            try
            {
                var eq = new EventLogQuery("System", PathType.LogName, query);
                int c = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && c < 1000) { using (rec) c++; }
                }
                return c;
            }
            catch (EventLogNotFoundException) { return 0; }
            catch (Exception ex) { Logger.Log("Gpu.VendorLocal: " + ex.Message); return 0; }
        }

        private int CountVendorErrorsWmi()
        {
            if (_cimv2 == null) return 0;
            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                var provClauses = new List<string>();
                foreach (string p in VendorProviders) provClauses.Add("SourceName='" + p + "'");
                string wql = "SELECT EventCode FROM Win32_NTLogEvent WHERE Logfile='System' " +
                             "AND EventType=1 AND (" + string.Join(" OR ", provClauses.ToArray()) + ") " +
                             "AND TimeGenerated >= '" + cutoff + "'";
                int c = 0;
                using (var s = new ManagementObjectSearcher(_cimv2, new ObjectQuery(wql)))
                    foreach (ManagementObject o in s.Get()) { c++; if (c >= 1000) break; }
                return c;
            }
            catch (Exception ex) { Logger.Log("Gpu.VendorWmi: " + ex.Message); return 0; }
        }

        // ── LiveKernelEvent 141 = WATCHDOG live-kernel dumps (video hardware error) ──
        private int CountLiveKernelWatchdog()
        {
            string dir = _isLocal
                ? @"C:\Windows\LiveKernelReports\WATCHDOG"
                : Helpers.SmbHelper.BuildUncPath(_machineName, @"C:\Windows\LiveKernelReports\WATCHDOG");
            try
            {
                if (!Directory.Exists(dir)) return 0;
                DateTime cutoff = DateTime.Now.AddDays(-_days);
                int c = 0;
                foreach (string f in Directory.GetFiles(dir, "*.dmp"))
                {
                    try { if (File.GetLastWriteTime(f) >= cutoff) c++; } catch { }
                }
                return c;
            }
            catch (Exception ex) { Logger.Log("Gpu.Watchdog: " + ex.Message); return 0; }
        }

        // ── Event count by provider + ids (local EventLogReader / network WMI) ──
        private int CountEvents(string provider, int[] ids)
        {
            if (_isLocal)
            {
                ulong ms = (ulong)((long)_days * 24 * 3600 * 1000);
                var idClauses = new List<string>();
                foreach (int id in ids) idClauses.Add("EventID=" + id);
                string query = "*[System[Provider[@Name='" + provider + "'] and (" +
                               string.Join(" or ", idClauses.ToArray()) + ") " +
                               "and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
                try
                {
                    var eq = new EventLogQuery("System", PathType.LogName, query);
                    int c = 0;
                    using (var reader = new EventLogReader(eq))
                    {
                        EventRecord rec;
                        while ((rec = reader.ReadEvent()) != null && c < 1000) { using (rec) c++; }
                    }
                    return c;
                }
                catch (EventLogNotFoundException) { return 0; }
                catch (Exception ex) { Logger.Log("Gpu.CountLocal " + provider + ": " + ex.Message); return 0; }
            }

            if (_cimv2 == null) return 0;
            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                var idClauses = new List<string>();
                foreach (int id in ids) idClauses.Add("EventCode=" + id);
                string wql = "SELECT EventCode FROM Win32_NTLogEvent WHERE Logfile='System' " +
                             "AND SourceName='" + provider + "' AND (" + string.Join(" OR ", idClauses.ToArray()) + ") " +
                             "AND TimeGenerated >= '" + cutoff + "'";
                int c = 0;
                using (var s = new ManagementObjectSearcher(_cimv2, new ObjectQuery(wql)))
                    foreach (ManagementObject o in s.Get()) { c++; if (c >= 1000) break; }
                return c;
            }
            catch (Exception ex) { Logger.Log("Gpu.CountWmi " + provider + ": " + ex.Message); return 0; }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private static string Str(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; } }

        private static string ParseDmtfDate(string dmtf)
        {
            if (string.IsNullOrEmpty(dmtf)) return "";
            try { return ManagementDateTimeConverter.ToDateTime(dmtf).ToString("yyyy-MM-dd"); }
            catch { return ""; }
        }
    }
}

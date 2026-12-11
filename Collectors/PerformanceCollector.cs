using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Text.RegularExpressions;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // System-level slowness evidence (part A). Snapshot, no live sampling.
    //   RAM pressure          - Win32_OperatingSystem / PerfOS_Memory (both modes)
    //   Power plan            - Win32_PowerPlan, root\cimv2\power (both modes)
    //   Disk error events     - System log 7/11/51/52/129/153 (both modes)
    //   Slow-boot culprits    - Microsoft-Windows-Diagnostics-Performance/Operational
    //                           Event 100/101/102/103 (LOCAL only - modern channel)
    public class PerformanceCollector
    {
        private readonly AppSettings _settings;
        private readonly bool _isLocal;
        private readonly int _days;

        public List<SlowStartItem> SlowStart { get; private set; }
        public List<SlowStartItem> SlowShutdown { get; private set; }

        private double _bootTimeMs;
        private double _mainPathMs;
        private bool _gotBoot;
        private double _shutTimeMs;
        private bool _gotShut;

        public PerformanceCollector(AppSettings settings, int days)
        {
            _settings    = settings;
            _isLocal     = settings.Mode == CollectionMode.Local;
            _days        = days > 0 ? days : 14;
            SlowStart    = new List<SlowStartItem>();
            SlowShutdown = new List<SlowStartItem>();
        }

        public List<PerfItem> Collect()
        {
            var items = new List<PerfItem>();
            try { CollectRam(items); }        catch (Exception ex) { Logger.Log("Perf.RAM: " + ex.Message); }
            try { CollectPowerPlan(items); }  catch (Exception ex) { Logger.Log("Perf.Power: " + ex.Message); }
            try { CollectDiskErrors(items); } catch (Exception ex) { Logger.Log("Perf.DiskErr: " + ex.Message); }
            try { CollectPageFile(items); }   catch (Exception ex) { Logger.Log("Perf.PageFile: " + ex.Message); }
            try { CollectThermalPower(items); } catch (Exception ex) { Logger.Log("Perf.Thermal: " + ex.Message); }
            try { CollectSlowBoot(items); }   catch (Exception ex) { Logger.Log("Perf.SlowBoot: " + ex.Message); }
            try { CollectSlowShutdown(items); } catch (Exception ex) { Logger.Log("Perf.SlowShutdown: " + ex.Message); }
            Logger.Log("PerformanceCollector: " + items.Count + " items, " + SlowStart.Count + " slow-start, " + SlowShutdown.Count + " slow-shutdown");
            return items;
        }

        // ── RAM pressure ──────────────────────────────────────────────────────
        private void CollectRam(List<PerfItem> items)
        {
            ManagementScope scope = BuildScope(@"root\cimv2");
            double totalKb = 0, freeKb = 0;
            using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem")))
            foreach (ManagementObject o in q.Get())
            {
                totalKb = GetD(o, "TotalVisibleMemorySize");
                freeKb  = GetD(o, "FreePhysicalMemory");
            }

            if (totalKb > 0)
            {
                double freePct = freeKb / totalKb * 100.0;
                double freeGb  = freeKb / 1024.0 / 1024.0;
                string lvl = freePct < 8 ? "bad" : (freePct < 15 ? "warn" : "ok");
                items.Add(new PerfItem
                {
                    Name = "RAM available",
                    Value = Math.Round(freeGb, 1) + " GB free (" + Math.Round(freePct) + "%)",
                    Level = lvl,
                    Source = "WMI Win32_OperatingSystem (TotalVisible/FreePhysicalMemory)"
                });
            }

            // Commit charge - the real "is it paging" signal
            try
            {
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT PercentCommittedBytesInUse FROM Win32_PerfFormattedData_PerfOS_Memory")))
                foreach (ManagementObject o in q.Get())
                {
                    double commit = GetD(o, "PercentCommittedBytesInUse");
                    if (commit > 0)
                    {
                        string lvl = commit > 90 ? "bad" : (commit > 80 ? "warn" : "ok");
                        items.Add(new PerfItem
                        {
                            Name = "Memory commit",
                            Value = Math.Round(commit) + "% used" + (commit > 85 ? " - paging likely" : ""),
                            Level = lvl,
                            Source = "WMI Win32_PerfFormattedData_PerfOS_Memory (PercentCommittedBytesInUse)"
                        });
                    }
                }
            }
            catch { }
        }

        // ── Power plan ────────────────────────────────────────────────────────
        private void CollectPowerPlan(List<PerfItem> items)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\cimv2\power");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT ElementName FROM Win32_PowerPlan WHERE IsActive = True")))
                foreach (ManagementObject o in q.Get())
                {
                    string name = GetS(o, "ElementName");
                    if (string.IsNullOrEmpty(name)) continue;
                    bool saver = name.IndexOf("saver", StringComparison.OrdinalIgnoreCase) >= 0
                              || name.IndexOf("power sav", StringComparison.OrdinalIgnoreCase) >= 0;
                    items.Add(new PerfItem
                    {
                        Name = "Power plan",
                        Value = name + (saver ? " - throttles CPU" : ""),
                        Level = saver ? "warn" : "ok",
                        Source = "WMI Win32_PowerPlan (root\\cimv2\\power, IsActive=True)"
                    });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Perf.PowerPlan skipped: " + ex.Message); }
        }

        // ── Disk error events ─────────────────────────────────────────────────
        // Collect the ACTUAL events (provider + id + date + text), not a bare count,
        // so an IT admin sees what fired and where it came from. Benign Error-level
        // noise (e.g. volmgr 162 "Dump file generation succeeded") is filtered out -
        // provider+id scoping alone is not enough, some Error-level events are informational.
        private void CollectDiskErrors(List<PerfItem> items)
        {
            List<string[]> evts = CollectDiskErrEvents();   // each: {date, provider, id, desc}
            if (evts == null) return;                        // collection failed - skip the row

            const string src = "System event log · storage providers (Level 1-2)";
            if (evts.Count == 0)
            {
                items.Add(new PerfItem
                {
                    Name = "Disk error events",
                    Value = "None in last " + _days + " days",
                    Level = "ok",
                    Source = src
                });
                return;
            }

            // Show the newest event(s) inline: "provider id 'text' @ date"
            evts.Sort(delegate(string[] a, string[] b) { return string.Compare(b[0], a[0], StringComparison.Ordinal); });
            string[] top = evts[0];
            string headline = evts.Count + (evts.Count == 1 ? " storage-stack error" : " storage-stack errors") +
                              " in last " + _days + " days. Latest: " + top[1] + " " + top[2] +
                              " '" + top[3] + "' @ " + top[0];
            if (evts.Count > 1) headline += "  (+" + (evts.Count - 1) + " more)";

            items.Add(new PerfItem
            {
                Name = "Disk error events",
                Value = headline,
                Level = evts.Count < 10 ? "warn" : "bad",
                Source = src
            });
        }

        // volmgr 162 "Dump file generation succeeded" is logged at Error level but is
        // informational (a crash dump was written OK after a bug check) - NOT a disk fault.
        // The BSOD itself is surfaced by BSOD Analysis / Shutdowns, so drop it here.
        private static bool IsBenignStorageEvent(string provider, string id, string desc)
        {
            // NB: Windows logs this with a typo - "Dump file generation succeded." - so
            // match the stem "succe" (covers both spellings) and never "failed".
            if (id == "162" && provider != null &&
                provider.IndexOf("volmgr", StringComparison.OrdinalIgnoreCase) >= 0 &&
                desc != null && desc.IndexOf("succe", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private static string ShortDesc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ").Trim();
            return s.Length > 70 ? s.Substring(0, 70) + "…" : s;
        }

        // Event IDs are only unique per provider, so scope to the real storage stack
        // providers - otherwise Event 11/129/153 from Kernel-General, Hyper-V, etc.
        // (all benign) get miscounted as disk errors.
        private static readonly string[] StorageProviders = {
            "disk", "Microsoft-Windows-Disk", "storahci", "Microsoft-Windows-StorAHCI",
            "stornvme", "iaStorA", "iaStorAC", "volmgr", "Ntfs", "Microsoft-Windows-Ntfs"
        };

        // Returns the real storage-stack Error/Critical events (benign ones filtered),
        // each as {date, provider, id, shortDesc}. null = query failed.
        private List<string[]> CollectDiskErrEvents()
        {
            return _isLocal ? CollectDiskErrLocal() : CollectDiskErrWmi();
        }

        private List<string[]> CollectDiskErrLocal()
        {
            try
            {
                var outp = new List<string[]>();
                ulong ms = (ulong)((long)_days * 24 * 3600 * 1000);
                var providerClauses = new List<string>();
                foreach (string p in StorageProviders)
                    providerClauses.Add("Provider[@Name='" + p + "']");
                // Level 1/2 = Critical/Error only - skip benign warnings (e.g. paging 51)
                string query = "*[System[(" + string.Join(" or ", providerClauses.ToArray()) + ") " +
                               "and (Level=1 or Level=2) " +
                               "and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
                var eq = new EventLogQuery("System", PathType.LogName, query);
                int c = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && c < 500)
                    {
                        using (rec)
                        {
                            string prov = rec.ProviderName ?? "";
                            string id   = rec.Id.ToString();
                            string desc = ""; try { desc = rec.FormatDescription() ?? ""; } catch { }
                            if (IsBenignStorageEvent(prov, id, desc)) continue;
                            string when = rec.TimeCreated.HasValue ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "";
                            outp.Add(new string[] { when, prov, id, ShortDesc(desc) });
                            c++;
                        }
                    }
                }
                return outp;
            }
            catch (Exception ex) { Logger.Log("Perf.DiskErr local: " + ex.Message); return null; }
        }

        private List<string[]> CollectDiskErrWmi()
        {
            try
            {
                var outp = new List<string[]>();
                ManagementScope scope = BuildScope(@"root\cimv2");
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                var srcClauses = new List<string>();
                foreach (string p in StorageProviders)
                    srcClauses.Add("SourceName='" + p + "'");
                string wql = "SELECT TimeGenerated, SourceName, EventCode, Message FROM Win32_NTLogEvent WHERE Logfile='System' " +
                             "AND (" + string.Join(" OR ", srcClauses.ToArray()) + ") " +
                             "AND EventType=1 AND TimeGenerated >= '" + cutoff + "'";
                int c = 0;
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(wql)))
                    foreach (ManagementObject o in q.Get())
                    {
                        string prov = GetS(o, "SourceName");
                        string id   = GetS(o, "EventCode");
                        string desc = GetS(o, "Message");
                        if (IsBenignStorageEvent(prov, id, desc)) continue;
                        string when = ""; try { when = ManagementDateTimeConverter.ToDateTime(GetS(o, "TimeGenerated")).ToString("yyyy-MM-dd HH:mm"); } catch { }
                        outp.Add(new string[] { when, prov, id, ShortDesc(desc) });
                        if (++c >= 500) break;
                    }
                return outp;
            }
            catch (Exception ex) { Logger.Log("Perf.DiskErr wmi: " + ex.Message); return null; }
        }

        // ── Page file + low-memory (C5) ───────────────────────────────────────
        private void CollectPageFile(List<PerfItem> items)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\cimv2");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage")))
                foreach (ManagementObject o in q.Get())
                {
                    double alloc = GetD(o, "AllocatedBaseSize");   // MB
                    double cur   = GetD(o, "CurrentUsage");
                    double peak  = GetD(o, "PeakUsage");
                    if (alloc <= 0) continue;
                    double peakPct = peak / alloc * 100.0;
                    items.Add(new PerfItem
                    {
                        Name = "Page file",
                        Value = Math.Round(cur) + " MB used, peak " + Math.Round(peak) + " / " + Math.Round(alloc) + " MB (" + Math.Round(peakPct) + "% peak)",
                        Level = peakPct > 90 ? "warn" : "ok",
                        Source = "WMI Win32_PageFileUsage (AllocatedBaseSize/CurrentUsage/PeakUsage)"
                    });
                    break;
                }
            }
            catch (Exception ex) { Logger.Log("Perf.PageFile skipped: " + ex.Message); }

            int lowMem = CountEvents("Microsoft-Windows-Resource-Exhaustion-Detector", new int[] { 2004 });
            if (lowMem >= 0)
                items.Add(new PerfItem
                {
                    Name = "Low-memory events",
                    Value = lowMem == 0 ? "None in last " + _days + " days"
                                        : lowMem + " in last " + _days + " days (commit hit the limit)",
                    Level = lowMem == 0 ? "ok" : "bad",
                    Source = "System event log · Resource-Exhaustion-Detector 2004"
                });
        }

        // ── Thermal / power throttling + display TDR (C2, C3) ─────────────────
        private void CollectThermalPower(List<PerfItem> items)
        {
            CollectThrottle(items);

            int tdr = CountEvents("Display", new int[] { 4101 });
            if (tdr >= 0)
                items.Add(new PerfItem
                {
                    Name = "Display driver resets (TDR)",
                    Value = tdr == 0 ? "None in last " + _days + " days"
                                     : tdr + " in last " + _days + " days (freezes/artifacts)",
                    Level = tdr == 0 ? "ok" : (tdr < 5 ? "warn" : "bad"),
                    Source = "System event log · Display 4101"
                });
        }

        // CPU throttling: Event 37 says "limited by system firmware ... for N seconds
        // since the last report" (reports come ~daily per core). The DURATION, not the
        // count, is the real signal: N ≈ 86400 (24h) means the CPU is held down CONSTANTLY,
        // not a brief thermal spike. Count alone is just the daily-per-core cadence.
        private void CollectThrottle(List<PerfItem> items)
        {
            int count; double maxSec;
            ReadThrottle(out count, out maxSec);
            if (count < 0) return;

            const string src = "System event log · Kernel-Processor-Power 37 (\"for N seconds\" duration parsed)";
            if (count == 0)
            {
                items.Add(new PerfItem { Name = "CPU throttling", Value = "None in last " + _days + " days", Level = "ok", Source = src });
                return;
            }

            double hours = maxSec / 3600.0;
            double frac = maxSec / 86400.0;   // fraction of a ~24h reporting window
            if (frac > 1) frac = 1;

            // NB: Event 37 fires whenever firmware reports a power-limit BUDGET - it does
            // NOT prove the CPU is actually held below turbo (Intel reports this even when
            // performance is fine). So we DON'T claim harm here; the "Performance test"
            // CPU load test confirms whether it really caps speed. Kept at warn, not bad.
            // Raw facts only - no verdict/advice. Event 37 just means firmware reported a
            // power-limit budget; whether it caps real speed is for the reader/AI to judge
            // (and the CPU load test measures it). Level drives UI colour only.
            string lvl = frac >= 0.8 ? "warn" : (maxSec >= 3600 ? "warn" : "ok");
            items.Add(new PerfItem
            {
                Name = "CPU throttling",
                Value = "Event 37 present: " + count + " reports in last " + _days + " days; " +
                        "reported ~" + Math.Round(frac * 100) + "% of a day (max duration " + maxSec +
                        " s, up to " + Math.Round(hours, 1) + " h/day)",
                Level = lvl,
                Source = src
            });
        }

        // Reads Event 37 messages and extracts the max "for N seconds" duration
        private static readonly Regex ThrottleSec = new Regex(@"for\s+(\d+)\s+seconds", RegexOptions.Compiled);

        private void ReadThrottle(out int count, out double maxSec)
        {
            count = -1; maxSec = 0;
            const string prov = "Microsoft-Windows-Kernel-Processor-Power";
            try
            {
                if (_isLocal)
                {
                    ulong ms = (ulong)((long)_days * 24 * 3600 * 1000);
                    string query = "*[System[Provider[@Name='" + prov + "'] and EventID=37 " +
                                   "and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
                    var eq = new EventLogQuery("System", PathType.LogName, query);
                    count = 0;
                    using (var reader = new EventLogReader(eq))
                    {
                        EventRecord rec;
                        while ((rec = reader.ReadEvent()) != null && count < 2000)
                        {
                            using (rec)
                            {
                                count++;
                                string m = null;
                                try { m = rec.FormatDescription(); } catch { }
                                UpdateMax(m, ref maxSec);
                            }
                        }
                    }
                }
                else
                {
                    ManagementScope scope = BuildScope(@"root\cimv2");
                    string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                    string wql = "SELECT Message FROM Win32_NTLogEvent WHERE Logfile='System' " +
                                 "AND SourceName='" + prov + "' AND EventCode=37 AND TimeGenerated >= '" + cutoff + "'";
                    count = 0;
                    using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(wql)))
                        foreach (ManagementObject o in q.Get())
                        {
                            count++;
                            object v = null; try { v = o["Message"]; } catch { }
                            UpdateMax(v != null ? v.ToString() : null, ref maxSec);
                            if (count >= 2000) break;
                        }
                }
            }
            catch (EventLogNotFoundException) { count = 0; }
            catch (Exception ex) { Logger.Log("Perf.Throttle: " + ex.Message); }
        }

        private static void UpdateMax(string message, ref double maxSec)
        {
            if (string.IsNullOrEmpty(message)) return;
            Match m = ThrottleSec.Match(message);
            double s;
            if (m.Success && double.TryParse(m.Groups[1].Value, out s) && s > maxSec) maxSec = s;
        }

        // Count events from one provider (local EventLogReader / network Win32_NTLogEvent)
        private int CountEvents(string provider, int[] ids)
        {
            return _isLocal ? CountEventsLocal(provider, ids) : CountEventsWmi(provider, ids);
        }

        private int CountEventsLocal(string provider, int[] ids)
        {
            try
            {
                ulong ms = (ulong)((long)_days * 24 * 3600 * 1000);
                var idClauses = new List<string>();
                foreach (int id in ids) idClauses.Add("EventID=" + id);
                string query = "*[System[Provider[@Name='" + provider + "'] and (" +
                               string.Join(" or ", idClauses.ToArray()) + ") " +
                               "and TimeCreated[timediff(@SystemTime) <= " + ms + "]]]";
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
            catch (Exception ex) { Logger.Log("Perf.CountLocal " + provider + ": " + ex.Message); return -1; }
        }

        private int CountEventsWmi(string provider, int[] ids)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\cimv2");
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                var idClauses = new List<string>();
                foreach (int id in ids) idClauses.Add("EventCode=" + id);
                string wql = "SELECT EventCode FROM Win32_NTLogEvent WHERE Logfile='System' " +
                             "AND SourceName='" + provider + "' AND (" + string.Join(" OR ", idClauses.ToArray()) +
                             ") AND TimeGenerated >= '" + cutoff + "'";
                int c = 0;
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(wql)))
                    foreach (ManagementObject o in q.Get()) { c++; if (c >= 1000) break; }
                return c;
            }
            catch (Exception ex) { Logger.Log("Perf.CountWmi " + provider + ": " + ex.Message); return -1; }
        }

        // ── Slow-boot culprits (local only) ───────────────────────────────────
        private void CollectSlowBoot(List<PerfItem> items)
        {
            if (!_isLocal)
            {
                items.Add(new PerfItem { Name = "Slow-boot culprits",
                    Value = "Local mode only (modern event channel)", Level = "ok" });
                return;
            }
            try
            {
                var eq = new EventLogQuery(
                    "Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName,
                    "*[System[(EventID=100 or EventID=101 or EventID=102 or EventID=103)]]");
                eq.ReverseDirection = true;

                int c = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && c < 60)
                    {
                        using (rec)
                        {
                            c++;
                            Dictionary<string, string> data = ParseEventData(rec);
                            AddSlowStart(rec.Id, data);
                        }
                    }
                }

                SlowStart = GroupCulprits(SlowStart);   // collapse per-boot repeats into one row + count

                // Overall boot time (Event 100)
                if (_gotBoot && _bootTimeMs > 0)
                    items.Add(new PerfItem
                    {
                        Name = "Last boot time",
                        Value = Math.Round(_bootTimeMs / 1000.0, 1) + " s total" +
                                (_mainPathMs > 0 ? " (main path " + Math.Round(_mainPathMs / 1000.0, 1) + " s)" : ""),
                        Level = _mainPathMs > 60000 ? "warn" : "ok",
                        Source = "Diagnostics-Performance/Operational · Event 100 (BootTime/MainPathBootTime)"
                    });

                items.Add(new PerfItem
                {
                    Name = "Slow-boot culprits",
                    Value = SlowStart.Count == 0
                        ? "None recorded - boot not degraded"
                        : SlowStart.Count + " found (see list below)",
                    Level = SlowStart.Count == 0 ? "ok" : "warn",
                    Source = "Diagnostics-Performance/Operational · Event 101/102/103"
                });
            }
            catch (EventLogNotFoundException)
            {
                items.Add(new PerfItem { Name = "Slow-boot culprits",
                    Value = "Diagnostics-Performance log not enabled", Level = "ok" });
            }
            catch (UnauthorizedAccessException)
            {
                items.Add(new PerfItem { Name = "Slow-boot culprits",
                    Value = "requires administrator", Level = "warn" });
            }
        }

        // ── Slow-shutdown culprits (local only) ───────────────────────────────
        // Microsoft-Windows-Diagnostics-Performance/Operational logs a degraded
        // shutdown the same way it logs a slow boot, but with event IDs 200-203:
        //   200 = overall shutdown time, 201 = application, 202 = driver, 203 = service.
        // These NAME what delayed the shutdown — the key evidence for a PC that
        // is slow to (or won't) power off. Note: a shutdown that fully hangs and
        // is force-powered-off may never let Windows finish writing this event.
        private void CollectSlowShutdown(List<PerfItem> items)
        {
            if (!_isLocal)
            {
                items.Add(new PerfItem { Name = "Slow-shutdown culprits",
                    Value = "Local mode only (modern event channel)", Level = "ok" });
                return;
            }
            try
            {
                var eq = new EventLogQuery(
                    "Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName,
                    "*[System[(EventID=200 or EventID=201 or EventID=202 or EventID=203)]]");
                eq.ReverseDirection = true;

                int c = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && c < 60)
                    {
                        using (rec)
                        {
                            c++;
                            Dictionary<string, string> data = ParseEventData(rec);
                            AddSlowShutdown(rec.Id, data);
                        }
                    }
                }

                SlowShutdown = GroupCulprits(SlowShutdown);

                if (_gotShut && _shutTimeMs > 0)
                    items.Add(new PerfItem
                    {
                        Name = "Last shutdown time",
                        Value = Math.Round(_shutTimeMs / 1000.0, 1) + " s total",
                        Level = _shutTimeMs > 60000 ? "warn" : "ok",
                        Source = "Diagnostics-Performance/Operational · Event 200 (ShutdownTime)"
                    });

                items.Add(new PerfItem
                {
                    Name = "Slow-shutdown culprits",
                    Value = SlowShutdown.Count == 0
                        ? "None recorded - shutdown not degraded"
                        : SlowShutdown.Count + " found (see list below)",
                    Level = SlowShutdown.Count == 0 ? "ok" : "warn",
                    Source = "Diagnostics-Performance/Operational · Event 201/202/203"
                });
            }
            catch (EventLogNotFoundException)
            {
                items.Add(new PerfItem { Name = "Slow-shutdown culprits",
                    Value = "Diagnostics-Performance log not enabled", Level = "ok" });
            }
            catch (UnauthorizedAccessException)
            {
                items.Add(new PerfItem { Name = "Slow-shutdown culprits",
                    Value = "requires administrator", Level = "warn" });
            }
        }

        private void AddSlowShutdown(int id, Dictionary<string, string> d)
        {
            if (id == 200)
            {
                // Event 200 = overall shutdown performance (most recent first).
                if (!_gotShut)
                {
                    _shutTimeMs = ParseD(Val(d, "ShutdownTime"));
                    if (_shutTimeMs <= 0) _shutTimeMs = ParseD(Val(d, "TotalTime"));
                    _gotShut = true;
                }
                return;
            }

            string name = Val(d, "FriendlyName");
            if (string.IsNullOrEmpty(name)) name = Val(d, "Name");
            if (string.IsNullOrEmpty(name)) return;

            string kind = id == 201 ? "Application" : id == 202 ? "Driver" : "Service";

            double ms = ParseD(Val(d, "TotalTime"));
            if (ms <= 0) ms = ParseD(Val(d, "DegradationTime"));
            if (ms < 1000) return;  // ignore sub-second noise

            SlowShutdown.Add(new SlowStartItem
            {
                Name   = name,
                Kind   = kind,
                Impact = Math.Round(ms / 1000.0, 1) + " s"
            });
        }

        // Group culprits by name: one row per app, worst impact + how many times it hit
        private List<SlowStartItem> GroupCulprits(List<SlowStartItem> src)
        {
            var order = new List<string>();
            var map = new Dictionary<string, SlowStartItem>();
            foreach (SlowStartItem s in src)
            {
                string key = (s.Name ?? "").ToLowerInvariant();
                SlowStartItem g;
                if (!map.TryGetValue(key, out g))
                {
                    s.Count = 1; map[key] = s; order.Add(key);
                }
                else
                {
                    g.Count++;
                    if (ImpactMs(s.Impact) > ImpactMs(g.Impact)) g.Impact = s.Impact;
                }
            }
            var grouped = new List<SlowStartItem>();
            foreach (string k in order) grouped.Add(map[k]);
            grouped.Sort(delegate(SlowStartItem a, SlowStartItem b)
            { return ImpactMs(b.Impact).CompareTo(ImpactMs(a.Impact)); });
            if (grouped.Count > 15) grouped.RemoveRange(15, grouped.Count - 15);
            return grouped;
        }

        private void AddSlowStart(int id, Dictionary<string, string> d)
        {
            if (id == 100)
            {
                // Event 100 = overall boot performance. ReverseDirection means the
                // first one we see is the most recent boot.
                if (!_gotBoot)
                {
                    _bootTimeMs = ParseD(Val(d, "BootTime"));
                    _mainPathMs = ParseD(Val(d, "MainPathBootTime"));
                    _gotBoot = true;
                }
                return;
            }

            string name = Val(d, "FriendlyName");
            if (string.IsNullOrEmpty(name)) name = Val(d, "Name");
            if (string.IsNullOrEmpty(name)) return;

            string kind = id == 101 ? "Application" : id == 102 ? "Driver" : "Service";

            // TotalTime / DegradationTime are in ms
            double ms = ParseD(Val(d, "TotalTime"));
            if (ms <= 0) ms = ParseD(Val(d, "DegradationTime"));
            if (ms < 1000) return;  // ignore sub-second noise

            SlowStart.Add(new SlowStartItem
            {
                Name   = name,
                Kind   = kind,
                Impact = Math.Round(ms / 1000.0, 1) + " s"
            });
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private static Dictionary<string, string> ParseEventData(EventRecord rec)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string xml = rec.ToXml();
                foreach (Match m in Regex.Matches(xml,
                    "<Data\\s+Name=['\"]([^'\"]+)['\"]>(.*?)</Data>", RegexOptions.Singleline))
                    map[m.Groups[1].Value] = m.Groups[2].Value;
            }
            catch { }
            return map;
        }

        private static string Val(Dictionary<string, string> d, string key)
        {
            string v;
            return d.TryGetValue(key, out v) ? v : "";
        }

        private static double ParseD(string s)
        {
            double v;
            return double.TryParse(s, out v) ? v : 0;
        }

        private static double ImpactMs(string impact)
        {
            if (string.IsNullOrEmpty(impact)) return 0;
            var digits = new System.Text.StringBuilder();
            foreach (char c in impact) if (char.IsDigit(c) || c == '.' || c == ',') digits.Append(c == ',' ? '.' : c);
            double v;
            return double.TryParse(digits.ToString(), System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private ManagementScope BuildScope(string ns)
        {
            if (_isLocal)
            {
                var s = new ManagementScope(@"\\.\" + ns);
                s.Connect();
                return s;
            }
            var opts = new ConnectionOptions
            {
                Username = _settings.Username, Password = _settings.Password,
                Impersonation = ImpersonationLevel.Impersonate,
                Authentication = AuthenticationLevel.PacketPrivacy
            };
            var ms = new ManagementScope(@"\\" + _settings.TargetIp + @"\" + ns, opts);
            ms.Connect();
            return ms;
        }

        private static double GetD(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? Convert.ToDouble(v) : 0; } catch { return 0; }
        }

        private static string GetS(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; }
        }
    }
}

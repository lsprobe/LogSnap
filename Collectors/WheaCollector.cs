using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // WHEA (Windows Hardware Error Architecture) events from the System log.
    // Provider: Microsoft-Windows-WHEA-Logger
    //   Corrected errors (Warning) = early signs of failing RAM / CPU / PCIe
    //   Fatal errors (Error/Critical) = uncorrectable hardware faults (cause BSOD 0x124)
    public class WheaCollector
    {
        private readonly string _machineName;  // null = local
        private readonly bool _isLocal;
        private readonly int _days;
        private readonly ManagementScope _scope;  // network mode only; local path never uses it

        public WheaCollector(string machineName, bool isLocal, int days = 90, ManagementScope scope = null)
        {
            _machineName = machineName;
            _isLocal     = isLocal;
            _days        = days;
            _scope       = scope;
        }

        public List<HardwareError> Collect()
        {
            // Network mode reads WHEA events over the already-working WMI channel.
            // Local mode is untouched (uses EventLogReader below).
            if (!_isLocal) return CollectViaWmi();

            var result = new List<HardwareError>();
            ulong msWindow = (ulong)((long)_days * 24 * 3600 * 1000);

            string query = "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger']" +
                           " and TimeCreated[timediff(@SystemTime) <= " + msWindow + "]]]";

            try
            {
                EventLogSession session = _isLocal
                    ? new EventLogSession()
                    : new EventLogSession(_machineName);

                var eq = new EventLogQuery("System", PathType.LogName, query)
                {
                    Session          = session,
                    ReverseDirection = true
                };

                int count = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null && count < 300)
                    {
                        using (rec)
                        {
                            string dt = rec.TimeCreated.HasValue
                                ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "";

                            // Level: 1=Critical, 2=Error -> fatal; 3=Warning -> corrected
                            byte level = rec.Level.HasValue ? rec.Level.Value : (byte)0;
                            bool fatal = (level == 1 || level == 2);

                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }
                            desc = CleanText(desc);

                            result.Add(new HardwareError
                            {
                                DateTime    = dt,
                                EventId     = rec.Id.ToString(),
                                Severity    = SeverityText(level, rec.Id),
                                Component   = DetectComponent(desc),
                                Description = desc,
                                IsFatal     = fatal
                            });
                            count++;
                        }
                    }
                }
                session.Dispose();
                Logger.Log("WheaCollector: " + result.Count + " hardware error events");
            }
            catch (Exception ex)
            {
                // No WHEA log / no events / access denied — treated as "no errors"
                Logger.Log("WheaCollector skipped: " + ex.Message);
            }

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));
            return result;
        }

        // ── Network path: Win32_NTLogEvent over WMI ───────────────────────────
        // WHEA-Logger lives in the classic System log, so Win32_NTLogEvent can read it.
        // EventType: 1=Error -> fatal, 2=Warning -> corrected.
        private List<HardwareError> CollectViaWmi()
        {
            var result = new List<HardwareError>();
            if (_scope == null) return result;

            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                string wql =
                    "SELECT TimeGenerated, EventCode, EventType, Message FROM Win32_NTLogEvent " +
                    "WHERE Logfile='System' AND SourceName='Microsoft-Windows-WHEA-Logger' " +
                    "AND TimeGenerated >= '" + cutoff + "'";

                using (var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery(wql)))
                {
                    int count = 0;
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (count >= 300) break;

                        int eventType = 0;
                        try { object v = obj["EventType"]; if (v != null) eventType = Convert.ToInt32(v); } catch { }
                        int code = 0;
                        try { object v = obj["EventCode"]; if (v != null) code = Convert.ToInt32(v); } catch { }

                        bool fatal = (eventType == 1);  // 1=Error, 2=Warning
                        string sev = eventType == 1 ? "Error (fatal)"
                                   : eventType == 2 ? "Warning (corrected)"
                                   : "Info";
                        string desc = CleanText(GetStr(obj, "Message"));

                        result.Add(new HardwareError
                        {
                            DateTime    = ParseDmtf(GetStr(obj, "TimeGenerated")),
                            EventId     = code.ToString(),
                            Severity    = sev,
                            Component   = DetectComponent(desc),
                            Description = desc,
                            IsFatal     = fatal
                        });
                        count++;
                    }
                }
                Logger.Log("WheaCollector.WMI: " + result.Count + " hardware error events");
            }
            catch (Exception ex)
            {
                Logger.Log("WheaCollector.WMI skipped: " + ex.Message);
            }

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));
            return result;
        }

        private static string GetStr(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; }
        }

        private string ParseDmtf(string dmtf)
        {
            if (string.IsNullOrEmpty(dmtf)) return "";
            try { return ManagementDateTimeConverter.ToDateTime(dmtf).ToString("yyyy-MM-dd HH:mm"); }
            catch { return dmtf; }
        }

        private string SeverityText(byte level, int eventId)
        {
            if (level == 1) return "Critical (fatal)";
            if (level == 2) return "Error (fatal)";
            if (level == 3) return "Warning (corrected)";
            // Fallback by known event IDs when level missing
            switch (eventId)
            {
                case 1:
                case 18:
                case 20:
                case 23: return "Fatal";
                case 17:
                case 19:
                case 41:
                case 46:
                case 47: return "Corrected";
                default: return "Info";
            }
        }

        // Best-effort component detection from the rendered message
        private string DetectComponent(string text)
        {
            if (string.IsNullOrEmpty(text)) return "—";
            string low = text.ToLowerInvariant();
            if (low.Contains("memory") || low.Contains("dimm") || low.Contains("dram")) return "Memory (RAM)";
            if (low.Contains("processor") || low.Contains("cache") || low.Contains("machine check") || low.Contains("cpu")) return "Processor (CPU)";
            if (low.Contains("pci express") || low.Contains("pcie") || low.Contains("root port")) return "PCI Express";
            if (low.Contains("bus") || low.Contains("interconnect")) return "Bus / Interconnect";
            return "—";
        }

        private string CleanText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace("\r\n", " ").Replace("\n", " ").Replace("\t", " ").Trim();
            while (text.Contains("  ")) text = text.Replace("  ", " ");
            return text.Length > 1000 ? text.Substring(0, 1000) + "..." : text;
        }
    }
}

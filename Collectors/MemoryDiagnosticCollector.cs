using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Windows Memory Diagnostic (mdsched.exe) results from the System event log.
    // Provider: Microsoft-Windows-MemoryDiagnostics-Results
    //   1201 / 1101 = Information -> test completed, no errors
    //   1102        = Error       -> memory errors detected (failing RAM)
    // Only the LATEST result matters (a later clean re-test supersedes an old fail).
    // The "no errors" result is Information-level, so no other collector surfaces it
    // (Crash/Logs only takes Level 1-2); this collector exists to show the pass case
    // and to correctly elevate a 1102 failure as a hardware problem.
    public class MemoryDiagnosticCollector
    {
        private readonly string _machineName;  // null = local
        private readonly bool _isLocal;
        private readonly ManagementScope _scope;  // network mode only

        private const string Provider = "Microsoft-Windows-MemoryDiagnostics-Results";

        public MemoryDiagnosticCollector(string machineName, bool isLocal, ManagementScope scope)
        {
            _machineName = machineName;
            _isLocal     = isLocal;
            _scope       = scope;
        }

        public MemoryDiagnostic Collect()
        {
            var md = new MemoryDiagnostic { WasRun = false };
            if (!_isLocal) return CollectViaWmi(md);

            try
            {
                EventLogSession session = new EventLogSession();
                var eq = new EventLogQuery("System", PathType.LogName,
                    "*[System[Provider[@Name='" + Provider + "']]]")
                {
                    Session          = session,
                    ReverseDirection = true   // newest first
                };

                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec = reader.ReadEvent();   // first = latest result
                    if (rec != null)
                    {
                        using (rec)
                        {
                            string dt = rec.TimeCreated.HasValue
                                ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "";
                            byte level = rec.Level.HasValue ? rec.Level.Value : (byte)0;
                            string desc = "";
                            try { object o = rec.FormatDescription(); if (o != null) desc = o.ToString(); } catch { }
                            Fill(md, rec.Id, level, dt, desc);
                        }
                    }
                }
                session.Dispose();
                Logger.Log("MemoryDiagnosticCollector: run=" + md.WasRun + " errors=" + md.HasErrors);
            }
            catch (Exception ex)
            {
                // No provider / no test ever run / access denied -> WasRun stays false.
                Logger.Log("MemoryDiagnosticCollector skipped: " + ex.Message);
            }
            return md;
        }

        // ── Network path: Win32_NTLogEvent over WMI ───────────────────────────
        private MemoryDiagnostic CollectViaWmi(MemoryDiagnostic md)
        {
            if (_scope == null) return md;
            try
            {
                string wql =
                    "SELECT TimeGenerated, EventCode, EventType, Message FROM Win32_NTLogEvent " +
                    "WHERE Logfile='System' AND SourceName='" + Provider + "'";

                string bestDmtf = null;
                using (var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery(wql)))
                foreach (ManagementObject obj in searcher.Get())
                {
                    string tg = GetStr(obj, "TimeGenerated");
                    if (bestDmtf != null && string.Compare(tg, bestDmtf, StringComparison.Ordinal) <= 0)
                        continue;   // keep only the newest
                    bestDmtf = tg;

                    int code = 0;
                    try { object v = obj["EventCode"]; if (v != null) code = Convert.ToInt32(v); } catch { }
                    int etype = 0;   // Win32_NTLogEvent EventType: 1=Error, 3=Information
                    try { object v = obj["EventType"]; if (v != null) etype = Convert.ToInt32(v); } catch { }
                    byte level = (byte)(etype == 1 ? 2 : 4);   // map to event Level
                    Fill(md, code, level, ParseDmtf(tg), CleanText(GetStr(obj, "Message")));
                }
                Logger.Log("MemoryDiagnosticCollector.WMI: run=" + md.WasRun + " errors=" + md.HasErrors);
            }
            catch (Exception ex)
            {
                Logger.Log("MemoryDiagnosticCollector.WMI skipped: " + ex.Message);
            }
            return md;
        }

        // Classify a result event. Error level (or Event 1102) => memory errors found.
        private static void Fill(MemoryDiagnostic md, int eventId, byte level, string date, string desc)
        {
            bool errors = (level == 1 || level == 2 || eventId == 1102);
            md.WasRun    = true;
            md.LastRun   = date;
            md.EventId   = eventId.ToString();
            md.HasErrors = errors;
            md.Result    = errors ? "Errors detected" : "No errors detected";
            md.Detail    = CleanText(desc);
            md.Source    = "System event log · " + Provider + " · Event " + eventId +
                           " (Level " + level + ")";
        }

        private static string GetStr(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; }
        }

        private static string ParseDmtf(string dmtf)
        {
            if (string.IsNullOrEmpty(dmtf)) return "";
            try { return ManagementDateTimeConverter.ToDateTime(dmtf).ToString("yyyy-MM-dd HH:mm"); }
            catch { return dmtf; }
        }

        private static string CleanText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ");
            while (s.IndexOf("  ", StringComparison.Ordinal) >= 0) s = s.Replace("  ", " ");
            return s.Trim();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class CrashLogsCollector
    {
        private readonly string _machineName;
        private readonly bool _isLocal;
        private readonly int _hours;
        private readonly ManagementScope _scope;  // network mode only; local path never uses it

        public CrashLogsCollector(string machineName, bool isLocal, int hours = 48, ManagementScope scope = null)
        {
            _machineName = machineName;
            _isLocal = isLocal;
            _hours = hours;
            _scope = scope;
        }

        public List<CrashEvent> CollectEvents()
        {
            // Network mode reads the event log over the already-working WMI channel.
            // Local mode is untouched (uses EventLogReader below).
            if (!_isLocal) return CollectEventsViaWmi();

            var result = new List<CrashEvent>();
            ulong msWindow = (ulong)(_hours * 3600000);

            string[] logNames = { "System", "Application" };
            foreach (string logName in logNames)
            {
                string queryStr = "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= " + msWindow + "]]]";
                try
                {
                    EventLogSession session = _isLocal
                        ? new EventLogSession()
                        : new EventLogSession(_machineName);

                    var eq = new EventLogQuery(logName, PathType.LogName, queryStr)
                    {
                        Session = session,
                        ReverseDirection = true
                    };

                    using (var reader = new EventLogReader(eq))
                    {
                        EventRecord rec;
                        int count = 0;
                        while ((rec = reader.ReadEvent()) != null && count < 100)
                        {
                            using (rec)
                            {
                                string desc = "";
                                try { desc = rec.FormatDescription() ?? ""; } catch { }

                                result.Add(new CrashEvent
                                {
                                    DateTime    = rec.TimeCreated.HasValue ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "",
                                    Description = TruncateDescription(desc),
                                    Type        = rec.Level == 1 ? "Critical" : "Error",
                                    EventId     = rec.Id.ToString(),
                                    FileName    = logName
                                });
                            }
                            count++;
                        }
                    }
                    session.Dispose();
                }
                catch { }
            }

            AddTargetedLocal(result, msWindow);   // app crashes/hangs, WER, logon/GP/time companions

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));
            return GroupCrashes(result);
        }

        // High-value events that are NOT Level 1/2 (WER is Info; Netlogon/GP/Time are
        // Warning). Provider-scoped so we never hit the cross-provider EventID collision.
        private void AddTargetedLocal(List<CrashEvent> result, ulong msWindow)
        {
            string tdiff = "TimeCreated[timediff(@SystemTime) <= " + msWindow + "]";
            string appXpath =
                "*[System[((Provider[@Name='Application Error'] and EventID=1000) or " +
                "(Provider[@Name='Application Hang'] and EventID=1002) or " +
                "(Provider[@Name='Windows Error Reporting'] and EventID=1001)) and " + tdiff + "]]";
            string sysXpath =
                "*[System[((Provider[@Name='NETLOGON'] and (EventID=5719 or EventID=5783 or EventID=5722)) or " +
                "(Provider[@Name='Microsoft-Windows-GroupPolicy'] and (EventID=1058 or EventID=1030)) or " +
                "(Provider[@Name='Microsoft-Windows-Time-Service'] and (EventID=129 or EventID=134))) and " + tdiff + "]]";

            AddTargetedFromLog("Application", appXpath, result);
            AddTargetedFromLog("System", sysXpath, result);
        }

        private void AddTargetedFromLog(string logName, string xpath, List<CrashEvent> result)
        {
            try
            {
                EventLogSession session = _isLocal ? new EventLogSession() : new EventLogSession(_machineName);
                var eq = new EventLogQuery(logName, PathType.LogName, xpath) { Session = session, ReverseDirection = true };
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec; int c = 0;
                    while ((rec = reader.ReadEvent()) != null && c < 150)
                    {
                        using (rec)
                        {
                            string desc = "";
                            try { desc = rec.FormatDescription() ?? ""; } catch { }
                            result.Add(new CrashEvent
                            {
                                DateTime    = rec.TimeCreated.HasValue ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "",
                                Description = TruncateDescription(desc),
                                Type        = TargetType(rec.ProviderName, rec.Id),
                                EventId     = rec.Id.ToString(),
                                FileName    = logName
                            });
                        }
                        c++;
                    }
                }
                session.Dispose();
            }
            catch { }
        }

        private static string TargetType(string provider, int id)
        {
            if (id == 1000) return "App crash";
            if (id == 1002) return "App hang";
            if (id == 1001) return "WER report";
            if (provider != null && provider.IndexOf("NETLOGON", StringComparison.OrdinalIgnoreCase) >= 0) return "Netlogon";
            if (provider != null && provider.IndexOf("GroupPolicy", StringComparison.OrdinalIgnoreCase) >= 0) return "Group Policy";
            if (provider != null && provider.IndexOf("Time-Service", StringComparison.OrdinalIgnoreCase) >= 0) return "Time sync";
            return "Event";
        }

        // Collapse identical repeated errors into one row with a count + last-seen date
        private static List<CrashEvent> GroupCrashes(List<CrashEvent> all)
        {
            var order = new List<string>();
            var map = new Dictionary<string, CrashEvent>();
            foreach (var c in all)
            {
                string sig = (c.EventId + "|" + c.FileName + "|" +
                    (c.Description != null && c.Description.Length > 80 ? c.Description.Substring(0, 80) : c.Description))
                    .ToLowerInvariant();
                CrashEvent g;
                if (!map.TryGetValue(sig, out g))
                {
                    c.Count = 1; c.LastSeen = c.DateTime;
                    map[sig] = c; order.Add(sig);
                }
                else
                {
                    g.Count++;
                    if (string.Compare(c.DateTime, g.LastSeen, StringComparison.Ordinal) > 0) g.LastSeen = c.DateTime;
                    if (string.Compare(c.DateTime, g.DateTime, StringComparison.Ordinal) < 0) g.DateTime = c.DateTime;
                }
            }
            var outp = new List<CrashEvent>();
            foreach (string sig in order) outp.Add(map[sig]);
            outp.Sort(delegate(CrashEvent a, CrashEvent b)
            { return string.Compare(b.LastSeen, a.LastSeen, StringComparison.Ordinal); });
            return outp;
        }

        // ── Network path: Win32_NTLogEvent over WMI (classic System+Application logs) ──
        // EventType 1 = Error (also covers Critical, which classic logs report as Error).
        private List<CrashEvent> CollectEventsViaWmi()
        {
            var result = new List<CrashEvent>();
            if (_scope == null) return result;

            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddHours(-_hours));
                string wql =
                    "SELECT TimeGenerated, SourceName, EventCode, Message, Logfile, Type " +
                    "FROM Win32_NTLogEvent " +
                    "WHERE (Logfile='System' OR Logfile='Application') " +
                    "AND EventType=1 AND TimeGenerated >= '" + cutoff + "'";

                using (var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery(wql)))
                {
                    int count = 0;
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (count >= 200) break;
                        string type = GetStr(obj, "Type");
                        result.Add(new CrashEvent
                        {
                            DateTime    = ParseDmtf(GetStr(obj, "TimeGenerated")),
                            Description = TruncateDescription(GetStr(obj, "Message")),
                            Type        = string.IsNullOrEmpty(type) ? "Error" : type,
                            EventId     = GetStr(obj, "EventCode"),
                            FileName    = GetStr(obj, "Logfile")
                        });
                        count++;
                    }
                }
                Logger.Log("CrashLogsCollector.WMI: " + result.Count + " events");
            }
            catch (Exception ex)
            {
                Logger.Log("CrashLogsCollector.WMI skipped: " + ex.Message);
            }

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));
            return GroupCrashes(result);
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

        public List<string> CollectDumpFiles()
        {
            var result = new List<string>();
            string dumpPath = _isLocal
                ? @"C:\Windows\Minidump\"
                : Helpers.SmbHelper.BuildUncPath(_machineName, @"C:\Windows\Minidump\");

            try
            {
                if (Directory.Exists(dumpPath))
                {
                    var files = Directory.GetFiles(dumpPath, "*.dmp");
                    Array.Sort(files);
                    Array.Reverse(files);
                    foreach (var f in files)
                        result.Add(f);
                }
            }
            catch { }

            return result;
        }

        // Copy only the most recent dumps that are not older than maxAgeDays (by file
        // date), newest first, capped. An arbitrary "newest 5" could bundle months-old
        // dumps unrelated to the current issue; this keeps the bundle relevant.
        public void CopyDumpsToOutput(List<string> dumpFiles, string outputFolder, int maxAgeDays)
        {
            string dumpOut = Path.Combine(outputFolder, "dumps");
            Directory.CreateDirectory(dumpOut);

            DateTime cutoff = DateTime.Now.AddDays(-maxAgeDays);
            var recent = new List<string>();
            foreach (var f in dumpFiles)
            {
                try { if (File.GetLastWriteTime(f) >= cutoff) recent.Add(f); }
                catch { }
            }
            recent.Sort(delegate(string a, string b)
            {
                DateTime da, db;
                try { da = File.GetLastWriteTime(a); } catch { da = DateTime.MinValue; }
                try { db = File.GetLastWriteTime(b); } catch { db = DateTime.MinValue; }
                return db.CompareTo(da);   // newest first
            });

            int copied = 0;
            foreach (var f in recent)
            {
                if (copied >= 5) break;
                try
                {
                    string dest = Path.Combine(dumpOut, Path.GetFileName(f));
                    File.Copy(f, dest, true);
                    copied++;
                }
                catch { }
            }
            Logger.Log("CopyDumpsToOutput: copied " + copied + " dump(s) within " + maxAgeDays + " days");
        }

        private string TruncateDescription(string desc)
        {
            if (string.IsNullOrEmpty(desc)) return "";
            desc = desc.Replace("\r\n", " ").Replace("\n", " ");
            return desc.Length > 1000 ? desc.Substring(0, 1000) + "..." : desc;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class ReliabilityCollector
    {
        private readonly ManagementScope _scope;
        private readonly int _days;

        public ReliabilityCollector(ManagementScope scope, int days = 14)
        {
            _scope = scope;
            _days = days;
        }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public List<ReliabilityRecord> Collect()
        {
            var result = new List<ReliabilityRecord>();
            var cutoff = DateTime.Now.AddDays(-_days);
            string cutoffStr = cutoff.ToString("yyyy-MM-dd");

            try
            {
                using (var q = new ManagementObjectSearcher(_scope,
                    new ObjectQuery("SELECT * FROM Win32_ReliabilityRecords")))
                foreach (ManagementObject obj in q.Get())
                {
                    string timeRaw  = GetStr(obj, "TimeGenerated") ?? "";
                    string date     = ParseWmiDate(timeRaw);

                    if (!string.IsNullOrEmpty(date) &&
                        string.Compare(date, cutoffStr, StringComparison.Ordinal) < 0)
                        continue;

                    string sourceName = GetStr(obj, "SourceName") ?? "";
                    string message    = GetStr(obj, "Message") ?? "";

                    int eventId = 0;
                    string eventIdStr = GetStr(obj, "EventIdentifier");
                    if (eventIdStr != null) int.TryParse(eventIdStr, out eventId);

                    string type = ClassifyEventType(sourceName, eventId);

                    result.Add(new ReliabilityRecord
                    {
                        Date        = date,
                        SourceName  = sourceName,
                        Description = TruncateMsg(message),
                        EventType   = type
                    });
                }
            }
            catch { }

            return GroupRepeats(result);
        }

        // Collapse identical repeated events into one row with a count + date range,
        // so recurring noise (e.g. an app update failing 40×) becomes one clear signal.
        private static List<ReliabilityRecord> GroupRepeats(List<ReliabilityRecord> all)
        {
            var order = new List<string>();
            var map = new Dictionary<string, ReliabilityRecord>();

            foreach (var r in all)
            {
                string sig = (r.SourceName + "|" + r.EventType + "|" +
                    (r.Description != null && r.Description.Length > 80 ? r.Description.Substring(0, 80) : r.Description))
                    .ToLowerInvariant();

                ReliabilityRecord g;
                if (!map.TryGetValue(sig, out g))
                {
                    r.Count = 1; r.LastSeen = r.Date;
                    map[sig] = r; order.Add(sig);
                }
                else
                {
                    g.Count++;
                    // keep the most recent date as LastSeen, earliest as Date
                    if (string.Compare(r.Date, g.LastSeen, StringComparison.Ordinal) > 0) g.LastSeen = r.Date;
                    if (string.Compare(r.Date, g.Date, StringComparison.Ordinal) < 0) g.Date = r.Date;
                }
            }

            var outp = new List<ReliabilityRecord>();
            foreach (string sig in order) outp.Add(map[sig]);
            // newest activity first
            outp.Sort(delegate(ReliabilityRecord a, ReliabilityRecord b)
            { return string.Compare(b.LastSeen, a.LastSeen, StringComparison.Ordinal); });
            return outp;
        }

        private string ClassifyEventType(string source, int eventId)
        {
            string s = source.ToLowerInvariant();
            if (s.Contains("bugcheck") || s.Contains("bluescreen")) return "BSOD";
            if (s.Contains("msiinstaller") || s.Contains("msi")) return "Install";
            if (s.Contains("windowsupdateclient")) return "Update";
            if (s.Contains("kernel-power")) return "Power";
            if (s.Contains(".net runtime") || s.Contains("application error")) return "AppCrash";
            return "Event";
        }

        private string ParseWmiDate(string wmi)
        {
            if (string.IsNullOrEmpty(wmi) || wmi.Length < 8) return "";
            try
            {
                DateTime dt;
                if (DateTime.TryParseExact(wmi.Substring(0, 8), "yyyyMMdd",
                    null, System.Globalization.DateTimeStyles.None, out dt))
                    return dt.ToString("yyyy-MM-dd");
            }
            catch { }
            return "";
        }

        private string TruncateMsg(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return "";
            msg = msg.Replace("\r\n", " ").Replace("\n", " ");
            return msg.Length > 1000 ? msg.Substring(0, 1000) + "..." : msg;
        }
    }
}

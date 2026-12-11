using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Detects unexpected/dirty shutdowns and BSOD bugcheck markers from the System log.
    //   41   (Kernel-Power)             - system rebooted without clean shutdown.
    //        Classified by its BugcheckCode / PowerButtonTimestamp payload into:
    //        BSOD (bugcheck != 0), power-button/forced off, or ABRUPT POWER LOSS
    //        (bugcheck 0 + no power button) - the latter points to a hardware power
    //        issue (PSU, cooling, cable/outlet, motherboard). Software cannot read the
    //        PSU directly, so repeated abrupt losses are surfaced as a suspicion, not a verdict.
    //   6008 (EventLog)                 - previous shutdown was unexpected
    //   1001 (BugCheck)                 - a bugcheck (BSOD) occurred; message has the stop code
    //   6005/6006 (EventLog)            - clean start / stop (context, not flagged bad)
    public class ShutdownCollector
    {
        private readonly string _machineName;  // null = local
        private readonly bool _isLocal;
        private readonly int _days;
        private readonly ManagementScope _scope;  // network mode only; local path never uses it

        // How many Event 41s were an abrupt power loss (no crash, no power button).
        // Local path only - the network (WMI) path can't read PowerButtonTimestamp reliably.
        public int AbruptPowerLossCount { get; private set; }

        public ShutdownCollector(string machineName, bool isLocal, int days = 30, ManagementScope scope = null)
        {
            _machineName = machineName;
            _isLocal     = isLocal;
            _days        = days;
            _scope       = scope;
        }

        public List<ShutdownEvent> Collect()
        {
            // Network mode reads the System log over the already-working WMI channel.
            // Local mode is untouched (uses EventLogReader below).
            if (!_isLocal) return CollectViaWmi();

            var result = new List<ShutdownEvent>();
            ulong msWindow = (ulong)((long)_days * 24 * 3600 * 1000);

            string query = "*[System[(EventID=41 or EventID=6008 or EventID=1001 or EventID=6005 or EventID=6006)" +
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
                    while ((rec = reader.ReadEvent()) != null && count < 200)
                    {
                        using (rec)
                        {
                            string dt = rec.TimeCreated.HasValue
                                ? rec.TimeCreated.Value.ToString("yyyy-MM-dd HH:mm") : "";

                            string type;
                            string desc;
                            bool bad = MapEvent(rec, out type, out desc);

                            // Skip clean start/stop unless they add context; keep them as info rows
                            result.Add(new ShutdownEvent
                            {
                                DateTime    = dt,
                                EventId     = rec.Id.ToString(),
                                Type        = type,
                                Description = desc,
                                IsBad       = bad
                            });
                            count++;
                        }
                    }
                }
                session.Dispose();
                Logger.Log("ShutdownCollector: " + result.Count + " events");
            }
            catch (Exception ex)
            {
                Logger.Log("ShutdownCollector skipped: " + ex.Message);
            }

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));

            // If several abrupt power losses happened, surface the pattern as a hint.
            // Kept as a suspicion, not a verdict - software cannot read the PSU directly.
            if (AbruptPowerLossCount >= 2)
                result.Insert(0, new ShutdownEvent
                {
                    DateTime    = "",
                    EventId     = "-",
                    Type        = "Power pattern",
                    Description = AbruptPowerLossCount + " abrupt power-offs with no crash in the last " + _days +
                                  " days. Software cannot confirm the cause, but this pattern often means a " +
                                  "hardware power issue - check the PSU, cooling, power cable/outlet and motherboard.",
                    IsBad       = true
                });

            return result;
        }

        private bool MapEvent(EventRecord rec, out string type, out string desc)
        {
            switch (rec.Id)
            {
                case 41:
                    long bugcheck, powerButton;
                    bool have41 = Read41(rec, out bugcheck, out powerButton);
                    type = "Kernel-Power";
                    desc = Classify41(have41, bugcheck, powerButton);
                    return true;
                case 6008:
                    type = "Unexpected shutdown";
                    desc = "The previous system shutdown was unexpected";
                    return true;
                case 1001:
                    type = "BugCheck (BSOD)";
                    desc = ExtractBugCheckText(rec);
                    return true;
                case 6005:
                    type = "System started";
                    desc = "Event Log service started (system powered on)";
                    return false;
                case 6006:
                    type = "Clean shutdown";
                    desc = "Event Log service stopped (orderly shutdown)";
                    return false;
                default:
                    type = "Event " + rec.Id;
                    desc = "";
                    return false;
            }
        }

        // Reads the two Event 41 payload fields that tell abrupt power loss apart
        // from a BSOD or a forced power-button shutdown. Returns false if absent.
        private bool Read41(EventRecord rec, out long bugcheck, out long powerButton)
        {
            bugcheck = -1; powerButton = -1;
            try
            {
                string xml = rec.ToXml();
                bugcheck    = GetLongData(xml, "BugcheckCode");
                powerButton = GetLongData(xml, "PowerButtonTimestamp");
            }
            catch { }
            return bugcheck >= 0;
        }

        private static long GetLongData(string xml, string name)
        {
            try
            {
                var m = System.Text.RegularExpressions.Regex.Match(xml,
                    "<Data\\s+Name=['\"]" + name + "['\"]\\s*>\\s*([0-9]+)\\s*</Data>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success) return long.Parse(m.Groups[1].Value);
            }
            catch { }
            return -1;
        }

        // Turns the raw Event 41 into a plain-language cause. Increments
        // AbruptPowerLossCount only for a true abrupt loss (no crash, no power button).
        private string Classify41(bool have41, long bugcheck, long powerButton)
        {
            if (!have41 || bugcheck < 0)
                return "System rebooted after an improper shutdown (power loss, BSOD, or forced restart)";

            if (bugcheck != 0)
                return "System came back from a crash (BSOD, bugcheck 0x" +
                       bugcheck.ToString("X") + ") - see the BSOD Analysis section";

            // bugcheck == 0 means no crash was recorded.
            if (powerButton > 0)
                return "Abrupt shutdown - power button held or forced off (no crash)";

            AbruptPowerLossCount++;
            return "Abrupt power loss - no crash, no clean shutdown. Possible hardware power " +
                   "issue (PSU, cooling, power cable/outlet, or motherboard)";
        }

        private string ExtractBugCheckText(EventRecord rec)
        {
            try
            {
                string msg = rec.FormatDescription();
                if (!string.IsNullOrEmpty(msg))
                {
                    msg = msg.Replace("\r\n", " ").Replace("\n", " ").Trim();
                    return msg.Length > 1000 ? msg.Substring(0, 1000) + "..." : msg;
                }
            }
            catch { }
            return "A BSOD (bugcheck) occurred - see the BSOD Analysis section";
        }

        // ── Network path: Win32_NTLogEvent over WMI ───────────────────────────
        private List<ShutdownEvent> CollectViaWmi()
        {
            var result = new List<ShutdownEvent>();
            if (_scope == null) return result;

            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                string wql =
                    "SELECT TimeGenerated, EventCode, Message, InsertionStrings FROM Win32_NTLogEvent " +
                    "WHERE Logfile='System' " +
                    "AND (EventCode=41 OR EventCode=6008 OR EventCode=1001 OR EventCode=6005 OR EventCode=6006) " +
                    "AND TimeGenerated >= '" + cutoff + "'";

                using (var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery(wql)))
                {
                    int count = 0;
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (count >= 200) break;
                        int code = 0;
                        try { object v = obj["EventCode"]; if (v != null) code = Convert.ToInt32(v); } catch { }

                        string type, desc;
                        bool bad;
                        if (code == 41)
                        {
                            type = "Kernel-Power";
                            desc = Classify41Wmi(obj);
                            bad  = true;
                        }
                        else
                        {
                            bad = MapByCode(code, GetStr(obj, "Message"), out type, out desc);
                        }

                        result.Add(new ShutdownEvent
                        {
                            DateTime    = ParseDmtf(GetStr(obj, "TimeGenerated")),
                            EventId     = code.ToString(),
                            Type        = type,
                            Description = desc,
                            IsBad       = bad
                        });
                        count++;
                    }
                }
                Logger.Log("ShutdownCollector.WMI: " + result.Count + " events");
            }
            catch (Exception ex)
            {
                Logger.Log("ShutdownCollector.WMI skipped: " + ex.Message);
            }

            result.Sort((a, b) => string.Compare(b.DateTime, a.DateTime, StringComparison.Ordinal));
            return result;
        }

        // Same mapping as MapEvent but driven by event code + WMI message text
        private bool MapByCode(int code, string message, out string type, out string desc)
        {
            switch (code)
            {
                case 41:
                    type = "Kernel-Power";
                    desc = "System rebooted after an improper shutdown (power loss, BSOD, or forced restart)";
                    return true;
                case 6008:
                    type = "Unexpected shutdown";
                    desc = "The previous system shutdown was unexpected";
                    return true;
                case 1001:
                    type = "BugCheck (BSOD)";
                    desc = CleanMessage(message, "A BSOD (bugcheck) occurred - see the BSOD Analysis section");
                    return true;
                case 6005:
                    type = "System started";
                    desc = "Event Log service started (system powered on)";
                    return false;
                case 6006:
                    type = "Clean shutdown";
                    desc = "Event Log service stopped (orderly shutdown)";
                    return false;
                default:
                    type = "Event " + code;
                    desc = "";
                    return false;
            }
        }

        // Network best-effort: Win32_NTLogEvent exposes the Event 41 payload as
        // InsertionStrings; index 0 is the BugcheckCode. PowerButtonTimestamp sits at
        // a version-dependent index, so over WMI we don't split "forced off" from
        // "power loss" and we don't drive the PSU-pattern counter (local path does that).
        private string Classify41Wmi(ManagementBaseObject obj)
        {
            long bugcheck = -1;
            try
            {
                string[] ins = obj["InsertionStrings"] as string[];
                if (ins != null && ins.Length > 0)
                {
                    long v;
                    if (long.TryParse((ins[0] ?? "").Trim(), out v)) bugcheck = v;
                }
            }
            catch { }

            if (bugcheck < 0)
                return "System rebooted after an improper shutdown (power loss, BSOD, or forced restart)";
            if (bugcheck != 0)
                return "System came back from a crash (BSOD, bugcheck 0x" +
                       bugcheck.ToString("X") + ") - see the BSOD Analysis section";
            return "Abrupt shutdown - no crash recorded (power loss or forced power-off; " +
                   "possible PSU, cooling or power-cable issue)";
        }

        private string CleanMessage(string msg, string fallback)
        {
            if (string.IsNullOrEmpty(msg)) return fallback;
            msg = msg.Replace("\r\n", " ").Replace("\n", " ").Trim();
            return msg.Length > 1000 ? msg.Substring(0, 1000) + "..." : msg;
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
    }
}

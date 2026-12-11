using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Sleep / wake history reconstructed from the System event log, paired into sessions.
    //   Kernel-Power 42        - entering sleep (EffectiveState = sleep vs hibernate, Reason = lid/button)
    //   Kernel-Power 107       - resumed from sleep
    //   Kernel-Power 506/507   - Modern Standby (S0 low power idle) enter / exit
    //   Power-Troubleshooter 1 - resume summary: Sleep Time, Wake Time, Wake Source
    //   Kernel-Power 41        - froze / forced power off
    //   Display 4101           - display driver crash (TDR) => black screen on resume
    //   Kernel-PnP 219         - a device failed its power transition
    // Works locally (EventLogReader) and over the network (Win32_NTLogEvent).
    public class PowerEventsCollector
    {
        private const int MaxSessions = 200;

        // One raw log record, normalised across the local and WMI paths
        private class Raw
        {
            public DateTime Time;
            public int Id;
            public string Provider;
            public string Message;
            public string[] Data;
        }

        // Session under construction (keeps real DateTimes for correlation)
        private class Build
        {
            public DateTime SleepAt;
            public DateTime? WakeAt;
            public string State;
            public string Trigger;
            public string WakeSource;
            public string Result;
            public bool Bad;
        }

        private readonly string _machineName;   // null = local
        private readonly bool _isLocal;
        private readonly int _days;
        private readonly ManagementScope _scope; // network mode only

        public PowerEventsCollector(string machineName, bool isLocal, int days, ManagementScope scope)
        {
            _machineName = machineName;
            _isLocal     = isLocal;
            _days        = days > 0 ? days : 14;
            _scope       = scope;
        }

        public List<PowerSession> Collect()
        {
            var result = new List<PowerSession>();
            try
            {
                List<Raw> raws = _isLocal ? ReadLocal() : ReadWmi();
                raws.Sort(delegate(Raw a, Raw b) { return a.Time.CompareTo(b.Time); });

                List<Build> builds = BuildSessions(raws);
                Classify(builds, raws);

                // Network mode has no PowerConfigCollector, and event 507 often records
                // only "Unknown" for Modern Standby wakes. Ask the remote machine what
                // woke it last (powercfg /lastwake) and fill in the newest session.
                if (!_isLocal && _scope != null)
                {
                    try { FillLastWake(builds); }
                    catch (Exception ex) { Logger.Log("PowerEvents lastwake skipped: " + ex.Message); }
                }

                // newest first
                builds.Reverse();
                int n = 0;
                foreach (Build b in builds)
                {
                    if (n++ >= MaxSessions) break;
                    result.Add(ToSession(b));
                }
                Logger.Log("PowerEventsCollector: " + raws.Count + " events -> " + result.Count + " sessions");
            }
            catch (Exception ex)
            {
                Logger.LogError("PowerEventsCollector", ex);
            }
            return result;
        }

        // ── Local path: EventLogReader ────────────────────────────────────────
        private List<Raw> ReadLocal()
        {
            var list = new List<Raw>();
            ulong msWindow = (ulong)((long)_days * 24 * 3600 * 1000);

            string query =
                "*[System[TimeCreated[timediff(@SystemTime) <= " + msWindow + "] and (" +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and " +
                "(EventID=42 or EventID=107 or EventID=506 or EventID=507 or EventID=41)) or " +
                "(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1) or " +
                "(Provider[@Name='Display'] and EventID=4101) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-PnP'] and EventID=219)" +
                ")]]";

            try
            {
                var eq = new EventLogQuery("System", PathType.LogName, query);
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            if (!rec.TimeCreated.HasValue) continue;
                            var r = new Raw
                            {
                                Time     = rec.TimeCreated.Value,
                                Id       = rec.Id,
                                Provider = rec.ProviderName,
                                Message  = SafeMessage(rec),
                                Data     = SafeProperties(rec)
                            };
                            list.Add(r);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("PowerEventsCollector local read skipped: " + ex.Message);
            }
            return list;
        }

        private static string SafeMessage(EventRecord rec)
        {
            try { return rec.FormatDescription(); }
            catch { return null; }
        }

        private static string[] SafeProperties(EventRecord rec)
        {
            try
            {
                var props = rec.Properties;
                if (props == null || props.Count == 0) return null;
                var arr = new string[props.Count];
                for (int i = 0; i < props.Count; i++)
                {
                    object v = props[i].Value;
                    if (v == null) arr[i] = "";
                    // Format dates deterministically - ToString() would follow the
                    // machine's locale and break parsing on non-US systems.
                    else if (v is DateTime) arr[i] = ((DateTime)v).ToString("o", CultureInfo.InvariantCulture);
                    else arr[i] = v.ToString();
                }
                return arr;
            }
            catch { return null; }
        }

        // ── Network path: Win32_NTLogEvent over WMI ───────────────────────────
        private List<Raw> ReadWmi()
        {
            var list = new List<Raw>();
            if (_scope == null) return list;

            try
            {
                string cutoff = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-_days));
                string wql =
                    "SELECT TimeGenerated, EventCode, SourceName, Message, InsertionStrings " +
                    "FROM Win32_NTLogEvent WHERE Logfile='System' AND TimeGenerated >= '" + cutoff + "' AND (" +
                    "(SourceName='Microsoft-Windows-Kernel-Power' AND " +
                    "(EventCode=42 OR EventCode=107 OR EventCode=506 OR EventCode=507 OR EventCode=41)) OR " +
                    "(SourceName='Microsoft-Windows-Power-Troubleshooter' AND EventCode=1) OR " +
                    "(SourceName='Display' AND EventCode=4101) OR " +
                    "(SourceName='Microsoft-Windows-Kernel-PnP' AND EventCode=219))";

                using (var searcher = new ManagementObjectSearcher(_scope, new ObjectQuery(wql)))
                foreach (ManagementObject obj in searcher.Get())
                {
                    int code = 0;
                    try { object v = obj["EventCode"]; if (v != null) code = Convert.ToInt32(v); } catch { }

                    DateTime t;
                    if (!TryParseDmtf(GetStr(obj, "TimeGenerated"), out t)) continue;

                    string[] ins = null;
                    try { ins = obj["InsertionStrings"] as string[]; } catch { }

                    list.Add(new Raw
                    {
                        Time     = t,
                        Id       = code,
                        Provider = GetStr(obj, "SourceName"),
                        Message  = GetStr(obj, "Message"),
                        Data     = ins
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Log("PowerEventsCollector WMI read skipped: " + ex.Message);
            }
            return list;
        }

        // ── Pair raw events into sleep -> wake sessions ───────────────────────
        private List<Build> BuildSessions(List<Raw> raws)
        {
            var list = new List<Build>();
            Build open = null;

            foreach (Raw r in raws)
            {
                bool isSleep = (r.Id == 42 || r.Id == 506);
                bool isWake  = (r.Id == 107 || r.Id == 507 || (r.Id == 1 && IsPowerTroubleshooter(r)));

                if (isSleep)
                {
                    if (open != null) list.Add(open);
                    open = new Build
                    {
                        SleepAt = r.Time,
                        State   = (r.Id == 506) ? "Modern Standby (S0)" : SleepStateFrom(r),
                        Trigger = SleepTriggerFrom(r)
                    };
                }
                else if (isWake)
                {
                    if (open == null)
                    {
                        // A resume with no matching sleep entry in the window.
                        // Power-Troubleshooter carries its own sleep time, so we can still show it.
                        DateTime st;
                        if (r.Id == 1 && TryExtractSleepTime(r, out st))
                        {
                            open = new Build
                            {
                                SleepAt = st,
                                State   = "Sleep (entry not logged)",
                                Trigger = "(not recorded)"
                            };
                        }
                        else continue;
                    }

                    if (!open.WakeAt.HasValue) open.WakeAt = r.Time;

                    if (r.Id == 1)
                    {
                        string src = ExtractLabel(r.Message, "Wake Source");
                        if (string.IsNullOrEmpty(src)) src = GuessWakeSource(r);
                        if (!string.IsNullOrEmpty(src)) open.WakeSource = src;

                        DateTime wt;
                        if (TryExtractWakeTime(r, out wt)) open.WakeAt = wt;
                    }
                    else if (r.Id == 507 && string.IsNullOrEmpty(open.WakeSource))
                    {
                        // Modern Standby exit carries "Reason: Lid." = the lid was opened
                        string reason = RawReason(r);
                        open.WakeSource = !string.IsNullOrEmpty(reason)
                            ? DescribeExitReason(reason)
                            : "Modern Standby exit";
                    }
                }
            }

            if (open != null) list.Add(open);
            return list;
        }

        // ── Network only: fill the wake source from powercfg /lastwake ─────────
        // The event log often leaves the source blank or "Unknown" (typical on
        // Modern Standby). powercfg /lastwake names the device or timer behind the
        // most recent wake, so run it on the remote machine over the existing
        // WMI + SMB channel. It knows only the single latest wake, so it can enrich
        // the newest session only.
        private void FillLastWake(List<Build> builds)
        {
            if (builds == null || builds.Count == 0) return;

            // Newest session that actually resumed (builds are oldest -> newest here)
            Build target = null;
            for (int i = builds.Count - 1; i >= 0; i--)
            {
                if (builds[i].WakeAt.HasValue) { target = builds[i]; break; }
            }
            if (target == null || !IsBlankSource(target.WakeSource)) return;

            bool ok;
            string txt = RemoteExec.Run(_scope, _machineName, "powercfg /lastwake", 20, out ok);
            if (!ok || string.IsNullOrEmpty(txt)) return;

            string src = ParseLastWake(txt);
            if (!string.IsNullOrEmpty(src))
                target.WakeSource = src + " (powercfg /lastwake)";
        }

        // Blank, or the non-answers the event log leaves behind
        private static bool IsBlankSource(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            string t = s.Trim().TrimEnd('.', ' ');
            return t.Length == 0
                || t.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                || t.Equals("Modern Standby exit", StringComparison.OrdinalIgnoreCase);
        }

        // Prefer the friendly device name, else the type (Wake Timer, Button).
        // "Type: Device" is noise next to a real name, so it is dropped.
        private static string ParseLastWake(string txt)
        {
            string friendly = FirstGroup(txt, @"Friendly Name:\s*(.+)");
            string type     = FirstGroup(txt, @"Type:\s*(.+)");

            if (!string.IsNullOrEmpty(friendly))
            {
                if (!string.IsNullOrEmpty(type) && !type.Equals("Device", StringComparison.OrdinalIgnoreCase))
                    return friendly + " (" + type + ")";
                return friendly;
            }
            if (!string.IsNullOrEmpty(type)) return type;
            // "Wake History Count - 0" => nothing device-level to add; leave the session as-is.
            return null;
        }

        private static string FirstGroup(string txt, string pattern)
        {
            try
            {
                Match m = Regex.Match(txt, pattern);
                return m.Success ? m.Groups[1].Value.Trim() : null;
            }
            catch { return null; }
        }

        // ── Work out what happened right after each resume ────────────────────
        private void Classify(List<Build> sessions, List<Raw> raws)
        {
            foreach (Build b in sessions)
            {
                if (!b.WakeAt.HasValue)
                {
                    b.Result = "No resume recorded (still asleep, or log gap)";
                    b.Bad    = false;
                    continue;
                }

                DateTime w = b.WakeAt.Value;
                string res = null;
                bool bad = false;

                // Display driver crashed around the resume -> the classic black screen
                if (AnyBetween(raws, 4101, w.AddMinutes(-2), w.AddMinutes(5)))
                {
                    res = "Black screen - display driver crashed (TDR)"; bad = true;
                }
                // A device failed its power transition
                else if (AnyBetween(raws, 219, w.AddMinutes(-2), w.AddMinutes(5)))
                {
                    res = "A device failed to resume"; bad = true;
                }
                // System never came back properly and was forced off
                else if (AnyBetween(raws, 41, w, w.AddMinutes(10)))
                {
                    res = "Froze on resume - forced power off"; bad = true;
                }
                else
                {
                    // Woke and went straight back down. Only a symptom if the machine
                    // did it by itself - a user closing the lid again is not a fault,
                    // and short cycles are normal behaviour on Modern Standby.
                    Raw next = FirstBetween(raws, 42, 506, w.AddSeconds(1), w.AddSeconds(60));
                    if (next != null)
                    {
                        string nextReason = RawReason(next);
                        bool modernStandby = b.State != null &&
                            b.State.IndexOf("Modern Standby", StringComparison.OrdinalIgnoreCase) >= 0;

                        if (IsUserAction(nextReason))
                        {
                            res = "OK - user put it back to sleep (" +
                                  DescribeEntryReason(nextReason).ToLowerInvariant() + ")";
                            bad = false;
                        }
                        else if (modernStandby)
                        {
                            res = "Brief standby cycle (normal for Modern Standby)"; bad = false;
                        }
                        else
                        {
                            res = "Went straight back to sleep"; bad = true;
                        }
                    }
                    else
                    {
                        res = "OK - resumed normally"; bad = false;
                    }
                }

                b.Result = res;
                b.Bad    = bad;
            }
        }

        private static bool AnyBetween(List<Raw> raws, int id, DateTime from, DateTime to)
        {
            foreach (Raw r in raws)
                if (r.Id == id && r.Time >= from && r.Time <= to) return true;
            return false;
        }

        // First event matching either id in the window, so its reason can be inspected
        private static Raw FirstBetween(List<Raw> raws, int idA, int idB, DateTime from, DateTime to)
        {
            foreach (Raw r in raws)
                if ((r.Id == idA || r.Id == idB) && r.Time >= from && r.Time <= to) return r;
            return null;
        }

        private PowerSession ToSession(Build b)
        {
            string dur = "";
            if (b.WakeAt.HasValue)
            {
                TimeSpan ts = b.WakeAt.Value - b.SleepAt;
                if (ts.TotalSeconds >= 0) dur = FormatDuration(ts);
            }

            return new PowerSession
            {
                SleepTime    = b.SleepAt.ToString("yyyy-MM-dd HH:mm"),
                SleepState   = b.State ?? "Sleep",
                SleepTrigger = string.IsNullOrEmpty(b.Trigger) ? "(not recorded)" : b.Trigger,
                WakeTime     = b.WakeAt.HasValue ? b.WakeAt.Value.ToString("yyyy-MM-dd HH:mm") : "-",
                WakeSource   = string.IsNullOrEmpty(b.WakeSource) ? "(not recorded)" : b.WakeSource,
                Duration     = dur,
                ResumeResult = b.Result ?? "",
                IsBad        = b.Bad
            };
        }

        private static string FormatDuration(TimeSpan ts)
        {
            if (ts.TotalDays >= 1)
                return (int)ts.TotalDays + " d " + ts.Hours + " h";
            if (ts.TotalHours >= 1)
                return (int)ts.TotalHours + " h " + ts.Minutes + " min";
            if (ts.TotalMinutes >= 1)
                return (int)ts.TotalMinutes + " min";
            return (int)ts.TotalSeconds + " s";
        }

        // ── Event 42 helpers ──────────────────────────────────────────────────
        // EventData order: TargetState, EffectiveState, Reason, Flags.
        // EffectiveState is what actually happened (hybrid sleep can land on S4).
        private string SleepStateFrom(Raw r)
        {
            int st;
            if (r.Data != null && r.Data.Length > 1 && int.TryParse(r.Data[1], out st)) return StateName(st);
            if (r.Data != null && r.Data.Length > 0 && int.TryParse(r.Data[0], out st)) return StateName(st);
            return "Sleep";
        }

        // These are SYSTEM_POWER_STATE values, NOT S-numbers:
        //   1 PowerSystemWorking, 2 Sleeping1 (S1), 3 Sleeping2 (S2),
        //   4 Sleeping3 (S3), 5 Hibernate (S4), 6 Shutdown (S5)
        // Verified against a real Event 42 (value 4 + message "entering sleep").
        private static string StateName(int s)
        {
            switch (s)
            {
                case 0: return "Unspecified";
                case 1: return "Modern Standby (S0)";
                case 2: return "Sleep (S1)";
                case 3: return "Sleep (S2)";
                case 4: return "Sleep (S3)";
                case 5: return "Hibernate (S4)";
                case 6: return "Shutdown (S5)";
                default: return "Sleep (state " + s + ")";
            }
        }

        // Event 42 renders "Sleep Reason: Button or Lid"; Modern Standby events
        // 506/507 render just "Reason: Lid." - handle both, then fall back to the
        // numeric Reason field on a non-English OS.
        private string SleepTriggerFrom(Raw r)
        {
            string fromMsg = RawReason(r);
            if (!string.IsNullOrEmpty(fromMsg)) return DescribeEntryReason(fromMsg);

            int reason;
            if (r.Data != null && r.Data.Length > 2 && int.TryParse(r.Data[2], out reason))
            {
                switch (reason)
                {
                    case 0: return "Button or Lid";
                    case 2: return "Battery";
                    case 4: return "Application API";
                    case 7: return "System Idle";
                    default: return "Reason code " + reason;
                }
            }
            return "";
        }

        // Reason text from either wording, trailing period stripped
        private static string RawReason(Raw r)
        {
            string s = ExtractLabel(r.Message, "Sleep Reason");
            if (string.IsNullOrEmpty(s)) s = ExtractLabel(r.Message, "Reason");
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim().TrimEnd('.', ' ');
            return s.Length == 0 ? null : s;
        }

        private static string DescribeEntryReason(string reason)
        {
            if (reason.Equals("Lid", StringComparison.OrdinalIgnoreCase)) return "Lid closed";
            return reason;
        }

        private static string DescribeExitReason(string reason)
        {
            if (reason.Equals("Lid", StringComparison.OrdinalIgnoreCase)) return "Lid opened";
            return reason;
        }

        // A sleep the user deliberately caused - not a symptom of anything
        private static bool IsUserAction(string reason)
        {
            if (string.IsNullOrEmpty(reason)) return false;
            return reason.IndexOf("Lid", StringComparison.OrdinalIgnoreCase) >= 0
                || reason.IndexOf("Button", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ── Power-Troubleshooter helpers ──────────────────────────────────────
        private static bool IsPowerTroubleshooter(Raw r)
        {
            return r.Provider != null &&
                   r.Provider.IndexOf("Power-Troubleshooter", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // The two ISO timestamps in the message are language independent:
        // the first is the sleep time, the second the wake time.
        private static readonly Regex IsoTime =
            new Regex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z?", RegexOptions.Compiled);

        private bool TryExtractSleepTime(Raw r, out DateTime value)
        {
            return TryExtractNthTime(r, 0, out value);
        }

        private bool TryExtractWakeTime(Raw r, out DateTime value)
        {
            return TryExtractNthTime(r, 1, out value);
        }

        private bool TryExtractNthTime(Raw r, int index, out DateTime value)
        {
            value = DateTime.MinValue;

            // EventData carries clean values; the rendered message is peppered with
            // Unicode direction marks, so it is only the fallback.
            if (r.Data != null && r.Data.Length > index && TryParseIso(r.Data[index], out value)) return true;

            if (!string.IsNullOrEmpty(r.Message))
            {
                MatchCollection m = IsoTime.Matches(StripMarks(r.Message));
                if (m.Count > index && TryParseIso(m[index].Value, out value)) return true;
            }
            return false;
        }

        // Windows embeds LRM/RLM marks inside rendered timestamps (2025-11-14T...)
        private static string StripMarks(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return s.Replace("‎", "").Replace("‏", "")   // LRM / RLM
                    .Replace("‪", "").Replace("‫", "")   // LRE / RLE
                    .Replace("‬", "");                        // PDF
        }

        private static bool TryParseIso(string s, out DateTime value)
        {
            value = DateTime.MinValue;
            if (string.IsNullOrEmpty(s)) return false;
            DateTime dt;
            if (!DateTime.TryParse(s, CultureInfo.InvariantCulture,
                                   DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out dt))
                return false;
            value = (dt.Kind == DateTimeKind.Utc) ? dt.ToLocalTime() : dt;
            return true;
        }

        // On a non-English OS the "Wake Source" label is translated, so fall back to
        // EventData: the wake source device name is the first long non-numeric field.
        private static string GuessWakeSource(Raw r)
        {
            if (r.Data == null) return null;
            for (int i = 2; i < r.Data.Length; i++)
            {
                string v = r.Data[i];
                if (string.IsNullOrEmpty(v) || v.Length < 8) continue;
                double num;
                if (double.TryParse(v, out num)) continue;
                DateTime dt;
                if (TryParseIso(v, out dt)) continue;
                return v.Length > 120 ? v.Substring(0, 120) + "..." : v;
            }
            return null;
        }

        // Pulls "<label>: value" out of a rendered message (English OS)
        private static string ExtractLabel(string message, string label)
        {
            if (string.IsNullOrEmpty(message)) return null;
            try
            {
                var m = Regex.Match(StripMarks(message), Regex.Escape(label) + @"\s*:\s*(.+)");
                if (!m.Success) return null;
                string v = m.Groups[1].Value.Trim();
                int nl = v.IndexOfAny(new char[] { '\r', '\n' });
                if (nl >= 0) v = v.Substring(0, nl).Trim();
                return v.Length > 120 ? v.Substring(0, 120) + "..." : v;
            }
            catch { return null; }
        }

        // ── Misc ──────────────────────────────────────────────────────────────
        private static string GetStr(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; }
        }

        private static bool TryParseDmtf(string dmtf, out DateTime value)
        {
            value = DateTime.MinValue;
            if (string.IsNullOrEmpty(dmtf)) return false;
            try { value = ManagementDateTimeConverter.ToDateTime(dmtf); return true; }
            catch { return false; }
        }
    }
}

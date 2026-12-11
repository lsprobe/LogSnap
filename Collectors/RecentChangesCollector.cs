using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // "What changed on this machine recently", merged into one timeline so a problem
    // can be correlated with the change that caused it ("broke after driver X").
    //   Apps    - InstalledProgram.InstallDate (already collected)
    //   Updates - WindowsUpdate.Date (already collected)
    //   Tasks   - ScheduledTask.CreatedDate (already collected)
    //   Drivers - C:\Windows\INF\setupapi.dev.log (local; the authoritative install time,
    //             NOT DriverDate which is the driver's build date)
    //   Restore - SystemRestore WMI restore points (local)
    public class RecentChangesCollector
    {
        private readonly AppSettings _settings;
        private readonly bool _isLocal;
        private readonly int _days;
        private readonly DateTime _cutoff;

        public RecentChangesCollector(AppSettings settings, int days)
        {
            _settings = settings;
            _isLocal  = settings.Mode == CollectionMode.Local;
            _days     = days > 0 ? days : 14;
            _cutoff   = DateTime.Now.AddDays(-_days);
        }

        public List<ChangeEvent> Collect(CollectedData data)
        {
            var list = new List<ChangeEvent>();
            try
            {
                FromPrograms(data, list);
                FromUpdates(data, list);
                FromTasks(data, list);
                if (_isLocal)
                {
                    FromSetupApiLog(list);
                    FromRestorePoints(list);
                }

                // newest first, de-duplicated by day + text
                list.Sort(delegate(ChangeEvent a, ChangeEvent b)
                { return string.Compare(b.SortKey, a.SortKey, StringComparison.Ordinal); });
                Dedupe(list);
                if (list.Count > 80) list.RemoveRange(80, list.Count - 80);

                Logger.Log("RecentChangesCollector: " + list.Count + " changes in " + _days + " days");
            }
            catch (Exception ex)
            {
                Logger.LogError("RecentChangesCollector", ex);
            }
            return list;
        }

        // ── Already-collected structured sources ──────────────────────────────
        private void FromPrograms(CollectedData data, List<ChangeEvent> list)
        {
            if (data.Programs == null) return;
            foreach (var p in data.Programs)
            {
                DateTime dt;
                if (!TryDate(p.InstallDate, out dt) || dt < _cutoff) continue;
                Add(list, dt, "App", "Installed: " + p.Name +
                    (string.IsNullOrEmpty(p.Version) ? "" : " " + p.Version));
            }
        }

        private void FromUpdates(CollectedData data, List<ChangeEvent> list)
        {
            if (data.Updates == null) return;
            foreach (var u in data.Updates)
            {
                DateTime dt;
                if (!TryDate(u.Date, out dt) || dt < _cutoff) continue;
                string what = !string.IsNullOrEmpty(u.HotFixId) ? u.HotFixId : u.Description;
                Add(list, dt, "Update", "Update installed: " + Trim(what, 90));
            }
        }

        private void FromTasks(CollectedData data, List<ChangeEvent> list)
        {
            if (data.ScheduledTasks == null) return;
            foreach (var t in data.ScheduledTasks)
            {
                DateTime dt;
                if (!TryDate(t.CreatedDate, out dt) || dt < _cutoff) continue;
                Add(list, dt, "Task", "Scheduled task created: " + t.TaskName);
            }
        }

        // ── setupapi.dev.log — real driver install times ──────────────────────
        private void FromSetupApiLog(List<ChangeEvent> list)
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"INF\setupapi.dev.log");
            if (!File.Exists(path)) return;

            var titleRx = new Regex(@">>>\s+\[(.+?)\]", RegexOptions.Compiled);
            var startRx = new Regex(@">>>\s+Section start (\d{4}/\d{2}/\d{2} \d{2}:\d{2}:\d{2})", RegexOptions.Compiled);

            try
            {
                using (var sr = new StreamReader(path))
                {
                    string line;
                    string pendingTitle = null;
                    while ((line = sr.ReadLine()) != null)
                    {
                        Match tm = titleRx.Match(line);
                        if (tm.Success) { pendingTitle = tm.Groups[1].Value; continue; }

                        Match sm = startRx.Match(line);
                        if (!sm.Success || pendingTitle == null) continue;

                        DateTime dt;
                        if (!DateTime.TryParseExact(sm.Groups[1].Value, "yyyy/MM/dd HH:mm:ss",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)) { pendingTitle = null; continue; }

                        if (dt >= _cutoff && IsDriverInstall(pendingTitle))
                            Add(list, dt, "Driver", "Driver installed: " + CleanTitle(pendingTitle));

                        pendingTitle = null;
                    }
                }
            }
            catch (Exception ex) { Logger.Log("RecentChanges.setupapi: " + ex.Message); }
        }

        // Real driver-package additions, not every USB re-enumeration
        private static bool IsDriverInstall(string title)
        {
            return title.IndexOf("Import Driver Package", StringComparison.OrdinalIgnoreCase) >= 0
                || title.IndexOf("SetupCopyOEMInf", StringComparison.OrdinalIgnoreCase) >= 0
                || title.IndexOf("Driver Install", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string CleanTitle(string title)
        {
            // Keep the meaningful tail (INF name / package), drop the verb prefix
            int dash = title.IndexOf(" - ");
            string s = dash > 0 ? title.Substring(dash + 3) : title;
            return Trim(s, 90);
        }

        // ── System restore points ─────────────────────────────────────────────
        private void FromRestorePoints(List<ChangeEvent> list)
        {
            try
            {
                var scope = new ManagementScope(@"\\.\root\default");
                scope.Connect();
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT Description, CreationTime FROM SystemRestore")))
                foreach (ManagementObject o in q.Get())
                {
                    DateTime dt;
                    if (!TryRestoreTime(GetS(o, "CreationTime"), out dt) || dt < _cutoff) continue;
                    Add(list, dt, "Restore", "Restore point: " + GetS(o, "Description"));
                }
            }
            catch (Exception ex) { Logger.Log("RecentChanges.restore: " + ex.Message); }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private void Add(List<ChangeEvent> list, DateTime dt, string type, string desc)
        {
            list.Add(new ChangeEvent
            {
                Date = dt.ToString(dt.TimeOfDay.Ticks == 0 ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm"),
                Type = type,
                Description = desc,
                SortKey = dt.ToString("yyyyMMddHHmm")
            });
        }

        private static void Dedupe(List<ChangeEvent> list)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                string key = list[i].SortKey.Substring(0, 8) + "|" +
                             (list[i].Description.Length > 40 ? list[i].Description.Substring(0, 40) : list[i].Description);
                if (!seen.Add(key)) list.RemoveAt(i);
            }
        }

        private static bool TryDate(string s, out DateTime dt)
        {
            dt = DateTime.MinValue;
            if (string.IsNullOrEmpty(s) || s == "N/A" || s == "Never") return false;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
        }

        private static bool TryRestoreTime(string s, out DateTime dt)
        {
            dt = DateTime.MinValue;
            if (string.IsNullOrEmpty(s) || s.Length < 14) return false;
            return DateTime.TryParseExact(s.Substring(0, 14), "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out dt);
        }

        private static string Trim(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > max ? s.Substring(0, max) + "…" : s;
        }

        private static string GetS(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; } }
    }
}

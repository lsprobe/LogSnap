using System;
using System.Collections.Generic;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class ScheduledTasksCollector
    {
        private readonly ManagementScope _cimv2Scope;
        private readonly AppSettings _settings;
        private static readonly int _recentDays = 30;

        public ScheduledTasksCollector(ManagementScope cimv2Scope, AppSettings settings)
        {
            _cimv2Scope = cimv2Scope;
            _settings   = settings;
        }

        public List<ScheduledTask> Collect()
        {
            var result = new List<ScheduledTask>();

            // Primary: Task Scheduler COM API (Schedule.Service) — same data as the
            // Task Scheduler MMC: LastRunTime, NextRunTime, LastTaskResult, Author, Date
            try
            {
                CollectViaCom(result);
            }
            catch (Exception ex)
            {
                Logger.LogError("ScheduledTasksCollector.COM", ex);
            }

            // Fallback: MSFT_ScheduledTask WMI (gives name/state/created but not run times)
            if (result.Count == 0)
            {
                Logger.Log("ScheduledTasksCollector: COM gave 0, trying MSFT_ScheduledTask WMI");
                try { CollectViaWmi(result); }
                catch (Exception ex) { Logger.LogError("ScheduledTasksCollector.WMI", ex); }
            }

            Logger.Log("ScheduledTasksCollector: total " + result.Count + " tasks");
            result.Sort((a, b) => string.Compare(b.CreatedDate, a.CreatedDate, StringComparison.Ordinal));
            return result;
        }

        // ── Task Scheduler COM API ────────────────────────────────────────────

        private void CollectViaCom(List<ScheduledTask> result)
        {
            Type svcType = Type.GetTypeFromProgID("Schedule.Service");
            if (svcType == null)
            {
                Logger.Log("ScheduledTasksCollector.COM: Schedule.Service not available");
                return;
            }

            object svc = Activator.CreateInstance(svcType);
            try
            {
                // Connect: local = all-missing args; remote = (server, user, domain, password)
                object[] connectArgs;
                if (_settings.Mode == CollectionMode.Local)
                {
                    connectArgs = new object[] { Type.Missing, Type.Missing, Type.Missing, Type.Missing };
                }
                else
                {
                    string user   = _settings.Username ?? "";
                    string domain = "";
                    int slash = user.IndexOf('\\');
                    if (slash >= 0) { domain = user.Substring(0, slash); user = user.Substring(slash + 1); }
                    connectArgs = new object[] { _settings.TargetIp, user, domain, _settings.Password };
                }

                svcType.InvokeMember("Connect", BindingFlags.InvokeMethod, null, svc, connectArgs);

                object rootFolder = svcType.InvokeMember(
                    "GetFolder", BindingFlags.InvokeMethod, null, svc, new object[] { "\\" });

                WalkFolder(rootFolder, result);
                Logger.Log("ScheduledTasksCollector.COM: " + result.Count + " tasks");
            }
            finally
            {
                try { Marshal.ReleaseComObject(svc); } catch { }
            }
        }

        private void WalkFolder(object folder, List<ScheduledTask> result)
        {
            Type folderType = folder.GetType();

            // Tasks in this folder (1 = include hidden)
            object tasks = folderType.InvokeMember(
                "GetTasks", BindingFlags.InvokeMethod, null, folder, new object[] { 1 });
            if (tasks != null)
            {
                Type tasksType = tasks.GetType();
                int count = (int)tasksType.InvokeMember("Count", BindingFlags.GetProperty, null, tasks, null);
                for (int i = 1; i <= count; i++)  // COM collections are 1-based
                {
                    object task = null;
                    try
                    {
                        task = tasksType.InvokeMember("Item", BindingFlags.GetProperty, null,
                            tasks, new object[] { i });
                        ScheduledTask st = ReadTask(task);
                        if (st != null) result.Add(st);
                    }
                    catch (Exception ex) { Logger.Log("ScheduledTasksCollector.task[" + i + "]: " + ex.Message); }
                    finally { if (task != null) try { Marshal.ReleaseComObject(task); } catch { } }
                }
                try { Marshal.ReleaseComObject(tasks); } catch { }
            }

            // Sub-folders (0 = no flags)
            object subFolders = folderType.InvokeMember(
                "GetFolders", BindingFlags.InvokeMethod, null, folder, new object[] { 0 });
            if (subFolders != null)
            {
                Type subType = subFolders.GetType();
                int count = (int)subType.InvokeMember("Count", BindingFlags.GetProperty, null, subFolders, null);
                for (int i = 1; i <= count; i++)
                {
                    object sub = null;
                    try
                    {
                        sub = subType.InvokeMember("Item", BindingFlags.GetProperty, null,
                            subFolders, new object[] { i });
                        WalkFolder(sub, result);
                    }
                    catch (Exception ex) { Logger.Log("ScheduledTasksCollector.folder[" + i + "]: " + ex.Message); }
                    finally { if (sub != null) try { Marshal.ReleaseComObject(sub); } catch { } }
                }
                try { Marshal.ReleaseComObject(subFolders); } catch { }
            }
        }

        private ScheduledTask ReadTask(object task)
        {
            Type t = task.GetType();

            string name = GetProp(t, task, "Name");
            string path = GetProp(t, task, "Path");

            int state = 0;
            try
            {
                object s = t.InvokeMember("State", BindingFlags.GetProperty, null, task, null);
                if (s != null) state = Convert.ToInt32(s);
            }
            catch { }

            string lastRun = FormatRunTime(GetDate(t, task, "LastRunTime"), true);
            string nextRun = FormatRunTime(GetDate(t, task, "NextRunTime"), false);

            string lastResult = "";
            bool lastFailed = false;
            try
            {
                object r = t.InvokeMember("LastTaskResult", BindingFlags.GetProperty, null, task, null);
                if (r != null)
                {
                    long code = Convert.ToInt64(r);
                    DecodeTaskResult(code, out lastResult, out lastFailed);
                }
            }
            catch { }

            // Created date + author from Definition.RegistrationInfo
            string created = "";
            string author  = "";
            try
            {
                object def = t.InvokeMember("Definition", BindingFlags.GetProperty, null, task, null);
                if (def != null)
                {
                    Type defType = def.GetType();
                    object regInfo = defType.InvokeMember("RegistrationInfo", BindingFlags.GetProperty, null, def, null);
                    if (regInfo != null)
                    {
                        Type riType = regInfo.GetType();
                        created = ParseRegDate(GetProp(riType, regInfo, "Date"));
                        author  = GetProp(riType, regInfo, "Author");
                        try { Marshal.ReleaseComObject(regInfo); } catch { }
                    }
                    try { Marshal.ReleaseComObject(def); } catch { }
                }
            }
            catch { }

            bool isRecent = false;
            if (!string.IsNullOrEmpty(created))
            {
                DateTime dt;
                if (DateTime.TryParse(created, out dt))
                    isRecent = dt > DateTime.Now.AddDays(-_recentDays);
            }

            return new ScheduledTask
            {
                TaskName    = string.IsNullOrEmpty(path) ? name : path.TrimStart('\\'),
                TaskPath    = path,
                Status      = TaskStateToString(state),
                LastRunTime = lastRun,
                NextRunTime = nextRun,
                LastResult  = lastResult,
                LastResultFailed = lastFailed,
                Author      = author,
                CreatedDate = created,
                IsRecent    = isRecent
            };
        }

        private string GetProp(Type type, object obj, string name)
        {
            try
            {
                object v = type.InvokeMember(name, BindingFlags.GetProperty, null, obj, null);
                return v != null ? v.ToString() : "";
            }
            catch { return ""; }
        }

        private DateTime GetDate(Type type, object obj, string name)
        {
            try
            {
                object v = type.InvokeMember(name, BindingFlags.GetProperty, null, obj, null);
                if (v is DateTime) return (DateTime)v;
                if (v != null)
                {
                    DateTime dt;
                    if (DateTime.TryParse(v.ToString(), out dt)) return dt;
                }
            }
            catch { }
            return DateTime.MinValue;
        }

        // Tasks never run / with no next run return a sentinel date (year <= 1999)
        private string FormatRunTime(DateTime dt, bool isLastRun)
        {
            if (dt == DateTime.MinValue || dt.Year <= 1999 || dt.Year > 2100)
                return isLastRun ? "Never" : "—";
            return dt.ToString("yyyy-MM-dd HH:mm");
        }

        private string ParseRegDate(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            DateTime dt;
            if (DateTime.TryParse(raw, out dt)) return dt.ToString("yyyy-MM-dd HH:mm");
            // ISO-ish "2026-06-10T08:07:05.123" — take date+time portion
            string cleaned = raw.Replace("T", " ");
            int dot = cleaned.IndexOf('.');
            if (dot > 0) cleaned = cleaned.Substring(0, dot);
            return cleaned;
        }

        // Task Scheduler LastTaskResult decoder. The SCHED_S_* codes (0x0004130x) are
        // SUCCESS-severity HRESULTs — informational status, NOT failures. Only genuine
        // errors (failure-severity HRESULTs, or a non-zero program exit code) count as
        // failures. Without this, "0x41303" (has-not-run) looks like an error to a reader.
        private static void DecodeTaskResult(long raw, out string meaning, out bool failed)
        {
            uint code = (uint)raw;
            failed = false;
            switch (code)
            {
                case 0x00000000: meaning = "OK (0x0)"; return;
                case 0x00041300: meaning = "Ready (0x41300)"; return;
                case 0x00041301: meaning = "Running now (0x41301)"; return;
                case 0x00041302: meaning = "Disabled (0x41302)"; return;
                case 0x00041303: meaning = "Not run yet (0x41303)"; return;
                case 0x00041304: meaning = "No more runs (0x41304)"; return;
                case 0x00041305: meaning = "Not scheduled (0x41305)"; return;
                case 0x00041306: meaning = "Terminated (0x41306)"; return;   // stopped by user - not a failure
                case 0x00041307: meaning = "No valid triggers (0x41307)"; return;
                case 0x00041308: meaning = "Event trigger, no run yet (0x41308)"; return;
                case 0x8004131F: meaning = "Already running (0x8004131F)"; return;   // instance already running - informational
            }

            // Any remaining SCHED_S_* success-facility code (0x000413xx) is informational.
            if ((code & 0xFFFFFF00) == 0x00041300) { meaning = "Status 0x" + code.ToString("X"); return; }

            // Everything else — a failure HRESULT (high bit set) or a non-zero program
            // exit code — is a genuine failure.
            failed = true;
            string known = KnownFailure(code);
            meaning = (known != null ? known : "Failed") + " (0x" + code.ToString("X") + ")";
        }

        private static string KnownFailure(uint code)
        {
            switch (code)
            {
                case 0x00000001: return "Incorrect function";
                case 0x00000002: return "File not found";
                case 0x00000005: return "Access denied";
                case 0x0000000A: return "Bad environment";
                case 0x00000041: return "Network access denied";
                case 0x80070002: return "File not found";
                case 0x80070005: return "Access denied";
                case 0x80041309: return "Trigger not found";
                case 0x8004130F: return "No saved credentials";
                case 0x80041310: return "Invalid task XML";
                case 0x80041314: return "Task disabled";
                case 0x80041325: return "Task queued but not running";
            }
            return null;
        }

        private string TaskStateToString(int state)
        {
            switch (state)
            {
                case 1: return "Disabled";
                case 2: return "Queued";
                case 3: return "Ready";
                case 4: return "Running";
                default: return "Unknown";
            }
        }

        // ── WMI fallback (MSFT_ScheduledTask) ─────────────────────────────────

        private void CollectViaWmi(List<ScheduledTask> result)
        {
            ManagementScope taskScope = BuildTaskScope();
            var searcher = new ManagementObjectSearcher(taskScope,
                new ObjectQuery("SELECT * FROM MSFT_ScheduledTask"));

            foreach (ManagementObject obj in searcher.Get())
            {
                try
                {
                    string taskName = GetStr(obj, "TaskName");
                    string taskPath = GetStr(obj, "TaskPath");
                    string path = taskPath.TrimStart('\\');
                    string fullName = string.IsNullOrEmpty(path)
                        ? taskName : path.TrimEnd('\\') + "\\" + taskName;

                    object stateObj = obj["State"];
                    int state = stateObj != null ? Convert.ToInt32(stateObj) : 0;

                    string created = ParseWmiDate(GetStr(obj, "Date"));
                    bool isRecent = false;
                    if (!string.IsNullOrEmpty(created))
                    {
                        DateTime dt;
                        if (DateTime.TryParse(created, out dt))
                            isRecent = dt > DateTime.Now.AddDays(-_recentDays);
                    }

                    result.Add(new ScheduledTask
                    {
                        TaskName    = fullName,
                        Status      = TaskStateToString(state),
                        LastRunTime = "N/A",
                        NextRunTime = "N/A",
                        LastResult  = "",
                        Author      = GetStr(obj, "Author"),
                        CreatedDate = created,
                        IsRecent    = isRecent
                    });
                }
                catch (Exception ex) { Logger.Log("ScheduledTasksCollector.wmiRow: " + ex.Message); }
            }
            Logger.Log("ScheduledTasksCollector.WMI: " + result.Count + " tasks");
        }

        private ManagementScope BuildTaskScope()
        {
            if (_settings.Mode == CollectionMode.Local)
            {
                var s = new ManagementScope(@"\\.\Root\Microsoft\Windows\TaskScheduler");
                s.Connect();
                return s;
            }
            var opts = new ConnectionOptions
            {
                Username         = _settings.Username,
                Password         = _settings.Password,
                Impersonation    = ImpersonationLevel.Impersonate,
                Authentication   = AuthenticationLevel.PacketPrivacy,
                EnablePrivileges = true
            };
            var ms = new ManagementScope(
                @"\\" + _settings.TargetIp + @"\Root\Microsoft\Windows\TaskScheduler", opts);
            ms.Connect();
            return ms;
        }

        private string ParseWmiDate(string wmiDate)
        {
            if (string.IsNullOrEmpty(wmiDate) || wmiDate.Length < 14) return "";
            try
            {
                int year   = int.Parse(wmiDate.Substring(0, 4));
                int month  = int.Parse(wmiDate.Substring(4, 2));
                int day    = int.Parse(wmiDate.Substring(6, 2));
                int hour   = int.Parse(wmiDate.Substring(8, 2));
                int minute = int.Parse(wmiDate.Substring(10, 2));
                if (year < 1970 || year > 2100) return "";
                return new DateTime(year, month, day, hour, minute, 0).ToString("yyyy-MM-dd HH:mm");
            }
            catch { return ""; }
        }

        private string GetStr(ManagementObject obj, string key)
        {
            try { object v = obj[key]; return v != null ? v.ToString() : ""; }
            catch { return ""; }
        }
    }
}

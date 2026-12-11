using System;
using System.Collections.Generic;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class StartupCollector
    {
        private readonly ManagementScope _scope;
        private readonly string _selectedSid;
        private readonly AppSettings _settings;

        // name (or shortcut file name) -> "Enabled" / "Disabled", from StartupApproved
        private Dictionary<string, string> _approved;

        private static readonly string[] _suspiciousKeywords = {
            "driver booster", "driver easy", "iobit", "driverpack",
            "advanced systemcare", "reimage", "pc optimizer", "speedupmypc"
        };

        public StartupCollector(ManagementScope scope, string selectedUserSid, AppSettings settings)
        {
            _scope = scope;
            _selectedSid = selectedUserSid;
            _settings = settings;
        }

        public List<StartupItem> Collect()
        {
            var result = new List<StartupItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Enabled/disabled state that Task Manager shows lives in StartupApproved
            _approved = CollectApprovedStates();

            // Primary: Win32_StartupCommand covers HKLM\Run, All Users startup folder,
            // and HKCU\Run/startup folder for the current WMI session user
            CollectViaWmi(result, seen);

            // Supplemental: WmiRegistry for selected/all users HKU run keys
            // (catches user-specific registry startup items not seen via WMI)
            CollectViaRegistry(result, seen);

            // Task Scheduler logon/boot entries - Task Manager lists these as startup
            // apps too (e.g. ShareX, Radeon Software), but Win32_StartupCommand never does.
            CollectLogonTasks(result, seen);

            Logger.Log("StartupCollector: total " + result.Count + " items");
            return result;
        }

        // ── StartupApproved: the Enabled/Disabled flag ────────────────────────
        // Binary blob; low bit of the first byte set => disabled (0x02 on, 0x03 off).
        private Dictionary<string, string> CollectApprovedStates()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            const string baseKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
            string[] leaves = { "Run", "Run32", "StartupFolder" };

            try
            {
                using (var reg = new WmiRegistry(_scope))
                {
                    foreach (string leaf in leaves)
                    {
                        ReadApproved(reg, WmiRegistry.HKLM, baseKey + leaf, map);

                        if (!string.IsNullOrEmpty(_selectedSid))
                        {
                            ReadApproved(reg, WmiRegistry.HKU, _selectedSid + @"\" + baseKey + leaf, map);
                        }
                        else
                        {
                            string[] sids = reg.EnumKeys(WmiRegistry.HKU, "");
                            foreach (string sid in sids)
                            {
                                if (!sid.StartsWith("S-1-5-21")) continue;
                                if (sid.EndsWith("_Classes")) continue;
                                ReadApproved(reg, WmiRegistry.HKU, sid + @"\" + baseKey + leaf, map);
                            }
                        }
                    }
                }
                Logger.Log("StartupCollector.StartupApproved: " + map.Count + " entries");
            }
            catch (Exception ex)
            {
                Logger.Log("StartupCollector.StartupApproved skipped: " + ex.Message);
            }
            return map;
        }

        private void ReadApproved(WmiRegistry reg, uint hive, string keyPath,
            Dictionary<string, string> map)
        {
            try
            {
                string[] names = reg.EnumValues(hive, keyPath);
                if (names == null) return;
                foreach (string name in names)
                {
                    byte[] blob = reg.GetBinary(hive, keyPath, name);
                    if (blob == null || blob.Length == 0) continue;
                    bool disabled = (blob[0] & 1) == 1;
                    map[name] = disabled ? "Disabled" : "Enabled";
                }
            }
            catch { }
        }

        // Startup folder entries are keyed by the shortcut file name ("ShareX.lnk")
        private string LookupStatus(string name, string command)
        {
            if (_approved == null || name == null) return "Enabled";
            string v;
            if (_approved.TryGetValue(name, out v)) return v;
            if (_approved.TryGetValue(name + ".lnk", out v)) return v;
            if (!string.IsNullOrEmpty(command))
            {
                try
                {
                    string file = System.IO.Path.GetFileName(command.Trim('"'));
                    if (!string.IsNullOrEmpty(file) && _approved.TryGetValue(file, out v)) return v;
                }
                catch { }
            }
            return "Enabled";
        }

        private void CollectViaWmi(List<StartupItem> result, HashSet<string> seen)
        {
            try
            {
                var searcher = new ManagementObjectSearcher(_scope,
                    new ObjectQuery("SELECT * FROM Win32_StartupCommand"));

                int added = 0;
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = GetStr(obj, "Name");
                    string cmd  = GetStr(obj, "Command");
                    string loc  = GetStr(obj, "Location");
                    string user = GetStr(obj, "User");

                    string dedupeKey = (name + "|" + cmd).ToLowerInvariant();
                    if (!seen.Add(dedupeKey)) continue;

                    result.Add(new StartupItem
                    {
                        Name         = name,
                        Command      = cmd,
                        Location     = loc,
                        User         = user,
                        Status       = LookupStatus(name, cmd),
                        IsSuspicious = IsSuspicious(name, cmd)
                    });
                    added++;
                }
                Logger.Log("StartupCollector.Win32StartupCommand: " + added + " items");
            }
            catch (Exception ex)
            {
                Logger.LogError("StartupCollector.Win32StartupCommand", ex);
            }
        }

        private void CollectViaRegistry(List<StartupItem> result, HashSet<string> seen)
        {
            try
            {
                using (var reg = new WmiRegistry(_scope))
                {
                    if (!string.IsNullOrEmpty(_selectedSid))
                    {
                        CollectUserRunKeys(reg, _selectedSid, "Selected user", result, seen);
                    }
                    else
                    {
                        string[] sids = reg.EnumKeys(WmiRegistry.HKU, "");
                        foreach (string sid in sids)
                        {
                            if (!sid.StartsWith("S-1-5-21")) continue;
                            if (sid.EndsWith("_Classes")) continue;
                            string userLabel = ResolveSid(sid);
                            CollectUserRunKeys(reg, sid, userLabel, result, seen);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.LogError("StartupCollector.WmiRegistry", ex);
            }
        }

        private void CollectUserRunKeys(WmiRegistry reg, string sid, string userLabel,
            List<StartupItem> result, HashSet<string> seen)
        {
            CollectRunKey(reg, WmiRegistry.HKU,
                sid + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
                @"HKU\...\Run", userLabel, result, seen);
            CollectRunKey(reg, WmiRegistry.HKU,
                sid + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
                @"HKU\...\RunOnce", userLabel, result, seen);
        }

        private void CollectRunKey(WmiRegistry reg, uint hive, string keyPath,
            string location, string user, List<StartupItem> result, HashSet<string> seen)
        {
            try
            {
                string[] valueNames = reg.EnumValues(hive, keyPath);
                int added = 0;
                foreach (string valueName in valueNames)
                {
                    string command = reg.GetString(hive, keyPath, valueName) ?? "";
                    if (string.IsNullOrEmpty(command))
                        command = reg.GetExpandedString(hive, keyPath, valueName) ?? "";

                    string dedupeKey = (valueName + "|" + command).ToLowerInvariant();
                    if (!seen.Add(dedupeKey)) continue;

                    result.Add(new StartupItem
                    {
                        Name         = valueName,
                        Command      = command,
                        Location     = location,
                        User         = user,
                        Status       = LookupStatus(valueName, command),
                        IsSuspicious = IsSuspicious(valueName, command)
                    });
                    added++;
                }
                if (added > 0)
                    Logger.Log("StartupCollector.Registry " + keyPath + " => " + added + " new items");
            }
            catch (Exception ex)
            {
                Logger.Log("StartupCollector.CollectRunKey(" + keyPath + "): " + ex.Message);
            }
        }

        // ── Task Scheduler logon / boot entries ──────────────────────────────
        // Task Manager's "Startup apps" list includes these; Win32_StartupCommand does not.
        private void CollectLogonTasks(List<StartupItem> result, HashSet<string> seen)
        {
            Type svcType = Type.GetTypeFromProgID("Schedule.Service");
            if (svcType == null) return;

            object svc = null;
            try
            {
                svc = Activator.CreateInstance(svcType);

                object[] connectArgs;
                if (_settings == null || _settings.Mode == CollectionMode.Local)
                {
                    connectArgs = new object[] { Type.Missing, Type.Missing, Type.Missing, Type.Missing };
                }
                else
                {
                    string user = _settings.Username ?? "";
                    string domain = "";
                    int slash = user.IndexOf('\\');
                    if (slash >= 0) { domain = user.Substring(0, slash); user = user.Substring(slash + 1); }
                    connectArgs = new object[] { _settings.TargetIp, user, domain, _settings.Password };
                }

                svcType.InvokeMember("Connect", BindingFlags.InvokeMethod, null, svc, connectArgs);

                object root = svcType.InvokeMember(
                    "GetFolder", BindingFlags.InvokeMethod, null, svc, new object[] { "\\" });

                int before = result.Count;
                WalkTaskFolder(root, result, seen);
                Logger.Log("StartupCollector.LogonTasks: " + (result.Count - before) + " items");
            }
            catch (Exception ex)
            {
                Logger.Log("StartupCollector.LogonTasks skipped: " + ex.Message);
            }
            finally
            {
                if (svc != null) try { Marshal.ReleaseComObject(svc); } catch { }
            }
        }

        private void WalkTaskFolder(object folder, List<StartupItem> result, HashSet<string> seen)
        {
            Type folderType = folder.GetType();

            object tasks = folderType.InvokeMember(
                "GetTasks", BindingFlags.InvokeMethod, null, folder, new object[] { 1 });
            if (tasks != null)
            {
                Type tasksType = tasks.GetType();
                int count = (int)tasksType.InvokeMember("Count", BindingFlags.GetProperty, null, tasks, null);
                for (int i = 1; i <= count; i++)
                {
                    object task = null;
                    try
                    {
                        task = tasksType.InvokeMember("Item", BindingFlags.GetProperty, null,
                            tasks, new object[] { i });
                        AddIfLogonTask(task, result, seen);
                    }
                    catch { }
                    finally { if (task != null) try { Marshal.ReleaseComObject(task); } catch { } }
                }
                try { Marshal.ReleaseComObject(tasks); } catch { }
            }

            object subs = folderType.InvokeMember(
                "GetFolders", BindingFlags.InvokeMethod, null, folder, new object[] { 0 });
            if (subs != null)
            {
                Type subType = subs.GetType();
                int count = (int)subType.InvokeMember("Count", BindingFlags.GetProperty, null, subs, null);
                for (int i = 1; i <= count; i++)
                {
                    object sub = null;
                    try
                    {
                        sub = subType.InvokeMember("Item", BindingFlags.GetProperty, null,
                            subs, new object[] { i });
                        WalkTaskFolder(sub, result, seen);
                    }
                    catch { }
                    finally { if (sub != null) try { Marshal.ReleaseComObject(sub); } catch { } }
                }
                try { Marshal.ReleaseComObject(subs); } catch { }
            }
        }

        private void AddIfLogonTask(object task, List<StartupItem> result, HashSet<string> seen)
        {
            Type t = task.GetType();

            object def = t.InvokeMember("Definition", BindingFlags.GetProperty, null, task, null);
            if (def == null) return;

            string xml = null;
            try
            {
                object x = def.GetType().InvokeMember("XmlText", BindingFlags.GetProperty, null, def, null);
                if (x != null) xml = x.ToString();
            }
            catch { }
            if (string.IsNullOrEmpty(xml)) return;

            // Only tasks that actually run at logon or boot
            if (xml.IndexOf("<LogonTrigger", StringComparison.OrdinalIgnoreCase) < 0 &&
                xml.IndexOf("<BootTrigger",  StringComparison.OrdinalIgnoreCase) < 0) return;

            string name = GetProp(t, task, "Name");
            string path = GetProp(t, task, "Path");
            if (string.IsNullOrEmpty(name)) return;

            // Skip the Windows' own maintenance tasks - they are not what a technician
            // means by "startup apps" and would swamp the list.
            if (!string.IsNullOrEmpty(path) &&
                path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase)) return;

            string command = ExtractBetween(xml, "<Command>", "</Command>");
            string args    = ExtractBetween(xml, "<Arguments>", "</Arguments>");
            if (!string.IsNullOrEmpty(args)) command = (command + " " + args).Trim();
            if (string.IsNullOrEmpty(command)) command = "(no command in task definition)";

            string dedupeKey = (name + "|" + command).ToLowerInvariant();
            if (!seen.Add(dedupeKey)) return;

            bool enabled = true;
            try
            {
                object e = t.InvokeMember("Enabled", BindingFlags.GetProperty, null, task, null);
                if (e != null) enabled = Convert.ToBoolean(e);
            }
            catch { }

            result.Add(new StartupItem
            {
                Name         = name,
                Command      = command,
                Location     = "Task Scheduler: " + (string.IsNullOrEmpty(path) ? "\\" : path),
                User         = ExtractBetween(xml, "<UserId>", "</UserId>"),
                Status       = enabled ? "Enabled" : "Disabled",
                IsSuspicious = IsSuspicious(name, command)
            });
        }

        private static string GetProp(Type t, object obj, string name)
        {
            try
            {
                object v = t.InvokeMember(name, BindingFlags.GetProperty, null, obj, null);
                return v != null ? v.ToString() : "";
            }
            catch { return ""; }
        }

        private static string ExtractBetween(string src, string open, string close)
        {
            if (string.IsNullOrEmpty(src)) return "";
            int a = src.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (a < 0) return "";
            a += open.Length;
            int b = src.IndexOf(close, a, StringComparison.OrdinalIgnoreCase);
            if (b < 0) return "";
            return src.Substring(a, b - a).Trim();
        }

        private string GetStr(ManagementObject obj, string key)
        {
            try { object v = obj[key]; return v != null ? v.ToString() : ""; }
            catch { return ""; }
        }

        private string ResolveSid(string sid)
        {
            try
            {
                var sidObj = new System.Security.Principal.SecurityIdentifier(sid);
                var acct = sidObj.Translate(typeof(System.Security.Principal.NTAccount));
                return acct.ToString();
            }
            catch { return sid; }
        }

        private bool IsSuspicious(string name, string command)
        {
            string combined = (name + " " + command).ToLowerInvariant();
            foreach (var kw in _suspiciousKeywords)
                if (combined.Contains(kw)) return true;
            return false;
        }
    }
}

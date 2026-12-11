using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Net.Sockets;
using System.Security.Principal;
using Microsoft.Win32;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Per-user profile slowness analysis (LOCAL mode only).
    // Answers "is it slow only from this profile?" - roaming, folder redirection,
    // dead mapped drives, bloated registry hive, orphan shell extensions.
    // Targets the selected user (UserProfileDialog) or the active interactive user.
    public class ProfileDiagCollector
    {
        private readonly AppSettings _settings;

        public ProfileDiagCollector(AppSettings settings) { _settings = settings; }

        public ProfileDiag Collect()
        {
            if (_settings.Mode != CollectionMode.Local) return null;

            var diag = new ProfileDiag
            {
                Items = new List<PerfItem>(),
                MappedDrives = new List<MappedDrive>(),
                RegistryHealth = new List<PerfItem>()
            };

            try
            {
                string sid, user, localPath;
                ResolveTarget(out sid, out user, out localPath);
                diag.Sid  = sid;
                diag.User = user;

                if (string.IsNullOrEmpty(sid))
                {
                    diag.Items.Add(new PerfItem { Name = "Profile", Value = "Could not resolve a user profile", Level = "warn" });
                    return diag;
                }

                CollectProfileFlags(diag, sid, ref localPath);
                CollectRedirection(diag, sid);
                CollectMappedDrives(diag, sid);
                CollectRegistryHealth(diag, sid, localPath);

                Logger.Log("ProfileDiagCollector: user=" + user + " items=" + diag.Items.Count);
            }
            catch (Exception ex)
            {
                Logger.LogError("ProfileDiagCollector", ex);
            }
            return diag;
        }

        // ── Which user ────────────────────────────────────────────────────────
        private void ResolveTarget(out string sid, out string user, out string localPath)
        {
            sid = _settings.SelectedUserSid;
            user = _settings.SelectedUsername;
            localPath = null;

            if (string.IsNullOrEmpty(sid))
            {
                // Active interactive user (Win32_ComputerSystem.UserName = DOMAIN\user).
                // NOTE: this is empty over RDP or when the console session is locked /
                // disconnected (it only reports the physical console session), so it is
                // just a first attempt - the reliable fallback below handles those cases.
                try
                {
                    using (var q = new ManagementObjectSearcher(
                        "SELECT UserName FROM Win32_ComputerSystem"))
                    foreach (ManagementObject o in q.Get())
                    {
                        object v = o["UserName"];
                        if (v != null) user = v.ToString();
                    }
                    if (!string.IsNullOrEmpty(user))
                        sid = new NTAccount(user).Translate(typeof(SecurityIdentifier)).Value;
                }
                catch (Exception ex) { Logger.Log("ProfileDiag.ResolveActive: " + ex.Message); }
            }

            if (string.IsNullOrEmpty(sid))
            {
                // Fallback: the identity actually running this process. Works over RDP,
                // on a locked console, and when Win32_ComputerSystem.UserName is empty.
                // Gives the SID directly (no NTAccount translation needed).
                try
                {
                    WindowsIdentity wi = WindowsIdentity.GetCurrent();
                    if (wi != null && wi.User != null)
                    {
                        sid = wi.User.Value;
                        if (string.IsNullOrEmpty(user)) user = wi.Name;
                    }
                }
                catch (Exception ex) { Logger.Log("ProfileDiag.ResolveCurrent: " + ex.Message); }
            }

            if (string.IsNullOrEmpty(user) && !string.IsNullOrEmpty(sid))
            {
                try { user = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
                catch { user = sid; }
            }
        }

        // ── Win32_UserProfile flags ───────────────────────────────────────────
        private void CollectProfileFlags(ProfileDiag diag, string sid, ref string localPath)
        {
            try
            {
                using (var q = new ManagementObjectSearcher(
                    "SELECT LocalPath, RoamingConfigured, RoamingPath, Status, Loaded FROM Win32_UserProfile " +
                    "WHERE SID='" + sid + "'"))
                foreach (ManagementObject o in q.Get())
                {
                    localPath = Str(o, "LocalPath");
                    bool roaming = Bool(o, "RoamingConfigured");
                    string roamPath = Str(o, "RoamingPath");
                    uint status = UInt(o, "Status");
                    bool temp = (status & 1) != 0;
                    bool corrupt = (status & 8) != 0;

                    diag.Items.Add(new PerfItem
                    {
                        Name = "Roaming profile",
                        Value = roaming ? "Yes" + (string.IsNullOrEmpty(roamPath) ? "" : " (" + roamPath + ")") : "No (local)",
                        Level = roaming ? "warn" : "ok"
                    });
                    if (temp)
                        diag.Items.Add(new PerfItem { Name = "Temporary profile",
                            Value = "Yes - real profile failed to load", Level = "bad" });
                    if (corrupt)
                        diag.Items.Add(new PerfItem { Name = "Profile state",
                            Value = "Marked corrupted", Level = "bad" });
                    if (!string.IsNullOrEmpty(localPath))
                        diag.Items.Add(new PerfItem { Name = "Profile path", Value = localPath, Level = "ok" });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.Flags: " + ex.Message); }
        }

        // ── Folder redirection to the network ─────────────────────────────────
        private void CollectRedirection(ProfileDiag diag, string sid)
        {
            string key = sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
            string[,] names = {
                { "Desktop", "Desktop" }, { "Personal", "Documents" },
                { "My Pictures", "Pictures" }, { "AppData", "AppData (roaming)" },
                { "Local AppData", "AppData (local)" }, { "Favorites", "Favorites" }
            };
            int redirected = 0;
            try
            {
                using (RegistryKey k = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)
                    .OpenSubKey(key))
                {
                    if (k == null) return;
                    for (int i = 0; i < names.GetLength(0); i++)
                    {
                        string val = k.GetValue(names[i, 0], "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                        if (string.IsNullOrEmpty(val)) continue;
                        if (val.StartsWith(@"\\"))
                        {
                            redirected++;
                            diag.Items.Add(new PerfItem
                            {
                                Name = "Redirected: " + names[i, 1],
                                Value = val + " - opens over the network",
                                Level = "warn"
                            });
                        }
                    }
                }
                if (redirected == 0)
                    diag.Items.Add(new PerfItem { Name = "Folder redirection", Value = "None (all local)", Level = "ok" });
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.Redirection: " + ex.Message); }
        }

        // ── Mapped network drives + reachability ──────────────────────────────
        private void CollectMappedDrives(ProfileDiag diag, string sid)
        {
            try
            {
                using (RegistryKey net = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64)
                    .OpenSubKey(sid + @"\Network"))
                {
                    if (net == null) return;
                    foreach (string letter in net.GetSubKeyNames())
                    {
                        using (RegistryKey d = net.OpenSubKey(letter))
                        {
                            if (d == null) continue;
                            string remote = d.GetValue("RemotePath", "") as string;
                            if (string.IsNullOrEmpty(remote)) continue;

                            bool ok = ServerReachable(remote);
                            diag.MappedDrives.Add(new MappedDrive
                            {
                                Letter = letter.ToUpperInvariant() + ":",
                                Path   = remote,
                                Status = ok ? "Reachable" : "Unreachable (timeout)",
                                Ok     = ok
                            });
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.MappedDrives: " + ex.Message); }
        }

        // Quick TCP probe to SMB port 445 so a dead share never hangs the collector
        private static bool ServerReachable(string uncPath)
        {
            try
            {
                string p = uncPath.TrimStart('\\');
                int slash = p.IndexOf('\\');
                string host = slash > 0 ? p.Substring(0, slash) : p;
                if (string.IsNullOrEmpty(host)) return false;

                using (var client = new TcpClient())
                {
                    IAsyncResult ar = client.BeginConnect(host, 445, null, null);
                    bool done = ar.AsyncWaitHandle.WaitOne(800, false);
                    if (!done) return false;
                    client.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        // ── Registry health ───────────────────────────────────────────────────
        private void CollectRegistryHealth(ProfileDiag diag, string sid, string localPath)
        {
            // Hive file sizes (FileInfo.Length works even while the hive is loaded)
            if (!string.IsNullOrEmpty(localPath))
            {
                AddHiveSize(diag, "NTUSER.DAT", Path.Combine(localPath, "NTUSER.DAT"), 100, 200);
                AddHiveSize(diag, "UsrClass.dat",
                    Path.Combine(localPath, @"AppData\Local\Microsoft\Windows\UsrClass.dat"), 150, 300);
            }
            string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "config");
            AddHiveSize(diag, "SOFTWARE hive", Path.Combine(cfg, "SOFTWARE"), 150, 300);
            AddHiveSize(diag, "SYSTEM hive", Path.Combine(cfg, "SYSTEM"), 60, 120);

            // Key counts in bloat-prone paths
            AddKeyCount(diag, "Installed programs (Uninstall)",
                RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", 400, 800);
            AddKeyCount(diag, "COM classes (HKCR\\CLSID)",
                RegistryHive.LocalMachine, @"SOFTWARE\Classes\CLSID", 12000, 20000);

            // Orphan shell extensions (approved handler -> missing DLL)
            CollectOrphanShellExt(diag);
        }

        private void AddHiveSize(ProfileDiag diag, string name, string path, int warnMb, int badMb)
        {
            try
            {
                if (!File.Exists(path)) return;
                double mb = new FileInfo(path).Length / 1024.0 / 1024.0;
                string lvl = mb >= badMb ? "bad" : (mb >= warnMb ? "warn" : "ok");
                diag.RegistryHealth.Add(new PerfItem
                {
                    Name = name, Value = Math.Round(mb, 1) + " MB" + (lvl != "ok" ? " - bloated" : ""), Level = lvl
                });
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.Hive " + name + ": " + ex.Message); }
        }

        private void AddKeyCount(ProfileDiag diag, string name, RegistryHive hive, string path, int warn, int bad)
        {
            try
            {
                using (RegistryKey k = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(path))
                {
                    if (k == null) return;
                    int n = k.SubKeyCount;
                    string lvl = n >= bad ? "bad" : (n >= warn ? "warn" : "ok");
                    diag.RegistryHealth.Add(new PerfItem
                    {
                        Name = name, Value = n.ToString("N0") + " keys" + (lvl != "ok" ? " - high" : ""), Level = lvl
                    });
                }
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.KeyCount " + name + ": " + ex.Message); }
        }

        // Approved shell extensions whose InprocServer32 points to a missing DLL:
        // these make Explorer wait/hang when it tries to load them.
        private void CollectOrphanShellExt(ProfileDiag diag)
        {
            var orphans = new List<string>();
            try
            {
                using (RegistryKey approved = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved"))
                using (RegistryKey classes = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Classes\CLSID"))
                {
                    if (approved == null || classes == null) return;
                    foreach (string clsid in approved.GetValueNames())
                    {
                        if (string.IsNullOrEmpty(clsid) || !clsid.StartsWith("{")) continue;
                        using (RegistryKey ips = classes.OpenSubKey(clsid + @"\InprocServer32"))
                        {
                            if (ips == null) continue;
                            string dll = ips.GetValue("", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (string.IsNullOrEmpty(dll)) continue;
                            string resolved = ResolveDllPath(dll);
                            if (!string.IsNullOrEmpty(resolved) && !File.Exists(resolved))
                            {
                                string label = approved.GetValue(clsid, "") as string;
                                orphans.Add((string.IsNullOrEmpty(label) ? clsid : label));
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { Logger.Log("ProfileDiag.OrphanShellExt: " + ex.Message); }

            diag.RegistryHealth.Add(new PerfItem
            {
                Name = "Orphan shell extensions",
                Value = orphans.Count == 0 ? "None" :
                    orphans.Count + " (missing DLL): " + string.Join(", ", orphans.ToArray()),
                Level = orphans.Count == 0 ? "ok" : "bad"
            });
        }

        private static string ResolveDllPath(string raw)
        {
            try
            {
                string s = Environment.ExpandEnvironmentVariables(raw).Trim('"');
                if (s.IndexOf('\\') < 0)  // bare name -> System32
                    s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), s);
                return s;
            }
            catch { return raw; }
        }

        // ── WMI value helpers ─────────────────────────────────────────────────
        private static string Str(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; } }
        private static bool Bool(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null && Convert.ToBoolean(v); } catch { return false; } }
        private static uint UInt(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? Convert.ToUInt32(v) : 0; } catch { return 0; } }
    }
}

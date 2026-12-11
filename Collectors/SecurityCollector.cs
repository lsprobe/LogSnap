using System;
using System.Collections.Generic;
using System.Management;
using System.Security.Principal;
using Microsoft.Win32;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Security posture. Answers "is this machine protected and current".
    //   Antivirus  - root\SecurityCenter2 AntiVirusProduct (the ACTIVE product, not
    //                hardcoded Defender - EDR/3rd-party AV pushes Defender to passive)
    //   Defender   - root\Microsoft\Windows\Defender MSFT_MpComputerStatus (detail)
    //   Firewall   - root\SecurityCenter2 FirewallProduct
    //   BitLocker  - Win32_EncryptableVolume (needs admin)
    //   Activation - SoftwareLicensingProduct
    //   Updates    - age of newest installed update
    //   Reboot     - pending-reboot registry flags
    public class SecurityCollector
    {
        private readonly AppSettings _settings;
        private readonly bool _isLocal;

        public SecurityCollector(AppSettings settings)
        {
            _settings = settings;
            _isLocal  = settings.Mode == CollectionMode.Local;
        }

        public List<PerfItem> Collect()
        {
            var items = new List<PerfItem>();
            try { CollectAntivirus(items); }  catch (Exception ex) { Logger.Log("Sec.AV: " + ex.Message); }
            try { CollectFirewall(items); }   catch (Exception ex) { Logger.Log("Sec.FW: " + ex.Message); }
            try { CollectBitLocker(items); }  catch (Exception ex) { Logger.Log("Sec.BL: " + ex.Message); }
            try { CollectActivation(items); } catch (Exception ex) { Logger.Log("Sec.Act: " + ex.Message); }
            try { CollectPendingReboot(items); } catch (Exception ex) { Logger.Log("Sec.Reboot: " + ex.Message); }
            Logger.Log("SecurityCollector: " + items.Count + " items");
            return items;
        }

        // ── Antivirus (active product from SecurityCenter2) ───────────────────
        private void CollectAntivirus(List<PerfItem> items)
        {
            var products = new List<string>();
            bool anyEnabled = false, anyOutdated = false;
            string activeName = null;

            try
            {
                ManagementScope scope = BuildScope(@"root\SecurityCenter2");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT displayName, productState, pathToSignedProductExe, pathToSignedReportingExe FROM AntiVirusProduct")))
                foreach (ManagementObject o in q.Get())
                {
                    string name = GetS(o, "displayName");
                    int state = GetI(o, "productState");
                    bool enabled  = ((state >> 8) & 0xFF) >= 0x10;   // 0x10/0x11 = on
                    bool upToDate = (state & 0xFF) == 0x00;

                    // Skip STALE registrations: an uninstalled AV often leaves its WSC entry
                    // (still decoding as "on"), but its signed exe path no longer exists. Only
                    // checkable locally (the paths live on the target machine's filesystem).
                    if (_isLocal && IsStaleWscRegistration(
                            GetS(o, "pathToSignedProductExe"), GetS(o, "pathToSignedReportingExe")))
                    {
                        Logger.Log("Sec.AV: skipping stale registration '" + name + "' (exe path missing)");
                        continue;
                    }

                    products.Add(name + (enabled ? " (on" : " (off") + (upToDate ? ")" : ", outdated)"));
                    if (enabled)
                    {
                        anyEnabled = true;
                        if (activeName == null) activeName = name;
                        if (!upToDate) anyOutdated = true;
                    }
                }
            }
            catch (Exception ex) { Logger.Log("Sec.AV SC2: " + ex.Message); }

            if (products.Count == 0)
            {
                // No Security Center (e.g. Server) - fall back to Defender status
                CollectDefenderOnly(items);
                return;
            }

            items.Add(new PerfItem
            {
                Name = "Antivirus",
                Value = anyEnabled
                    ? "Active: " + activeName + (anyOutdated ? " - definitions OUTDATED" : " (up to date)")
                    : "No active antivirus - " + string.Join(", ", products.ToArray()),
                Level = !anyEnabled ? "bad" : (anyOutdated ? "warn" : "ok")
            });

            // Extra Defender detail (informational; passive is normal with 3rd-party AV)
            AddDefenderDetail(items, anyEnabled && activeName != null &&
                activeName.IndexOf("Defender", StringComparison.OrdinalIgnoreCase) < 0);
        }

        // A SecurityCenter2 entry (AntiVirus/Firewall) is stale (leftover from an uninstalled
        // product) when it provides a real filesystem exe path but none of those paths exist
        // any more. If the paths are empty or URIs (e.g. Defender), it is NOT treated as stale.
        private static bool IsStaleWscRegistration(string productExe, string reportingExe)
        {
            bool checkable = IsRealFsPath(productExe) || IsRealFsPath(reportingExe);
            if (!checkable) return false;
            bool present = FileThere(productExe) || FileThere(reportingExe);
            return !present;
        }

        private static bool IsRealFsPath(string p)
        {
            return !string.IsNullOrEmpty(p) && p.IndexOf("://", StringComparison.Ordinal) < 0;
        }

        private static bool FileThere(string p)
        {
            try
            {
                if (!IsRealFsPath(p)) return false;
                // WSC paths can contain unexpanded env vars, e.g. "%ProgramFiles%\..."
                return System.IO.File.Exists(Environment.ExpandEnvironmentVariables(p));
            }
            catch { return false; }
        }

        private void AddDefenderDetail(List<PerfItem> items, bool thirdPartyActive)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\Microsoft\Windows\Defender");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT RealTimeProtectionEnabled, AMRunningMode FROM MSFT_MpComputerStatus")))
                foreach (ManagementObject o in q.Get())
                {
                    bool rtp = GetB(o, "RealTimeProtectionEnabled");
                    string mode = GetS(o, "AMRunningMode");
                    string val = "Real-time protection " + (rtp ? "on" : "off") +
                                 (string.IsNullOrEmpty(mode) ? "" : " (" + mode + ")");
                    if (!rtp && thirdPartyActive) val += " - normal, third-party AV is active";
                    items.Add(new PerfItem
                    {
                        Name = "Windows Defender",
                        Value = val,
                        Level = (!rtp && !thirdPartyActive) ? "warn" : "ok"
                    });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Sec.Defender: " + ex.Message); }
        }

        private void CollectDefenderOnly(List<PerfItem> items)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\Microsoft\Windows\Defender");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT RealTimeProtectionEnabled, AntivirusEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus")))
                foreach (ManagementObject o in q.Get())
                {
                    bool av  = GetB(o, "AntivirusEnabled");
                    bool rtp = GetB(o, "RealTimeProtectionEnabled");
                    int age  = GetI(o, "AntivirusSignatureAge");
                    items.Add(new PerfItem
                    {
                        Name = "Antivirus (Defender)",
                        Value = av ? ("Enabled, real-time " + (rtp ? "on" : "off") +
                                      (age >= 0 && age < 65535 ? ", definitions " + age + " day(s) old" : ""))
                                   : "Disabled",
                        Level = !av ? "bad" : (!rtp ? "warn" : "ok")
                    });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Sec.DefenderOnly: " + ex.Message); }
        }

        // ── Firewall ──────────────────────────────────────────────────────────
        private void CollectFirewall(List<PerfItem> items)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\SecurityCenter2");
                var names = new List<string>();
                bool anyOn = false;
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT displayName, productState, pathToSignedProductExe, pathToSignedReportingExe FROM FirewallProduct")))
                foreach (ManagementObject o in q.Get())
                {
                    // Skip stale registrations left by an uninstalled 3rd-party firewall (same
                    // as AV) - otherwise a dead "Kaspersky firewall (off)" hides the real
                    // Windows Firewall state (which the registry fallback below reports).
                    if (_isLocal && IsStaleWscRegistration(
                            GetS(o, "pathToSignedProductExe"), GetS(o, "pathToSignedReportingExe")))
                    {
                        Logger.Log("Sec.FW: skipping stale registration '" + GetS(o, "displayName") + "'");
                        continue;
                    }
                    int state = GetI(o, "productState");
                    bool enabled = ((state >> 8) & 0xFF) >= 0x10;
                    names.Add(GetS(o, "displayName") + (enabled ? " (on)" : " (off)"));
                    if (enabled) anyOn = true;
                }
                if (names.Count > 0)
                {
                    items.Add(new PerfItem
                    {
                        Name = "Firewall",
                        Value = anyOn ? string.Join(", ", names.ToArray()) : "OFF - " + string.Join(", ", names.ToArray()),
                        Level = anyOn ? "ok" : "bad"
                    });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Sec.FW SC2: " + ex.Message); }

            // Fallback: Windows Firewall per-profile state from the registry
            CollectFirewallRegistry(items);
        }

        // HKLM\SYSTEM\...\SharedAccess\Parameters\FirewallPolicy\<profile>\EnableFirewall
        private void CollectFirewallRegistry(List<PerfItem> items)
        {
            string baseP = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
            string[,] profiles = { { "DomainProfile", "domain" }, { "StandardProfile", "private" }, { "PublicProfile", "public" } };
            var states = new List<string>();
            int onCount = 0, total = 0;

            try
            {
                if (_isLocal)
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    for (int i = 0; i < profiles.GetLength(0); i++)
                        using (var k = hklm.OpenSubKey(baseP + profiles[i, 0]))
                        {
                            object v = k != null ? k.GetValue("EnableFirewall") : null;
                            bool on = v != null && Convert.ToInt32(v) == 1;
                            states.Add(profiles[i, 1] + ": " + (on ? "on" : "off"));
                            total++; if (on) onCount++;
                        }
                }
                else
                {
                    using (var reg = new WmiRegistry(BuildScope(@"root\cimv2")))
                    for (int i = 0; i < profiles.GetLength(0); i++)
                    {
                        uint? v = reg.GetDword(WmiRegistry.HKLM, baseP + profiles[i, 0], "EnableFirewall");
                        bool on = v.HasValue && v.Value == 1;
                        states.Add(profiles[i, 1] + ": " + (on ? "on" : "off"));
                        total++; if (on) onCount++;
                    }
                }
            }
            catch (Exception ex) { Logger.Log("Sec.FW reg: " + ex.Message); }

            if (total > 0)
                items.Add(new PerfItem
                {
                    Name = "Windows Firewall",
                    Value = string.Join(", ", states.ToArray()),
                    Level = onCount == 0 ? "bad" : (onCount < total ? "warn" : "ok")
                });
        }

        // ── BitLocker (admin) ─────────────────────────────────────────────────
        private void CollectBitLocker(List<PerfItem> items)
        {
            if (_isLocal && !IsElevated())
            {
                items.Add(new PerfItem { Name = "BitLocker (C:)", Value = "requires administrator", Level = "warn" });
                return;
            }
            try
            {
                ManagementScope scope = BuildScope(@"root\cimv2\Security\MicrosoftVolumeEncryption");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume")))
                foreach (ManagementObject o in q.Get())
                {
                    string drv = GetS(o, "DriveLetter");
                    if (drv != "C:") continue;
                    int st = GetI(o, "ProtectionStatus");   // 0 off, 1 on, 2 unknown
                    items.Add(new PerfItem
                    {
                        Name = "BitLocker (C:)",
                        Value = st == 1 ? "Encrypted (protection on)" : (st == 0 ? "Not encrypted" : "Unknown"),
                        Level = st == 1 ? "ok" : "warn"
                    });
                    return;
                }
                items.Add(new PerfItem { Name = "BitLocker (C:)", Value = "Not encrypted", Level = "warn" });
            }
            catch (Exception ex) { Logger.Log("Sec.BL: " + ex.Message); }
        }

        // ── Windows activation ────────────────────────────────────────────────
        private void CollectActivation(List<PerfItem> items)
        {
            try
            {
                ManagementScope scope = BuildScope(@"root\cimv2");
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT Name, LicenseStatus FROM SoftwareLicensingProduct " +
                    "WHERE PartialProductKey IS NOT NULL AND ApplicationID = '55c92734-d682-4d71-983e-d6ec3f16059f'")))
                foreach (ManagementObject o in q.Get())
                {
                    int status = GetI(o, "LicenseStatus");   // 1 = licensed
                    items.Add(new PerfItem
                    {
                        Name = "Windows activation",
                        Value = status == 1 ? "Activated" : "Not activated (status " + status + ")",
                        Level = status == 1 ? "ok" : "warn"
                    });
                    return;
                }
            }
            catch (Exception ex) { Logger.Log("Sec.Act: " + ex.Message); }
        }

        // ── Pending reboot ────────────────────────────────────────────────────
        private void CollectPendingReboot(List<PerfItem> items)
        {
            // Track WHICH flag triggered - "restart to finish updates" is only true for
            // the WU/CBS flags; PendingFileRenameOperations or a rename are different.
            var sources = new List<string>();
            try
            {
                if (_isLocal)
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    {
                        if (SubKeyExists(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) sources.Add("CBS servicing");
                        if (SubKeyExists(hklm, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) sources.Add("Windows Update");
                        using (var sm = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
                            if (sm != null && sm.GetValue("PendingFileRenameOperations") != null) sources.Add("PendingFileRenameOperations");
                        using (var cn = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Netlogon"))
                            if (cn != null && (cn.GetValue("JoinDomain") != null || cn.GetValue("AvoidSpnSet") != null)) sources.Add("Domain join");
                        if (ComputerRenamePending(hklm)) sources.Add("Computer rename");
                    }
                }
                else
                {
                    using (var reg = new WmiRegistry(BuildScope(@"root\cimv2")))
                    {
                        if (ChildExists(reg, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing", "RebootPending")) sources.Add("CBS servicing");
                        if (ChildExists(reg, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update", "RebootRequired")) sources.Add("Windows Update");
                    }
                }
            }
            catch (Exception ex) { Logger.Log("Sec.Reboot: " + ex.Message); }

            items.Add(new PerfItem
            {
                Name = "Pending reboot",
                Value = sources.Count > 0 ? "Yes (" + string.Join(", ", sources.ToArray()) + ")" : "No",
                Level = sources.Count > 0 ? "warn" : "ok"
            });
        }

        // Computer rename queued: ActiveComputerName != pending ComputerName
        private static bool ComputerRenamePending(RegistryKey hklm)
        {
            try
            {
                using (var a = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName"))
                using (var p = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName"))
                {
                    if (a == null || p == null) return false;
                    string an = a.GetValue("ComputerName") as string;
                    string pn = p.GetValue("ComputerName") as string;
                    return !string.IsNullOrEmpty(an) && !string.IsNullOrEmpty(pn) &&
                           !string.Equals(an, pn, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private static bool SubKeyExists(RegistryKey baseKey, string path)
        {
            try { using (var k = baseKey.OpenSubKey(path)) return k != null; }
            catch { return false; }
        }

        private static bool ChildExists(WmiRegistry reg, string parentPath, string child)
        {
            try
            {
                string[] keys = reg.EnumKeys(WmiRegistry.HKLM, parentPath);
                if (keys == null) return false;
                foreach (string k in keys)
                    if (string.Equals(k, child, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            catch { return false; }
        }

        private static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private ManagementScope BuildScope(string ns)
        {
            if (_isLocal)
            {
                var s = new ManagementScope(@"\\.\" + ns);
                s.Connect();
                return s;
            }
            var opts = new ConnectionOptions
            {
                Username = _settings.Username, Password = _settings.Password,
                Impersonation = ImpersonationLevel.Impersonate,
                Authentication = AuthenticationLevel.PacketPrivacy
            };
            var ms = new ManagementScope(@"\\" + _settings.TargetIp + @"\" + ns, opts);
            ms.Connect();
            return ms;
        }

        private static string GetS(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; } }
        private static int GetI(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? Convert.ToInt32(v) : 0; } catch { return 0; } }
        private static bool GetB(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null && Convert.ToBoolean(v); } catch { return false; } }
    }
}

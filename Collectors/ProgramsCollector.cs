using System;
using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class ProgramsCollector
    {
        private readonly ManagementScope _scope;
        private readonly string _selectedSid;

        private static readonly string[] _suspiciousKeywords = {
            "driver booster", "driver easy", "driver genius", "driverpack",
            "advanced systemcare", "iobit", "reimage", "pc optimizer",
            "registry cleaner", "system mechanic", "speedupmypc"
        };

        public ProgramsCollector(ManagementScope scope, string selectedUserSid)
        {
            _scope = scope;
            _selectedSid = selectedUserSid;
        }

        public List<InstalledProgram> Collect()
        {
            var result = new List<InstalledProgram>();

            using (var reg = new WmiRegistry(_scope))
            {
                // HKLM 64-bit
                CollectFromKey(reg, WmiRegistry.HKLM,
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", result, "System");
                // HKLM 32-bit (WOW6432Node)
                CollectFromKey(reg, WmiRegistry.HKLM,
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", result, "System (32-bit)");

                // Selected user via HKU\{SID}
                if (!string.IsNullOrEmpty(_selectedSid))
                {
                    CollectFromKey(reg, WmiRegistry.HKU,
                        _selectedSid + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                        result, "User");
                    CollectFromKey(reg, WmiRegistry.HKU,
                        _selectedSid + @"\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                        result, "User (32-bit)");
                }
                else
                {
                    // Enumerate all loaded user profiles
                    string[] sids = reg.EnumKeys(WmiRegistry.HKU, "");
                    foreach (string sid in sids)
                    {
                        if (!sid.StartsWith("S-1-5-21")) continue;
                        if (sid.EndsWith("_Classes")) continue;
                        CollectFromKey(reg, WmiRegistry.HKU,
                            sid + @"\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                            result, "User-" + sid.Substring(sid.Length - 4));
                    }
                }
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deduped = new List<InstalledProgram>();
            foreach (var p in result)
                if (seen.Add(p.Name))
                    deduped.Add(p);

            deduped.Sort((a, b) => string.Compare(b.InstallDate, a.InstallDate, StringComparison.Ordinal));
            return deduped;
        }

        private void CollectFromKey(WmiRegistry reg, uint hive, string keyPath,
            List<InstalledProgram> result, string source)
        {
            try
            {
                string[] subkeys = reg.EnumKeys(hive, keyPath);
                Logger.Log("ProgramsCollector: " + keyPath + " => " + subkeys.Length + " subkeys");

                foreach (string subkey in subkeys)
                {
                    string fullPath = keyPath + @"\" + subkey;
                    string name = reg.GetString(hive, fullPath, "DisplayName");
                    // Some installers write DisplayName as REG_EXPAND_SZ, which
                    // GetStringValue returns as null - those entries were being dropped.
                    if (string.IsNullOrWhiteSpace(name))
                        name = reg.GetExpandedString(hive, fullPath, "DisplayName");
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    string version   = reg.GetString(hive, fullPath, "DisplayVersion") ?? "";
                    string publisher = reg.GetString(hive, fullPath, "Publisher") ?? "";
                    string dateRaw   = reg.GetString(hive, fullPath, "InstallDate") ?? "";
                    string date      = ParseInstallDate(dateRaw);

                    bool suspicious = IsSuspicious(name, publisher);
                    result.Add(new InstalledProgram
                    {
                        Name         = name,
                        Version      = version,
                        Publisher    = publisher,
                        InstallDate  = date,
                        IsSuspicious = suspicious,
                        Note         = suspicious ? "SUSPICIOUS" : ""
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Log("ProgramsCollector.CollectFromKey(" + keyPath + "): " + ex.Message);
            }
        }

        private string ParseInstallDate(string raw)
        {
            DateTime dt;
            if (!string.IsNullOrEmpty(raw) && raw.Length == 8 &&
                DateTime.TryParseExact(raw, "yyyyMMdd", null,
                    System.Globalization.DateTimeStyles.None, out dt))
                return dt.ToString("yyyy-MM-dd");
            return raw;
        }

        private bool IsSuspicious(string name, string publisher)
        {
            string combined = (name + " " + publisher).ToLowerInvariant();
            foreach (var kw in _suspiciousKeywords)
                if (combined.Contains(kw)) return true;
            return false;
        }
    }
}

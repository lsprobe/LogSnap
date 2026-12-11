using System;
using System.Collections.Generic;
using System.Management;
using System.Security.Principal;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Physical disk health, SSD-aware.
    //   MSFT_PhysicalDisk (root\Microsoft\Windows\Storage) - MediaType (SSD/HDD),
    //       BusType (NVMe/SATA), model, size, HealthStatus. No admin needed.
    //   MSFT_StorageReliabilityCounter (associated) - Wear %, Temperature,
    //       PowerOnHours, read/write errors. REQUIRES ADMIN.
    //   MSStorageDriver_FailurePredictStatus (root\WMI) - SMART predict-fail flag.
    //   Win32_DiskDrive (cimv2) - fallback for pre-Win8 systems without the Storage API.
    public class DiskHealthCollector
    {
        private readonly ManagementScope _cimv2Scope;
        private readonly AppSettings _settings;

        public DiskHealthCollector(ManagementScope cimv2Scope, AppSettings settings)
        {
            _cimv2Scope = cimv2Scope;
            _settings   = settings;
        }

        public List<DiskHealth> Collect()
        {
            List<bool> predictFlags = CollectSmartPredict();

            // Preferred path: the modern Storage Management API (Win8 / 2012+)
            List<DiskHealth> result = CollectViaStorageApi(predictFlags);
            if (result.Count > 0) return result;

            // Fallback: legacy Win32_DiskDrive (e.g. Server 2008 R2)
            return CollectViaWin32(predictFlags);
        }

        // ── MSFT_PhysicalDisk + reliability counters ──────────────────────────
        private List<DiskHealth> CollectViaStorageApi(List<bool> predictFlags)
        {
            var result = new List<DiskHealth>();
            try
            {
                ManagementScope scope = BuildScope(@"root\Microsoft\Windows\Storage");

                var disks = new List<ManagementObject>();
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(
                    "SELECT FriendlyName, MediaType, BusType, Size, HealthStatus, DeviceId " +
                    "FROM MSFT_PhysicalDisk")))
                    foreach (ManagementObject o in q.Get()) disks.Add(o);

                disks.Sort(delegate(ManagementObject a, ManagementObject b)
                { return GetInt(a, "DeviceId").CompareTo(GetInt(b, "DeviceId")); });

                for (int i = 0; i < disks.Count; i++)
                {
                    ManagementObject disk = disks[i];

                    string media  = MediaTypeName(GetInt(disk, "MediaType"));
                    string bus     = BusTypeName(GetInt(disk, "BusType"));
                    string health  = HealthName(GetInt(disk, "HealthStatus"));
                    bool smartFail = i < predictFlags.Count && predictFlags[i];

                    var d = new DiskHealth
                    {
                        Model         = GetStr(disk, "FriendlyName"),
                        MediaType     = media,
                        BusType       = bus,
                        InterfaceType = bus,
                        Size          = FormatSize(GetStr(disk, "Size")),
                        HealthStatus  = health,
                        Status        = health,
                        SmartStatus   = smartFail ? "FAILURE PREDICTED" : "OK",
                        Wear          = "n/a",
                        Temperature   = "n/a",
                        PowerOnHours  = "n/a",
                        ReadWriteErrors = "n/a"
                    };

                    // Reliability counters need admin; over the network they run as the
                    // supplied account (assumed privileged), so only gate the local case.
                    if (_settings.Mode == CollectionMode.Local)
                    {
                        // Preferred: direct SMART pass-through - the same source HD Sentinel
                        // uses. Windows' MSFT_StorageReliabilityCounter is empty/0 for many
                        // consumer NVMe drives. The NVMe query needs NO admin (zero-access
                        // handle); only the ATA fallback + WMI reliability need elevation.
                        bool filled = false;
                        SmartInfo si = SmartReader.Read(GetInt(disk, "DeviceId"), bus == "NVMe");
                        if (si != null)
                        {
                            if (si.HasWear) d.Wear = "used " + si.WearPercent + "%";
                            if (si.HasTemp) d.Temperature = si.TempC + " C";
                            if (si.HasPoh)  d.PowerOnHours = si.PowerOnHours + " h";
                            d.SmartSource = si.Source;
                            filled = si.HasWear || si.HasTemp;
                        }

                        if (!filled)
                        {
                            if (IsElevated()) ReadReliability(disk, d);
                            else
                            {
                                d.Wear = "requires administrator";
                                d.Temperature = "requires administrator";
                                d.PowerOnHours = "requires administrator";
                                d.ReadWriteErrors = "requires administrator";
                            }
                        }
                    }
                    else
                    {
                        // Network: reliability counter runs as the supplied (privileged) account.
                        ReadReliability(disk, d);
                    }

                    d.HasWarning =
                        smartFail ||
                        (health != "Healthy" && health != "n/a") ||
                        WearIsHigh(d.Wear);

                    result.Add(d);
                }

                Logger.Log("DiskHealthCollector.StorageApi: " + result.Count + " disks");
            }
            catch (Exception ex)
            {
                Logger.Log("DiskHealthCollector.StorageApi skipped: " + ex.Message);
            }
            return result;
        }

        // Associated MSFT_StorageReliabilityCounter - the SSD SMART summary (admin only)
        private void ReadReliability(ManagementObject disk, DiskHealth d)
        {
            try
            {
                foreach (ManagementObject rc in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                using (rc)
                {
                    int wear = GetInt(rc, "Wear");           // percent used
                    int temp = GetInt(rc, "Temperature");    // Celsius
                    long poh  = GetLong(rc, "PowerOnHours");
                    long re   = GetLong(rc, "ReadErrorsTotal");
                    long we   = GetLong(rc, "WriteErrorsTotal");

                    if (wear > 0) d.Wear = "used " + wear + "%";
                    if (temp > 0) d.Temperature = temp + " C";
                    if (poh  > 0) d.PowerOnHours = poh + " h";
                    d.ReadWriteErrors = re + " / " + we;
                    d.SmartSource = "WMI MSFT_StorageReliabilityCounter";
                    return;
                }
            }
            catch (ManagementException mex)
            {
                // Access denied when not elevated
                if (mex.Message.IndexOf("Access", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    d.Wear = "requires administrator";
                    d.Temperature = "requires administrator";
                    d.PowerOnHours = "requires administrator";
                }
                else Logger.Log("DiskHealth reliability skipped: " + mex.Message);
            }
            catch (Exception ex)
            {
                Logger.Log("DiskHealth reliability skipped: " + ex.Message);
            }
        }

        // ── Legacy fallback: Win32_DiskDrive ──────────────────────────────────
        private List<DiskHealth> CollectViaWin32(List<bool> predictFlags)
        {
            var result = new List<DiskHealth>();
            try
            {
                using (var q = new ManagementObjectSearcher(_cimv2Scope,
                    new ObjectQuery("SELECT Model, InterfaceType, Size, Status, Index FROM Win32_DiskDrive")))
                {
                    var disks = new List<ManagementBaseObject>();
                    foreach (ManagementObject obj in q.Get()) disks.Add(obj);
                    disks.Sort((a, b) => GetInt(a, "Index").CompareTo(GetInt(b, "Index")));

                    for (int i = 0; i < disks.Count; i++)
                    {
                        var obj = disks[i];
                        string status = GetStr(obj, "Status");
                        bool smartFail = i < predictFlags.Count && predictFlags[i];
                        bool warn = smartFail
                            || (!string.IsNullOrEmpty(status)
                                && status.IndexOf("OK", StringComparison.OrdinalIgnoreCase) < 0);

                        result.Add(new DiskHealth
                        {
                            Model         = GetStr(obj, "Model"),
                            InterfaceType = GetStr(obj, "InterfaceType"),
                            BusType       = GetStr(obj, "InterfaceType"),
                            MediaType     = "n/a",
                            Size          = FormatSize(GetStr(obj, "Size")),
                            Status        = string.IsNullOrEmpty(status) ? "Unknown" : status,
                            HealthStatus  = string.IsNullOrEmpty(status) ? "Unknown" : status,
                            SmartStatus   = smartFail ? "FAILURE PREDICTED" : "OK",
                            Wear          = "n/a", Temperature = "n/a",
                            PowerOnHours  = "n/a", ReadWriteErrors = "n/a",
                            HasWarning    = warn
                        });
                    }
                }
                Logger.Log("DiskHealthCollector.Win32: " + result.Count + " disks");
            }
            catch (Exception ex)
            {
                Logger.LogError("DiskHealthCollector.Win32", ex);
            }
            return result;
        }

        // root\WMI : MSStorageDriver_FailurePredictStatus.PredictFailure (bool)
        private List<bool> CollectSmartPredict()
        {
            var flags = new List<bool>();
            try
            {
                ManagementScope wmiScope = BuildScope(@"root\WMI");
                using (var q = new ManagementObjectSearcher(wmiScope,
                    new ObjectQuery("SELECT PredictFailure FROM MSStorageDriver_FailurePredictStatus")))
                foreach (ManagementObject obj in q.Get())
                {
                    bool pf = false;
                    try { object v = obj["PredictFailure"]; if (v != null) pf = Convert.ToBoolean(v); }
                    catch { }
                    flags.Add(pf);
                }
                Logger.Log("DiskHealthCollector.SMART: " + flags.Count + " disks reporting");
            }
            catch (Exception ex)
            {
                Logger.Log("DiskHealthCollector.SMART skipped: " + ex.Message);
            }
            return flags;
        }

        private ManagementScope BuildScope(string namespacePath)
        {
            if (_settings.Mode == CollectionMode.Local)
            {
                var s = new ManagementScope(@"\\.\" + namespacePath);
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
            var ms = new ManagementScope(@"\\" + _settings.TargetIp + @"\" + namespacePath, opts);
            ms.Connect();
            return ms;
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

        private static bool WearIsHigh(string wear)
        {
            if (string.IsNullOrEmpty(wear)) return false;
            int p;
            var digits = new System.Text.StringBuilder();
            foreach (char c in wear) if (char.IsDigit(c)) digits.Append(c);
            if (digits.Length == 0) return false;
            return int.TryParse(digits.ToString(), out p) && p >= 80;
        }

        private static string MediaTypeName(int t)
        {
            switch (t)
            {
                case 3:  return "HDD";
                case 4:  return "SSD";
                case 5:  return "SCM";
                default: return "Unspecified";
            }
        }

        private static string BusTypeName(int t)
        {
            switch (t)
            {
                case 1:  return "SCSI";
                case 3:  return "ATA";
                case 7:  return "USB";
                case 8:  return "RAID";
                case 9:  return "iSCSI";
                case 10: return "SAS";
                case 11: return "SATA";
                case 16: return "Storage Spaces";
                case 17: return "NVMe";
                default: return "Bus " + t;
            }
        }

        private static string HealthName(int h)
        {
            switch (h)
            {
                case 0:  return "Healthy";
                case 1:  return "Warning";
                case 2:  return "Unhealthy";
                default: return "Unknown";
            }
        }

        private string FormatSize(string sizeBytes)
        {
            if (string.IsNullOrEmpty(sizeBytes)) return "";
            ulong bytes;
            if (!ulong.TryParse(sizeBytes, out bytes)) return "";
            double gb = bytes / 1024.0 / 1024.0 / 1024.0;
            if (gb >= 1000) return Math.Round(gb / 1024.0, 2) + " TB";
            return Math.Round(gb, 1) + " GB";
        }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            try { object v = obj[key]; return v != null ? v.ToString() : ""; }
            catch { return ""; }
        }

        private static int GetInt(ManagementBaseObject obj, string key)
        {
            try { object v = obj[key]; return v != null ? Convert.ToInt32(v) : 0; }
            catch { return 0; }
        }

        private static long GetLong(ManagementBaseObject obj, string key)
        {
            try { object v = obj[key]; return v != null ? Convert.ToInt64(v) : 0; }
            catch { return 0; }
        }
    }
}

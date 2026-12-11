using System;
using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class DriversCollector
    {
        private readonly ManagementScope _scope;

        // Drivers older than this are flagged — 3 years rolling window
        private static readonly DateTime _oldThreshold = DateTime.Now.AddYears(-3);

        // DeviceClass values that actually matter to update
        // Microsoft docs: https://docs.microsoft.com/windows-hardware/drivers/install/system-defined-device-setup-classes-available-to-vendors
        private static readonly HashSet<string> _importantClasses = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase)
        {
            "Display",      // GPU (NVIDIA, AMD, Intel Arc)
            "Net",          // Network adapters (Ethernet, Wi-Fi)
            "Media",        // Audio / Video codecs, sound cards
            "DiskDrive",    // Hard drives, SSDs
            "HDC",          // IDE/SATA/NVMe storage controllers
            "SCSIAdapter",  // SCSI / NVMe host controllers
            "Bluetooth",    // Bluetooth adapters
            "Camera",       // Webcams
            "Biometric",    // Fingerprint readers
        };

        public DriversCollector(ManagementScope scope) { _scope = scope; }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public List<Driver> Collect()
        {
            var result = new List<Driver>();

            using (var q = new ManagementObjectSearcher(_scope,
                new ObjectQuery("SELECT * FROM Win32_PnPSignedDriver WHERE DriverVersion IS NOT NULL")))
            foreach (ManagementObject obj in q.Get())
            {
                string deviceName = GetStr(obj, "DeviceName");
                if (string.IsNullOrEmpty(deviceName)) continue;

                string version    = GetStr(obj, "DriverVersion") ?? "";
                string dateRaw    = GetStr(obj, "DriverDate") ?? "";
                string infName    = GetStr(obj, "InfName") ?? "";
                string devClass   = GetStr(obj, "DeviceClass") ?? "";
                string provider   = GetStr(obj, "DriverProviderName") ?? "";

                string driverDate = ParseWmiDate(dateRaw);
                bool isOld = IsOldDriver(dateRaw, devClass, provider);

                result.Add(new Driver
                {
                    DeviceName    = deviceName,
                    DriverVersion = version,
                    DriverDate    = driverDate,
                    InfName       = infName,
                    Status        = isOld ? "Old" : "OK",
                    IsOld         = isOld
                });
            }

            // Old drivers first, then alphabetical within each group
            result.Sort((a, b) =>
            {
                if (a.IsOld != b.IsOld) return a.IsOld ? -1 : 1;
                return string.Compare(a.DeviceName, b.DeviceName, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private bool IsOldDriver(string wmiDate, string devClass, string provider)
        {
            // Only flag drivers in categories where updates actually matter
            if (!_importantClasses.Contains(devClass)) return false;

            // Microsoft-provided drivers are maintained via Windows Update — not user's responsibility
            if (provider.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) return false;

            if (string.IsNullOrEmpty(wmiDate) || wmiDate.Length < 8) return false;
            try
            {
                DateTime dt;
                if (DateTime.TryParseExact(wmiDate.Substring(0, 8), "yyyyMMdd", null,
                    System.Globalization.DateTimeStyles.None, out dt))
                {
                    // Firmware placeholder dates (e.g. 1968-07-18) are parse anomalies,
                    // not genuinely old drivers — never flag them as old.
                    if (dt.Year < 2000) return false;
                    return dt < _oldThreshold;
                }
            }
            catch { }
            return false;
        }

        private string ParseWmiDate(string wmiDate)
        {
            if (string.IsNullOrEmpty(wmiDate) || wmiDate.Length < 8) return "N/A";
            try
            {
                DateTime dt;
                if (DateTime.TryParseExact(wmiDate.Substring(0, 8), "yyyyMMdd", null,
                    System.Globalization.DateTimeStyles.None, out dt))
                {
                    string s = dt.ToString("yyyy-MM-dd");
                    return dt.Year < 2000 ? s + " (invalid)" : s;
                }
            }
            catch { }
            return wmiDate;
        }
    }
}

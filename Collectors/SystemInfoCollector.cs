using System;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class SystemInfoCollector
    {
        private readonly ManagementScope _scope;

        public SystemInfoCollector(ManagementScope scope)
        {
            _scope = scope;
        }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public SystemInfo Collect()
        {
            var info = new SystemInfo();

            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_OperatingSystem")))
            foreach (ManagementObject obj in q.Get())
            {
                info.ComputerName = GetStr(obj, "CSName");
                info.OS = GetStr(obj, "Caption");
                info.OSBuild = GetStr(obj, "BuildNumber");

                string lastBootRaw = GetStr(obj, "LastBootUpTime");
                if (lastBootRaw != null && lastBootRaw.Length >= 14)
                {
                    DateTime boot;
                    if (DateTime.TryParseExact(lastBootRaw.Substring(0, 14),
                        "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out boot))
                    {
                        info.LastBoot = boot.ToString("yyyy-MM-dd HH:mm");
                        var uptime = DateTime.Now - boot;
                        info.Uptime = (int)uptime.TotalDays + "d " + uptime.Hours + "h " + uptime.Minutes + "min";
                    }
                }

                ulong totalKb;
                string totalKbStr = GetStr(obj, "TotalVisibleMemorySize");
                if (totalKbStr != null && ulong.TryParse(totalKbStr, out totalKb))
                    info.RAM = (totalKb / 1024 / 1024) + " GB";

                ulong freeKb;
                string freeKbStr = GetStr(obj, "FreePhysicalMemory");
                if (freeKbStr != null && ulong.TryParse(freeKbStr, out freeKb))
                    info.RAMFree = string.Format("{0:F1} GB", freeKb / 1024.0 / 1024.0);
            }

            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_ComputerSystem")))
            foreach (ManagementObject obj in q.Get())
            {
                info.Manufacturer = GetStr(obj, "Manufacturer");
                info.Model = GetStr(obj, "Model");
            }

            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_BIOS")))
            foreach (ManagementObject obj in q.Get())
            {
                info.SerialNumber = GetStr(obj, "SerialNumber");
                info.BiosVersion = GetStr(obj, "SMBIOSBIOSVersion");
            }

            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery("SELECT * FROM Win32_Processor")))
            foreach (ManagementObject obj in q.Get())
            {
                string cpu = GetStr(obj, "Name");
                info.CPU = cpu != null ? cpu.Trim() : null;
                break;
            }

            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery(
                "SELECT * FROM Win32_LogicalDisk WHERE DeviceID='C:'")))
            foreach (ManagementObject obj in q.Get())
            {
                ulong size, free;
                string sizeStr = GetStr(obj, "Size");
                string freeStr = GetStr(obj, "FreeSpace");
                if (sizeStr != null && freeStr != null &&
                    ulong.TryParse(sizeStr, out size) && ulong.TryParse(freeStr, out free))
                {
                    double totalGb = size / 1024.0 / 1024 / 1024;
                    double freeGb = free / 1024.0 / 1024 / 1024;
                    int pct = size > 0 ? (int)(free * 100 / size) : 0;
                    info.DiskCTotal = string.Format("{0:F0} GB", totalGb);
                    info.DiskCFree = string.Format("{0:F1} GB", freeGb);
                    info.DiskCFreePercent = pct + "%";
                }
            }

            return info;
        }
    }
}

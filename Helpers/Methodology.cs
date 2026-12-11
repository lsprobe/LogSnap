namespace ITDiagnosticsTool.Helpers
{
    // "How is this collected" reference, shown by the hidden 4-click gesture on a
    // section title. One entry per nav/panel index. Queries mirror the collectors.
    public class MethodologyEntry
    {
        public string Title { get; set; }
        public string Source { get; set; }
        public string Query { get; set; }
        public string PowerShell { get; set; }
    }

    public static class Methodology
    {
        public static MethodologyEntry Get(int navIndex)
        {
            switch (navIndex)
            {
                case 0: return E("System information",
                    "WMI (root\\cimv2): Win32_OperatingSystem, Win32_ComputerSystem, Win32_BIOS, Win32_Processor, Win32_LogicalDisk.",
                    "SELECT * FROM Win32_OperatingSystem\nSELECT * FROM Win32_ComputerSystem\nSELECT * FROM Win32_LogicalDisk WHERE DeviceID='C:'",
                    "Get-CimInstance Win32_OperatingSystem\nGet-CimInstance Win32_ComputerSystem\nGet-CimInstance Win32_LogicalDisk -Filter \"DeviceID='C:'\"");

                case 1: return E("Network adapters",
                    "WMI: Win32_NetworkAdapterConfiguration (IP-enabled) joined to Win32_NetworkAdapter.",
                    "SELECT * FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True",
                    "Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True'");

                case 2: return E("Windows Updates",
                    "Local: Windows Update Agent COM (Microsoft.Update.Session) on an STA thread - same history as Settings. Network: WindowsUpdateClient/Operational event log (Event 19 installed, 20 failed). Fallback: Win32_QuickFixEngineering.",
                    "IUpdateSearcher.QueryHistory(0, count)   // WUA COM",
                    "$s = New-Object -ComObject Microsoft.Update.Session\n$s.CreateUpdateSearcher().QueryHistory(0,100) | Select Date,Title,ResultCode");

                case 3: return E("Installed programs",
                    "Registry Uninstall keys via WMI StdRegProv (HKLM 64-bit, WOW6432Node 32-bit, and each loaded user HKU\\{SID}).",
                    "HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*  ->  DisplayName, DisplayVersion, Publisher, InstallDate",
                    "Get-ItemProperty 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*',\n  'HKLM:\\SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*' |\n  Select DisplayName, DisplayVersion, Publisher, InstallDate");

                case 4: return E("Drivers",
                    "WMI: Win32_PnPSignedDriver. Flagged 'old' only for update-relevant classes (Display, Net, Media, storage, Bluetooth, Camera, Biometric) older than 3 years and not Microsoft-provided.",
                    "SELECT * FROM Win32_PnPSignedDriver WHERE DriverVersion IS NOT NULL",
                    "Get-CimInstance Win32_PnPSignedDriver |\n  Select DeviceName, DriverVersion, DriverDate, DriverProviderName, DeviceClass");

                case 5: return E("Startup apps",
                    "Three sources merged: Win32_StartupCommand; HKU\\{SID}\\...\\Run and RunOnce via WMI registry; Task Scheduler logon/boot tasks (Schedule.Service COM). Enabled/Disabled from the StartupApproved binary flag (0x02 on / 0x03 off).",
                    "SELECT * FROM Win32_StartupCommand\n+ HKCU\\...\\Explorer\\StartupApproved\\Run  (binary state)",
                    "Get-CimInstance Win32_StartupCommand | Select Name, Command, Location\nGet-ScheduledTask | ? { $_.Triggers.CimClass.CimClassName -match 'Logon|Boot' }");

                case 6: return E("Scheduled tasks",
                    "Task Scheduler COM API (Schedule.Service) walked recursively - same data as taskschd.msc, including LastRunTime, NextRunTime, LastTaskResult, Author.",
                    "Schedule.Service -> GetFolder(\"\\\").GetTasks(1)  // 1 = include hidden",
                    "Get-ScheduledTask | Get-ScheduledTaskInfo |\n  Select TaskName, LastRunTime, NextRunTime, LastTaskResult");

                case 7: return E("Services",
                    "WMI: Win32_Service. A service is flagged problematic when a critical auto-start service is Stopped.",
                    "SELECT * FROM Win32_Service",
                    "Get-CimInstance Win32_Service |\n  Select DisplayName, Name, State, StartMode");

                case 8: return E("Processes",
                    "WMI: Win32_Process - ALL running processes, sorted by working-set RAM (most first, no cap). The Performance report also carries a top-11 slice for context.",
                    "SELECT ProcessId, Name, WorkingSetSize FROM Win32_Process",
                    "Get-CimInstance Win32_Process | Sort-Object WorkingSetSize -Descending |\n  Select Name, ProcessId, @{n='RAM_MB';e={[int]($_.WorkingSetSize/1MB)}}");

                case 9: return E("Crash / Logs",
                    "System + Application event logs, Critical + Error level, over the chosen window. Local: EventLogReader. Network: Win32_NTLogEvent (EventType=1) over WMI. Minidumps listed from C:\\Windows\\Minidump.",
                    "*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= N]]]",
                    "Get-WinEvent -FilterHashtable @{LogName='System','Application'; Level=1,2;\n  StartTime=(Get-Date).AddHours(-48)}");

                case 10: return E("Reliability",
                    "WMI: Win32_ReliabilityRecords - the same source as Windows Reliability Monitor (perfmon /rel).",
                    "SELECT * FROM Win32_ReliabilityRecords",
                    "Get-CimInstance Win32_ReliabilityRecords |\n  Select TimeGenerated, SourceName, Message");

                case 11: return E("Disk health (SSD / SMART)",
                    "Storage API (root\\Microsoft\\Windows\\Storage): MSFT_PhysicalDisk (SSD/HDD, NVMe/SATA, HealthStatus) + associated MSFT_StorageReliabilityCounter (wear %, temperature, power-on hours - needs admin). SMART predict-fail from root\\WMI MSStorageDriver_FailurePredictStatus.",
                    "SELECT * FROM MSFT_PhysicalDisk\nSELECT PredictFailure FROM MSStorageDriver_FailurePredictStatus",
                    "Get-PhysicalDisk | Select FriendlyName, MediaType, BusType, HealthStatus\nGet-PhysicalDisk | Get-StorageReliabilityCounter | Select Wear, Temperature, PowerOnHours");

                case 12: return E("BSOD analysis",
                    "Minidump files in C:\\Windows\\Minidump are parsed directly - the binary DUMP_HEADER32/64 is read to extract the BugCheckCode. No WinDbg required.",
                    "Read *.dmp header -> BugCheckCode -> stop-code name + probable cause",
                    "Get-ChildItem C:\\Windows\\Minidump\\*.dmp   # LogSnap parses the header itself");

                case 13: return E("Shutdowns",
                    "System event log: 41 (Kernel-Power, dirty reboot), 6008 (unexpected shutdown), 1001 (bugcheck/BSOD), 6005/6006 (clean start/stop). 30-day window.",
                    "*[System[(EventID=41 or EventID=6008 or EventID=1001 or EventID=6005 or EventID=6006)]]",
                    "Get-WinEvent -FilterHashtable @{LogName='System'; Id=41,6008,1001,6005,6006}");

                case 14: return E("Store apps",
                    "Get-AppxPackage via powershell.exe (local only). Update status matched from WUA COM history by 12-char product-id prefix.",
                    "Get-AppxPackage   // via powershell.exe -EncodedCommand",
                    "Get-AppxPackage | Select Name, Version, Publisher, InstallLocation");

                case 15: return E("Hardware errors (WHEA) + Memory Diagnostic + GPU",
                    "Three sources. WHEA: System event log, provider Microsoft-Windows-WHEA-Logger. Level 1-2 = fatal (causes BSOD 0x124), Level 3 = corrected (early sign of failing RAM/CPU/PCIe). 90-day window. Windows Memory Diagnostic (mdsched.exe): System event log, provider Microsoft-Windows-MemoryDiagnostics-Results - Event 1201/1101 (Information) = no errors, Event 1102 (Error) = memory errors detected. GPU: Win32_VideoController (model, driver version/date); TDR = Display event 4101; driver crashes = Error/Critical events from vendor providers (nvlddmkm/amdkmdag/amdwddmg/igfx*); video hardware errors = LiveKernelEvent 141 dumps under C:\\Windows\\LiveKernelReports\\WATCHDOG.",
                    "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger']]]\n*[System[Provider[@Name='Microsoft-Windows-MemoryDiagnostics-Results']]]\nSELECT * FROM Win32_VideoController   +   *[System[Provider[@Name='Display'] and EventID=4101]]",
                    "Get-WinEvent -FilterHashtable @{LogName='System';\n  ProviderName='Microsoft-Windows-WHEA-Logger'}\nGet-CimInstance Win32_VideoController | Select Name, DriverVersion, DriverDate\nGet-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Display'; Id=4101}\nGet-ChildItem C:\\Windows\\LiveKernelReports\\WATCHDOG");

                case 16: return E("Problem devices",
                    "WMI: Win32_PnPEntity with a non-zero ConfigManagerErrorCode - exactly the devices with a yellow mark in Device Manager. The code maps to the CM_PROB_* constant.",
                    "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0",
                    "Get-CimInstance Win32_PnPEntity -Filter 'ConfigManagerErrorCode<>0' |\n  Select Name, ConfigManagerErrorCode, DeviceID");

                case 17: return E("Power / Sleep",
                    "System log: Kernel-Power 42/107 (sleep/resume), 506/507 (Modern Standby), Power-Troubleshooter 1 (wake source). Config (local): powercfg /a, /q (lid), /lastwake, /devicequery, /sleepstudy.",
                    "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=42 or EventID=107 or EventID=506 or EventID=507)]]",
                    "Get-WinEvent -FilterHashtable @{LogName='System'; Id=42,107,506,507,1}\npowercfg /a ; powercfg /lastwake");

                case 18: return E("Battery",
                    "WMI: Win32_Battery (cimv2) + BatteryStaticData / BatteryFullChargedCapacity / BatteryCycleCount (root\\WMI). Health = FullChargedCapacity / DesignedCapacity. History (local): powercfg /batteryreport.",
                    "SELECT * FROM Win32_Battery\nSELECT DesignedCapacity FROM BatteryStaticData   // root\\WMI",
                    "Get-CimInstance Win32_Battery\npowercfg /batteryreport /output battery.html");

                case 19: return E("Performance / slowness",
                    "A: Diagnostics-Performance/Operational (Event 100-103, slow-boot culprits), Win32_OperatingSystem (RAM), Win32_PowerPlan, storage-provider error events. B (local): Win32_UserProfile + registry (roaming, redirection, hive sizes, mapped drives, orphan shell ext). C (local): live registry/file/process-launch latency micro-benchmarks.",
                    "Microsoft-Windows-Diagnostics-Performance/Operational  (EventID 101/102/103 -> FriendlyName, TotalTime)",
                    "Get-WinEvent -LogName 'Microsoft-Windows-Diagnostics-Performance/Operational' |\n  ? Id -in 101,102,103 | Select Id, Message");

                case 20: return E("Security",
                    "Antivirus/firewall from root\\SecurityCenter2 (productState decoded to on/off + up-to-date, so a 3rd-party AV like CrowdStrike isn't misread as 'Defender off'). Defender detail from MSFT_MpComputerStatus. BitLocker from Win32_EncryptableVolume (admin). Activation from SoftwareLicensingProduct. Pending reboot from registry flags.",
                    "SELECT displayName, productState FROM AntiVirusProduct   // root\\SecurityCenter2\nSELECT ProtectionStatus FROM Win32_EncryptableVolume   // admin",
                    "Get-CimInstance -Namespace root\\SecurityCenter2 AntiVirusProduct, FirewallProduct\nGet-MpComputerStatus | Select RealTimeProtectionEnabled, AMRunningMode\nGet-BitLockerVolume; (Get-CimInstance SoftwareLicensingProduct -Filter \"PartialProductKey IS NOT NULL\").LicenseStatus");

                case 21: return E("Overview (health summary)",
                    "Not a data source. It aggregates every warning/problem found by the other sections into one ranked list, adds a plain-language recommendation per item, and computes an overall score (100 - problems*10 - warnings*3). Verdict and recommendations live in the app only - the exported report stays raw so the AI does its own analysis.",
                    "(in-app aggregation of all sections - no query)",
                    "");

                case 22: return E("Recent Changes",
                    "One timeline merged from: installed programs (registry InstallDate), Windows updates, scheduled tasks (RegistrationDate), driver installs (C:\\Windows\\INF\\setupapi.dev.log - the real install time, not DriverDate), and system restore points. Filtered to the chosen day window.",
                    "setupapi.dev.log  ->  >>> Section start <date>  +  [Import Driver Package ...]\nSELECT Description, CreationTime FROM SystemRestore   // root\\default",
                    "Select-String 'Section start' C:\\Windows\\INF\\setupapi.dev.log\nGet-CimInstance -Namespace root\\default SystemRestore | Select CreationTime, Description\nGet-CimInstance Win32_Product   # or the Uninstall registry keys, by InstallDate");

                case 23: return E("Disk Space",
                    "Volumes: WMI Win32_LogicalDisk (DriveType=3, fixed). Consumers: direct folder/file sizing of the well-known reclaimable hot-spots (Windows Update cache, Delivery Optimization, Windows\\Temp, CBS logs, WER, Recycle Bin, Minidump, Windows.old, hiberfil/pagefile/swapfile). Walks are time-boxed (6s) and skip reparse points so junctions/hardlink farms can't hang or overcount. WinSxS is NOT walked (raw size overcounts hardlinks) - use DISM AnalyzeComponentStore instead. Local mode only for the folder sizing.",
                    "SELECT * FROM Win32_LogicalDisk WHERE DriveType=3\n(folder walk of SoftwareDistribution\\Download, Temp, Windows.old, $Recycle.Bin, ...)",
                    "Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' |\n  Select DeviceID, @{n='FreeGB';e={[math]::Round($_.FreeSpace/1GB,1)}}, @{n='SizeGB';e={[math]::Round($_.Size/1GB,1)}}\nDism /Online /Cleanup-Image /AnalyzeComponentStore   # WinSxS reclaimable size");

                default: return E("Section",
                    "Data is collected via WMI, the Windows event log, or COM APIs.",
                    "(see LogSnap methodology document)", "");
            }
        }

        private static MethodologyEntry E(string title, string source, string query, string ps)
        {
            var e = new MethodologyEntry();
            e.Title = title; e.Source = source; e.Query = query; e.PowerShell = ps;
            return e;
        }
    }
}

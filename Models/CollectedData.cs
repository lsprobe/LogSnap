using System;
using System.Collections.Generic;

namespace ITDiagnosticsTool.Models
{
    public class SystemInfo
    {
        public string ComputerName { get; set; }
        public string OS { get; set; }
        public string OSBuild { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string CPU { get; set; }
        public string RAM { get; set; }
        public string RAMFree { get; set; }
        public string DiskCTotal { get; set; }
        public string DiskCFree { get; set; }
        public string DiskCFreePercent { get; set; }
        public string BiosVersion { get; set; }
        public string LastBoot { get; set; }
        public string Uptime { get; set; }
    }

    public class NetworkAdapter
    {
        public string Name { get; set; }
        public string Status { get; set; }
        public string LinkSpeed { get; set; }
        public string IpAddress { get; set; }
        public string SubnetMask { get; set; }
        public string Gateway { get; set; }
        public string DnsPrimary { get; set; }
        public string DnsSecondary { get; set; }
        public string MacAddress { get; set; }
    }

    public class WindowsUpdate
    {
        public string Date { get; set; }
        public string HotFixId { get; set; }
        public string Description { get; set; }
        public string Status { get; set; }
    }

    public class InstalledProgram
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string InstallDate { get; set; }
        public string Publisher { get; set; }
        public bool IsSuspicious { get; set; }
        public string Note { get; set; }
    }

    public class Driver
    {
        public string DeviceName { get; set; }
        public string DriverVersion { get; set; }
        public string DriverDate { get; set; }
        public string InfName { get; set; }
        public string Status { get; set; }
        public bool IsOld { get; set; }
    }

    public class StartupItem
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string Location { get; set; }
        public string User { get; set; }
        public string Status { get; set; }   // Enabled / Disabled (from StartupApproved)
        public bool IsSuspicious { get; set; }
    }

    public class ScheduledTask
    {
        public string TaskName { get; set; }
        public string TaskPath { get; set; }
        public string Status { get; set; }
        public string LastRunTime { get; set; }
        public string NextRunTime { get; set; }
        public string LastResult { get; set; }        // decoded "meaning (0xCODE)"
        public bool LastResultFailed { get; set; }     // true only for genuine failures (not S_* status codes)
        public string Author { get; set; }
        public string CreatedDate { get; set; }
        public bool IsRecent { get; set; }
    }

    public class ServiceItem
    {
        public string DisplayName { get; set; }
        public string ServiceName { get; set; }
        public string Status { get; set; }
        public string StartType { get; set; }
        public bool IsProblematic { get; set; }
    }

    public class ProcessItem
    {
        public string Name { get; set; }
        public double CpuPercent { get; set; }
        public string RamMb { get; set; }
        public int Pid { get; set; }
        public bool IsHighCpu { get; set; }
    }

    public class CrashEvent
    {
        public string DateTime { get; set; }
        public string Description { get; set; }
        public string Type { get; set; }
        public string FileName { get; set; }
        public string EventId { get; set; }
        public int Count { get; set; }        // >1 = grouped repeats
        public string LastSeen { get; set; }
    }

    public class ReliabilityRecord
    {
        public string Date { get; set; }
        public string SourceName { get; set; }
        public string Description { get; set; }
        public string EventType { get; set; }
        public int Count { get; set; }        // >1 = grouped repeats
        public string LastSeen { get; set; }
    }

    public class MinidumpInfo
    {
        public string FileName { get; set; }
        public string CrashTime { get; set; }
        public string BugCheckCode { get; set; }
        public string BugCheckName { get; set; }
        public string ProbableCause { get; set; }
        public string Parameters { get; set; }
    }

    public class ShutdownEvent
    {
        public string DateTime { get; set; }
        public string EventId { get; set; }
        public string Type { get; set; }
        public string Description { get; set; }
        public bool IsBad { get; set; }
    }

    public class DiskHealth
    {
        public string Model { get; set; }
        public string InterfaceType { get; set; }
        public string Size { get; set; }
        public string Status { get; set; }        // Win32_DiskDrive.Status
        public string SmartStatus { get; set; }   // OK / FAILURE PREDICTED
        public string MediaType { get; set; }     // SSD / HDD / SCM
        public string BusType { get; set; }        // NVMe / SATA / USB ...
        public string HealthStatus { get; set; }   // Healthy / Warning / Unhealthy (MSFT_PhysicalDisk)
        public string Wear { get; set; }           // SSD wear ("used X%", or admin note)
        public string Temperature { get; set; }    // "41 C"
        public string PowerOnHours { get; set; }   // "3200 h"
        public string ReadWriteErrors { get; set; }// "0 / 0"
        public string SmartSource { get; set; }    // where Wear/Temp came from (pass-through vs WMI)
        public bool HasWarning { get; set; }
    }

    // "What is filling up the disk" forensics (nav 23).
    public class DiskVolumeInfo
    {
        public string Drive { get; set; }        // "C:"
        public string Label { get; set; }
        public string FileSystem { get; set; }
        public string Total { get; set; }        // "465 GB"
        public string Used { get; set; }
        public string Free { get; set; }
        public int UsedPercent { get; set; }
        public bool Low { get; set; }             // free below the low-space threshold
    }

    public class SpaceConsumer
    {
        public string Name { get; set; }          // "Windows Update cache"
        public string Path { get; set; }
        public string Size { get; set; }          // "1.8 GB"
        public long Bytes { get; set; }
        public string Hint { get; set; }          // how to reclaim it
        public string Level { get; set; }         // ok / warn (large stands out)
        public bool Partial { get; set; }         // walk hit its time budget - size is a lower bound
    }

    public class DiskSpaceReport
    {
        public List<DiskVolumeInfo> Volumes { get; set; }
        public List<SpaceConsumer> Consumers { get; set; }
        public List<SpaceConsumer> Profiles { get; set; }  // per-user profile sizes (deep scan only)
        public string ComponentStoreNote { get; set; }     // WinSxS RAW facts (MD) + skip-case message

        // WinSxS extras for the UI only (rich text with the cleanup command). The MD keeps
        // ComponentStoreNote (raw facts, no advice) so it doesn't steer the AI's analysis.
        public bool WinSxsAnalyzed { get; set; }
        public string WinSxsSize { get; set; }      // DISM actual size, e.g. "22.86 GB"
        public string WinSxsPath { get; set; }
        public string WinSxsUiText { get; set; }    // rich, with "To reclaim: Dism ..." (UI only)
    }

    public class StoreApp
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string UpdateStatus { get; set; }  // "—" / "Updated" / "Failed"
        public string LastUpdate { get; set; }    // date of last update attempt
        public bool HasFailure { get; set; }
    }

    // Windows Memory Diagnostic (mdsched.exe) result, read from the System event log
    // provider Microsoft-Windows-MemoryDiagnostics-Results. Shown in the Hardware
    // Errors section since a RAM test result is a hardware-health signal.
    public class MemoryDiagnostic
    {
        public bool WasRun { get; set; }        // a result event was found in the log
        public string LastRun { get; set; }     // "yyyy-MM-dd HH:mm" of the latest result
        public bool HasErrors { get; set; }     // latest result was an error (Event 1102 / Level 2)
        public string Result { get; set; }      // "No errors detected" / "Errors detected"
        public string Detail { get; set; }      // event message text
        public string EventId { get; set; }     // 1101 / 1201 / 1102
        public string Source { get; set; }      // trace: provider + event id + log
    }

    // GPU health — inventory (Win32_VideoController) + error-event counts. Shown in the
    // Hardware Errors section (a GPU fault is a hardware-health signal).
    public class GpuAdapter
    {
        public string Name { get; set; }
        public string DriverVersion { get; set; }
        public string DriverDate { get; set; }
    }

    public class GpuInfo
    {
        public List<GpuAdapter> Adapters { get; set; }
        public int Days { get; set; }
        public int TdrCount { get; set; }        // Display event 4101 (TDR resets)
        public int DriverCrashes { get; set; }   // Error/Critical events from GPU vendor providers
        public int VideoHwErrors { get; set; }   // LiveKernelEvent 141 (LiveKernelReports\WATCHDOG dumps)
        public bool HasWarning { get; set; }
    }

    public class HardwareError
    {
        public string DateTime { get; set; }
        public string EventId { get; set; }
        public string Severity { get; set; }   // Corrected / Fatal
        public string Component { get; set; }  // Memory / Processor / PCI Express
        public string Description { get; set; }
        public bool IsFatal { get; set; }
    }

    public class ProblemDevice
    {
        public string Name { get; set; }
        public string ProblemCode { get; set; }   // "Code 12 (CM_PROB_NORMAL_CONFLICT)"
        public string Description { get; set; }
        public string InstanceId { get; set; }
    }

    // One sleep -> wake cycle, reconstructed from the System event log
    public class PowerSession
    {
        public string SleepTime { get; set; }
        public string SleepState { get; set; }     // Sleep (S3) / Hibernate (S4) / Modern Standby (S0)
        public string SleepTrigger { get; set; }   // Button or Lid / Battery / Application API ...
        public string WakeTime { get; set; }
        public string WakeSource { get; set; }
        public string Duration { get; set; }
        public string ResumeResult { get; set; }   // OK, or what went wrong on resume
        public bool IsBad { get; set; }
    }

    // A single powercfg-derived setting (local mode only)
    public class PowerSetting
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public bool IsWarning { get; set; }
    }

    // ── Performance / slowness diagnostics ────────────────────────────────────
    // Generic evidence row. Level: "ok" | "warn" | "bad".
    public class PerfItem
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public string Level { get; set; }
        public string Source { get; set; }   // where taken from: log/provider+id, WMI class, powercfg (IT-admin trace)
    }

    // A boot/shutdown slowdown culprit from the Diagnostics-Performance log
    public class SlowStartItem
    {
        public string Name { get; set; }
        public string Kind { get; set; }    // Application / Driver / Service
        public string Impact { get; set; }  // worst impact, e.g. "8.4 s"
        public int Count { get; set; }      // how many boots it appeared in
    }

    // A mapped network drive and whether its server responds
    public class MappedDrive
    {
        public string Letter { get; set; }
        public string Path { get; set; }
        public string Status { get; set; } // Reachable / Unreachable
        public bool Ok { get; set; }
    }

    // Per-user profile analysis (local mode only)
    public class ProfileDiag
    {
        public string User { get; set; }
        public string Sid { get; set; }
        public List<PerfItem> Items { get; set; }          // roaming, size, redirection, temp
        public List<MappedDrive> MappedDrives { get; set; }
        public List<PerfItem> RegistryHealth { get; set; } // hive sizes, key counts, orphan CLSID
    }

    // One dated change on the machine (install / update / driver / task / restore point)
    public class ChangeEvent
    {
        public string Date { get; set; }
        public string Type { get; set; }         // App / Update / Driver / Task / Restore
        public string Description { get; set; }
        public string SortKey { get; set; }      // yyyyMMddHHmm for ordering
    }

    // Live latency test results (local mode only, separate button)
    public class LatencyTest
    {
        public bool WasRun { get; set; }
        public List<PerfItem> Resources { get; set; }  // CPU %, disk queue, RAM free
        public List<PerfItem> Latencies { get; set; }  // registry / file / process launch
        public List<PerfItem> CpuLoad { get; set; }    // active all-core load test (throttle check)

        // Structured load-test outcome, used to qualify the passive Event 37 verdict
        public bool CpuTestRun { get; set; }
        public bool CpuReachedTurbo { get; set; }      // peak clock > ~110% of base => turbo works
        public bool CpuDrooped { get; set; }           // sustained dropped from peak => thermal/power throttle
        public double CpuPeakMhz { get; set; }
        public double CpuSustainedMhz { get; set; }
        public double CpuBaseMhz { get; set; }
        public bool CpuLoadInconclusive { get; set; }  // load never reached ~full CPU (busy machine) => don't judge throttle
        public double CpuLoadPct { get; set; }          // actual % CPU utilization reached under load
    }

    // Battery wear: FullChargeCapacity / DesignCapacity
    public class BatteryInfo
    {
        public string Name { get; set; }
        public string Manufacturer { get; set; }
        public string SerialNumber { get; set; }
        public string Chemistry { get; set; }
        public string DesignCapacity { get; set; }
        public string FullChargeCapacity { get; set; }
        public string HealthPercent { get; set; }
        public string CycleCount { get; set; }
        public string ChargeRemaining { get; set; }
        public string Status { get; set; }
        public string Voltage { get; set; }
        public string EstimatedRuntime { get; set; }
        public bool HasWarning { get; set; }    // worn  (< 80 %)
        public bool IsCritical { get; set; }    // replace (< 60 %)
    }

    // One row of the powercfg battery report capacity history (local mode only)
    public class BatteryHistoryPoint
    {
        public string Period { get; set; }
        public string FullCharge { get; set; }
        public string DesignCapacity { get; set; }
        public string Health { get; set; }
    }

    public class CollectedData
    {
        public AppSettings Settings { get; set; }
        public DateTime CollectedAt { get; set; }
        public SystemInfo SystemInfo { get; set; }
        public List<NetworkAdapter> NetworkAdapters { get; set; }
        public List<WindowsUpdate> Updates { get; set; }
        public List<InstalledProgram> Programs { get; set; }
        public List<Driver> Drivers { get; set; }
        public List<StartupItem> StartupItems { get; set; }
        public List<ScheduledTask> ScheduledTasks { get; set; }
        public List<ServiceItem> Services { get; set; }
        public List<ProcessItem> Processes { get; set; }
        public List<CrashEvent> CrashEvents { get; set; }
        public List<ReliabilityRecord> ReliabilityRecords { get; set; }
        public List<string> DumpFiles { get; set; }
        public List<MinidumpInfo> Minidumps { get; set; }
        public List<ShutdownEvent> Shutdowns { get; set; }
        public List<DiskHealth> Disks { get; set; }
        public List<StoreApp> StoreApps { get; set; }
        public List<HardwareError> HardwareErrors { get; set; }
        public MemoryDiagnostic MemoryTest { get; set; }
        public GpuInfo Gpu { get; set; }
        public DiskSpaceReport DiskSpace { get; set; }
        public List<ProblemDevice> ProblemDevices { get; set; }
        public List<PowerSession> PowerSessions { get; set; }
        public List<PowerSetting> PowerConfig { get; set; }
        public List<PerfItem> SystemPerf { get; set; }        // A
        public List<SlowStartItem> SlowStartItems { get; set; } // A (perf log)
        public List<SlowStartItem> SlowShutdownItems { get; set; } // A (perf log, shutdown)
        public List<PerfItem> Security { get; set; }           // Security section
        public List<ChangeEvent> RecentChanges { get; set; }   // recent changes timeline
        public ProfileDiag ProfileDiag { get; set; }           // B
        public LatencyTest LatencyTest { get; set; }           // C
        public string SlownessVerdict { get; set; }
        public string SlownessVerdictLevel { get; set; }       // ok / warn / bad
        public List<BatteryInfo> Batteries { get; set; }
        public List<BatteryHistoryPoint> BatteryHistory { get; set; }
        public string BatteryReportPath { get; set; }
        public string SleepStudyPath { get; set; }
        public string Errors { get; set; }

        public CollectedData()
        {
            CollectedAt = DateTime.Now;
            NetworkAdapters = new List<NetworkAdapter>();
            Updates = new List<WindowsUpdate>();
            Programs = new List<InstalledProgram>();
            Drivers = new List<Driver>();
            StartupItems = new List<StartupItem>();
            ScheduledTasks = new List<ScheduledTask>();
            Services = new List<ServiceItem>();
            Processes = new List<ProcessItem>();
            CrashEvents = new List<CrashEvent>();
            ReliabilityRecords = new List<ReliabilityRecord>();
            DumpFiles = new List<string>();
            Minidumps = new List<MinidumpInfo>();
            Shutdowns = new List<ShutdownEvent>();
            Disks = new List<DiskHealth>();
            StoreApps = new List<StoreApp>();
            HardwareErrors = new List<HardwareError>();
            ProblemDevices = new List<ProblemDevice>();
            PowerSessions = new List<PowerSession>();
            PowerConfig = new List<PowerSetting>();
            SystemPerf = new List<PerfItem>();
            SlowStartItems = new List<SlowStartItem>();
            SlowShutdownItems = new List<SlowStartItem>();
            Security = new List<PerfItem>();
            RecentChanges = new List<ChangeEvent>();
            LatencyTest = new LatencyTest();
            SlownessVerdict = "";
            SlownessVerdictLevel = "ok";
            Batteries = new List<BatteryInfo>();
            BatteryHistory = new List<BatteryHistoryPoint>();
            BatteryReportPath = "";
            SleepStudyPath = "";
            Errors = "";
        }
    }
}

using System;
using System.IO;
using System.Text;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Helpers
{
    public static class MarkdownExporter
    {
        public static string Export(CollectedData data, AppSettings settings)
        {
            var sb = new StringBuilder();
            var si = data.SystemInfo;

            sb.AppendLine("# " + BrandHelper.AppName + " Report");
            sb.AppendLine("**Generated:** " + data.CollectedAt.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine("**Computer:** " + (si != null ? si.ComputerName : "N/A"));
            sb.AppendLine("**Mode:** " + (settings.Mode == CollectionMode.Local
                ? "Local"
                : "Network (" + settings.TargetIp + ")"));
            sb.AppendLine();

            sb.AppendLine("## System Information");
            sb.AppendLine("- **OS:** " + (si != null ? si.OS : "") + " (Build " + (si != null ? si.OSBuild : "") + ")");
            sb.AppendLine("- **Model:** " + (si != null ? si.Manufacturer + " " + si.Model : ""));
            sb.AppendLine("- **Serial:** " + (si != null ? si.SerialNumber : ""));
            sb.AppendLine("- **CPU:** " + (si != null ? si.CPU : ""));
            sb.AppendLine("- **RAM:** " + (si != null ? si.RAM + (string.IsNullOrEmpty(si.RAMFree) ? "" : " (" + si.RAMFree + " free)") : ""));
            sb.AppendLine("- **Disk C: Free:** " + (si != null ? si.DiskCFree + " / " + si.DiskCTotal + " (" + si.DiskCFreePercent + ")" : ""));
            sb.AppendLine("- **BIOS:** " + (si != null ? si.BiosVersion : ""));
            sb.AppendLine("- **Last Boot:** " + (si != null ? si.LastBoot : ""));
            sb.AppendLine("- **Uptime:** " + (si != null ? si.Uptime : ""));
            sb.AppendLine();

            sb.AppendLine("## Security");
            if (data.Security != null && data.Security.Count > 0)
                AppendPerfItems(sb, data.Security);
            else sb.AppendLine("_No security data collected._");
            sb.AppendLine();

            sb.AppendLine("## Recent Changes (last " + settings.ReliabilityDays + " days)");
            if (data.RecentChanges != null && data.RecentChanges.Count > 0)
            {
                sb.AppendLine("| When | Type | What changed |");
                sb.AppendLine("|------|------|--------------|");
                foreach (var c in data.RecentChanges)
                    sb.AppendLine("| " + c.Date + " | " + c.Type + " | " + c.Description + " |");
            }
            else sb.AppendLine("_No changes recorded in this period._");
            sb.AppendLine();

            sb.AppendLine("## Network Adapters");
            foreach (var a in data.NetworkAdapters)
            {
                sb.AppendLine("### " + a.Name);
                sb.AppendLine("- **Status:** " + a.Status);
                sb.AppendLine("- **Link Speed:** " + a.LinkSpeed);
                sb.AppendLine("- **IP:** " + a.IpAddress + " / " + a.SubnetMask);
                sb.AppendLine("- **Gateway:** " + a.Gateway);
                sb.AppendLine("- **DNS:** " + a.DnsPrimary + ", " + a.DnsSecondary);
                sb.AppendLine("- **MAC:** " + a.MacAddress);
            }
            sb.AppendLine();

            sb.AppendLine("## Windows Updates (recent)");
            sb.AppendLine("| Date | KB | Description | Status |");
            sb.AppendLine("|------|----|-------------|--------|");
            int updateCount = 0;
            foreach (var u in data.Updates)
            {
                if (updateCount++ > 20) break;
                sb.AppendLine("| " + u.Date + " | " + u.HotFixId + " | " + u.Description + " | " + u.Status + " |");
            }
            sb.AppendLine();

            sb.AppendLine("## Installed Programs");
            sb.AppendLine("| Name | Version | Installed | Note |");
            sb.AppendLine("|------|---------|-----------|------|");
            foreach (var p in data.Programs)
                sb.AppendLine("| " + p.Name + " | " + p.Version + " | " + p.InstallDate + " | " + (p.IsSuspicious ? "SUSPICIOUS" : "") + " |");
            sb.AppendLine();

            sb.AppendLine("## Drivers");
            sb.AppendLine("| Device | Version | Date | Status |");
            sb.AppendLine("|--------|---------|------|--------|");
            foreach (var d in data.Drivers)
                sb.AppendLine("| " + d.DeviceName + " | " + d.DriverVersion + " | " + d.DriverDate + " | " + (d.IsOld ? "OLD" : "OK") + " |");
            sb.AppendLine();

            sb.AppendLine("## Startup Items");
            sb.AppendLine("| Name | Status | Command | Location | User |");
            sb.AppendLine("|------|--------|---------|----------|------|");
            foreach (var s in data.StartupItems)
                sb.AppendLine("| " + (s.IsSuspicious ? "[!] " : "") + s.Name + " | " + s.Status +
                              " | " + s.Command + " | " + s.Location + " | " + s.User + " |");
            sb.AppendLine();

            if (data.ScheduledTasks.Count > 0)
            {
                sb.AppendLine("## Scheduled Tasks");
                sb.AppendLine("| Name | Status | Last Run | Next Run | Result | Created |");
                sb.AppendLine("|------|--------|----------|----------|--------|---------|");
                foreach (var t in data.ScheduledTasks)
                    sb.AppendLine("| " + (t.IsRecent ? "[NEW] " : "") + t.TaskName + " | " + t.Status +
                                  " | " + t.LastRunTime + " | " + t.NextRunTime + " | " + t.LastResult +
                                  " | " + t.CreatedDate + " |");
                sb.AppendLine();
            }

            sb.AppendLine("## Services (stopped auto-start)");
            bool anyProblematic = false;
            foreach (var svc in data.Services)
            {
                if (!svc.IsProblematic) continue;
                if (!anyProblematic)
                {
                    sb.AppendLine("| Service | Name | Status | Start Type |");
                    sb.AppendLine("|---------|------|--------|-----------|");
                    anyProblematic = true;
                }
                sb.AppendLine("| " + svc.DisplayName + " | " + svc.ServiceName + " | " + svc.Status + " | " + svc.StartType + " |");
            }
            if (!anyProblematic) sb.AppendLine("_No stopped auto-start services found._");
            sb.AppendLine();

            sb.AppendLine("## Running Processes (by RAM, " + data.Processes.Count + " total)");
            sb.AppendLine("| Process | RAM | PID |");
            sb.AppendLine("|---------|-----|-----|");
            foreach (var p in data.Processes)
                sb.AppendLine("| " + p.Name + " | " + p.RamMb + " | " + p.Pid + " |");
            sb.AppendLine();

            sb.AppendLine("## Crash Events & Errors (last " + settings.EventLogHours + "h)");
            sb.AppendLine("| First seen | Count | Last seen | Type | EventID | Description |");
            sb.AppendLine("|-----------|-------|-----------|------|---------|-------------|");
            foreach (var c in data.CrashEvents)
                sb.AppendLine("| " + c.DateTime + " | " + (c.Count > 1 ? "×" + c.Count : "1") + " | " +
                              (c.Count > 1 ? c.LastSeen : "") + " | " + c.Type + " | " + c.EventId +
                              " | " + Clean(c.Description) + " |");
            sb.AppendLine();

            if (data.DumpFiles.Count > 0)
            {
                sb.AppendLine("## Minidump Files");
                foreach (var f in data.DumpFiles)
                    sb.AppendLine("- `" + Path.GetFileName(f) + "`");
                sb.AppendLine();
            }

            sb.AppendLine("## BSOD / Minidump Analysis");
            if (data.Minidumps != null && data.Minidumps.Count > 0)
            {
                sb.AppendLine("| Crash Time | Stop Code | Name | Probable Cause | File |");
                sb.AppendLine("|------------|-----------|------|----------------|------|");
                foreach (var m in data.Minidumps)
                    sb.AppendLine("| " + m.CrashTime + " | " + m.BugCheckCode + " | " + m.BugCheckName +
                                  " | " + m.ProbableCause + " | " + m.FileName + " |");
            }
            else sb.AppendLine("_No BSOD crash dumps found._");
            sb.AppendLine();

            sb.AppendLine("## Unexpected Shutdowns & Bugchecks");
            if (data.Shutdowns != null && data.Shutdowns.Count > 0)
            {
                sb.AppendLine("| DateTime | EventID | Type | Description |");
                sb.AppendLine("|----------|---------|------|-------------|");
                foreach (var sh in data.Shutdowns)
                    sb.AppendLine("| " + sh.DateTime + " | " + sh.EventId + " | " + sh.Type +
                                  " | " + sh.Description + " |");
            }
            else sb.AppendLine("_No shutdown events recorded._");
            sb.AppendLine();

            sb.AppendLine("## Battery Health");
            if (data.Batteries != null && data.Batteries.Count > 0)
            {
                foreach (var bt in data.Batteries)
                {
                    string flag = bt.IsCritical ? " [!] WORN OUT - REPLACEMENT RECOMMENDED"
                                : (bt.HasWarning ? " [!] noticeably worn" : "");
                    sb.AppendLine("### " + bt.Name + flag);
                    sb.AppendLine("- **Health:** " + bt.HealthPercent);
                    sb.AppendLine("- **Design capacity:** " + bt.DesignCapacity);
                    sb.AppendLine("- **Full charge capacity:** " + bt.FullChargeCapacity);
                    sb.AppendLine("- **Cycle count:** " + bt.CycleCount);
                    sb.AppendLine("- **Current charge:** " + bt.ChargeRemaining);
                    sb.AppendLine("- **Status:** " + bt.Status);
                    sb.AppendLine("- **Estimated runtime:** " + bt.EstimatedRuntime);
                    sb.AppendLine("- **Voltage:** " + bt.Voltage);
                    sb.AppendLine("- **Chemistry:** " + bt.Chemistry);
                    sb.AppendLine("- **Manufacturer:** " + bt.Manufacturer);
                    sb.AppendLine("- **Serial number:** " + bt.SerialNumber);
                    sb.AppendLine();
                }

                if (data.BatteryHistory != null && data.BatteryHistory.Count > 0)
                {
                    sb.AppendLine("### Capacity History");
                    sb.AppendLine("| Period | Full Charge | Design Capacity | Health |");
                    sb.AppendLine("|--------|-------------|-----------------|--------|");
                    foreach (var h in data.BatteryHistory)
                        sb.AppendLine("| " + h.Period + " | " + h.FullCharge + " | " +
                                      h.DesignCapacity + " | " + h.Health + " |");
                    sb.AppendLine();
                }
                else if (settings.Mode != CollectionMode.Local)
                {
                    sb.AppendLine("_Capacity history requires powercfg on the machine itself - local mode only._");
                    sb.AppendLine();
                }

                if (!string.IsNullOrEmpty(data.BatteryReportPath))
                {
                    sb.AppendLine("Battery report: `" + data.BatteryReportPath + "`");
                    sb.AppendLine();
                }
            }
            else
            {
                sb.AppendLine("_No battery detected - this is a desktop system._");
                sb.AppendLine();
            }

            sb.AppendLine("## Power / Sleep & Wake (last " + settings.ReliabilityDays + " days)");
            if (data.PowerSessions != null && data.PowerSessions.Count > 0)
            {
                sb.AppendLine("| Slept at | State | Trigger | Woke at | Duration | Wake Source | Resume Result |");
                sb.AppendLine("|----------|-------|---------|---------|----------|-------------|---------------|");
                foreach (var p in data.PowerSessions)
                    sb.AppendLine("| " + (p.IsBad ? "[!] " : "") + p.SleepTime + " | " + p.SleepState +
                                  " | " + p.SleepTrigger + " | " + p.WakeTime + " | " + p.Duration +
                                  " | " + p.WakeSource + " | " + p.ResumeResult + " |");
            }
            else sb.AppendLine("_No sleep or wake activity recorded in this period._");
            sb.AppendLine();

            sb.AppendLine("### Power Configuration");
            if (settings.Mode != CollectionMode.Local)
            {
                sb.AppendLine("_Power configuration (lid action, hibernate, wake devices, sleep study) " +
                              "requires powercfg on the machine itself - local mode only._");
            }
            else if (data.PowerConfig != null && data.PowerConfig.Count > 0)
            {
                sb.AppendLine("| Setting | Value |");
                sb.AppendLine("|---------|-------|");
                foreach (var ps in data.PowerConfig)
                    sb.AppendLine("| " + (ps.IsWarning ? "[!] " : "") + ps.Name + " | " + ps.Value + " |");
                if (!string.IsNullOrEmpty(data.SleepStudyPath))
                    sb.AppendLine("\r\nSleep study report: `" + data.SleepStudyPath + "`");
            }
            else sb.AppendLine("_No power configuration data._");
            sb.AppendLine();

            sb.AppendLine("## Microsoft Store Apps");
            if (data.StoreApps != null && data.StoreApps.Count > 0)
            {
                sb.AppendLine("| App | Version | Publisher | Update | Last |");
                sb.AppendLine("|-----|---------|-----------|--------|------|");
                foreach (var sa in data.StoreApps)
                    sb.AppendLine("| " + (sa.HasFailure ? "[!] " : "") + sa.Name + " | " + sa.Version +
                                  " | " + sa.Publisher + " | " + sa.UpdateStatus + " | " + sa.LastUpdate + " |");
            }
            else sb.AppendLine("_No Store apps data (local mode only)._");
            sb.AppendLine();

            sb.AppendLine("## Problem Devices (Device Manager)");
            if (data.ProblemDevices != null && data.ProblemDevices.Count > 0)
            {
                sb.AppendLine("| Device | Problem | Description | Instance ID |");
                sb.AppendLine("|--------|---------|-------------|-------------|");
                foreach (var d in data.ProblemDevices)
                    sb.AppendLine("| [!] " + d.Name + " | " + d.ProblemCode + " | " + d.Description +
                                  " | " + d.InstanceId + " |");
            }
            else sb.AppendLine("_No problem devices found (all devices OK)._");
            sb.AppendLine();

            sb.AppendLine("## Hardware Errors (WHEA)");
            if (data.HardwareErrors != null && data.HardwareErrors.Count > 0)
            {
                sb.AppendLine("| DateTime | Severity | Component | Description |");
                sb.AppendLine("|----------|----------|-----------|-------------|");
                foreach (var he in data.HardwareErrors)
                    sb.AppendLine("| " + (he.IsFatal ? "[!] " : "") + he.DateTime + " | " + he.Severity +
                                  " | " + he.Component + " | " + he.Description + " |");
            }
            else sb.AppendLine("_No WHEA hardware errors found (hardware healthy)._");
            sb.AppendLine();

            sb.AppendLine("### Windows Memory Diagnostic (RAM test)");
            if (data.MemoryTest != null && data.MemoryTest.WasRun)
            {
                sb.AppendLine("- Last run: " + data.MemoryTest.LastRun);
                sb.AppendLine("- Result: " + (data.MemoryTest.HasErrors ? "[!] " : "") + data.MemoryTest.Result);
                if (!string.IsNullOrEmpty(data.MemoryTest.Detail))
                    sb.AppendLine("- Detail: " + data.MemoryTest.Detail);
                if (!string.IsNullOrEmpty(data.MemoryTest.Source))
                    sb.AppendLine("- Source: " + data.MemoryTest.Source);
            }
            else sb.AppendLine("_Never run on this PC (no Microsoft-Windows-MemoryDiagnostics-Results events)._");
            sb.AppendLine();

            sb.AppendLine("### Graphics (GPU)");
            if (data.Gpu != null)
            {
                if (data.Gpu.Adapters != null)
                    foreach (var a in data.Gpu.Adapters)
                        sb.AppendLine("- **" + a.Name + "** — driver " + a.DriverVersion +
                                      (string.IsNullOrEmpty(a.DriverDate) ? "" : " (" + a.DriverDate + ")"));
                sb.AppendLine("- Display driver resets (TDR, Display 4101): " + data.Gpu.TdrCount + " in last " + data.Gpu.Days + " days");
                sb.AppendLine("- GPU driver crashes (vendor providers nvlddmkm/amdkmdag/igfx): " + data.Gpu.DriverCrashes + " in last " + data.Gpu.Days + " days");
                sb.AppendLine("- Video hardware errors (LiveKernelEvent 141, LiveKernelReports\\WATCHDOG): " + data.Gpu.VideoHwErrors + " in last " + data.Gpu.Days + " days");
            }
            else sb.AppendLine("_No GPU data._");
            sb.AppendLine();

            sb.AppendLine("## Disk Health (SSD / SMART)");
            if (data.Disks != null && data.Disks.Count > 0)
            {
                sb.AppendLine("| Disk | Type | Bus | Size | Health | Wear | Temp | Power-on | R/W errors | SMART |");
                sb.AppendLine("|------|------|-----|------|--------|------|------|----------|------------|-------|");
                foreach (var dk in data.Disks)
                    sb.AppendLine("| " + (dk.HasWarning ? "[!] " : "") + dk.Model + " | " + dk.MediaType +
                                  " | " + dk.BusType + " | " + dk.Size + " | " + dk.HealthStatus +
                                  " | " + dk.Wear + " | " + dk.Temperature + " | " + dk.PowerOnHours +
                                  " | " + dk.ReadWriteErrors + " | " + dk.SmartStatus + " |");
                foreach (var dk in data.Disks)
                    if (!string.IsNullOrEmpty(dk.SmartSource))
                        sb.AppendLine("- Wear/Temp source for " + dk.Model + ": " + dk.SmartSource);
            }
            else sb.AppendLine("_No disk health data._");
            sb.AppendLine();

            sb.AppendLine("## Disk Space (what is filling the disk)");
            if (data.DiskSpace != null)
            {
                if (data.DiskSpace.Volumes != null && data.DiskSpace.Volumes.Count > 0)
                {
                    sb.AppendLine("| Drive | Label | FS | Total | Used | Free | % used |");
                    sb.AppendLine("|-------|-------|----|-------|------|------|--------|");
                    foreach (var v in data.DiskSpace.Volumes)
                        sb.AppendLine("| " + (v.Low ? "[!] " : "") + v.Drive + " | " + v.Label + " | " + v.FileSystem +
                                      " | " + v.Total + " | " + v.Used + " | " + v.Free + " | " + v.UsedPercent + "% |");
                    sb.AppendLine();
                }
                if (data.DiskSpace.Consumers != null && data.DiskSpace.Consumers.Count > 0)
                {
                    sb.AppendLine("Largest reclaimable consumers:");
                    sb.AppendLine("| Item | Size | Path | How to reclaim |");
                    sb.AppendLine("|------|------|------|----------------|");
                    foreach (var c in data.DiskSpace.Consumers)
                        sb.AppendLine("| " + c.Name + " | " + c.Size + " | " + c.Path + " | " + c.Hint + " |");
                    sb.AppendLine();
                }
                if (data.DiskSpace.Profiles != null && data.DiskSpace.Profiles.Count > 0)
                {
                    sb.AppendLine("User profiles (largest first):");
                    sb.AppendLine("| Profile | Size | Path |");
                    sb.AppendLine("|---------|------|------|");
                    foreach (var p in data.DiskSpace.Profiles)
                        sb.AppendLine("| " + p.Name + " | " + p.Size + " | " + p.Path + " |");
                    sb.AppendLine();
                }
                if (!string.IsNullOrEmpty(data.DiskSpace.ComponentStoreNote))
                    sb.AppendLine("- " + data.DiskSpace.ComponentStoreNote);
            }
            else sb.AppendLine("_No disk-space data._");
            sb.AppendLine();

            sb.AppendLine("## Reliability History (last " + settings.ReliabilityDays + " days)");
            sb.AppendLine("| First seen | Count | Last seen | Source | Type | Description |");
            sb.AppendLine("|-----------|-------|-----------|--------|------|-------------|");
            foreach (var r in data.ReliabilityRecords)
                sb.AppendLine("| " + r.Date + " | " + (r.Count > 1 ? "×" + r.Count : "1") + " | " +
                              (r.Count > 1 ? r.LastSeen : "") + " | " + r.SourceName + " | " + r.EventType +
                              " | " + Clean(r.Description) + " |");
            sb.AppendLine();

            sb.AppendLine("---");
            sb.AppendLine("*Generated by " + BrandHelper.AppName + " " + BrandHelper.AppVersion + "*");

            return sb.ToString();
        }

        public static string SaveToFile(CollectedData data, AppSettings settings)
        {
            string content = Export(data, settings);
            return WriteReport(data, settings, "AI_Analysis_", content);
        }

        public static string SavePerformanceReport(CollectedData data, AppSettings settings)
        {
            string content = ExportPerformance(data, settings);
            return WriteReport(data, settings, "AI_Performance_", content);
        }

        // Neutral orientation file for whichever AI reads the report - explains what the
        // files are and the reading conventions, and tells the AI to analyse independently
        // (no verdicts are baked in) and to ask for read-only PowerShell when data is missing.
        // Written to a fixed name so it sorts to the top of the folder.
        public static string SaveStartHere(CollectedData data, AppSettings settings, bool full, bool perf)
        {
            string computer = (data.SystemInfo != null && data.SystemInfo.ComputerName != null)
                ? data.SystemInfo.ComputerName : (settings.TargetIp ?? "local");
            string mode = settings.Mode == CollectionMode.Local ? "local mode" : "network mode";
            int updates  = data.Updates != null ? data.Updates.Count : 0;
            int programs = data.Programs != null ? data.Programs.Count : 0;
            int crashes  = data.CrashEvents != null ? data.CrashEvents.Count : 0;

            var sb = new StringBuilder();
            sb.AppendLine("# LogSnap diagnostic snapshot — start here");
            sb.AppendLine();
            sb.AppendLine("You are analyzing a **read-only diagnostic snapshot** of a Windows PC, collected by");
            sb.AppendLine("LogSnap (a technician tool). Nothing on the machine was changed. This snapshot is a");
            sb.AppendLine("point-in-time capture, not live data.");
            sb.AppendLine();
            sb.AppendLine("**Machine:** " + computer);
            sb.AppendLine("**Collected:** " + data.CollectedAt.ToString("yyyy-MM-dd HH:mm") + " (" + mode + ")");
            sb.AppendLine("**Contents:** " + updates + " updates · " + programs + " programs · " + crashes + " crashes recorded");
            sb.AppendLine();
            sb.AppendLine("## Files in this folder");
            sb.AppendLine();
            sb.AppendLine("| File | What it contains |");
            sb.AppendLine("|------|------------------|");
            if (full)
                sb.AppendLine("| `AI_Analysis_*.md` | Full inventory — system, security, network, updates, programs, drivers, startup, scheduled tasks, disk health, disk space, memory diagnostic, hardware errors (WHEA + GPU), reliability, shutdowns |");
            if (perf)
                sb.AppendLine("| `AI_Performance_*.md` | Slowness deep-dive — RAM/commit/page file, CPU throttle evidence + a 30 s CPU load test, boot time, slow-boot culprits, user-profile and registry health, live latency benchmarks |");
            sb.AppendLine("| `dumps/*.dmp` | Windows BSOD minidump files (raw kernel dumps), if any crashes occurred |");
            sb.AppendLine("| `collection_info.txt` | One-line summary counts |");
            sb.AppendLine();
            sb.AppendLine("## How to read the data");
            sb.AppendLine();
            sb.AppendLine("- **These are raw facts, deliberately with no diagnosis.** LogSnap does NOT decide what");
            sb.AppendLine("  is good or bad — that is your job. Draw your own conclusions from the evidence.");
            sb.AppendLine("- **`↳ source:` lines** show exactly where a figure came from (WMI class, event-log");
            sb.AppendLine("  provider + ID, DISM, etc.) so you can judge how much to trust it.");
            sb.AppendLine("- **Status codes are shown as `meaning (0xCODE)`** — e.g. a scheduled task");
            sb.AppendLine("  `Not run yet (0x41303)` is an informational status, not a failure; `Failed (0x800700B7)`");
            sb.AppendLine("  is a real failure. Both the plain meaning and the raw code are given.");
            sb.AppendLine("- **`(warn)` and `[!]`** are mild severity hints only. Weigh them yourself; they are not");
            sb.AppendLine("  verdicts.");
            sb.AppendLine("- **Source-tool fields are passed through verbatim and attributed** (e.g. SMART");
            sb.AppendLine("  \"FAILURE PREDICTED\", DISM \"cleanup-recommended flag\") — these are inputs for you to");
            sb.AppendLine("  weigh, not LogSnap's opinion.");
            sb.AppendLine("- **Missing / \"requires administrator\" / \"not measured\"** means the data could not be");
            sb.AppendLine("  collected in this run — treat it as unknown, not as a negative finding.");
            sb.AppendLine();
            sb.AppendLine("## Your task");
            sb.AppendLine();
            sb.AppendLine("Act as the analyst, and **stay available for the technician's follow-up questions** about");
            sb.AppendLine("this machine. From the raw facts:");
            sb.AppendLine();
            sb.AppendLine("1. Identify genuine problems and their likely severity, and say why (cite the specific");
            sb.AppendLine("   facts).");
            sb.AppendLine("2. Separate real issues from normal/benign states (e.g. Defender off while a third-party");
            sb.AppendLine("   AV is active; Event 37 firmware reporting vs. an actual measured speed cap).");
            sb.AppendLine("3. Suggest what to check or do next, based on the evidence here.");
            sb.AppendLine();
            sb.AppendLine("**Recent Windows updates are a prime suspect.** If any updates were installed in the last");
            sb.AppendLine("~14 days (see the Windows Updates and Recent Changes sections), treat them as a leading");
            sb.AppendLine("candidate whenever a NEW problem appeared - correlate the symptom's onset with the install");
            sb.AppendLine("dates (this is especially common on servers: RDP/RDS session hangs, WinRM, auth, drivers).");
            sb.AppendLine("For each recent KB: if you can browse the web, look up its known issues and community reports");
            sb.AppendLine("(search \"KBxxxxxxx known issues\" and \"KBxxxxxxx <symptom, e.g. RDP session hang>\") and whether");
            sb.AppendLine("Microsoft has acknowledged the issue and released a fix, a mitigation, or an out-of-band");
            sb.AppendLine("update. If you CANNOT browse, do not guess the issue from memory - instead list the exact KBs");
            sb.AppendLine("and install dates, tell the technician what to search, and how to confirm: compare the");
            sb.AppendLine("problem's start time to the install time, review the Reliability timeline, and test uninstalling");
            sb.AppendLine("the update (`Get-HotFix | Sort InstalledOn`; uninstall via `wusa /uninstall /kb:NNNNNNN`).");
            sb.AppendLine("Present this as a hypothesis to confirm, not a verdict.");
            sb.AppendLine();
            sb.AppendLine("**When this snapshot doesn't contain what's needed** to answer a question or confirm a");
            sb.AppendLine("cause, don't guess — give the technician the exact **read-only PowerShell command(s)** to");
            sb.AppendLine("run to gather that extra information, and say what each one will show. Keep them safe and");
            sb.AppendLine("non-destructive (`Get-*`, `Get-CimInstance`, `Get-WinEvent`, etc.) — never suggest");
            sb.AppendLine("changing settings, deleting data, or stopping services. Note when a command needs");
            sb.AppendLine("administrator. Then continue the diagnosis using whatever the technician pastes back.");
            if (settings.Mode == CollectionMode.Network)
            {
                sb.AppendLine();
                sb.AppendLine("This snapshot was collected **over the network**, so the technician can run those read-only");
                sb.AppendLine("commands against the same machine without leaving LogSnap: open **Remote PowerShell** in the");
                sb.AppendLine("Network-mode toolbar, paste the command, Run, and paste the output back here. (It executes");
                sb.AppendLine("on the remote machine via WMI + SMB as the connected account - keep the commands read-only.)");
            }
            sb.AppendLine();
            sb.AppendLine("Nothing in this snapshot is pre-judged. If the evidence is inconclusive, say so, and name");
            sb.AppendLine("the data that would settle it.");

            string computerName = computer;
            string timestamp = data.CollectedAt.ToString("yyyy-MM-dd_HH-mm");
            string outFolder = Path.Combine(settings.OutputFolder, computerName, timestamp);
            Directory.CreateDirectory(outFolder);
            string filePath = Path.Combine(outFolder, "_START_HERE_AI.md");
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            return filePath;
        }

        private static string WriteReport(CollectedData data, AppSettings settings, string prefix, string content)
        {
            string computer = (data.SystemInfo != null && data.SystemInfo.ComputerName != null)
                ? data.SystemInfo.ComputerName
                : (settings.TargetIp ?? "local");
            string timestamp = data.CollectedAt.ToString("yyyy-MM-dd_HH-mm");
            string fileName = prefix + computer + "_" + timestamp + ".md";
            string outFolder = Path.Combine(settings.OutputFolder, computer, timestamp);
            Directory.CreateDirectory(outFolder);
            string filePath = Path.Combine(outFolder, fileName);
            File.WriteAllText(filePath, content, Encoding.UTF8);
            return filePath;
        }

        // Self-contained slowness report (A + B + C + relevant inventory slices).
        public static string ExportPerformance(CollectedData data, AppSettings settings)
        {
            var sb = new StringBuilder();
            var si = data.SystemInfo;

            sb.AppendLine("# LogSnap — Performance & Slowness Report");
            sb.AppendLine("**Generated:** " + data.CollectedAt.ToString("yyyy-MM-dd HH:mm"));
            sb.AppendLine("**Computer:** " + (si != null ? si.ComputerName : "N/A"));
            sb.AppendLine("**Mode:** " + (settings.Mode == CollectionMode.Local
                ? "Local" : "Network (" + settings.TargetIp + ")"));
            sb.AppendLine();

            sb.AppendLine("## A — System evidence");
            AppendPerfItems(sb, data.SystemPerf);
            if (data.SlowStartItems != null && data.SlowStartItems.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Slow-boot culprits");
                sb.AppendLine("| Kind | Name | Worst impact | Boots |");
                sb.AppendLine("|------|------|--------------|-------|");
                foreach (var s in data.SlowStartItems)
                    sb.AppendLine("| " + s.Kind + " | " + s.Name + " | +" + s.Impact + " | " +
                                  (s.Count > 1 ? "×" + s.Count : "1") + " |");
            }
            if (data.SlowShutdownItems != null && data.SlowShutdownItems.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Slow-shutdown culprits");
                sb.AppendLine("Source: Microsoft-Windows-Diagnostics-Performance/Operational, Event 201/202/203 (app/driver/service that delayed shutdown).");
                sb.AppendLine();
                sb.AppendLine("| Kind | Name | Worst impact | Times |");
                sb.AppendLine("|------|------|--------------|-------|");
                foreach (var s in data.SlowShutdownItems)
                    sb.AppendLine("| " + s.Kind + " | " + s.Name + " | +" + s.Impact + " | " +
                                  (s.Count > 1 ? "×" + s.Count : "1") + " |");
            }
            sb.AppendLine();

            sb.AppendLine("### Disk health (SSD / SMART)");
            if (data.Disks != null && data.Disks.Count > 0)
            {
                sb.AppendLine("| Disk | Type | Bus | Health | Wear | Temp | SMART |");
                sb.AppendLine("|------|------|-----|--------|------|------|-------|");
                foreach (var dk in data.Disks)
                    sb.AppendLine("| " + (dk.HasWarning ? "[!] " : "") + dk.Model + " | " + dk.MediaType +
                                  " | " + dk.BusType + " | " + dk.HealthStatus + " | " + dk.Wear +
                                  " | " + dk.Temperature + " | " + dk.SmartStatus + " |");
            }
            else sb.AppendLine("_No disk data._");
            sb.AppendLine();

            if (settings.Mode == CollectionMode.Local && data.ProfileDiag != null)
            {
                var p = data.ProfileDiag;
                sb.AppendLine("## B — User profile" +
                    (string.IsNullOrEmpty(p.User) ? "" : ": " + p.User));
                AppendPerfItems(sb, p.Items);
                if (p.MappedDrives != null && p.MappedDrives.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("### Mapped drives");
                    sb.AppendLine("| Drive | Path | Status |");
                    sb.AppendLine("|-------|------|--------|");
                    foreach (var m in p.MappedDrives)
                        sb.AppendLine("| " + (m.Ok ? "" : "[!] ") + m.Letter + " | " + m.Path + " | " + m.Status + " |");
                }
                if (p.RegistryHealth != null && p.RegistryHealth.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("### Registry health");
                    AppendPerfItems(sb, p.RegistryHealth);
                }
                sb.AppendLine();
            }
            else if (settings.Mode != CollectionMode.Local)
            {
                sb.AppendLine("## B — User profile");
                sb.AppendLine("_Profile analysis is available in local mode only._");
                sb.AppendLine();
            }

            sb.AppendLine("## C — Live latency test");
            if (data.LatencyTest != null && data.LatencyTest.WasRun)
            {
                sb.AppendLine("### Resources");
                AppendPerfItems(sb, data.LatencyTest.Resources);
                sb.AppendLine();
                if (data.LatencyTest.CpuLoad != null && data.LatencyTest.CpuLoad.Count > 0)
                {
                    sb.AppendLine("### CPU load test (throttle check)");
                    AppendPerfItems(sb, data.LatencyTest.CpuLoad);
                    sb.AppendLine();
                }
                sb.AppendLine("### Latency benchmarks");
                AppendPerfItems(sb, data.LatencyTest.Latencies);
            }
            else sb.AppendLine("_Live test not run._");
            sb.AppendLine();

            sb.AppendLine("## Context — top processes by RAM");
            sb.AppendLine("| Process | RAM | PID |");
            sb.AppendLine("|---------|-----|-----|");
            int pc = 0;
            if (data.Processes != null)
                foreach (var pr in data.Processes) { if (pc++ > 10) break;
                    sb.AppendLine("| " + pr.Name + " | " + pr.RamMb + " | " + pr.Pid + " |"); }
            sb.AppendLine();

            sb.AppendLine("---");
            sb.AppendLine("*Generated by LogSnap v1.0*");
            return sb.ToString();
        }

        // Make free text safe inside a Markdown table cell: escape pipes, one line.
        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Trim();
        }

        private static void AppendPerfItems(StringBuilder sb, System.Collections.Generic.List<PerfItem> items)
        {
            if (items == null || items.Count == 0) { sb.AppendLine("_No data._"); return; }
            foreach (var it in items)
            {
                string flag = it.Level == "bad" ? " **[!]**" : (it.Level == "warn" ? " (warn)" : "");
                sb.AppendLine("- **" + it.Name + ":** " + it.Value + flag);
                if (!string.IsNullOrEmpty(it.Source))
                    sb.AppendLine("  ↳ source: " + it.Source);
            }
        }
    }
}

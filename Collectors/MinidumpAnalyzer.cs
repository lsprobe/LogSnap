using System;
using System.Collections.Generic;
using System.IO;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Parses the kernel minidump header (C:\Windows\Minidump\*.dmp) to extract the
    // BugCheck (BSOD stop) code. Header layout: DUMP_HEADER32 / DUMP_HEADER64.
    //   Signature  "PAGE" (offset 0x00)
    //   ValidDump  "DUMP" = 32-bit, "DU64" = 64-bit (offset 0x04)
    //   BugCheckCode + 4 parameters at a version-specific offset.
    public class MinidumpAnalyzer
    {
        private const uint SIG_PAGE = 0x45474150;  // "PAGE"
        private const uint SIG_DUMP = 0x504D5544;  // "DUMP" -> 32-bit
        private const uint SIG_DU64 = 0x34365544;  // "DU64" -> 64-bit

        public List<MinidumpInfo> Analyze(List<string> dumpFilePaths)
        {
            var result = new List<MinidumpInfo>();
            if (dumpFilePaths == null) return result;

            int analyzed = 0;
            foreach (string path in dumpFilePaths)
            {
                if (analyzed >= 30) break;  // safety cap
                try
                {
                    MinidumpInfo info = AnalyzeOne(path);
                    if (info != null) { result.Add(info); analyzed++; }
                }
                catch (Exception ex)
                {
                    Logger.Log("MinidumpAnalyzer(" + path + "): " + ex.Message);
                }
            }
            Logger.Log("MinidumpAnalyzer: analyzed " + result.Count + " dumps");
            return result;
        }

        private MinidumpInfo AnalyzeOne(string path)
        {
            // Read first 0x100 bytes — enough for the bugcheck fields in both layouts
            byte[] head = new byte[0x100];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read = fs.Read(head, 0, head.Length);
                if (read < 0x60) return null;
            }

            uint sig   = BitConverter.ToUInt32(head, 0x00);
            uint valid = BitConverter.ToUInt32(head, 0x04);
            if (sig != SIG_PAGE) return null;  // not a kernel dump

            uint bugCode;
            ulong p1, p2, p3, p4;

            if (valid == SIG_DU64)
            {
                // DUMP_HEADER64: BugCheckCode @ 0x38, params (ULONG64) @ 0x40,0x48,0x50,0x58
                bugCode = BitConverter.ToUInt32(head, 0x38);
                p1 = BitConverter.ToUInt64(head, 0x40);
                p2 = BitConverter.ToUInt64(head, 0x48);
                p3 = BitConverter.ToUInt64(head, 0x50);
                p4 = BitConverter.ToUInt64(head, 0x58);
            }
            else if (valid == SIG_DUMP)
            {
                // DUMP_HEADER32: BugCheckCode @ 0x28, params (ULONG) @ 0x2C,0x30,0x34,0x38
                bugCode = BitConverter.ToUInt32(head, 0x28);
                p1 = BitConverter.ToUInt32(head, 0x2C);
                p2 = BitConverter.ToUInt32(head, 0x30);
                p3 = BitConverter.ToUInt32(head, 0x34);
                p4 = BitConverter.ToUInt32(head, 0x38);
            }
            else
            {
                return null;  // unknown dump variant
            }

            string crashTime = "";
            try { crashTime = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm"); }
            catch { }

            return new MinidumpInfo
            {
                FileName      = Path.GetFileName(path),
                CrashTime     = crashTime,
                BugCheckCode  = "0x" + bugCode.ToString("X8"),
                BugCheckName  = BugCheckName(bugCode),
                ProbableCause = ProbableCause(bugCode),
                Parameters    = "0x" + p1.ToString("X") + ", 0x" + p2.ToString("X") +
                                ", 0x" + p3.ToString("X") + ", 0x" + p4.ToString("X")
            };
        }

        // Common BSOD stop-code names
        private string BugCheckName(uint code)
        {
            switch (code)
            {
                case 0x0000000A: return "IRQL_NOT_LESS_OR_EQUAL";
                case 0x00000019: return "BAD_POOL_HEADER";
                case 0x0000001A: return "MEMORY_MANAGEMENT";
                case 0x0000001E: return "KMODE_EXCEPTION_NOT_HANDLED";
                case 0x00000024: return "NTFS_FILE_SYSTEM";
                case 0x0000002E: return "DATA_BUS_ERROR";
                case 0x0000003B: return "SYSTEM_SERVICE_EXCEPTION";
                case 0x0000004A: return "IRQL_GT_ZERO_AT_SYSTEM_SERVICE";
                case 0x00000050: return "PAGE_FAULT_IN_NONPAGED_AREA";
                case 0x0000007A: return "KERNEL_DATA_INPAGE_ERROR";
                case 0x0000007E: return "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED";
                case 0x0000007F: return "UNEXPECTED_KERNEL_MODE_TRAP";
                case 0x0000009C: return "MACHINE_CHECK_EXCEPTION";
                case 0x0000009F: return "DRIVER_POWER_STATE_FAILURE";
                case 0x000000BE: return "ATTEMPTED_WRITE_TO_READONLY_MEMORY";
                case 0x000000C2: return "BAD_POOL_CALLER";
                case 0x000000C5: return "DRIVER_CORRUPTED_EXPOOL";
                case 0x000000CE: return "DRIVER_UNLOADED_WITHOUT_CANCELLING_PENDING_OPERATIONS";
                case 0x000000D1: return "DRIVER_IRQL_NOT_LESS_OR_EQUAL";
                case 0x000000EF: return "CRITICAL_PROCESS_DIED";
                case 0x000000F4: return "CRITICAL_OBJECT_TERMINATION";
                case 0x000000FC: return "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY";
                case 0x00000109: return "CRITICAL_STRUCTURE_CORRUPTION";
                case 0x00000116: return "VIDEO_TDR_FAILURE";
                case 0x00000117: return "VIDEO_TDR_TIMEOUT_DETECTED";
                case 0x00000119: return "VIDEO_SCHEDULER_INTERNAL_ERROR";
                case 0x0000011B: return "DRIVER_RETURNED_HOLDING_CANCEL_LOCK";
                case 0x00000124: return "WHEA_UNCORRECTABLE_ERROR";
                case 0x0000012B: return "FAULTY_HARDWARE_CORRUPTED_PAGE";
                case 0x00000133: return "DPC_WATCHDOG_VIOLATION";
                case 0x00000139: return "KERNEL_SECURITY_CHECK_FAILURE";
                case 0x0000013A: return "KERNEL_MODE_HEAP_CORRUPTION";
                case 0x00000154: return "UNEXPECTED_STORE_EXCEPTION";
                case 0x000001E3: return "WORKER_THREAD_RETURNED_AT_BAD_IRQL";
                case 0x0000005C: return "HAL_INITIALIZATION_FAILED";
                default:         return "Unknown bugcheck";
            }
        }

        // Short hint about what category of fault this usually means
        private string ProbableCause(uint code)
        {
            switch (code)
            {
                case 0x0000000A:
                case 0x000000D1:
                    return "A driver accessed memory at too high an IRQL - a driver is the likely cause";
                case 0x0000001A:
                case 0x00000019:
                case 0x000000C2:
                case 0x0000013A:
                    return "Memory management / pool error - possibly bad RAM or a driver";
                case 0x00000050:
                case 0x0000007A:
                    return "Invalid memory access - usually bad RAM or disk/driver";
                case 0x0000001E:
                case 0x0000003B:
                case 0x0000007E:
                case 0x0000007F:
                    return "System exception - usually a driver or antivirus";
                case 0x0000009F:
                    return "A driver hung during a power state change (sleep/wake problem)";
                case 0x00000116:
                case 0x00000117:
                case 0x00000119:
                    return "Graphics (GPU) driver - update/reinstall the GPU driver";
                case 0x00000124:
                case 0x0000009C:
                case 0x0000002E:
                case 0x0000012B:
                    return "Hardware error (CPU/RAM/PCIe/bus) - check the hardware";
                case 0x000000EF:
                case 0x000000F4:
                    return "A critical process terminated - system file / disk corruption";
                case 0x00000133:
                    return "DPC watchdog - a driver stalled the CPU too long (often an SSD/storage driver)";
                case 0x00000139:
                    return "Kernel security check - memory corruption or malware";
                case 0x00000024:
                    return "NTFS file system error - check the disk (chkdsk)";
                case 0x00000154:
                    return "Store exception - often bad disk/RAM";
                default:
                    return "Open the dump in WinDbg (!analyze -v) for the exact cause";
            }
        }
    }
}

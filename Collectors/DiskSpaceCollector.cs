using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Disk-space forensics - "what is filling up C:".
    //   Volumes   : Win32_LogicalDisk (fixed drives) total / used / free.
    //   Consumers : the well-known reclaimable hot-spots (WU cache, temp, dumps,
    //               hiberfil/pagefile, Windows.old, Recycle Bin, WER, CBS logs).
    // Folder walks are time-boxed and skip reparse points (junctions/symlinks) so a
    // huge or looping tree can never hang the collector. WinSxS is NOT walked - its
    // raw size overcounts hardlinks and takes ~1 min; we point to DISM instead.
    public class DiskSpaceCollector
    {
        private readonly ManagementScope _scope;
        private readonly bool _isLocal;
        private readonly bool _deep;   // deep scan also sizes each user profile (slow)

        private const int WalkBudgetMs    = 6000;    // per-folder cap (caches)
        private const int ProfileBudgetMs = 20000;   // per-profile cap (deep scan)
        private const long WarnBytes      = 2L * 1024 * 1024 * 1024;   // >=2 GB stands out

        public DiskSpaceCollector(ManagementScope scope, bool isLocal, bool deep)
        {
            _scope   = scope;
            _isLocal = isLocal;
            _deep    = deep;
        }

        public DiskSpaceReport Collect()
        {
            var report = new DiskSpaceReport
            {
                Volumes   = new List<DiskVolumeInfo>(),
                Consumers = new List<SpaceConsumer>()
            };

            try { CollectVolumes(report); } catch (Exception ex) { Logger.Log("DiskSpace.Volumes: " + ex.Message); }

            // Folder/file sizing needs direct filesystem access (local only).
            if (_isLocal)
            {
                try { CollectConsumers(report); } catch (Exception ex) { Logger.Log("DiskSpace.Consumers: " + ex.Message); }
                if (_deep)
                {
                    try { CollectProfiles(report); } catch (Exception ex) { Logger.Log("DiskSpace.Profiles: " + ex.Message); }
                    try { AnalyzeComponentStore(report); } catch (Exception ex) { Logger.Log("DiskSpace.WinSxS: " + ex.Message); }
                }
            }

            report.Consumers.Sort(delegate(SpaceConsumer a, SpaceConsumer b) { return b.Bytes.CompareTo(a.Bytes); });
            Logger.Log("DiskSpaceCollector: " + report.Volumes.Count + " volumes, " + report.Consumers.Count +
                " consumers, " + (report.Profiles != null ? report.Profiles.Count : 0) + " profiles");
            return report;
        }

        // ── Volumes ───────────────────────────────────────────────────────────
        private void CollectVolumes(DiskSpaceReport report)
        {
            using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery(
                "SELECT DeviceID, VolumeName, FileSystem, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3")))
            foreach (ManagementObject o in q.Get())
            {
                double size = ToD(o["Size"]);
                double free = ToD(o["FreeSpace"]);
                if (size <= 0) continue;
                double used = size - free;
                int usedPct = (int)Math.Round(used / size * 100.0);
                int freePct = 100 - usedPct;

                report.Volumes.Add(new DiskVolumeInfo
                {
                    Drive       = GetStr(o, "DeviceID"),
                    Label       = GetStr(o, "VolumeName"),
                    FileSystem  = GetStr(o, "FileSystem"),
                    Total       = FormatSize(size),
                    Used        = FormatSize(used),
                    Free        = FormatSize(free),
                    UsedPercent = usedPct,
                    Low         = freePct < 12
                });
            }
        }

        // ── Reclaimable consumers ─────────────────────────────────────────────
        private void CollectConsumers(DiskSpaceReport report)
        {
            string win  = Environment.GetFolderPath(Environment.SpecialFolder.Windows);   // C:\Windows
            string root = Path.GetPathRoot(win);                                          // C:\
            string pd   = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); // C:\ProgramData

            AddFolder(report, "Windows Update cache", Path.Combine(win, @"SoftwareDistribution\Download"),
                "Downloaded update files - safe to clear (stop the Windows Update service first).");
            AddFolder(report, "Delivery Optimization cache", Path.Combine(pd, @"Microsoft\Network\Downloader"),
                "Peer-to-peer update cache - safe to clear.");
            AddFolder(report, "Windows Temp", Path.Combine(win, "Temp"),
                "Temporary files - safe to clear.");
            AddFolder(report, "Servicing logs (CBS)", Path.Combine(win, @"Logs\CBS"),
                "Component servicing logs - safe to clear.");
            AddFolder(report, "Error reports (WER)", Path.Combine(pd, @"Microsoft\Windows\WER"),
                "Queued crash reports - safe to clear.");
            AddFolder(report, "Recycle Bin", Path.Combine(root, "$Recycle.Bin"),
                "Empty the Recycle Bin to reclaim this.");
            AddFolder(report, "Minidumps", Path.Combine(win, "Minidump"),
                "Old BSOD crash dumps - safe to delete once analysed.");
            AddFolder(report, "Previous Windows (Windows.old)", Path.Combine(root, "Windows.old"),
                "Leftover from a Windows upgrade - fully reclaimable via Disk Cleanup.");

            AddFile(report, "Full memory dump (MEMORY.DMP)", Path.Combine(win, "MEMORY.DMP"),
                "Last BSOD kernel dump - safe to delete once analysed.");
            AddFile(report, "Hibernation file (hiberfil.sys)", Path.Combine(root, "hiberfil.sys"),
                "Equals RAM size - remove with 'powercfg /h off' if hibernation is unused.");
            AddFile(report, "Page file (pagefile.sys)", Path.Combine(root, "pagefile.sys"),
                "Virtual memory - normally leave to Windows to manage.");
            AddFile(report, "Swap file (swapfile.sys)", Path.Combine(root, "swapfile.sys"),
                "Store-app swap - managed by Windows.");

            report.ComponentStoreNote =
                "Component store (WinSxS) at " + Path.Combine(win, "WinSxS") +
                " not measured in this scan (a raw folder walk overcounts hardlinks); the deep scan " +
                "measures it via DISM AnalyzeComponentStore.";
        }

        private void AddFolder(DiskSpaceReport report, string name, string path, string hint)
        {
            bool partial;
            long bytes = DirSize(path, WalkBudgetMs, out partial);
            if (bytes <= 0) return;   // missing or empty
            report.Consumers.Add(new SpaceConsumer
            {
                Name    = name,
                Path    = path,
                Bytes   = bytes,
                Size    = FormatSize(bytes) + (partial ? "+ (partial)" : ""),
                Hint    = hint,
                Level   = bytes >= WarnBytes ? "warn" : "ok",
                Partial = partial
            });
        }

        // WinSxS component store analysis (deep scan only). DISM gives the REAL size and
        // reclaimable amount - unlike a raw folder walk, which overcounts hardlinks. Needs
        // administrator; on any failure (not elevated, timeout, unrecognised output) we skip
        // and leave a plain note. LogSnap ships 32-bit, so we must launch the 64-bit DISM via
        // the Sysnative path, and pass /English so the labels parse regardless of OS language.
        private void AnalyzeComponentStore(DiskSpaceReport report)
        {
            if (!IsElevated())
            {
                report.ComponentStoreNote =
                    "Component store (WinSxS): not measured - DISM AnalyzeComponentStore requires administrator.";
                return;
            }

            string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string dism = (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
                ? Path.Combine(windir, "Sysnative", "Dism.exe")
                : Path.Combine(windir, "System32", "Dism.exe");
            if (!File.Exists(dism)) dism = "Dism.exe";

            string outp;
            try
            {
                var psi = new ProcessStartInfo(dism, "/Online /Cleanup-Image /AnalyzeComponentStore /English")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                var sbOut = new System.Text.StringBuilder();
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    // Read output ASYNCHRONOUSLY. A synchronous StandardOutput.ReadToEnd() blocks
                    // until DISM closes stdout - if DISM hangs (e.g. waiting for the servicing
                    // lock while an update installs), that blocks forever and the timeout below
                    // never runs. Async drain lets WaitForExit(timeout) actually fire.
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) sbOut.AppendLine(e.Data); };
                    p.ErrorDataReceived  += delegate(object s, DataReceivedEventArgs e) { };   // drain stderr so a full pipe can't block DISM
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(120000))
                    {
                        try { p.Kill(); } catch { }
                        report.ComponentStoreNote = "Component store (WinSxS): not measured - DISM " +
                            "AnalyzeComponentStore did not complete within 120 s (a Windows update/servicing " +
                            "operation may hold the servicing lock).";
                        Logger.Log("DiskSpace.WinSxS: DISM timed out (killed)");
                        return;
                    }
                    try { p.WaitForExit(); } catch { }   // let the async buffers flush after exit
                    outp = sbOut.ToString();
                }
            }
            catch (Exception ex)
            {
                report.ComponentStoreNote = "Component store (WinSxS): not measured - DISM " +
                    "AnalyzeComponentStore failed (" + ex.Message + ").";
                return;
            }

            string actual      = Extract(outp, "Actual Size of Component Store");
            string shared      = Extract(outp, "Shared with Windows");
            string backups     = Extract(outp, "Backups and Disabled Features");
            string cache       = Extract(outp, "Cache and Temporary Data");
            string recommended = Extract(outp, "Component Store Cleanup Recommended");
            string packages    = Extract(outp, "Number of Reclaimable Packages");

            if (string.IsNullOrEmpty(actual))
            {
                report.ComponentStoreNote = "Component store (WinSxS): not measured - DISM " +
                    "AnalyzeComponentStore output not recognised.";
                Logger.Log("DiskSpace.WinSxS: DISM output not parsed");
                return;
            }

            // MD: raw DISM figures only, using DISM's own labels, attributed to the source -
            // no advice ("run cleanup"), so the MD doesn't steer the AI's analysis.
            var sb = new System.Text.StringBuilder();
            sb.Append("Component store (WinSxS), DISM AnalyzeComponentStore: actual size " + actual);
            if (!string.IsNullOrEmpty(shared))      sb.Append(", shared with Windows " + shared);
            if (!string.IsNullOrEmpty(backups))     sb.Append(", backups and disabled features " + backups);
            if (!string.IsNullOrEmpty(cache))       sb.Append(", cache and temporary data " + cache);
            if (!string.IsNullOrEmpty(packages))    sb.Append(", reclaimable packages " + packages);
            if (!string.IsNullOrEmpty(recommended)) sb.Append(", DISM cleanup-recommended flag " + recommended);
            sb.Append(".");
            report.ComponentStoreNote = sb.ToString();

            // UI: richer text with the reclaim command (advice is fine in the UI, not the MD).
            var ui = new System.Text.StringBuilder();
            ui.Append("actual size " + actual);
            if (!string.IsNullOrEmpty(shared)) ui.Append(" (" + shared + " shared with Windows)");
            ui.Append(".");
            if (!string.IsNullOrEmpty(backups) || !string.IsNullOrEmpty(cache))
            {
                ui.Append(" Reclaimable:");
                if (!string.IsNullOrEmpty(backups)) ui.Append(" " + backups + " backups/disabled features");
                if (!string.IsNullOrEmpty(cache)) ui.Append((string.IsNullOrEmpty(backups) ? " " : " + ") + cache + " cache");
                ui.Append(".");
            }
            if (!string.IsNullOrEmpty(recommended)) ui.Append(" Cleanup recommended: " + recommended + ".");
            if (!string.IsNullOrEmpty(packages))    ui.Append(" Reclaimable packages: " + packages + ".");
            ui.Append(" To reclaim: Dism /Online /Cleanup-Image /StartComponentCleanup.");

            report.WinSxsAnalyzed = true;
            report.WinSxsSize     = actual;
            report.WinSxsPath     = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WinSxS");
            report.WinSxsUiText   = ui.ToString();
            Logger.Log("DiskSpace.WinSxS analyzed: actual=" + actual + " recommended=" + recommended);
        }

        // Value after the "<label> :" on its line in DISM output.
        private static string Extract(string text, string label)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int i = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return "";
            int colon = text.IndexOf(':', i);
            if (colon < 0) return "";
            int nl = text.IndexOf('\n', colon);
            if (nl < 0) nl = text.Length;
            return text.Substring(colon + 1, nl - colon - 1).Trim();
        }

        private static bool IsElevated()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id)
                        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // Per-user profile sizes under C:\Users (deep scan only - can take ~20s each).
        // DirSize skips reparse points, so the legacy junctions inside a profile
        // (Application Data, Local Settings, ...) are not double-counted.
        private void CollectProfiles(DiskSpaceReport report)
        {
            report.Profiles = new List<SpaceConsumer>();
            string win   = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string users = Path.Combine(Path.GetPathRoot(win), "Users");
            if (!Directory.Exists(users)) return;

            string[] skip = { "public", "default", "default user", "all users" };
            string[] dirs;
            try { dirs = Directory.GetDirectories(users); } catch { return; }

            foreach (string d in dirs)
            {
                string name = Path.GetFileName(d);
                bool skipThis = false;
                foreach (string sk in skip) if (string.Equals(name, sk, StringComparison.OrdinalIgnoreCase)) skipThis = true;
                if (skipThis) continue;

                bool partial;
                long bytes = DirSize(d, ProfileBudgetMs, out partial);
                if (bytes <= 0) continue;
                report.Profiles.Add(new SpaceConsumer
                {
                    Name    = name,
                    Path    = d,
                    Bytes   = bytes,
                    Size    = FormatSize(bytes) + (partial ? "+ (partial)" : ""),
                    Hint    = "User profile data - check Downloads, Desktop and AppData caches.",
                    Level   = bytes >= WarnBytes ? "warn" : "ok",
                    Partial = partial
                });
            }
            report.Profiles.Sort(delegate(SpaceConsumer a, SpaceConsumer b) { return b.Bytes.CompareTo(a.Bytes); });
        }

        private void AddFile(DiskSpaceReport report, string name, string path, string hint)
        {
            long bytes = FileSize(path);
            if (bytes <= 0) return;
            report.Consumers.Add(new SpaceConsumer
            {
                Name  = name,
                Path  = path,
                Bytes = bytes,
                Size  = FormatSize(bytes),
                Hint  = hint,
                Level = bytes >= WarnBytes ? "warn" : "ok"
            });
        }

        // Iterative, time-boxed directory sizer. Skips reparse points so junctions /
        // symlinks / hardlink farms cannot cause loops or massive overcounting.
        private static long DirSize(string path, int budgetMs, out bool partial)
        {
            partial = false;
            if (!Directory.Exists(path)) return -1;

            long total = 0;
            var sw = Stopwatch.StartNew();
            var stack = new Stack<string>();
            stack.Push(path);

            while (stack.Count > 0)
            {
                if (sw.ElapsedMilliseconds > budgetMs) { partial = true; break; }
                string dir = stack.Pop();

                try
                {
                    var di = new DirectoryInfo(dir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                }
                catch { continue; }

                try { foreach (string f in Directory.GetFiles(dir)) { try { total += new FileInfo(f).Length; } catch { } } }
                catch { }
                try { foreach (string sub in Directory.GetDirectories(dir)) stack.Push(sub); }
                catch { }
            }
            return total;
        }

        private static long FileSize(string path)
        {
            try { return File.Exists(path) ? new FileInfo(path).Length : -1; }
            catch { return -1; }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private static string FormatSize(double bytes)
        {
            if (bytes <= 0) return "0";
            double gb = bytes / 1024.0 / 1024.0 / 1024.0;
            if (gb >= 1) return Math.Round(gb, 2) + " GB";
            double mb = bytes / 1024.0 / 1024.0;
            if (mb >= 1) return Math.Round(mb, 1) + " MB";
            return Math.Round(bytes / 1024.0) + " KB";
        }

        private static double ToD(object v)
        { try { return v != null ? Convert.ToDouble(v) : 0; } catch { return 0; } }

        private static string GetStr(ManagementBaseObject o, string k)
        { try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; } }
    }
}

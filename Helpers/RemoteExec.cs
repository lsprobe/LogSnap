using System;
using System.IO;
using System.Management;
using System.Text;

namespace ITDiagnosticsTool.Helpers
{
    // Runs a PowerShell command on a remote machine WITHOUT WinRM - reusing LogSnap's
    // existing WMI + SMB channel (the same one collection uses). It:
    //   1. starts powershell.exe remotely via WMI Win32_Process.Create,
    //   2. redirects all output to C:\Windows\Temp\logsnap_<id>.txt and drops a .done marker,
    //   3. polls for the marker over SMB (\\ip\C$\...), reads the output, then deletes both.
    // One-shot (not an interactive shell). Runs as the connected (admin) account on the remote.
    public static class RemoteExec
    {
        public static string Run(ManagementScope scope, string ip, string command, int timeoutSec, out bool ok)
        {
            ok = false;
            if (string.IsNullOrEmpty(command)) return "(empty command)";

            string id       = Guid.NewGuid().ToString("N").Substring(0, 12);
            string outLocal = @"C:\Windows\Temp\logsnap_" + id + ".txt";
            string doneLocal= @"C:\Windows\Temp\logsnap_" + id + ".done";
            string outUnc   = SmbHelper.BuildUncPath(ip, outLocal);
            string doneUnc  = SmbHelper.BuildUncPath(ip, doneLocal);

            // Wrap the user command so every stream is captured to the output file, then
            // signal completion. Passed as -EncodedCommand to avoid all quoting problems.
            string script =
                "$ErrorActionPreference='Continue';" +
                "try { & { " + command + " } *>&1 | Out-File -FilePath '" + outLocal + "' -Encoding UTF8 } " +
                "catch { $_ | Out-File -FilePath '" + outLocal + "' -Encoding UTF8 };" +
                "New-Item -ItemType File -Path '" + doneLocal + "' -Force | Out-Null";
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            string cmdLine = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + b64;

            try
            {
                using (var proc = new ManagementClass(scope, new ManagementPath("Win32_Process"), null))
                {
                    ManagementBaseObject inp = proc.GetMethodParameters("Create");
                    inp["CommandLine"] = cmdLine;
                    ManagementBaseObject res = proc.InvokeMethod("Create", inp, null);
                    uint rv = res != null ? Convert.ToUInt32(res["ReturnValue"]) : 999;
                    if (rv != 0)
                        return "Remote process could not be started (Win32_Process.Create returned " + rv +
                               "). The account may lack rights, or WMI process creation is blocked (EDR/policy).";
                }
            }
            catch (Exception ex)
            {
                return "Failed to start the remote command: " + ex.Message;
            }

            // Wait for the .done marker (output is fully written by then).
            DateTime until = DateTime.UtcNow.AddSeconds(timeoutSec);
            bool done = false;
            while (DateTime.UtcNow < until)
            {
                try { if (File.Exists(doneUnc)) { done = true; break; } } catch { }
                System.Threading.Thread.Sleep(700);
            }

            string output;
            try { output = File.Exists(outUnc) ? File.ReadAllText(outUnc) : ""; }
            catch (Exception ex) { output = "(could not read remote output: " + ex.Message + ")"; }

            try { if (File.Exists(outUnc)) File.Delete(outUnc); } catch { }
            try { if (File.Exists(doneUnc)) File.Delete(doneUnc); } catch { }

            if (!done && string.IsNullOrEmpty(output))
                return "Timed out after " + timeoutSec + " s with no output. The command may still be running remotely, " +
                       "or the temp file could not be read over SMB.";

            ok = true;
            if (!done) output = "[!] Timed out - partial output:\r\n" + output;
            return string.IsNullOrEmpty(output) ? "(command produced no output)" : output;
        }
    }
}

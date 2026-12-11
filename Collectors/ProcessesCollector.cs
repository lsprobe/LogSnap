using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class ProcessesCollector
    {
        private readonly ManagementScope _scope;

        public ProcessesCollector(ManagementScope scope) { _scope = scope; }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public List<ProcessItem> Collect()
        {
            // Keep the working-set bytes alongside each item for a reliable numeric sort
            var rows = new List<KeyValuePair<ulong, ProcessItem>>();

            using (var q = new ManagementObjectSearcher(_scope,
                new ObjectQuery("SELECT ProcessId, Name, WorkingSetSize FROM Win32_Process")))
            foreach (ManagementObject obj in q.Get())
            {
                int pid;
                string pidStr = GetStr(obj, "ProcessId");
                if (pidStr == null || !int.TryParse(pidStr, out pid)) continue;

                ulong ws;
                string wsStr = GetStr(obj, "WorkingSetSize");
                if (wsStr == null || !ulong.TryParse(wsStr, out ws)) continue;

                string name = GetStr(obj, "Name") ?? "";
                double ramMb = ws / 1024.0 / 1024.0;

                rows.Add(new KeyValuePair<ulong, ProcessItem>(ws, new ProcessItem
                {
                    Name       = name,
                    Pid        = pid,
                    RamMb      = string.Format("{0:F0} MB", ramMb),
                    CpuPercent = 0,
                    IsHighCpu  = false
                }));
            }

            // Most RAM first, ALL processes (no cap)
            rows.Sort(delegate(KeyValuePair<ulong, ProcessItem> a, KeyValuePair<ulong, ProcessItem> b)
            { return b.Key.CompareTo(a.Key); });

            var result = new List<ProcessItem>();
            foreach (var r in rows) result.Add(r.Value);
            return result;
        }
    }
}

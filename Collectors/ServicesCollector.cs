using System;
using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class ServicesCollector
    {
        private readonly ManagementScope _scope;

        private static readonly string[] _criticalServices = {
            "wuauserv", "WSearch", "WinDefend", "MpsSvc", "Spooler",
            "EventLog", "RpcSs", "Schedule", "LanmanServer", "Dnscache"
        };

        public ServicesCollector(ManagementScope scope) { _scope = scope; }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public List<ServiceItem> Collect()
        {
            var result = new List<ServiceItem>();

            using (var q = new ManagementObjectSearcher(_scope,
                new ObjectQuery("SELECT * FROM Win32_Service")))
            foreach (ManagementObject obj in q.Get())
            {
                string serviceName = GetStr(obj, "Name") ?? "";
                string state       = GetStr(obj, "State") ?? "";
                string startMode   = GetStr(obj, "StartMode") ?? "";
                bool isCritical    = IsCritical(serviceName);
                bool isStopped     = state == "Stopped" && startMode == "Auto";

                result.Add(new ServiceItem
                {
                    DisplayName  = GetStr(obj, "DisplayName") ?? serviceName,
                    ServiceName  = serviceName,
                    Status       = state,
                    StartType    = startMode,
                    IsProblematic = isCritical && isStopped
                });
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private bool IsCritical(string serviceName)
        {
            foreach (var s in _criticalServices)
                if (s.ToLower() == serviceName.ToLower()) return true;
            return false;
        }
    }
}

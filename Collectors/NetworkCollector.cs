using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class NetworkCollector
    {
        private readonly ManagementScope _scope;

        public NetworkCollector(ManagementScope scope) { _scope = scope; }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        public List<NetworkAdapter> Collect()
        {
            var result = new List<NetworkAdapter>();

            using (var q = new ManagementObjectSearcher(_scope,
                new ObjectQuery("SELECT * FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True")))
            foreach (ManagementObject cfg in q.Get())
            {
                var adapter = new NetworkAdapter();

                string[] ips      = cfg["IPAddress"] as string[];
                string[] subnets  = cfg["IPSubnet"] as string[];
                string[] gateways = cfg["DefaultIPGateway"] as string[];
                string[] dns      = cfg["DNSServerSearchOrder"] as string[];

                adapter.IpAddress   = (ips      != null && ips.Length      > 0) ? ips[0]      : "";
                adapter.SubnetMask  = (subnets  != null && subnets.Length  > 0) ? subnets[0]  : "";
                adapter.Gateway     = (gateways != null && gateways.Length > 0) ? gateways[0] : "";
                adapter.DnsPrimary  = (dns      != null && dns.Length      > 0) ? dns[0]      : "";
                adapter.DnsSecondary= (dns      != null && dns.Length      > 1) ? dns[1]      : "";
                adapter.MacAddress  = GetStr(cfg, "MACAddress");

                string index = GetStr(cfg, "Index");
                if (index != null)
                {
                    using (var q2 = new ManagementObjectSearcher(_scope,
                        new ObjectQuery("SELECT * FROM Win32_NetworkAdapter WHERE Index=" + index)))
                    foreach (ManagementObject na in q2.Get())
                    {
                        adapter.Name = GetStr(na, "Name");
                        string status = GetStr(na, "NetConnectionStatus");
                        adapter.Status = status == "2" ? "Connected" : "Disconnected";

                        ulong speedBps;
                        string speedStr = GetStr(na, "Speed");
                        if (speedStr != null && ulong.TryParse(speedStr, out speedBps))
                        {
                            ulong mbps = speedBps / 1000000;
                            adapter.LinkSpeed = mbps >= 1000
                                ? (mbps / 1000) + " Gbps"
                                : mbps + " Mbps";
                        }
                    }
                }

                result.Add(adapter);
            }

            return result;
        }
    }
}

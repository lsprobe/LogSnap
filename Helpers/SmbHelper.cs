using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ITDiagnosticsTool.Helpers
{
    public static class SmbHelper
    {
        [DllImport("mpr.dll")]
        private static extern int WNetAddConnection2(ref NETRESOURCE netResource,
            string password, string username, int flags);

        [DllImport("mpr.dll")]
        private static extern int WNetCancelConnection2(string name, int flags, bool force);

        [StructLayout(LayoutKind.Sequential)]
        private struct NETRESOURCE
        {
            public int dwScope;
            public int dwType;
            public int dwDisplayType;
            public int dwUsage;
            public string lpLocalName;
            public string lpRemoteName;
            public string lpComment;
            public string lpProvider;
        }

        // 0 = RESOURCETYPE_ANY — needed for IPC$ which is not a disk share
        private const int RESOURCETYPE_ANY = 0;

        public static void Connect(string ip, string username, string password)
        {
            string unc = @"\\" + ip + @"\IPC$";
            Logger.Log("SMB: connecting to " + unc + " as " + username);

            var nr = new NETRESOURCE
            {
                dwType = RESOURCETYPE_ANY,
                lpRemoteName = unc
            };

            int result = WNetAddConnection2(ref nr, password, username, 0);
            if (result == 0)
            {
                Logger.Log("SMB: connected OK");
                return;
            }

            // Error 1219 = multiple connections with different credentials (already connected)
            // Error 1312 = session does not exist (can still try WMI)
            // Error 53   = network path not found
            Logger.Log("SMB: WNetAddConnection2 returned " + result + " - " + new Win32Exception(result).Message);

            if (result == 1219 || result == 1312)
            {
                Logger.Log("SMB: non-fatal, continuing with WMI");
                return;
            }

            throw new Win32Exception(result, "SMB connection failed (" + result + "): " + new Win32Exception(result).Message);
        }

        public static void Disconnect(string ip)
        {
            try { WNetCancelConnection2(@"\\" + ip + @"\IPC$", 0, true); }
            catch { }
        }

        public static string BuildUncPath(string ip, string localPath)
        {
            if (localPath.Length >= 2 && localPath[1] == ':')
            {
                char d = localPath[0];
                string rest = localPath.Substring(2);
                return @"\\" + ip + @"\" + d + "$" + rest;
            }
            return @"\\" + ip + @"\" + localPath;
        }

        public static System.Management.ManagementScope GetWmiScope(string ip, string username, string password)
        {
            Logger.Log("WMI: creating scope for " + ip);
            var options = new System.Management.ConnectionOptions
            {
                Username       = username,
                Password       = password,
                Impersonation  = System.Management.ImpersonationLevel.Impersonate,
                Authentication = System.Management.AuthenticationLevel.PacketPrivacy,
                EnablePrivileges = true
            };
            var scope = new System.Management.ManagementScope(@"\\" + ip + @"\root\cimv2", options);
            scope.Connect();
            Logger.Log("WMI: scope connected OK");
            return scope;
        }
    }
}

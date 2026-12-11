using System;
using System.Collections.Generic;
using System.Management;

namespace ITDiagnosticsTool.Helpers
{
    /// <summary>
    /// Remote-safe registry access via WMI StdRegProv.
    /// Works without the Remote Registry service being enabled.
    /// </summary>
    public class WmiRegistry : IDisposable
    {
        public const uint HKCR = 0x80000000;
        public const uint HKCU = 0x80000001;
        public const uint HKLM = 0x80000002;
        public const uint HKU  = 0x80000003;

        private readonly ManagementClass _reg;
        private ManagementScope _scope;

        public WmiRegistry(ManagementScope cimv2Scope)
        {
            // StdRegProv lives in root\default but is accessible via cimv2 too
            _scope = cimv2Scope;
            _reg = new ManagementClass(cimv2Scope, new ManagementPath("StdRegProv"), null);
        }

        /// <summary>Enumerate subkey names under hive\keyPath</summary>
        public string[] EnumKeys(uint hive, string keyPath)
        {
            try
            {
                var mp = _reg.GetMethodParameters("EnumKey");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                var r = _reg.InvokeMethod("EnumKey", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return new string[0];
                string[] names = r["sNames"] as string[];
                return names ?? new string[0];
            }
            catch (Exception ex)
            {
                Logger.Log("WmiRegistry.EnumKeys(" + keyPath + "): " + ex.Message);
                return new string[0];
            }
        }

        /// <summary>Enumerate value names under hive\keyPath</summary>
        public string[] EnumValues(uint hive, string keyPath)
        {
            try
            {
                var mp = _reg.GetMethodParameters("EnumValues");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                var r = _reg.InvokeMethod("EnumValues", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return new string[0];
                string[] names = r["sNames"] as string[];
                return names ?? new string[0];
            }
            catch { return new string[0]; }
        }

        /// <summary>Get REG_SZ string value</summary>
        public string GetString(uint hive, string keyPath, string valueName)
        {
            try
            {
                var mp = _reg.GetMethodParameters("GetStringValue");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                mp["sValueName"] = valueName;
                var r = _reg.InvokeMethod("GetStringValue", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return null;
                return r["sValue"] as string;
            }
            catch { return null; }
        }

        /// <summary>Get REG_EXPAND_SZ expanded string value</summary>
        public string GetExpandedString(uint hive, string keyPath, string valueName)
        {
            try
            {
                var mp = _reg.GetMethodParameters("GetExpandedStringValue");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                mp["sValueName"] = valueName;
                var r = _reg.InvokeMethod("GetExpandedStringValue", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return null;
                return r["sValue"] as string;
            }
            catch { return null; }
        }

        /// <summary>Get REG_DWORD value</summary>
        public uint? GetDword(uint hive, string keyPath, string valueName)
        {
            try
            {
                var mp = _reg.GetMethodParameters("GetDWORDValue");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                mp["sValueName"] = valueName;
                var r = _reg.InvokeMethod("GetDWORDValue", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return null;
                object v = r["uValue"];
                return v != null ? (uint?)Convert.ToUInt32(v) : null;
            }
            catch { return null; }
        }

        /// <summary>Get REG_BINARY value</summary>
        public byte[] GetBinary(uint hive, string keyPath, string valueName)
        {
            try
            {
                var mp = _reg.GetMethodParameters("GetBinaryValue");
                mp["hDefKey"]    = hive;
                mp["sSubKeyName"]= keyPath;
                mp["sValueName"] = valueName;
                var r = _reg.InvokeMethod("GetBinaryValue", mp, null);
                if (r == null || (uint)r["ReturnValue"] != 0) return null;
                return r["uValue"] as byte[];
            }
            catch { return null; }
        }

        public void Dispose()
        {
            try { if (_reg != null) _reg.Dispose(); } catch { }
        }
    }
}

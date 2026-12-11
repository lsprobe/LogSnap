using System;
using System.Collections.Generic;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Devices flagged with a problem in Device Manager (the "yellow exclamation").
    // Win32_PnPEntity.ConfigManagerErrorCode != 0 — the value is the Device Manager
    // error code (== the CM_PROB_* constant). Works locally and over WMI remotely.
    public class ProblemDevicesCollector
    {
        private readonly ManagementScope _scope;

        public ProblemDevicesCollector(ManagementScope scope) { _scope = scope; }

        public List<ProblemDevice> Collect()
        {
            var result = new List<ProblemDevice>();
            try
            {
                using (var q = new ManagementObjectSearcher(_scope, new ObjectQuery(
                    "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity " +
                    "WHERE ConfigManagerErrorCode <> 0")))
                foreach (ManagementObject obj in q.Get())
                {
                    int code = 0;
                    try { object v = obj["ConfigManagerErrorCode"]; if (v != null) code = Convert.ToInt32(v); }
                    catch { }
                    if (code == 0) continue;

                    string name = GetStr(obj, "Name");
                    if (string.IsNullOrEmpty(name)) name = "(unnamed device)";

                    result.Add(new ProblemDevice
                    {
                        Name        = name,
                        ProblemCode = "Code " + code + " (" + ProbName(code) + ")",
                        Description = ProbDescription(code),
                        InstanceId  = GetStr(obj, "DeviceID")
                    });
                }
                Logger.Log("ProblemDevicesCollector: " + result.Count + " problem devices");
            }
            catch (Exception ex)
            {
                Logger.LogError("ProblemDevicesCollector", ex);
            }

            result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        // ConfigManagerErrorCode == CM_PROB_* constant
        private string ProbName(int code)
        {
            switch (code)
            {
                case 1:  return "CM_PROB_NOT_CONFIGURED";
                case 3:  return "CM_PROB_OUT_OF_MEMORY";
                case 9:  return "CM_PROB_INVALID_DATA";
                case 10: return "CM_PROB_FAILED_START";
                case 12: return "CM_PROB_NORMAL_CONFLICT";
                case 14: return "CM_PROB_NEED_RESTART";
                case 16: return "CM_PROB_PARTIAL_LOG_CONF";
                case 18: return "CM_PROB_REINSTALL";
                case 19: return "CM_PROB_REGISTRY";
                case 21: return "CM_PROB_WILL_BE_REMOVED";
                case 22: return "CM_PROB_DISABLED";
                case 24: return "CM_PROB_DEVICE_NOT_THERE";
                case 28: return "CM_PROB_FAILED_INSTALL";
                case 29: return "CM_PROB_HARDWARE_DISABLED";
                case 31: return "CM_PROB_FAILED_DRIVER_ENTRY";
                case 32: return "CM_PROB_DRIVER_DISABLED";
                case 33: return "CM_PROB_UNKNOWN_RESOURCE";
                case 34: return "CM_PROB_NEED_FORCED_CONFIG";
                case 37: return "CM_PROB_DRIVER_FAILED_PRIOR_UNLOAD";
                case 38: return "CM_PROB_DRIVER_FAILED_LOAD";
                case 39: return "CM_PROB_DRIVER_FAILED_LOAD";
                case 40: return "CM_PROB_INVALID_DATA";
                case 41: return "CM_PROB_DRIVER_FAILED_ADD";
                case 42: return "CM_PROB_DUPLICATE_DEVICE";
                case 43: return "CM_PROB_FAILED_POST_START";
                case 44: return "CM_PROB_HALTED";
                case 45: return "CM_PROB_PHANTOM";
                case 47: return "CM_PROB_HELD_FOR_EJECT";
                case 48: return "CM_PROB_DRIVER_BLOCKED";
                case 49: return "CM_PROB_REGISTRY_TOO_LARGE";
                case 52: return "CM_PROB_UNSIGNED_DRIVER";
                default: return "CM_PROB";
            }
        }

        // Device Manager wording for each error code
        private string ProbDescription(int code)
        {
            switch (code)
            {
                case 1:  return "Device is not configured correctly";
                case 3:  return "Driver may be corrupted, or system is low on memory/resources";
                case 9:  return "Windows cannot identify this hardware";
                case 10: return "This device cannot start";
                case 12: return "Cannot find enough free resources to use — resource (IRQ) conflict";
                case 14: return "Device needs a restart to work properly";
                case 16: return "Windows cannot identify all the resources this device uses";
                case 18: return "Reinstall the drivers for this device";
                case 19: return "Registry returned an unknown / corrupt configuration";
                case 21: return "Windows is removing this device";
                case 22: return "This device is disabled";
                case 24: return "Device is not present, not working, or missing a driver";
                case 28: return "The drivers for this device are not installed";
                case 29: return "Device disabled — firmware did not give it resources";
                case 31: return "Device not working properly — Windows cannot load the driver";
                case 32: return "A driver (service) for this device has been disabled";
                case 33: return "Windows cannot determine which resources are required";
                case 34: return "Windows cannot determine settings — manual configuration needed";
                case 35: return "BIOS is missing resource information for this device";
                case 36: return "Device is requesting a PCI interrupt but is configured for ISA";
                case 37: return "Driver returned a failure when initializing";
                case 38: return "A previous instance of the driver is still in memory";
                case 39: return "Windows cannot load the driver — corrupted or missing";
                case 40: return "Driver service key information in the registry is invalid";
                case 41: return "Driver loaded but Windows cannot find the device";
                case 42: return "A duplicate device was detected";
                case 43: return "Windows stopped this device because it reported problems";
                case 44: return "An application or service shut this device down";
                case 45: return "Device is not connected to the computer";
                case 46: return "Device not available — Windows is shutting down";
                case 47: return "Device prepared for safe removal but not removed";
                case 48: return "Driver blocked from starting (known to be incompatible)";
                case 49: return "System hive exceeded the registry size limit";
                case 52: return "Cannot verify the driver's digital signature";
                default: return "Device has a problem (Device Manager code " + code + ")";
            }
        }

        private static string GetStr(ManagementBaseObject o, string k)
        {
            try { object v = o[k]; return v != null ? v.ToString() : ""; } catch { return ""; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Battery wear level. Works locally and over the network (same root\WMI
    // channel DiskHealthCollector already uses for SMART).
    //   Win32_Battery (cimv2)              - presence, charge %, status, runtime
    //   BatteryStaticData (root\WMI)       - DesignedCapacity, serial, manufacturer
    //   BatteryFullChargedCapacity         - FullChargedCapacity  <- the wear number
    //   BatteryCycleCount                  - CycleCount (often not reported by firmware)
    //   BatteryStatus                      - Voltage, charging state
    // Health = FullChargedCapacity / DesignedCapacity * 100
    // Desktops have no battery driver at all, so these classes simply do not exist
    // there - every query is guarded independently.
    public class BatteryCollector
    {
        private readonly ManagementScope _cimv2Scope;
        private readonly AppSettings _settings;

        public BatteryCollector(ManagementScope cimv2Scope, AppSettings settings)
        {
            _cimv2Scope = cimv2Scope;
            _settings   = settings;
        }

        public List<BatteryInfo> Collect()
        {
            var result = new List<BatteryInfo>();

            // 1. Is there a battery at all?
            var basics = new List<ManagementBaseObject>();
            try
            {
                using (var q = new ManagementObjectSearcher(_cimv2Scope, new ObjectQuery(
                    "SELECT Name, DeviceID, EstimatedChargeRemaining, BatteryStatus, " +
                    "Chemistry, EstimatedRunTime, DesignVoltage FROM Win32_Battery")))
                foreach (ManagementObject obj in q.Get()) basics.Add(obj);
            }
            catch (Exception ex)
            {
                Logger.Log("BatteryCollector.Win32_Battery skipped: " + ex.Message);
            }

            if (basics.Count == 0)
            {
                Logger.Log("BatteryCollector: no battery present");
                return result;   // desktop - caller shows "no battery detected"
            }

            // 2. Detailed capacity data from root\WMI (may be unavailable)
            var designed  = ReadWmi("SELECT InstanceName, DesignedCapacity, SerialNumber, " +
                                    "ManufactureName, DeviceName, Chemistry FROM BatteryStaticData");
            var fullCharge = ReadWmi("SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity");
            var cycles     = ReadWmi("SELECT InstanceName, CycleCount FROM BatteryCycleCount");
            var status     = ReadWmi("SELECT InstanceName, Voltage FROM BatteryStatus");

            for (int i = 0; i < basics.Count; i++)
            {
                ManagementBaseObject b = basics[i];

                // root\WMI classes key on InstanceName; with a single battery just
                // take the first row rather than failing on a name mismatch.
                ManagementBaseObject sd = Pick(designed,   i);
                ManagementBaseObject fc = Pick(fullCharge, i);
                ManagementBaseObject cc = Pick(cycles,     i);
                ManagementBaseObject st = Pick(status,     i);

                double design = GetDouble(sd, "DesignedCapacity");
                double full   = GetDouble(fc, "FullChargedCapacity");

                var info = new BatteryInfo
                {
                    Name         = FirstNonEmpty(GetStr(sd, "DeviceName"), GetStr(b, "Name"), "Battery"),
                    Manufacturer = GetStr(sd, "ManufactureName"),
                    SerialNumber = GetStr(sd, "SerialNumber"),
                    Chemistry    = FirstNonEmpty(GetStr(sd, "Chemistry"),
                                                 ChemistryName(GetInt(b, "Chemistry"))),
                    DesignCapacity     = design > 0 ? design.ToString("N0") + " mWh" : "Not reported",
                    FullChargeCapacity = full   > 0 ? full.ToString("N0")   + " mWh" : "Not reported",
                    CycleCount         = CycleText(cc),
                    ChargeRemaining    = ChargeText(b),
                    Status             = StatusName(GetInt(b, "BatteryStatus")),
                    Voltage            = VoltageText(st, b),
                    EstimatedRuntime   = RuntimeText(b)
                };

                if (design > 0 && full > 0)
                {
                    double pct = full / design * 100.0;
                    if (pct > 100) pct = 100;
                    info.HealthPercent = Math.Round(pct, 1).ToString(CultureInfo.InvariantCulture) + " %";
                    info.HasWarning = pct < 80;
                    info.IsCritical = pct < 60;
                }
                else
                {
                    info.HealthPercent = "Cannot calculate (capacity not reported)";
                }

                result.Add(info);
            }

            Logger.Log("BatteryCollector: " + result.Count + " batteries");
            return result;
        }

        // ── root\WMI access ───────────────────────────────────────────────────
        private List<ManagementBaseObject> ReadWmi(string wql)
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                ManagementScope scope = BuildWmiScope();
                using (var q = new ManagementObjectSearcher(scope, new ObjectQuery(wql)))
                foreach (ManagementObject obj in q.Get()) list.Add(obj);
            }
            catch (Exception ex)
            {
                // Missing class on a machine without a battery driver is expected
                Logger.Log("BatteryCollector query skipped (" + wql + "): " + ex.Message);
            }
            return list;
        }

        private ManagementScope BuildWmiScope()
        {
            if (_settings.Mode == CollectionMode.Local)
            {
                var s = new ManagementScope(@"\\.\root\WMI");
                s.Connect();
                return s;
            }
            var opts = new ConnectionOptions
            {
                Username         = _settings.Username,
                Password         = _settings.Password,
                Impersonation    = ImpersonationLevel.Impersonate,
                Authentication   = AuthenticationLevel.PacketPrivacy,
                EnablePrivileges = true
            };
            var ms = new ManagementScope(@"\\" + _settings.TargetIp + @"\root\WMI", opts);
            ms.Connect();
            return ms;
        }

        // ── Formatting helpers ────────────────────────────────────────────────
        private static ManagementBaseObject Pick(List<ManagementBaseObject> list, int index)
        {
            if (list == null || list.Count == 0) return null;
            return index < list.Count ? list[index] : list[0];
        }

        // Many OEM batteries simply do not expose a cycle count
        private static string CycleText(ManagementBaseObject cc)
        {
            if (cc == null) return "Not reported by firmware";
            double v = GetDouble(cc, "CycleCount");
            return v > 0 ? v.ToString("N0") : "Not reported by firmware";
        }

        private static string ChargeText(ManagementBaseObject b)
        {
            double v = GetDouble(b, "EstimatedChargeRemaining");
            return v > 0 ? v.ToString("N0") + " %" : "Unknown";
        }

        private static string VoltageText(ManagementBaseObject st, ManagementBaseObject b)
        {
            double mv = GetDouble(st, "Voltage");
            if (mv <= 0) mv = GetDouble(b, "DesignVoltage");
            if (mv <= 0) return "Unknown";
            return Math.Round(mv / 1000.0, 2).ToString(CultureInfo.InvariantCulture) + " V";
        }

        // Win32_Battery.EstimatedRunTime is in minutes; 71582788 == "on AC power"
        private static string RuntimeText(ManagementBaseObject b)
        {
            double m = GetDouble(b, "EstimatedRunTime");
            if (m <= 0 || m >= 71582788) return "On AC power";
            if (m >= 60) return (int)(m / 60) + " h " + (int)(m % 60) + " min";
            return (int)m + " min";
        }

        private static string StatusName(int code)
        {
            switch (code)
            {
                case 1:  return "Discharging";
                case 2:  return "On AC power";
                case 3:  return "Fully charged";
                case 4:  return "Low";
                case 5:  return "Critical";
                case 6:  return "Charging";
                case 7:  return "Charging (high)";
                case 8:  return "Charging (low)";
                case 9:  return "Charging (critical)";
                case 10: return "Undefined";
                case 11: return "Partially charged";
                default: return "Unknown";
            }
        }

        private static string ChemistryName(int code)
        {
            switch (code)
            {
                case 1:  return "Other";
                case 2:  return "Unknown";
                case 3:  return "Lead Acid";
                case 4:  return "Nickel Cadmium";
                case 5:  return "Nickel Metal Hydride";
                case 6:  return "Lithium-ion";
                case 7:  return "Zinc Air";
                case 8:  return "Lithium Polymer";
                default: return "";
            }
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string v in values)
                if (!string.IsNullOrEmpty(v) && v.Trim().Length > 0) return v.Trim();
            return "";
        }

        private static string GetStr(ManagementBaseObject o, string k)
        {
            if (o == null) return "";
            try { object v = o[k]; return v != null ? v.ToString().Trim() : ""; } catch { return ""; }
        }

        private static double GetDouble(ManagementBaseObject o, string k)
        {
            if (o == null) return 0;
            try { object v = o[k]; return v != null ? Convert.ToDouble(v) : 0; } catch { return 0; }
        }

        private static int GetInt(ManagementBaseObject o, string k)
        {
            if (o == null) return 0;
            try { object v = o[k]; return v != null ? Convert.ToInt32(v) : 0; } catch { return 0; }
        }
    }
}

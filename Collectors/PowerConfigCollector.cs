using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Power configuration via powercfg.exe. LOCAL MODE ONLY - these commands have to
    // run on the machine being inspected, so there is no WMI equivalent.
    //   /a                            which sleep states exist (is hibernate even enabled?)
    //   /q SUB_BUTTONS <lid guid>     what closing the lid actually does (AC / battery)
    //   /lastwake                     what woke the machine last
    //   /devicequery wake_armed       which devices are allowed to wake it
    //   /sleepstudy                   Modern Standby report (HTML for the tech, XML for parsing)
    public class PowerConfigCollector
    {
        // Power setting GUIDs
        private const string SubButtons  = "4f971e89-eebd-4455-a8de-9e59040e7347";
        private const string LidCloseAct = "5ca83367-6e45-459f-a27b-476b1d01c936";

        private readonly string _outputFolder;
        private readonly bool _hasBattery;   // portable machine => it has a lid
        private bool _modernStandby;

        public string ReportPath { get; private set; }

        public PowerConfigCollector(string outputFolder, bool hasBattery)
        {
            _outputFolder = outputFolder;
            _hasBattery   = hasBattery;
        }

        public List<PowerSetting> Collect()
        {
            var list = new List<PowerSetting>();
            try
            {
                CollectSleepStates(list);
                CollectLidAction(list);
                CollectLastWake(list);
                CollectWakeArmed(list);
                CollectSleepStudy(list);
                Logger.Log("PowerConfigCollector: " + list.Count + " settings");
            }
            catch (Exception ex)
            {
                Logger.LogError("PowerConfigCollector", ex);
            }
            return list;
        }

        // ── powercfg /a ───────────────────────────────────────────────────────
        private void CollectSleepStates(List<PowerSetting> list)
        {
            string txt = Run("/a", 15000);
            if (string.IsNullOrEmpty(txt)) return;

            // Everything before the "not available" heading is the supported set.
            var available = new List<string>();
            int cut = txt.IndexOf("not available", StringComparison.OrdinalIgnoreCase);
            string head = cut > 0 ? txt.Substring(0, cut) : txt;

            foreach (string raw in head.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.EndsWith(":")) continue;               // heading
                if (line.IndexOf("sleep states", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                available.Add(line);
            }

            string joined = available.Count > 0 ? string.Join(", ", available.ToArray()) : "(none reported)";
            list.Add(new PowerSetting
            {
                Name = "Sleep states available",
                Value = joined,
                IsWarning = available.Count == 0
            });

            bool hibernate = joined.IndexOf("Hibernate", StringComparison.OrdinalIgnoreCase) >= 0;
            list.Add(new PowerSetting
            {
                Name = "Hibernate enabled",
                Value = hibernate ? "Yes" : "No",
                IsWarning = !hibernate
            });

            _modernStandby = joined.IndexOf("S0 Low Power Idle", StringComparison.OrdinalIgnoreCase) >= 0;
            list.Add(new PowerSetting
            {
                Name = "Sleep type",
                Value = _modernStandby ? "Modern Standby (S0)" : "Classic standby (S3)",
                IsWarning = false
            });
        }

        // ── Lid close action ──────────────────────────────────────────────────
        private void CollectLidAction(List<PowerSetting> list)
        {
            string txt = Run("/q SCHEME_CURRENT " + SubButtons + " " + LidCloseAct, 15000);

            string ac = txt != null ? MatchIndex(txt, "AC") : null;
            string dc = txt != null ? MatchIndex(txt, "DC") : null;

            // powercfg prints only the scheme header when the setting is hidden, so
            // fall back to reading the scheme straight out of the registry.
            if (ac == null && dc == null) ReadLidFromRegistry(out ac, out dc);

            if (ac == null && dc == null)
            {
                // Only claim there is no lid when the machine is not a portable one -
                // otherwise be honest that we could not read the setting.
                list.Add(new PowerSetting
                {
                    Name = "Lid close action",
                    Value = _hasBattery
                        ? "Could not read (setting not exposed by this system)"
                        : "Not available (no lid on this system)",
                    IsWarning = false
                });
                return;
            }

            list.Add(new PowerSetting
            {
                Name = "Lid close action (plugged in)",
                Value = LidActionName(ac),
                IsWarning = false
            });
            list.Add(new PowerSetting
            {
                Name = "Lid close action (on battery)",
                Value = LidActionName(dc),
                IsWarning = false
            });
        }

        // HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\
        //      {active scheme}\{SUB_BUTTONS}\{lid close action}  ->  AC/DCSettingIndex
        private void ReadLidFromRegistry(out string ac, out string dc)
        {
            ac = null; dc = null;
            try
            {
                const string root = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
                using (var schemes = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root))
                {
                    if (schemes == null) return;

                    object active = schemes.GetValue("ActivePowerScheme");
                    if (active == null) return;

                    string path = active.ToString() + "\\" + SubButtons + "\\" + LidCloseAct;
                    using (var setting = schemes.OpenSubKey(path))
                    {
                        if (setting == null) return;
                        object a = setting.GetValue("ACSettingIndex");
                        object d = setting.GetValue("DCSettingIndex");
                        if (a != null) ac = Convert.ToInt32(a).ToString("x");
                        if (d != null) dc = Convert.ToInt32(d).ToString("x");
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("Lid close action registry read skipped: " + ex.Message);
            }
        }

        private static string MatchIndex(string txt, string rail)
        {
            var m = Regex.Match(txt, "Current " + rail + @" Power Setting Index:\s*0x([0-9a-fA-F]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        private static string LidActionName(string hex)
        {
            if (hex == null) return "(unknown)";
            int v;
            if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v))
                return "(unknown)";
            switch (v)
            {
                case 0: return "Do nothing";
                case 1: return "Sleep";
                case 2: return "Hibernate";
                case 3: return "Shut down";
                default: return "Action " + v;
            }
        }

        // ── powercfg /lastwake ────────────────────────────────────────────────
        private void CollectLastWake(List<PowerSetting> list)
        {
            string txt = Run("/lastwake", 15000);
            if (string.IsNullOrEmpty(txt)) return;

            // Prefer the friendly name if the wake came from a device
            string friendly = FirstGroup(txt, @"Friendly Name:\s*(.+)");
            string type     = FirstGroup(txt, @"Type:\s*(.+)");

            string value;
            if (!string.IsNullOrEmpty(friendly)) value = friendly + (string.IsNullOrEmpty(type) ? "" : " (" + type + ")");
            else if (!string.IsNullOrEmpty(type)) value = type;
            else if (Regex.IsMatch(txt, @"Wake History Count\s*-\s*0"))
            {
                // /lastwake is an S3 concept - it is always empty on Modern Standby,
                // where the real wake reason lives in the Sleep/Wake sessions instead.
                value = _modernStandby
                    ? "Not tracked on Modern Standby - see Sleep / Wake Sessions below"
                    : "No wake history recorded";
            }
            else value = Condense(txt, 160);

            list.Add(new PowerSetting { Name = "Last wake source", Value = value, IsWarning = false });
        }

        // ── powercfg /devicequery wake_armed ──────────────────────────────────
        private void CollectWakeArmed(List<PowerSetting> list)
        {
            string txt = Run("/devicequery wake_armed", 15000);
            if (string.IsNullOrEmpty(txt)) return;

            var devices = new List<string>();
            foreach (string raw in txt.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.Equals("NONE", StringComparison.OrdinalIgnoreCase)) continue;
                devices.Add(line);
            }

            list.Add(new PowerSetting
            {
                Name = "Devices allowed to wake",
                Value = devices.Count > 0 ? string.Join(", ", devices.ToArray()) : "None",
                IsWarning = false
            });
        }

        // ── powercfg /sleepstudy ──────────────────────────────────────────────
        private void CollectSleepStudy(List<PowerSetting> list)
        {
            if (!IsElevated())
            {
                list.Add(new PowerSetting
                {
                    Name = "Sleep study report",
                    Value = "Skipped - requires running as administrator",
                    IsWarning = true
                });
                return;
            }

            if (string.IsNullOrEmpty(_outputFolder)) return;

            try { Directory.CreateDirectory(_outputFolder); }
            catch { return; }

            string html = Path.Combine(_outputFolder, "sleepstudy-report.html");
            string xml  = Path.Combine(_outputFolder, "sleepstudy.xml");

            // Human-readable report for the technician
            Run("/sleepstudy /output \"" + html + "\"", 90000);

            // Machine-readable copy we can pull numbers out of
            Run("/sleepstudy /output \"" + xml + "\" /XML", 90000);

            if (File.Exists(html))
            {
                ReportPath = html;
                list.Add(new PowerSetting { Name = "Sleep study report", Value = html, IsWarning = false });
            }
            else
            {
                // S3 machines have no sleep study; fall back to the S3 diagnostics report
                string s3 = Path.Combine(_outputFolder, "sleepdiagnostics-report.html");
                Run("/systemsleepdiagnostics /output \"" + s3 + "\"", 90000);
                if (File.Exists(s3))
                {
                    ReportPath = s3;
                    list.Add(new PowerSetting { Name = "Sleep diagnostics report", Value = s3, IsWarning = false });
                }
                else
                {
                    list.Add(new PowerSetting
                    {
                        Name = "Sleep study report",
                        Value = "Not available on this machine",
                        IsWarning = false
                    });
                }
            }

            if (File.Exists(xml)) ParseSleepStudyXml(xml, list);
        }

        // Best-effort parse: the sleepstudy XML schema is not documented and varies
        // between builds, so we look for session-like nodes rather than a fixed path.
        private void ParseSleepStudyXml(string path, List<PowerSetting> list)
        {
            try
            {
                var doc = new XmlDocument();
                doc.Load(path);

                XmlNodeList all = doc.GetElementsByTagName("*");
                int sessions = 0;
                double dripsSum = 0;
                int dripsCount = 0;

                foreach (XmlNode node in all)
                {
                    if (node.LocalName.IndexOf("Session", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (node.Attributes == null || node.Attributes.Count == 0) continue;
                    sessions++;

                    foreach (XmlAttribute a in node.Attributes)
                    {
                        bool isDrips =
                            a.Name.IndexOf("Drips", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            a.Name.IndexOf("LowPower", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!isDrips) continue;

                        double d;
                        if (double.TryParse(a.Value.TrimEnd('%'),
                                            System.Globalization.NumberStyles.Any,
                                            System.Globalization.CultureInfo.InvariantCulture, out d))
                        {
                            dripsSum += d; dripsCount++;
                        }
                    }
                }

                if (sessions > 0)
                    list.Add(new PowerSetting
                    {
                        Name = "Sleep study sessions",
                        Value = sessions.ToString(),
                        IsWarning = false
                    });

                if (dripsCount > 0)
                {
                    double avg = dripsSum / dripsCount;
                    list.Add(new PowerSetting
                    {
                        Name = "Avg. time in low power state",
                        Value = avg.ToString("0.0") + " %",
                        IsWarning = avg < 60   // poor Modern Standby efficiency
                    });
                }
            }
            catch (Exception ex)
            {
                Logger.Log("Sleep study XML parse skipped: " + ex.Message);
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    var p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private string Run(string args, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo("powercfg.exe", args)
                {
                    UseShellExecute        = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError  = true,
                    CreateNoWindow         = true
                };

                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    string err  = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        Logger.Log("powercfg " + args + " timed out");
                        return null;
                    }
                    return string.IsNullOrEmpty(outp) ? err : outp;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("powercfg " + args + " failed: " + ex.Message);
                return null;
            }
        }

        private static string FirstGroup(string txt, string pattern)
        {
            try
            {
                var m = Regex.Match(txt, pattern);
                if (!m.Success) return null;
                return m.Groups[1].Value.Trim();
            }
            catch { return null; }
        }

        private static string Condense(string txt, int max)
        {
            if (string.IsNullOrEmpty(txt)) return "";
            string s = txt.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ").Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Length > max ? s.Substring(0, max) + "..." : s;
        }
    }
}

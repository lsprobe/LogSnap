using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Xml;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // powercfg /batteryreport - LOCAL MODE ONLY (has to run on the machine itself).
    // Produces the HTML report a technician can read, plus an XML copy we parse for
    // the capacity history: how fast the battery has been losing capacity over time.
    // The XML schema is not documented, so parsing is deliberately structural -
    // we look for any element carrying both a design and a full-charge capacity
    // rather than assuming a fixed path.
    public class BatteryReportCollector
    {
        private const int MaxHistory = 60;

        private readonly string _outputFolder;

        public string ReportPath { get; private set; }

        public BatteryReportCollector(string outputFolder)
        {
            _outputFolder = outputFolder;
        }

        public List<BatteryHistoryPoint> Collect()
        {
            var history = new List<BatteryHistoryPoint>();
            if (string.IsNullOrEmpty(_outputFolder)) return history;

            try { Directory.CreateDirectory(_outputFolder); }
            catch { return history; }

            string html = Path.Combine(_outputFolder, "battery-report.html");
            string xml  = Path.Combine(_outputFolder, "battery-report.xml");

            Run("/batteryreport /output \"" + html + "\"", 60000);
            Run("/batteryreport /output \"" + xml + "\" /XML", 60000);

            if (File.Exists(html)) ReportPath = html;

            if (File.Exists(xml))
            {
                try { history = ParseHistory(xml); }
                catch (Exception ex) { Logger.Log("Battery report XML parse skipped: " + ex.Message); }
            }

            Logger.Log("BatteryReportCollector: " + history.Count + " history points");
            return history;
        }

        // Structural parse: any element that has both a design capacity and a full
        // charge capacity child is treated as one history entry.
        private List<BatteryHistoryPoint> ParseHistory(string path)
        {
            var list = new List<BatteryHistoryPoint>();

            var doc = new XmlDocument();
            doc.Load(path);

            foreach (XmlNode node in doc.GetElementsByTagName("*"))
            {
                if (!node.HasChildNodes) continue;

                string design = null, full = null, start = null, end = null;

                foreach (XmlNode child in node.ChildNodes)
                {
                    if (child.NodeType != XmlNodeType.Element) continue;
                    string n = child.LocalName;
                    string v = child.InnerText;

                    if (Has(n, "DesignCapacity")) design = v;
                    else if (Has(n, "FullChargeCapacity")) full = v;
                    else if (Has(n, "StartDate") || n.Equals("Start", StringComparison.OrdinalIgnoreCase)) start = v;
                    else if (Has(n, "EndDate") || n.Equals("End", StringComparison.OrdinalIgnoreCase)) end = v;
                }

                // Some builds put the values in attributes instead
                if ((design == null || full == null) && node.Attributes != null)
                {
                    foreach (XmlAttribute a in node.Attributes)
                    {
                        if (design == null && Has(a.Name, "DesignCapacity")) design = a.Value;
                        else if (full == null && Has(a.Name, "FullChargeCapacity")) full = a.Value;
                        else if (start == null && Has(a.Name, "StartDate")) start = a.Value;
                        else if (end == null && Has(a.Name, "EndDate")) end = a.Value;
                    }
                }

                if (design == null || full == null) continue;

                double d, f;
                if (!TryNum(design, out d) || !TryNum(full, out f)) continue;
                if (d <= 0) continue;

                double pct = f / d * 100.0;
                if (pct > 100) pct = 100;

                list.Add(new BatteryHistoryPoint
                {
                    Period         = BuildPeriod(start, end),
                    DesignCapacity = d.ToString("N0") + " mWh",
                    FullCharge     = f.ToString("N0") + " mWh",
                    Health         = Math.Round(pct, 1).ToString(CultureInfo.InvariantCulture) + " %"
                });
            }

            // Newest first, capped
            list.Reverse();
            if (list.Count > MaxHistory) list.RemoveRange(MaxHistory, list.Count - MaxHistory);
            return list;
        }

        private static string BuildPeriod(string start, string end)
        {
            start = Clean(start);
            end   = Clean(end);
            if (!string.IsNullOrEmpty(start) && !string.IsNullOrEmpty(end))
                return start == end ? start : start + " - " + end;
            if (!string.IsNullOrEmpty(start)) return start;
            if (!string.IsNullOrEmpty(end)) return end;
            return "(no date)";
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            // Trim an ISO time part if present
            int t = s.IndexOf('T');
            return t > 0 ? s.Substring(0, t) : s;
        }

        private static bool Has(string name, string needle)
        {
            return name != null && name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool TryNum(string s, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim().Replace(",", "").Replace(" ", "");
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out value);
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
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Microsoft Store / UWP apps (local only):
    //   Installed list  -> Get-AppxPackage (via powershell.exe)
    //   Update status   -> Windows Update Agent COM history (Store entries)
    // The two are merged by package name to flag apps whose update failed.
    public class StoreAppsCollector
    {
        private readonly bool _isLocal;

        public StoreAppsCollector(bool isLocal) { _isLocal = isLocal; }

        private class UpdateStat
        {
            public bool Failed;
            public string Date;
        }

        public List<StoreApp> Collect()
        {
            var result = new List<StoreApp>();
            if (!_isLocal)
            {
                Logger.Log("StoreAppsCollector: skipped (network mode not supported)");
                return result;
            }

            // 1. latest update status per package, from WUA history
            var statusMap = new Dictionary<string, UpdateStat>(StringComparer.OrdinalIgnoreCase);
            try { CollectUpdateStatus(statusMap); }
            catch (Exception ex) { Logger.Log("StoreAppsCollector.status: " + ex.Message); }

            // 2. installed apps
            List<StoreApp> apps;
            try { apps = GetInstalledApps(); }
            catch (Exception ex) { Logger.LogError("StoreAppsCollector.GetInstalledApps", ex); return result; }

            // 3. merge
            foreach (var app in apps)
            {
                UpdateStat stat = MatchStatus(statusMap, app.Name);
                if (stat != null)
                {
                    app.UpdateStatus = stat.Failed ? "Failed" : "Updated";
                    app.LastUpdate   = stat.Date;
                    app.HasFailure   = stat.Failed;
                }
                else
                {
                    app.UpdateStatus = "—";
                    app.LastUpdate   = "";
                    app.HasFailure   = false;
                }
                result.Add(app);
            }

            // failures first, then alphabetical
            result.Sort(delegate(StoreApp a, StoreApp b)
            {
                if (a.HasFailure != b.HasFailure) return a.HasFailure ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            Logger.Log("StoreAppsCollector: " + result.Count + " apps");
            return result;
        }

        // ── Installed apps via Get-AppxPackage ────────────────────────────────

        private List<StoreApp> GetInstalledApps()
        {
            var list = new List<StoreApp>();

            string script =
                "$ProgressPreference='SilentlyContinue'; " +
                "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " +
                "Get-AppxPackage | Where-Object { -not $_.IsFramework } | " +
                "ForEach-Object { \"$($_.Name)|$($_.Version)|$($_.Publisher)\" }";

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

            var psi = new ProcessStartInfo
            {
                FileName               = "powershell.exe",
                Arguments              = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                UseShellExecute        = false,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
                CreateNoWindow         = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using (var proc = Process.Start(psi))
            {
                string output = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(25000))
                {
                    try { proc.Kill(); } catch { }
                    Logger.Log("StoreAppsCollector: Get-AppxPackage timed out");
                    return list;
                }

                string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    string[] parts = line.Split('|');
                    if (parts.Length < 2) continue;

                    string name = parts[0].Trim();
                    if (string.IsNullOrEmpty(name) || IsGuidLike(name)) continue;

                    list.Add(new StoreApp
                    {
                        Name      = name,
                        Version   = parts.Length > 1 ? parts[1].Trim() : "",
                        Publisher = CleanPublisher(parts.Length > 2 ? parts[2].Trim() : "")
                    });
                }
            }
            Logger.Log("StoreAppsCollector.GetInstalledApps: " + list.Count + " apps");
            return list;
        }

        // ── Update status from WUA history (STA thread, like UpdatesCollector) ─

        private void CollectUpdateStatus(Dictionary<string, UpdateStat> map)
        {
            Exception threadEx = null;
            var sta = new System.Threading.Thread(delegate()
            {
                try { WuaStoreWork(map); }
                catch (Exception ex) { threadEx = ex; }
            });
            sta.SetApartmentState(System.Threading.ApartmentState.STA);
            sta.IsBackground = true;
            sta.Start();
            sta.Join();

            if (threadEx != null)
            {
                string inner = threadEx.InnerException != null ? " | inner: " + threadEx.InnerException.Message : "";
                Logger.Log("StoreAppsCollector.WUA skipped: " + threadEx.Message + inner);
            }
        }

        private void WuaStoreWork(Dictionary<string, UpdateStat> map)
        {
            object session = null, searcher = null, hist = null;
            try
            {
                Type sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType == null) return;

                session  = Activator.CreateInstance(sessionType);
                searcher = sessionType.InvokeMember("CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null);
                Type st  = searcher.GetType();

                int total = Convert.ToInt32(st.InvokeMember("GetTotalHistoryCount", BindingFlags.InvokeMethod, null, searcher, null));
                if (total == 0) return;

                hist = st.InvokeMember("QueryHistory", BindingFlags.InvokeMethod, null, searcher, new object[] { 0, total });
                Type lt = hist.GetType();
                int count = Convert.ToInt32(lt.InvokeMember("Count", BindingFlags.GetProperty, null, hist, null));

                for (int i = 0; i < count; i++)
                {
                    object item = lt.InvokeMember("Item", BindingFlags.GetProperty, null, hist, new object[] { i });
                    try
                    {
                        Type it = item.GetType();
                        string title = "";
                        try { title = (string)it.InvokeMember("Title", BindingFlags.GetProperty, null, item, null); } catch { }
                        if (string.IsNullOrEmpty(title)) continue;
                        title = title.Trim();

                        // Store entries: 12-char product-ID prefix + '-' + package name
                        if (title.Length < 14 || title[12] != '-') continue;
                        string pkg = title.Substring(13);

                        // history is newest-first; keep only the first (latest) per package
                        if (map.ContainsKey(pkg)) continue;

                        int rc = 0;
                        try { rc = Convert.ToInt32(it.InvokeMember("ResultCode", BindingFlags.GetProperty, null, item, null)); } catch { }

                        string date = "";
                        try
                        {
                            object dt = it.InvokeMember("Date", BindingFlags.GetProperty, null, item, null);
                            if (dt is DateTime) date = ((DateTime)dt).ToString("yyyy-MM-dd");
                        }
                        catch { }

                        map[pkg] = new UpdateStat { Failed = (rc == 4 || rc == 5), Date = date };
                    }
                    finally { try { Marshal.ReleaseComObject(item); } catch { } }
                }
                Logger.Log("StoreAppsCollector.WUA: " + map.Count + " package statuses");
            }
            finally
            {
                if (hist     != null) try { Marshal.ReleaseComObject(hist);     } catch { }
                if (searcher != null) try { Marshal.ReleaseComObject(searcher); } catch { }
                if (session  != null) try { Marshal.ReleaseComObject(session);  } catch { }
            }
        }

        private UpdateStat MatchStatus(Dictionary<string, UpdateStat> map, string appName)
        {
            if (map.Count == 0 || string.IsNullOrEmpty(appName)) return null;

            UpdateStat exact;
            if (map.TryGetValue(appName, out exact)) return exact;

            // prefix match (package name may carry a trailing version segment)
            foreach (var kv in map)
                if (kv.Key.StartsWith(appName, StringComparison.OrdinalIgnoreCase) ||
                    appName.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                    return kv.Value;
            return null;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private bool IsGuidLike(string name)
        {
            // System component packages are named as bare GUIDs — skip them
            Guid g;
            return Guid.TryParse(name, out g);
        }

        private string CleanPublisher(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            // "CN=Microsoft Corporation, O=..., L=Redmond, ..." -> "Microsoft Corporation"
            string[] parts = raw.Split(',');
            foreach (string p in parts)
            {
                string t = p.Trim();
                if (t.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                    return t.Substring(3).Trim();
            }
            return raw;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    public class UpdatesCollector
    {
        private readonly ManagementScope _scope;
        private readonly string _machineName;
        private readonly bool _isLocal;

        public UpdatesCollector(ManagementScope scope, string machineName = null)
        {
            _scope       = scope;
            _machineName = machineName;
            _isLocal     = string.IsNullOrEmpty(machineName);
        }

        public List<WindowsUpdate> Collect()
        {
            var result = new List<WindowsUpdate>();
            var seenKb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_isLocal)
            {
                // Local: Windows Update Agent COM API — exact same data as Settings > Update History
                CollectFromWuaHistory(result, seenKb);
            }
            else
            {
                // Network: event log (best available remotely)
                CollectFromEventLog(result, seenKb);
            }

            // Supplement with Win32_QuickFixEngineering for any older hotfixes not in above sources
            CollectFromWmi(result, seenKb);

            result.Sort((a, b) => string.Compare(b.Date, a.Date, StringComparison.Ordinal));
            Logger.Log("UpdatesCollector: total " + result.Count);
            return result;
        }

        // ── Windows Update Agent COM API (local only) ─────────────────────────
        // Microsoft.Update.Session → IUpdateSearcher.QueryHistory()
        // Same data source as Windows Settings > Windows Update > Update History.
        // WUA COM is apartment-sensitive: it works on an STA thread but throws
        // TargetInvocationException on the MTA thread-pool thread used by Task.Run,
        // so the whole query is marshalled onto a dedicated STA thread.
        private void CollectFromWuaHistory(List<WindowsUpdate> result, HashSet<string> seenKb)
        {
            Exception threadEx = null;
            var staThread = new System.Threading.Thread(delegate()
            {
                try { WuaHistoryWork(result, seenKb); }
                catch (Exception ex) { threadEx = ex; }
            });
            staThread.SetApartmentState(System.Threading.ApartmentState.STA);
            staThread.IsBackground = true;
            staThread.Start();
            staThread.Join();

            if (threadEx != null)
            {
                string inner = threadEx.InnerException != null
                    ? " | inner: " + threadEx.InnerException.Message : "";
                Logger.Log("UpdatesCollector.WUA skipped: " + threadEx.Message + inner);
            }
        }

        private void WuaHistoryWork(List<WindowsUpdate> result, HashSet<string> seenKb)
        {
            object session  = null;
            object searcher = null;
            object histList = null;
            var seenTitle = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                Type sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType == null)
                {
                    Logger.Log("UpdatesCollector.WUA: COM class not found");
                    return;
                }

                session  = Activator.CreateInstance(sessionType);
                searcher = sessionType.InvokeMember(
                    "CreateUpdateSearcher", BindingFlags.InvokeMethod, null, session, null);

                Type searcherType = searcher.GetType();
                int totalCount = Convert.ToInt32(searcherType.InvokeMember(
                    "GetTotalHistoryCount", BindingFlags.InvokeMethod, null, searcher, null));

                if (totalCount == 0)
                {
                    Logger.Log("UpdatesCollector.WUA: 0 history entries");
                    return;
                }

                histList = searcherType.InvokeMember(
                    "QueryHistory", BindingFlags.InvokeMethod, null, searcher,
                    new object[] { 0, totalCount });

                Type listType  = histList.GetType();
                int listCount  = Convert.ToInt32(listType.InvokeMember(
                    "Count", BindingFlags.GetProperty, null, histList, null));

                int added = 0, skipped = 0;
                for (int i = 0; i < listCount; i++)
                {
                    // COM default indexer must be accessed as a property, not a method
                    object item = listType.InvokeMember(
                        "Item", BindingFlags.GetProperty, null, histList, new object[] { i });
                    try
                    {
                        Type itemType = item.GetType();

                        string title = "";
                        try { title = (string)itemType.InvokeMember("Title", BindingFlags.GetProperty, null, item, null); } catch { }
                        if (title == null) title = "";
                        title = title.Trim();

                        // Skip empty titles and Microsoft Store app updates
                        // (12-char product-ID prefix, e.g. "9PLJQ12FQ3CV-Microsoft...")
                        if (title.Length == 0 || IsStoreApp(title)) { skipped++; continue; }

                        // De-duplicate exact repeats (same update tried multiple times)
                        if (!seenTitle.Add(title.ToLowerInvariant())) { skipped++; continue; }

                        string date = "";
                        try
                        {
                            object dtObj = itemType.InvokeMember("Date", BindingFlags.GetProperty, null, item, null);
                            if (dtObj is DateTime) date = ((DateTime)dtObj).ToString("yyyy-MM-dd");
                        }
                        catch { }

                        int resultCode = 0;
                        try { resultCode = Convert.ToInt32(itemType.InvokeMember("ResultCode", BindingFlags.GetProperty, null, item, null)); } catch { }

                        // ResultCode: 2=Succeeded, 3=SucceededWithErrors, 4=Failed, 5=Aborted
                        string status;
                        switch (resultCode)
                        {
                            case 2:  status = "Installed";               break;
                            case 3:  status = "Installed (with errors)"; break;
                            case 4:  status = "Failed";                  break;
                            case 5:  status = "Aborted";                 break;
                            default: status = "Unknown";                 break;
                        }

                        string kb = ExtractKb(title);
                        if (!string.IsNullOrEmpty(kb)) seenKb.Add(kb);

                        result.Add(new WindowsUpdate
                        {
                            HotFixId    = string.IsNullOrEmpty(kb) ? "—" : kb,
                            Description = title,
                            Date        = date,
                            Status      = status
                        });
                        added++;
                    }
                    finally
                    {
                        try { Marshal.ReleaseComObject(item); } catch { }
                    }
                }
                Logger.Log("UpdatesCollector.WUA: " + added + " entries (" + skipped + " skipped, " + totalCount + " total)");
            }
            finally
            {
                if (histList  != null) try { Marshal.ReleaseComObject(histList);  } catch { }
                if (searcher  != null) try { Marshal.ReleaseComObject(searcher);  } catch { }
                if (session   != null) try { Marshal.ReleaseComObject(session);   } catch { }
            }
        }

        // Microsoft Store app updates have a 12-char product-ID prefix followed by '-'
        private bool IsStoreApp(string title)
        {
            if (title.Length < 13 || title[12] != '-') return false;
            for (int i = 0; i < 12; i++)
            {
                char c = title[i];
                bool ok = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
                if (!ok) return false;
            }
            return true;
        }

        // ── Event log (network / fallback) ────────────────────────────────────
        // Microsoft-Windows-WindowsUpdateClient/Operational
        //   Event 19 = installation successful
        //   Event 20 = installation failed
        private void CollectFromEventLog(List<WindowsUpdate> result, HashSet<string> seenKb)
        {
            try
            {
                string query = "*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient']" +
                               " and (EventID=19 or EventID=20)]]";

                EventLogSession session = _isLocal
                    ? new EventLogSession()
                    : new EventLogSession(_machineName);

                var eq = new EventLogQuery(
                    "Microsoft-Windows-WindowsUpdateClient/Operational",
                    PathType.LogName, query)
                {
                    Session          = session,
                    ReverseDirection = true
                };

                int count = 0;
                using (var reader = new EventLogReader(eq))
                {
                    EventRecord rec;
                    while ((rec = reader.ReadEvent()) != null)
                    {
                        using (rec)
                        {
                            bool failed = rec.Id == 20;
                            string date = rec.TimeCreated.HasValue
                                ? rec.TimeCreated.Value.ToString("yyyy-MM-dd") : "";
                            string name    = GetEventData(rec, 0);
                            string errCode = failed ? GetEventData(rec, 1) : "";

                            if (string.IsNullOrEmpty(name))
                            {
                                try { name = rec.FormatDescription() ?? ""; } catch { }
                                if (name.Length > 200) name = name.Substring(0, 200);
                            }

                            string kb = ExtractKb(name);
                            if (!string.IsNullOrEmpty(kb)) seenKb.Add(kb);

                            result.Add(new WindowsUpdate
                            {
                                HotFixId    = string.IsNullOrEmpty(kb) ? "—" : kb,
                                Description = name,
                                Date        = date,
                                Status      = failed
                                    ? ("Failed" + (string.IsNullOrEmpty(errCode) ? "" : " (" + errCode + ")"))
                                    : "Installed"
                            });
                            count++;
                        }
                    }
                }
                session.Dispose();
                Logger.Log("UpdatesCollector.EventLog: " + count + " entries");
            }
            catch (Exception ex)
            {
                Logger.Log("UpdatesCollector.EventLog skipped: " + ex.Message);
            }
        }

        // ── Win32_QuickFixEngineering supplement ──────────────────────────────
        private void CollectFromWmi(List<WindowsUpdate> result, HashSet<string> seenKb)
        {
            try
            {
                int added = 0;
                using (var q = new ManagementObjectSearcher(_scope,
                    new ObjectQuery("SELECT * FROM Win32_QuickFixEngineering")))
                foreach (ManagementObject obj in q.Get())
                {
                    string hotfix = GetStr(obj, "HotFixID");
                    if (string.IsNullOrEmpty(hotfix)) continue;
                    if (seenKb.Contains(hotfix)) continue;

                    result.Add(new WindowsUpdate
                    {
                        HotFixId    = hotfix,
                        Description = GetStr(obj, "Description") ?? "",
                        Date        = ParseUpdateDate(GetStr(obj, "InstalledOn")),
                        Status      = "Installed"
                    });
                    added++;
                }
                Logger.Log("UpdatesCollector.WMI supplement: " + added + " extra entries");
            }
            catch (Exception ex) { Logger.LogError("UpdatesCollector.WMI", ex); }
        }

        private string GetEventData(EventRecord rec, int index)
        {
            try
            {
                var props = rec.Properties;
                if (props != null && index < props.Count)
                {
                    object v = props[index].Value;
                    return v != null ? v.ToString() : "";
                }
            }
            catch { }
            return "";
        }

        private static string GetStr(ManagementBaseObject obj, string key)
        {
            object val = obj[key];
            return val != null ? val.ToString() : null;
        }

        private string ExtractKb(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOf("KB", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            int end = idx + 2;
            while (end < text.Length && char.IsDigit(text[end])) end++;
            if (end > idx + 2) return text.Substring(idx, end - idx);
            return "";
        }

        private string ParseUpdateDate(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string[] formats = { "M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd", "d/M/yyyy" };
            DateTime dt;
            if (DateTime.TryParseExact(raw, formats, null,
                System.Globalization.DateTimeStyles.None, out dt))
                return dt.ToString("yyyy-MM-dd");
            if (DateTime.TryParse(raw, out dt))
                return dt.ToString("yyyy-MM-dd");
            return raw;
        }
    }
}

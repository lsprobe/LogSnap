using System;
using System.IO;

namespace ITDiagnosticsTool.Helpers
{
    public static class Logger
    {
        private static string _logPath;
        private static readonly object _lock = new object();

        public static void Init(string outputFolder)
        {
            try
            {
                Directory.CreateDirectory(outputFolder);
                _logPath = Path.Combine(outputFolder, "ITDiag_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".log");
            }
            catch
            {
                _logPath = Path.Combine(Path.GetTempPath(), "ITDiag.log");
            }
            Log("=== " + BrandHelper.AppName + " " + BrandHelper.AppVersion + " session started ===");
        }

        public static void Log(string message)
        {
            try
            {
                if (string.IsNullOrEmpty(_logPath))
                    _logPath = Path.Combine(Path.GetTempPath(), "ITDiag.log");

                lock (_lock)
                {
                    File.AppendAllText(_logPath, "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + message + "\r\n");
                }
            }
            catch { }
        }

        public static void LogError(string context, Exception ex)
        {
            Log("ERROR in " + context + ": " + ex.GetType().Name + " - " + ex.Message);
            if (ex.InnerException != null)
                Log("  Inner: " + ex.InnerException.Message);
        }

        public static string GetLogPath() { return _logPath; }
    }
}

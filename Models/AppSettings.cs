namespace ITDiagnosticsTool.Models
{
    public enum CollectionMode { Network, Local }
    public enum AppLanguage { LT, EN }

    public class AppSettings
    {
        public CollectionMode Mode { get; set; }
        public string TargetIp { get; set; }
        public string Username { get; set; }
        public string Password { get; set; }
        public string OutputFolder { get; set; }
        public AppLanguage Language { get; set; }
        public int EventLogHours { get; set; }
        public int WerReportCount { get; set; }
        public int ReliabilityDays { get; set; }
        public string SelectedUserSid { get; set; }
        public string SelectedUsername { get; set; }

        public AppSettings()
        {
            Mode = CollectionMode.Network;
            TargetIp = "";
            Username = "";
            Password = "";
            OutputFolder = @"C:\ClientLogs\";
            Language = AppLanguage.EN;
            EventLogHours = 48;
            WerReportCount = 10;
            ReliabilityDays = 14;
        }
    }
}

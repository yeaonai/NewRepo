using System;

namespace BackupMaster
{
    public class AppSettings
    {
        public bool AutoStart { get; set; }
        public bool MinimizeToTray { get; set; }
        public bool AutoCheckUpdate { get; set; }
        public int LogRetentionDays { get; set; }
        public int DefaultTimeout { get; set; }
        public int BackupVersions { get; set; }
        public int LogFrequencyMinutes { get; set; }
        public string OrgName { get; set; }
    }
}

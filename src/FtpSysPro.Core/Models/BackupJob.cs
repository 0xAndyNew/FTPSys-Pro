using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FtpSysPro.Core.Models
{
    public class BackupJob
    {
        private static readonly JsonSerializerSettings ReplaceCollectionSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public BackupType BackupType { get; set; } = BackupType.Incremental;

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> SourceDirectories { get; set; } = new List<string>();

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> ExcludePatterns { get; set; } = new List<string> { "*.tmp", "~$*", "Thumbs.db", "desktop.ini" };

        public DestinationConfig Destination { get; set; } = new DestinationConfig();
        public CompressionOptions Compression { get; set; } = new CompressionOptions();
        public IntegrityOptions Integrity { get; set; } = new IntegrityOptions();

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<ScheduleDefinition> Schedules { get; set; } = new List<ScheduleDefinition>();

        public RetentionPolicy Retention { get; set; } = new RetentionPolicy();
        public NotificationOptions Notification { get; set; } = new NotificationOptions();

        public long SourceSizeBytes { get; set; }
        public int SourceFileCount { get; set; }
        public DateTime? LastRunUtc { get; set; }
        public JobExecutionStatus LastStatus { get; set; } = JobExecutionStatus.Idle;
        public string LastMessage { get; set; } = string.Empty;
        public long LastSizeBytes { get; set; }
        public int LastFileCount { get; set; }
        public DateTime? NextRunUtc { get; set; }

        /// <summary>
        /// Creates a deep copy preserving Id, Name, and runtime status fields (used for editing an existing job).
        /// </summary>
        public BackupJob DeepCopyForEdit()
        {
            var json = JsonConvert.SerializeObject(this);
            return JsonConvert.DeserializeObject<BackupJob>(json, ReplaceCollectionSettings) ?? new BackupJob();
        }

        /// <summary>
        /// Creates a duplicated job with new Job Id, new Schedule Ids, and reset execution history.
        /// </summary>
        public BackupJob Clone()
        {
            var copy = DeepCopyForEdit();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = Name + " - Copy";
            copy.LastRunUtc = null;
            copy.LastStatus = JobExecutionStatus.Idle;
            copy.LastMessage = string.Empty;
            copy.LastSizeBytes = 0;
            copy.LastFileCount = 0;
            copy.NextRunUtc = null;
            if (copy.Schedules != null)
            {
                foreach (var s in copy.Schedules)
                {
                    s.Id = Guid.NewGuid().ToString("N");
                }
            }
            return copy;
        }
    }

    public class DestinationConfig
    {
        public DestinationType Type { get; set; } = DestinationType.LocalOrUnc;

        // Local / UNC
        public string LocalPath { get; set; } = string.Empty;
        public string UncUsername { get; set; } = string.Empty;
        public string UncPasswordProtected { get; set; } = string.Empty;

        // FTP / FTPS
        public string FtpHost { get; set; } = string.Empty;
        public int FtpPort { get; set; } = 21;
        public string FtpUsername { get; set; } = string.Empty;
        public string FtpPasswordProtected { get; set; } = string.Empty;
        public string FtpRemotePath { get; set; } = "/";
        public FtpEncryptionMode FtpEncryption { get; set; } = FtpEncryptionMode.None;
        public bool FtpPassiveMode { get; set; } = true;
        public bool FtpValidateCertificate { get; set; } = true;

        // SFTP
        public string SftpHost { get; set; } = string.Empty;
        public int SftpPort { get; set; } = 22;
        public string SftpUsername { get; set; } = string.Empty;
        public string SftpPasswordProtected { get; set; } = string.Empty;
        public string SftpPrivateKeyPath { get; set; } = string.Empty;
        public string SftpPrivateKeyPassphraseProtected { get; set; } = string.Empty;
        public string SftpRemotePath { get; set; } = "/";
        public string SftpTrustedFingerprint { get; set; } = string.Empty;
    }

    public class CompressionOptions
    {
        public bool Enabled { get; set; } = false; // Tùy chọn: false = đẩy nguyên thư mục sang; true = nén file .zip
        public CompressionLevel Level { get; set; } = CompressionLevel.Normal;
        public bool EncryptWithPassword { get; set; } = false;
        public string PasswordProtected { get; set; } = string.Empty;
    }

    public class IntegrityOptions
    {
        public bool EnableVss { get; set; } = true;
        public bool CheckFreeDiskSpace { get; set; } = true;
        public bool VerifySha256Checksum { get; set; } = true;
        public int NetworkRetryCount { get; set; } = 3;
    }

    public class ScheduleDefinition
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public BackupType BackupType { get; set; } = BackupType.Incremental;
        public ScheduleIntervalType IntervalType { get; set; } = ScheduleIntervalType.Daily;

        // Local time: "HH:mm" (e.g. "02:00")
        public string TimeOfDay { get; set; } = "02:00";

        // Weekly: Days of week (0=Sunday, 6=Saturday)
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<int> DaysOfWeek { get; set; } = new List<int> { 1, 2, 3, 4, 5 };

        // Monthly: Day of month (1-31)
        public int DayOfMonth { get; set; } = 1;

        // RepeatEvery: minutes
        public int RepeatIntervalMinutes { get; set; } = 60;
        public string RepeatStartTime { get; set; } = "08:00";
        public string RepeatEndTime { get; set; } = "18:00";

        // One-time run
        public DateTime? RunOnceLocalTime { get; set; }

        public bool MissedRunCatchUp { get; set; } = true;
    }

    public class RetentionPolicy
    {
        public RetentionType Type { get; set; } = RetentionType.KeepFullCount;
        public int KeepFullCount { get; set; } = 5;
        public int KeepDays { get; set; } = 30;
        public bool AutoFullAfterIncrementals { get; set; } = false;
        public int FullBackupEveryNIncrementals { get; set; } = 6;
    }

    public class NotificationOptions
    {
        public bool Enabled { get; set; } = false;
        public NotificationCondition Condition { get; set; } = NotificationCondition.Always;

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> Recipients { get; set; } = new List<string>();

        public string CustomSubjectPrefix { get; set; } = "[FtpSysPro]";
    }
}

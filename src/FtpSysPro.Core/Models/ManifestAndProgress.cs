using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace FtpSysPro.Core.Models
{
    public class BackupRunResult
    {
        public string RunId { get; set; } = Guid.NewGuid().ToString("N");
        public string JobId { get; set; } = string.Empty;
        public string JobName { get; set; } = string.Empty;
        public BackupType BackupType { get; set; }
        public DateTime StartTimeUtc { get; set; }
        public DateTime EndTimeUtc { get; set; }
        public JobExecutionStatus Status { get; set; }
        public string Message { get; set; } = string.Empty;

        public int ScannedFiles { get; set; }
        public long ScannedBytes { get; set; }
        public int BackedUpFiles { get; set; }
        public long BackedUpBytes { get; set; }
        public int DeletedFiles { get; set; }

        private int _warningCount;
        private int _errorCount;

        public int WarningCount
        {
            get => Math.Max(_warningCount, Warnings?.Count ?? 0);
            set => _warningCount = value;
        }

        public int ErrorCount
        {
            get => Math.Max(_errorCount, Errors?.Count ?? 0);
            set => _errorCount = value;
        }

        public string BackupSetName { get; set; } = string.Empty;
        public string ManifestPathOnDestination { get; set; } = string.Empty;

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> Warnings { get; set; } = new List<string>();

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> Errors { get; set; } = new List<string>();

        [JsonIgnore]
        public TimeSpan Duration => EndTimeUtc > StartTimeUtc ? EndTimeUtc - StartTimeUtc : TimeSpan.Zero;
    }

    public class BackupSetManifest
    {
        internal bool HasStoredFileCatalog { get; set; }
        public int ManifestVersion { get; set; } = 2;
        public string BackupSetId { get; set; } = string.Empty;
        public string JobId { get; set; } = string.Empty;
        public string JobName { get; set; } = string.Empty;
        public BackupType BackupType { get; set; }
        public DateTime CreatedUtc { get; set; }
        public string BaseFullBackupSetId { get; set; } = string.Empty;
        public string PreviousBackupSetId { get; set; } = string.Empty;

        public bool IsCompressed { get; set; }
        public string ArchiveFileName { get; set; } = string.Empty;
        public bool IsEncrypted { get; set; }
        public string RelativeLocation { get; set; } = string.Empty;

        /// <summary>
        /// Files actually stored in THIS backup set (delta for Incremental, all files for Full).
        /// </summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<ManifestFileEntry> Files { get; set; } = new List<ManifestFileEntry>();

        /// <summary>
        /// Cumulative snapshot of all existing files at the time of this backup set.
        /// Used by ChangeDetector on subsequent Incremental runs so unchanged files are not re-backed up.
        /// </summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<ManifestFileEntry> SnapshotFiles { get; set; } = new List<ManifestFileEntry>();

        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<string> DeletedRelativePaths { get; set; } = new List<string>();

        public long TotalSizeBytes { get; set; }
        public int FileCount { get; set; }
    }

    public class ManifestFileEntry
    {
        public string SourceRoot { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTime LastWriteTimeUtc { get; set; }
        public string StoredRelativePath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
    }

    public class SubFolderStats
    {
        public string RelativePath { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public int FileCount { get; set; }

        public string FormatBytes()
        {
            return FormatSizeBytes(SizeBytes);
        }

        public static string FormatSizeBytes(long bytes)
        {
            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            double dbl = Math.Max(0, bytes);
            while (dbl >= 1024 && i < suffixes.Length - 1)
            {
                dbl /= 1024;
                i++;
            }
            return $"{dbl:0.##} {suffixes[i]}";
        }

        public string GetSizeDisplay(bool isVi = true)
        {
            if (SizeBytes <= 0 && FileCount <= 0) return "-";
            return $"{FormatBytes()} ({FileCount:N0} {(isVi ? "tệp" : "files")})";
        }
    }

    public class JobProgressInfo
    {
        public string JobId { get; set; } = string.Empty;
        public string JobName { get; set; } = string.Empty;
        public BackupType BackupType { get; set; }
        public string CurrentPhase { get; set; } = string.Empty; // Queued, Scanning, Compressing, Uploading, Finalizing
        public string CurrentFile { get; set; } = string.Empty;
        public int ProcessedFiles { get; set; }
        public int TotalFiles { get; set; }
        public long ProcessedBytes { get; set; }
        public long TotalBytes { get; set; }
        public double PercentComplete { get; set; }
        public double TransferSpeedBytesPerSec { get; set; }
        public TimeSpan Elapsed { get; set; }
        public TimeSpan? EstimatedRemaining { get; set; }

        public JobProgressInfo Clone()
        {
            return (JobProgressInfo)MemberwiseClone();
        }
    }
}

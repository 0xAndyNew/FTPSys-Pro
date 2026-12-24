using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class ProductionSafetyTests : IDisposable
    {
        private readonly string _tempRoot;

        public ProductionSafetyTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FtpSysPro_Safety_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                    Directory.Delete(_tempRoot, true);
            }
            catch { }
        }

        [Fact]
        public async Task BackupEngine_OfflineSourceDirectory_FailsAndPreservesExistingFullBackups()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg");
            var srcDir = Path.Combine(_tempRoot, "src");
            var dstDir = Path.Combine(_tempRoot, "dst");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(Path.Combine(srcDir, "important.txt"), "production-data");

            var store = new ConfigStore(cfgDir);
            var engine = new BackupEngine(store);
            var job = new BackupJob
            {
                Id = "offline-src-job",
                Name = "OfflineSrcJob",
                BackupType = BackupType.Incremental,
                SourceDirectories = new List<string> { srcDir },
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir },
                Compression = new CompressionOptions { Enabled = false },
                Integrity = new IntegrityOptions { EnableVss = false, VerifySha256Checksum = true },
                Retention = new RetentionPolicy { Type = RetentionType.KeepFullCount, KeepFullCount = 1 }
            };

            // Run 1: Healthy Full backup
            var r1 = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, r1.Status);
            var fullSetDir = Path.Combine(dstDir, "OfflineSrcJob", r1.BackupSetName);
            Assert.True(Directory.Exists(fullSetDir));

            // Simulate USB / UNC source going offline
            Directory.Delete(srcDir, true);

            // Run 2: Must FAIL immediately, NOT publish empty backup, NOT prune healthy Full backup
            var r2 = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Failed, r2.Status);
            Assert.True(Directory.Exists(fullSetDir), "Healthy Full backup must NOT be deleted when source is offline.");

            var manifests = store.LoadLocalManifests(job.Id);
            Assert.Single(manifests);
            Assert.Equal(r1.BackupSetName, manifests[0].BackupSetId);
        }

        [Fact]
        public async Task BackupEngine_CompressedBackup_RemovesLockedSkippedFileFromManifestAndSnapshot()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-zip");
            var srcDir = Path.Combine(_tempRoot, "src-zip");
            var dstDir = Path.Combine(_tempRoot, "dst-zip");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);

            var okFile = Path.Combine(srcDir, "ok.txt");
            var lockedFile = Path.Combine(srcDir, "locked.db");
            File.WriteAllText(okFile, "ok-content");
            File.WriteAllText(lockedFile, "locked-content");

            var store = new ConfigStore(cfgDir);
            var engine = new BackupEngine(store);
            var job = new BackupJob
            {
                Id = "zip-locked-job",
                Name = "ZipLockedJob",
                BackupType = BackupType.Incremental,
                SourceDirectories = new List<string> { srcDir },
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir },
                Compression = new CompressionOptions { Enabled = true, Level = CompressionLevel.Normal },
                Integrity = new IntegrityOptions { EnableVss = false, VerifySha256Checksum = true },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };

            // Lock locked.db exclusively so ZipArchiveHelper cannot open it
            using (var exclusiveLock = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var r1 = await engine.ExecuteBackupAsync(job, BackupType.Full);
                Assert.Equal(JobExecutionStatus.Warning, r1.Status);
                Assert.Equal(1, r1.BackedUpFiles);

                var m1 = store.LoadLatestLocalManifest(job.Id);
                Assert.NotNull(m1);
                Assert.Single(m1.Files);
                Assert.Equal("src-zip/ok.txt", m1.Files[0].RelativePath.Replace('\\', '/'));
                Assert.DoesNotContain(m1.SnapshotFiles, f => f.RelativePath.Replace('\\', '/').Equals("src-zip/locked.db", StringComparison.OrdinalIgnoreCase));
            }

            // Once unlocked, next Incremental MUST detect and back up locked.db!
            var r2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, r2.Status);
            Assert.Equal(BackupType.Incremental, r2.BackupType);
            Assert.Equal(1, r2.BackedUpFiles);

            var m2 = store.LoadLatestLocalManifest(job.Id);
            Assert.Contains(m2.Files, f => f.RelativePath.Replace('\\', '/').Equals("src-zip/locked.db", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public async Task BackupEngine_MissingIntermediateIncrementalOnDestination_ConvertsToFull()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-chain");
            var srcDir = Path.Combine(_tempRoot, "src-chain");
            var dstDir = Path.Combine(_tempRoot, "dst-chain");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);

            File.WriteAllText(Path.Combine(srcDir, "a.txt"), "v1");

            var store = new ConfigStore(cfgDir);
            var engine = new BackupEngine(store);
            var job = new BackupJob
            {
                Id = "chain-check-job",
                Name = "ChainCheckJob",
                BackupType = BackupType.Incremental,
                SourceDirectories = new List<string> { srcDir },
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir },
                Compression = new CompressionOptions { Enabled = false },
                Integrity = new IntegrityOptions { EnableVss = false, VerifySha256Checksum = false },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };

            var rFull = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(BackupType.Full, rFull.BackupType);

            File.WriteAllText(Path.Combine(srcDir, "b.txt"), "v1");
            var rIncr1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, rIncr1.BackupType);

            // Delete Incr1 directly on destination while keeping Full intact
            Directory.Delete(Path.Combine(dstDir, "ChainCheckJob", rIncr1.BackupSetName), true);

            // Next Incremental must detect missing PreviousBackupSetId and auto-convert to Full!
            File.WriteAllText(Path.Combine(srcDir, "c.txt"), "v1");
            var rNext = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Warning, rNext.Status);
            Assert.Equal(BackupType.Full, rNext.BackupType);
            Assert.Equal(3, rNext.BackedUpFiles);
        }

        [Fact]
        public void ConfigStore_CorruptedConfigWithoutBackup_ThrowsInsteadOfReturningEmptyConfig()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-corrupt");
            var store = new ConfigStore(cfgDir);
            var cfg = new AppConfig();
            cfg.Jobs.Add(new BackupJob { Id = "j1", Name = "CriticalJob" });
            store.SaveConfig(cfg);

            // Corrupt primary config and remove backup
            var cfgPath = Path.Combine(cfgDir, "config.json");
            var bakPath = cfgPath + ".bak";
            if (File.Exists(bakPath)) File.Delete(bakPath);
            File.WriteAllText(cfgPath, "{ broken json !!!");

            Assert.Throws<InvalidDataException>(() => store.LoadConfig());
            Assert.Throws<InvalidDataException>(() => store.UpdateConfig(c => c.Jobs.Add(new BackupJob { Name = "Other" })));
        }

        [Fact]
        public async Task RestoreEngine_BlocksSystemDirectoryTarget()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-sys");
            var dstDir = Path.Combine(_tempRoot, "dst-sys");
            Directory.CreateDirectory(dstDir);

            var store = new ConfigStore(cfgDir);
            var restoreEngine = new RestoreEngine(store);
            var destCfg = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir };
            var windowsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "TempTestRestore");

            var res = await restoreEngine.RestoreFromDestinationToPointInTimeAsync(
                destCfg,
                "",
                "AnySet_20260101_000000_FULL",
                new RestoreOptions { TargetDirectory = windowsDir, OverwriteExisting = true });

            Assert.False(res.Success);
            Assert.NotEmpty(res.Errors);
        }

        [Fact]
        public async Task RetentionManager_DeletesIncrementalsBeforeBaseFull_AndHandlesSameSecondNumericSequence()
        {
            var dstDir = Path.Combine(_tempRoot, "dst-ret");
            var jobDir = Path.Combine(dstDir, "RetJob");
            Directory.CreateDirectory(jobDir);

            // Two Full backups created in the same second: _FULL (seq 1) and _2_FULL (seq 2), plus an Incremental on seq 1
            var full1Dir = Path.Combine(jobDir, "RetJob_20260101_120000_FULL");
            var incr1Dir = Path.Combine(jobDir, "RetJob_20260101_120001_INCR");
            var full2Dir = Path.Combine(jobDir, "RetJob_20260101_120000_2_FULL");
            Directory.CreateDirectory(full1Dir);
            Directory.CreateDirectory(incr1Dir);
            Directory.CreateDirectory(full2Dir);

            var store = new ConfigStore(Path.Combine(_tempRoot, "cfg-ret"));
            var t = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            store.SaveLocalManifest(new BackupSetManifest
            {
                BackupSetId = "RetJob_20260101_120000_FULL",
                JobId = "ret-job",
                JobName = "RetJob",
                BackupType = BackupType.Full,
                BaseFullBackupSetId = "RetJob_20260101_120000_FULL",
                CreatedUtc = t
            });
            store.SaveLocalManifest(new BackupSetManifest
            {
                BackupSetId = "RetJob_20260101_120001_INCR",
                JobId = "ret-job",
                JobName = "RetJob",
                BackupType = BackupType.Incremental,
                BaseFullBackupSetId = "RetJob_20260101_120000_FULL",
                CreatedUtc = t.AddSeconds(1)
            });
            store.SaveLocalManifest(new BackupSetManifest
            {
                BackupSetId = "RetJob_20260101_120000_2_FULL",
                JobId = "ret-job",
                JobName = "RetJob",
                BackupType = BackupType.Full,
                BaseFullBackupSetId = "RetJob_20260101_120000_2_FULL",
                CreatedUtc = t
            });

            var deletedOrder = new List<string>();
            using (var inner = new LocalDestination(dstDir))
            using (var tracking = new TrackingDeleteDestination(inner, deletedOrder))
            {
                var mgr = new RetentionManager(tracking, store, "ret-job");
                int deleted = await mgr.ApplyRetentionAsync("RetJob", new RetentionPolicy
                {
                    Type = RetentionType.KeepFullCount,
                    KeepFullCount = 1
                });

                Assert.Equal(2, deleted);
                // Incremental MUST be deleted BEFORE its Base Full!
                Assert.Equal(2, deletedOrder.Count);
                Assert.EndsWith("RetJob_20260101_120001_INCR", deletedOrder[0], StringComparison.OrdinalIgnoreCase);
                Assert.EndsWith("RetJob_20260101_120000_FULL", deletedOrder[1], StringComparison.OrdinalIgnoreCase);
                // Newer _2_FULL MUST be preserved!
                Assert.True(Directory.Exists(full2Dir));
                Assert.False(Directory.Exists(full1Dir));
                Assert.False(Directory.Exists(incr1Dir));
            }
        }

        [Fact]
        public void DestinationPaths_BlockCrlfAndTraversal_AndAllowLeadingSlashInLocal()
        {
            var baseDir = Path.Combine(_tempRoot, "dest-paths");
            Directory.CreateDirectory(baseDir);

            using (var local = new LocalDestination(baseDir))
            {
                var leadingSlash = local.ResolvePath("/SubJob/data.zip");
                Assert.StartsWith(baseDir, leadingSlash, StringComparison.OrdinalIgnoreCase);
                Assert.Throws<UnauthorizedAccessException>(() => local.ResolvePath("/../escape.zip"));
            }

            var ftpCfg = new DestinationConfig { Type = DestinationType.Ftp, FtpHost = "127.0.0.1", FtpRemotePath = "/backups" };
            using (var ftp = new FtpDestination(ftpCfg, "pass"))
            {
                Assert.Throws<ArgumentException>(() => ftp.ResolveRemotePath("job\r\nDELE evil"));
            }

            var sftpCfg = new DestinationConfig { Type = DestinationType.Sftp, SftpHost = "127.0.0.1", SftpUsername = "u", SftpRemotePath = "/../etc" };
            using (var sftp = new SftpDestination(sftpCfg, "pass", null))
            {
                Assert.Throws<UnauthorizedAccessException>(() => sftp.ResolveRemotePath("file.zip"));
            }
        }

        [Fact]
        public void FileScanner_DeduplicatesDuplicateSourceDirectories()
        {
            var srcDir = Path.Combine(_tempRoot, "dup-src");
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(Path.Combine(srcDir, "one.txt"), "hello");

            var scan = FileScanner.Scan(new[] { srcDir, srcDir + "\\", srcDir.ToUpperInvariant() }, null);
            Assert.Single(scan.Files);
        }

        [Fact]
        public void ConfigStore_SaveHistoryRecord_PrunesBeyondKeepHistoryRecordsLimit()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-hist-cap");
            var store = new ConfigStore(cfgDir);
            var cfg = new AppConfig { Settings = new AppSettings { KeepHistoryRecords = 20 } };
            store.SaveConfig(cfg);

            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < 25; i++)
            {
                store.SaveHistoryRecord(new BackupRunResult
                {
                    JobId = "cap-job",
                    JobName = "CapJob",
                    RunId = $"run-{i:D2}",
                    StartTimeUtc = start.AddMinutes(i),
                    EndTimeUtc = start.AddMinutes(i).AddSeconds(5),
                    Status = JobExecutionStatus.Success
                });
            }

            var loaded = store.LoadHistoryRecords("cap-job", 100);
            Assert.Equal(20, loaded.Count);
        }

        [Fact]
        public async Task LargeManifest_StreamingSummaryAndListBackupSets_StayCompactForIpc()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-big-ipc");
            var dstDir = Path.Combine(_tempRoot, "dst-big-ipc");
            var jobDir = Path.Combine(dstDir, "MailServerJob");
            var setId = "MailServerJob_20261224_090127_FULL";
            Directory.CreateDirectory(Path.Combine(jobDir, setId));

            var store = new ConfigStore(cfgDir);
            var bigManifest = new BackupSetManifest
            {
                BackupSetId = setId,
                JobId = "mail-job-big",
                JobName = "MailServerJob",
                BackupType = BackupType.Full,
                BaseFullBackupSetId = setId,
                CreatedUtc = new DateTime(2026, 12, 24, 2, 1, 27, DateTimeKind.Utc),
                FileCount = 60000,
                TotalSizeBytes = 184244595632L,
                IsCompressed = false,
                IsEncrypted = false
            };

            // Populate 60,000 file entries (enough to blow past 8 MB raw JSON!)
            for (int i = 0; i < 60000; i++)
            {
                var entry = new ManifestFileEntry
                {
                    SourceRoot = @"D:\MDaemon",
                    RelativePath = $@"Users\domain.com\user{i % 500}\INBOX.IMAP\folder_{i % 20}\msg_{i:D6}.msg",
                    SizeBytes = 3072,
                    LastWriteTimeUtc = bigManifest.CreatedUtc,
                    StoredRelativePath = $@"Users\domain.com\user{i % 500}\INBOX.IMAP\folder_{i % 20}\msg_{i:D6}.msg",
                    Sha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
                };
                bigManifest.Files.Add(entry);
                bigManifest.SnapshotFiles.Add(entry);
            }

            store.SaveLocalManifest(bigManifest);

            // Verify raw manifest JSON on disk actually exceeds 8 MB
            var manifestPath = Path.Combine(cfgDir, "catalog", "mail-job-big", setId + ".manifest.json");
            Assert.True(new FileInfo(manifestPath).Length > FtpSysPro.Core.Ipc.IpcConstants.MaxMessageChars);

            // 1. Streaming summary reader must preserve metadata and skip Files/SnapshotFiles
            var summaries = store.LoadLocalManifestSummaries("mail-job-big");
            var summary = Assert.Single(summaries);
            Assert.Equal(setId, summary.BackupSetId);
            Assert.Equal(60000, summary.FileCount);
            Assert.Equal(184244595632L, summary.TotalSizeBytes);
            Assert.Equal(BackupType.Full, summary.BackupType);
            Assert.Empty(summary.Files);
            Assert.Empty(summary.SnapshotFiles);

            // 2. RestoreEngine.ListAvailableBackupSetsAsync must return compact IPC-safe summaries (< 2 KB)
            var job = new BackupJob
            {
                Id = "mail-job-big",
                Name = "MailServerJob",
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir }
            };
            var restoreEngine = new RestoreEngine(store);
            var listed = await restoreEngine.ListAvailableBackupSetsAsync(job);
            var item = Assert.Single(listed);
            Assert.Equal(60000, item.FileCount);
            Assert.Equal(184244595632L, item.TotalSizeBytes);
            Assert.Empty(item.Files);
            Assert.Empty(item.SnapshotFiles);

            var ipcJson = Newtonsoft.Json.JsonConvert.SerializeObject(listed);
            Assert.True(ipcJson.Length < 2048, $"Expected compact IPC payload (<2 KB), got {ipcJson.Length} chars");

            // 3. BackupRunResult.ToIpcSummary must cap huge warning lists while keeping true WarningCount
            var hugeRun = new BackupRunResult { JobId = "mail-job-big", WarningCount = 5000 };
            for (int i = 0; i < 5000; i++)
                hugeRun.Warnings.Add($"Warning #{i}: sample long message for file path");
            var compactRun = hugeRun.ToIpcSummary(maxDetailEntries: 50);
            Assert.Equal(5000, compactRun.WarningCount);
            Assert.Equal(51, compactRun.Warnings.Count);
        }

        [Fact]
        public async Task BackupEngine_UsesCompactServerLocalBackupSetName_AndRestoresAlongsideLegacySets()
        {
            var cfgDir = Path.Combine(_tempRoot, "cfg-local-name");
            var srcDir = Path.Combine(_tempRoot, "src-local-name");
            var dstDir = Path.Combine(_tempRoot, "dst-local-name");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(dstDir);
            File.WriteAllText(Path.Combine(srcDir, "mail.eml"), "hello-server-time");

            var store = new ConfigStore(cfgDir);
            var engine = new BackupEngine(store);
            var job = new BackupJob
            {
                Id = "server-time-job",
                Name = "Backup Mail 92.246,246,82.163",
                BackupType = BackupType.Incremental,
                SourceDirectories = new List<string> { srcDir },
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir },
                Compression = new CompressionOptions { Enabled = false },
                Integrity = new IntegrityOptions { EnableVss = false, VerifySha256Checksum = true },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };

            var beforeLocal = DateTime.Now.AddSeconds(-2);
            var res = await engine.ExecuteBackupAsync(job, BackupType.Full);
            var afterLocal = DateTime.Now.AddSeconds(2);

            Assert.Equal(JobExecutionStatus.Success, res.Status);
            // Must NOT repeat the long job name prefix; must match yyyyMMdd_HHmmss_FULL in server local time
            Assert.DoesNotContain("Backup Mail", res.BackupSetName, StringComparison.OrdinalIgnoreCase);
            Assert.Matches(@"^\d{8}_\d{6}_FULL$", res.BackupSetName);

            var parsedLocal = DateTime.ParseExact(
                res.BackupSetName.Substring(0, 15),
                "yyyyMMdd_HHmmss",
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(parsedLocal >= beforeLocal && parsedLocal <= afterLocal,
                $"Expected server-local timestamp between {beforeLocal:HH:mm:ss} and {afterLocal:HH:mm:ss}, got {parsedLocal:HH:mm:ss}");

            // Verify source folder name (src-local-name) is preserved inside the backup set and on restore!
            var jobFolder = Path.Combine(dstDir, ConfigStore.Sanitize(job.Name));
            Assert.True(File.Exists(Path.Combine(jobFolder, res.BackupSetName, "src-local-name", "mail.eml")));

            // Add a legacy prefixed backup set alongside the new compact set in the same job folder
            var legacyDir = Path.Combine(jobFolder, "Backup Mail 92.246,246,82.163_20261220_140000_FULL");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "old.eml"), "legacy-content");

            // Detached restore discovery (no local catalog) must find BOTH new & legacy sets and infer JobName from parent folder
            var restoreEngine = new RestoreEngine(new ConfigStore(Path.Combine(_tempRoot, "cfg-fresh")));
            var destCfg = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = dstDir };
            var sets = await restoreEngine.ListAvailableBackupSetsFromDestinationAsync(destCfg, "");

            Assert.Equal(2, sets.Count);
            var newSet = Assert.Single(sets, s => s.BackupSetId == res.BackupSetName);
            Assert.Equal(ConfigStore.Sanitize(job.Name), newSet.JobName);
            Assert.Contains(sets, s => s.BackupSetId == "Backup Mail 92.246,246,82.163_20261220_140000_FULL");

            // Verify restoring the new compact set preserves the source folder name cleanly
            var restoreTarget = Path.Combine(_tempRoot, "restored-local-name");
            var restoreRes = await restoreEngine.RestoreFromDestinationToPointInTimeAsync(
                destCfg, "", res.BackupSetName, new RestoreOptions { TargetDirectory = restoreTarget, OverwriteExisting = true });
            Assert.True(restoreRes.Success, restoreRes.Message);
            Assert.Equal("hello-server-time", File.ReadAllText(Path.Combine(restoreTarget, "src-local-name", "mail.eml")));
        }

        private sealed class TrackingDeleteDestination : IDestination
        {
            private readonly IDestination _inner;
            private readonly List<string> _deletedPaths;

            public TrackingDeleteDestination(IDestination inner, List<string> deletedPaths)
            {
                _inner = inner;
                _deletedPaths = deletedPaths;
            }

            public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) => _inner.TestConnectionAsync(cancellationToken);
            public Task EnsureDirectoryAsync(string remotePath, CancellationToken cancellationToken = default) => _inner.EnsureDirectoryAsync(remotePath, cancellationToken);
            public Task UploadFileAsync(string localFilePath, string remoteFilePath, IProgress<long> progress = null, CancellationToken cancellationToken = default) => _inner.UploadFileAsync(localFilePath, remoteFilePath, progress, cancellationToken);
            public Task UploadStreamAsync(Stream sourceStream, string remoteFilePath, IProgress<long> progress = null, CancellationToken cancellationToken = default) => _inner.UploadStreamAsync(sourceStream, remoteFilePath, progress, cancellationToken);
            public Task DownloadFileAsync(string remoteFilePath, string localFilePath, IProgress<long> progress = null, CancellationToken cancellationToken = default) => _inner.DownloadFileAsync(remoteFilePath, localFilePath, progress, cancellationToken);
            public Task<Stream> OpenReadStreamAsync(string remoteFilePath, CancellationToken cancellationToken = default) => _inner.OpenReadStreamAsync(remoteFilePath, cancellationToken);
            public Task<List<RemoteFileInfo>> ListAsync(string remotePath, CancellationToken cancellationToken = default) => _inner.ListAsync(remotePath, cancellationToken);
            public Task RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => _inner.RenameAsync(oldPath, newPath, cancellationToken);
            public Task<bool> FileExistsAsync(string remoteFilePath, CancellationToken cancellationToken = default) => _inner.FileExistsAsync(remoteFilePath, cancellationToken);
            public Task<bool> DirectoryExistsAsync(string remotePath, CancellationToken cancellationToken = default) => _inner.DirectoryExistsAsync(remotePath, cancellationToken);
            public void Dispose() { }

            public Task DeleteFileAsync(string remoteFilePath, CancellationToken cancellationToken = default)
            {
                _deletedPaths.Add(remoteFilePath);
                return _inner.DeleteFileAsync(remoteFilePath, cancellationToken);
            }

            public Task DeleteDirectoryAsync(string remotePath, bool recursive, CancellationToken cancellationToken = default)
            {
                _deletedPaths.Add(remotePath);
                return _inner.DeleteDirectoryAsync(remotePath, recursive, cancellationToken);
            }
        }
    }
}

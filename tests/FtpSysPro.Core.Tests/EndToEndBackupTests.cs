using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class EndToEndBackupTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _sourceDir;
        private readonly string _destDir;
        private readonly string _restoreDir;
        private readonly ConfigStore _configStore;

        public EndToEndBackupTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FtpSysPro_E2E_" + Guid.NewGuid().ToString("N"));
            _sourceDir = Path.Combine(_tempRoot, "source");
            _destDir = Path.Combine(_tempRoot, "destination");
            _restoreDir = Path.Combine(_tempRoot, "restore");

            Directory.CreateDirectory(_sourceDir);
            Directory.CreateDirectory(_destDir);
            Directory.CreateDirectory(_restoreDir);

            _configStore = new ConfigStore(Path.Combine(_tempRoot, "appdata"));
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
        public async Task FullThenIncrementalBackup_ThenRestore_RestoresAllCorrectly()
        {
            // Prepare initial source files
            var f1 = Path.Combine(_sourceDir, "doc1.txt");
            var f2 = Path.Combine(_sourceDir, "sub", "doc2.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(f2));

            File.WriteAllText(f1, "Version 1 of Doc 1");
            File.WriteAllText(f2, "Content of Doc 2");

            var job = new BackupJob
            {
                Name = "E2EJob",
                SourceDirectories = { _sourceDir },
                Destination = new DestinationConfig
                {
                    Type = DestinationType.LocalOrUnc,
                    LocalPath = _destDir
                },
                Compression = new CompressionOptions
                {
                    Enabled = true,
                    Level = CompressionLevel.Normal
                },
                Integrity = new IntegrityOptions
                {
                    EnableVss = false
                }
            };

            var engine = new BackupEngine(_configStore);

            // 1. Run FULL backup
            var fullResult = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, fullResult.Status);
            Assert.Equal(2, fullResult.BackedUpFiles);

            // 2. Modify doc1, add doc3 (advance LastWriteTimeUtc deterministically without touching doc2)
            var baseUtc = DateTime.UtcNow;
            File.WriteAllText(f1, "Version 2 of Doc 1 (Modified)");
            File.SetLastWriteTimeUtc(f1, baseUtc.AddSeconds(5));
            var f3 = Path.Combine(_sourceDir, "doc3.txt");
            File.WriteAllText(f3, "Brand new Doc 3");
            File.SetLastWriteTimeUtc(f3, baseUtc.AddSeconds(5));

            // 3. Run INCREMENTAL #1 backup
            var incrResult = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incrResult.Status);
            Assert.Equal(2, incrResult.BackedUpFiles); // doc1 modified + doc3 added

            // 3b. Add only doc4 and run INCREMENTAL #2 — unchanged doc2/doc1/doc3 MUST NOT be re-backed up!
            var f4 = Path.Combine(_sourceDir, "doc4.txt");
            File.WriteAllText(f4, "Brand new Doc 4 in Incr #2");
            File.SetLastWriteTimeUtc(f4, baseUtc.AddSeconds(15));

            var incr2Result = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incr2Result.Status);
            Assert.Equal(1, incr2Result.BackedUpFiles); // ONLY doc4! Proves cumulative SnapshotFiles works!

            // 4. Restore to latest point in time (Incr #2)
            var restoreEngine = new RestoreEngine(_configStore);
            var sets = await restoreEngine.ListAvailableBackupSetsAsync(job);
            Assert.Equal(3, sets.Count);

            var restoreResult = await restoreEngine.RestoreToPointInTimeAsync(
                job,
                sets[0].BackupSetId, // latest (incremental #2)
                new RestoreOptions { TargetDirectory = _restoreDir });

            Assert.True(restoreResult.Success, restoreResult.Message);
            Assert.True(restoreResult.RestoredFiles >= 4);
            Assert.True(restoreResult.RestoredBytes > 0);

            // Verify restored files across Full + Incr #1 + Incr #2 (preserving source folder name)
            var srcName = Path.GetFileName(_sourceDir);
            var restoredF1 = Path.Combine(_restoreDir, srcName, "doc1.txt");
            var restoredF2 = Path.Combine(_restoreDir, srcName, "sub", "doc2.txt");
            var restoredF3 = Path.Combine(_restoreDir, srcName, "doc3.txt");
            var restoredF4 = Path.Combine(_restoreDir, srcName, "doc4.txt");

            Assert.True(File.Exists(restoredF1));
            Assert.True(File.Exists(restoredF2));
            Assert.True(File.Exists(restoredF3));
            Assert.True(File.Exists(restoredF4));

            Assert.Equal("Version 2 of Doc 1 (Modified)", File.ReadAllText(restoredF1));
            Assert.Equal("Content of Doc 2", File.ReadAllText(restoredF2));
            Assert.Equal("Brand new Doc 3", File.ReadAllText(restoredF3));
            Assert.Equal("Brand new Doc 4 in Incr #2", File.ReadAllText(restoredF4));
        }

        [Fact]
        public async Task CancelledFolderBackupAfterAnUpload_PreservesOnlyCompleteRestorePoints()
        {
            File.WriteAllText(Path.Combine(_sourceDir, "a.txt"), "first file");
            File.WriteAllText(Path.Combine(_sourceDir, "b.txt"), "second file");
            var job = new BackupJob
            {
                Name = "CancelledFolderBackup",
                SourceDirectories = { _sourceDir },
                Destination = new DestinationConfig { LocalPath = _destDir },
                Integrity = new IntegrityOptions { EnableVss = false },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };
            var engine = new BackupEngine(_configStore);
            var completed = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, completed.Status);

            using (var cancellation = new CancellationTokenSource())
            {
                var progress = new BackupProgress(value =>
                {
                    if (value.CurrentPhase == "Uploading" && value.ProcessedFiles == 2)
                        cancellation.Cancel();
                });
                var cancelled = await engine.ExecuteBackupAsync(job, BackupType.Full, progress, cancellation.Token);
                Assert.Equal(JobExecutionStatus.Cancelled, cancelled.Status);
            }

            var jobDirectory = Path.Combine(_destDir, job.Name);
            Assert.Equal(Path.Combine(jobDirectory, completed.BackupSetName),
                Assert.Single(Directory.GetDirectories(jobDirectory)));

            // Simulate staging left by an abrupt process exit. Backup-like user files are still private.
            var staleStaging = Path.Combine(jobDirectory, ".ftpsyspro-incomplete-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staleStaging);
            File.WriteAllText(Path.Combine(staleStaging, "nested_20261219_120000_FULL.zip"), "source content");

            var restore = new RestoreEngine(_configStore);
            var known = Assert.Single(await restore.ListAvailableBackupSetsAsync(job));
            Assert.Equal(completed.BackupSetName, known.BackupSetId);
            var scanned = Assert.Single(await restore.ListAvailableBackupSetsFromDestinationAsync(
                new DestinationConfig { LocalPath = jobDirectory }));
            Assert.Equal(known.BackupSetId, scanned.BackupSetId);
            var result = await restore.RestoreToPointInTimeAsync(job, known.BackupSetId,
                new RestoreOptions { TargetDirectory = _restoreDir });
            Assert.True(result.Success, result.Message);
            var srcName = Path.GetFileName(_sourceDir);
            Assert.Equal("first file", File.ReadAllText(Path.Combine(_restoreDir, srcName, "a.txt")));
            Assert.Equal("second file", File.ReadAllText(Path.Combine(_restoreDir, srcName, "b.txt")));
        }

        private sealed class BackupProgress : IProgress<JobProgressInfo>
        {
            private readonly Action<JobProgressInfo> _report;

            public BackupProgress(Action<JobProgressInfo> report)
            {
                _report = report;
            }

            public void Report(JobProgressInfo value)
            {
                _report(value);
            }
        }

        [Fact]
        public async Task RestoreFromDestination_ReadsLegacyFolderManifest()
        {
            const string setId = "Legacy_20261218_120000_FULL";
            var setDirectory = Path.Combine(_destDir, setId);
            Directory.CreateDirectory(setDirectory);
            File.WriteAllText(Path.Combine(setDirectory, "document.txt"), "legacy contents");
            File.WriteAllText(Path.Combine(setDirectory, "manifest.json"),
                "{\"ManifestVersion\":1,\"BackupSetId\":\"" + setId + "\",\"JobName\":\"Legacy\","
                + "\"CreatedUtc\":\"2026-12-18T12:00:00Z\",\"Files\":[{\"RelativePath\":\"document.txt\"}]}");

            var restore = new RestoreEngine(_configStore);
            var destination = new DestinationConfig { LocalPath = _destDir };
            var set = Assert.Single(await restore.ListAvailableBackupSetsFromDestinationAsync(destination));
            Assert.Equal(1, set.ManifestVersion);
            var result = await restore.RestoreFromDestinationToPointInTimeAsync(destination, "", setId,
                new RestoreOptions { TargetDirectory = _restoreDir });
            Assert.True(result.Success, result.Message);
            Assert.Equal("legacy contents", File.ReadAllText(Path.Combine(_restoreDir, "document.txt")));
            Assert.False(File.Exists(Path.Combine(_restoreDir, "manifest.json")));
        }

        [Fact]
        public async Task UncompressedFolderBackup_ThenRestore_RestoresDirectoryStructureCorrectly()
        {
            var uncompressedSource = Path.Combine(_tempRoot, "uncomp_source");
            var uncompressedDest = Path.Combine(_tempRoot, "uncomp_dest");
            var uncompressedRestore = Path.Combine(_tempRoot, "uncomp_restore");
            Directory.CreateDirectory(uncompressedSource);
            Directory.CreateDirectory(uncompressedDest);
            Directory.CreateDirectory(uncompressedRestore);

            // Source files including nested subdirectories
            var fileA = Path.Combine(uncompressedSource, "fileA.txt");
            var fileB = Path.Combine(uncompressedSource, "folder1", "folder2", "fileB.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(fileB));

            File.WriteAllText(fileA, "Plain File A content");
            File.WriteAllText(fileB, "Nested File B content");
            const string userManifest = "{\"description\":\"source application settings\"}";
            File.WriteAllText(Path.Combine(uncompressedSource, "manifest.json"), userManifest);

            var job = new BackupJob
            {
                Name = "DirectFolderJob",
                SourceDirectories = { uncompressedSource },
                Destination = new DestinationConfig
                {
                    Type = DestinationType.LocalOrUnc,
                    LocalPath = uncompressedDest
                },
                Compression = new CompressionOptions
                {
                    Enabled = false // KHONG nen, day ca thu muc sang dich
                },
                Integrity = new IntegrityOptions
                {
                    EnableVss = false,
                    CheckFreeDiskSpace = true,
                    VerifySha256Checksum = true,
                    NetworkRetryCount = 3
                }
            };

            var engine = new BackupEngine(_configStore);

            // 1. Run FULL uncompressed backup
            var fullResult = await engine.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, fullResult.Status);
            Assert.Equal(3, fullResult.BackedUpFiles);

            // Check that files exist uncompressed in destination folder under preserved source folder name
            var jobFolder = Path.Combine(uncompressedDest, "DirectFolderJob");
            Assert.True(Directory.Exists(jobFolder));
            Assert.Equal(userManifest, File.ReadAllText(Path.Combine(jobFolder, fullResult.BackupSetName, "uncomp_source", "manifest.json")));

            // 2. Modify fileA, add fileC deterministically
            var ts = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(fileA, ts.AddSeconds(-10));
            File.WriteAllText(fileA, "Plain File A modified content");
            File.SetLastWriteTimeUtc(fileA, ts.AddSeconds(5));
            var fileC = Path.Combine(uncompressedSource, "fileC.txt");
            File.WriteAllText(fileC, "File C content");
            File.SetLastWriteTimeUtc(fileC, ts.AddSeconds(5));

            // 3. Run INCREMENTAL uncompressed backup
            var incrResult = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incrResult.Status);
            Assert.Equal(2, incrResult.BackedUpFiles);

            // 4. Restore to latest backup set
            var restoreEngine = new RestoreEngine(_configStore);
            var sets = await restoreEngine.ListAvailableBackupSetsAsync(job);
            Assert.Equal(2, sets.Count);
            Assert.False(sets[0].IsCompressed);

            var restoreResult = await restoreEngine.RestoreToPointInTimeAsync(
                job,
                sets[0].BackupSetId,
                new RestoreOptions { TargetDirectory = uncompressedRestore });

            Assert.True(restoreResult.Success);

            // Verify restored files and directory structure (preserving source folder name)
            var restoredA = Path.Combine(uncompressedRestore, "uncomp_source", "fileA.txt");
            var restoredB = Path.Combine(uncompressedRestore, "uncomp_source", "folder1", "folder2", "fileB.txt");
            var restoredC = Path.Combine(uncompressedRestore, "uncomp_source", "fileC.txt");

            Assert.True(File.Exists(restoredA));
            Assert.True(File.Exists(restoredB));
            Assert.True(File.Exists(restoredC));

            Assert.Equal("Plain File A modified content", File.ReadAllText(restoredA));
            Assert.Equal("Nested File B content", File.ReadAllText(restoredB));
            Assert.Equal("File C content", File.ReadAllText(restoredC));
            Assert.Equal(userManifest, File.ReadAllText(Path.Combine(uncompressedRestore, "uncomp_source", "manifest.json")));
        }
    }
}

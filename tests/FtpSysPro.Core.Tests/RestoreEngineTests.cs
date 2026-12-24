using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Compression;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class RestoreEngineTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly ConfigStore _configStore;

        public RestoreEngineTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "FtpSysPro_RestoreTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _configStore = new ConfigStore(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                    Directory.Delete(_tempDir, true);
            }
            catch { }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RawSelection_CombinesRootAndNestedFilesWithFoldersAtAnIncrementalPoint(bool zipFull)
        {
            var source = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
            var repository = Directory.CreateDirectory(Path.Combine(_tempDir, "repository")).FullName;
            var output = Directory.CreateDirectory(Path.Combine(_tempDir, "restored")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            Directory.CreateDirectory(Path.Combine(source, "whole"));
            File.WriteAllText(Path.Combine(source, "root;file.txt"), "original");
            File.WriteAllText(Path.Combine(source, "nested", "selected.txt"), "selected");
            File.WriteAllText(Path.Combine(source, "nested", "skipped.txt"), "skipped");
            File.WriteAllText(Path.Combine(source, "whole", "retained.txt"), "retained");
            File.WriteAllText(Path.Combine(source, "whole", "deleted.txt"), "deleted");
            var job = new BackupJob
            {
                Name = "Raw Selection",
                SourceDirectories = { source },
                Destination = new DestinationConfig { LocalPath = repository },
                Compression = new CompressionOptions { Enabled = zipFull },
                Integrity = new IntegrityOptions { EnableVss = false },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };
            var backup = new BackupEngine(_configStore);
            var full = await backup.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, full.Status);
            job.Compression.Enabled = false;
            File.WriteAllText(Path.Combine(source, "root;file.txt"), "updated root");
            File.Delete(Path.Combine(source, "whole", "deleted.txt"));
            File.WriteAllText(Path.Combine(source, "whole", "new.txt"), "new file within selected folder");
            var incremental = await backup.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incremental.Status);

            File.WriteAllText(Path.Combine(source, "nested", "selected.txt"), "selected at the latest point");
            var latest = await backup.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, latest.Status);

            var engine = new RestoreEngine(_configStore);
            var preview = await engine.PreviewRawAsync(job.Destination, ConfigStore.Sanitize(job.Name),
                latest.BackupSetName, job);
            Assert.Equal(new[] { full.BackupSetName, incremental.BackupSetName, latest.BackupSetName },
                preview.BackupSetIds);
            Assert.Equal(new[] { BackupType.Full, BackupType.Incremental, BackupType.Incremental },
                preview.BackupSets.Select(set => set.BackupType));
            Assert.Equal(_configStore.LoadLatestLocalManifest(job.Id).CreatedUtc, preview.BackupSets[2].CreatedUtc);
            Assert.Equal(new[] { "source/nested/selected.txt", "source/nested/skipped.txt", "source/root;file.txt", "source/whole/new.txt", "source/whole/retained.txt" },
                preview.Files.Select(file => file.RelativePath.Replace('\\', '/')).OrderBy(path => path));
            Assert.Equal(full.BackupSetName, preview.FileSources["source/whole/retained.txt"]);
            Assert.Equal(incremental.BackupSetName, preview.FileSources["source/whole/new.txt"]);
            Assert.Equal(latest.BackupSetName, preview.FileSources["source/nested/selected.txt"]);
            Assert.Contains(preview.BackupSets[0].Files, file => file.RelativePath.Replace('\\', '/') == "source/whole/deleted.txt");
            Assert.Contains(preview.BackupSets[1].Files, file => file.RelativePath.Replace('\\', '/') == "source/root;file.txt");
            Assert.Contains(preview.BackupSets[2].Files, file => file.RelativePath.Replace('\\', '/') == "source/nested/selected.txt");

            var earlierVersions = Path.Combine(_tempDir, "earlier-versions");
            var versionedResult = await engine.RestoreToPointInTimeAsync(job, latest.BackupSetName, new RestoreOptions
            {
                TargetDirectory = earlierVersions,
                SelectedRawFileVersions = new Dictionary<string, string>
                {
                    ["source/nested/selected.txt"] = full.BackupSetName,
                    ["source/whole/deleted.txt"] = full.BackupSetName,
                    ["source/whole/new.txt"] = incremental.BackupSetName
                }
            });
            Assert.True(versionedResult.Success, versionedResult.Message);
            Assert.Equal(3, versionedResult.RestoredFiles);
            Assert.Equal("selected", File.ReadAllText(Path.Combine(earlierVersions, "source", "nested", "selected.txt")));
            Assert.Equal("deleted", File.ReadAllText(Path.Combine(earlierVersions, "source", "whole", "deleted.txt")));
            Assert.Equal("new file within selected folder", File.ReadAllText(Path.Combine(earlierVersions, "source", "whole", "new.txt")));

            var wrongVersionTarget = Path.Combine(_tempDir, "wrong-version");
            var wrongVersion = await engine.RestoreToPointInTimeAsync(job, latest.BackupSetName, new RestoreOptions
            {
                TargetDirectory = wrongVersionTarget,
                SelectedRawFileVersions = new Dictionary<string, string> { ["source/whole/new.txt"] = full.BackupSetName }
            });
            Assert.False(wrongVersion.Success);
            Assert.False(Directory.Exists(wrongVersionTarget));

            Directory.CreateDirectory(Path.Combine(output, "source", "whole"));
            File.WriteAllText(Path.Combine(output, "source", "whole", "deleted.txt"), "unrelated destination file");
            File.WriteAllText(Path.Combine(output, "source", "whole", "retained.txt"), "keep existing version");
            var result = await engine.RestoreToPointInTimeAsync(job, incremental.BackupSetName, new RestoreOptions
            {
                TargetDirectory = output,
                OverwriteExisting = false,
                SelectedFiles = { "source/root;file.txt", "source/nested/selected.txt" },
                SelectedSubFolders = { "source/whole" }
            });
            Assert.True(result.Success, result.Message);
            Assert.Equal(3, result.RestoredFiles);
            Assert.Equal("updated root", File.ReadAllText(Path.Combine(output, "source", "root;file.txt")));
            Assert.Equal("selected", File.ReadAllText(Path.Combine(output, "source", "nested", "selected.txt")));
            Assert.False(File.Exists(Path.Combine(output, "source", "nested", "skipped.txt")));
            Assert.Equal("unrelated destination file", File.ReadAllText(Path.Combine(output, "source", "whole", "deleted.txt")));
            Assert.Equal("keep existing version", File.ReadAllText(Path.Combine(output, "source", "whole", "retained.txt")));
            Assert.Equal("new file within selected folder", File.ReadAllText(Path.Combine(output, "source", "whole", "new.txt")));
        }

        [Fact]
        public async Task RawSelection_RejectsAMissingLinkedIncrementalInsteadOfShowingAnIncompleteSnapshot()
        {
            const string full = "Chain_20261219_120000_FULL";
            const string missing = "Chain_20261219_130000_INCR";
            const string latest = "Chain_20261219_140000_INCR";
            var repository = Path.Combine(_tempDir, "repository");
            Directory.CreateDirectory(Path.Combine(repository, "Chain", full));
            Directory.CreateDirectory(Path.Combine(repository, "Chain", latest));
            var job = new BackupJob { Name = "Chain", Destination = new DestinationConfig { LocalPath = repository } };
            _configStore.SaveLocalManifest(new BackupSetManifest
            {
                BackupSetId = latest,
                JobId = job.Id,
                JobName = job.Name,
                BackupType = BackupType.Incremental,
                CreatedUtc = new DateTime(2026, 12, 19, 14, 0, 0, DateTimeKind.Utc),
                BaseFullBackupSetId = full,
                PreviousBackupSetId = missing
            });
            var engine = new RestoreEngine(_configStore);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                engine.PreviewRawAsync(job.Destination, job.Name, latest, job));
            Assert.Contains(missing, error.Message);

            var output = Path.Combine(_tempDir, "restore");
            var result = await engine.RestoreToPointInTimeAsync(job, latest, new RestoreOptions { TargetDirectory = output });
            Assert.False(result.Success);
            Assert.Contains(missing, result.Message);
            Assert.Empty(Directory.EnumerateFileSystemEntries(output));
        }

        [Fact]
        public async Task RawSelection_ListsAndRestoresRootFilesFromADetachedLegacyBackup()
        {
            const string setId = "Detached_20261219_120000_FULL";
            var repository = Path.Combine(_tempDir, "repository");
            var backupSet = Directory.CreateDirectory(Path.Combine(repository, "Detached", setId)).FullName;
            File.WriteAllText(Path.Combine(backupSet, "root.txt"), "root content");
            File.WriteAllText(Path.Combine(backupSet, "skip.txt"), "other file");

            var engine = new RestoreEngine(_configStore);
            var destination = new DestinationConfig { LocalPath = repository };
            var preview = await engine.PreviewRawFilesAsync(destination, "", setId);
            Assert.Equal(new[] { "root.txt", "skip.txt" }, preview.Select(file => file.RelativePath).OrderBy(path => path));

            var output = Path.Combine(_tempDir, "restored");
            var result = await engine.RestoreFromDestinationToPointInTimeAsync(destination, "", setId,
                new RestoreOptions { TargetDirectory = output, SelectedFiles = { "root.txt" } });
            Assert.True(result.Success, result.Message);
            Assert.Equal("root content", File.ReadAllText(Assert.Single(Directory.GetFiles(output))));
            Assert.False(File.Exists(Path.Combine(output, "skip.txt")));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ZipSelection_GroupsTheChainAndRestoresTheChosenVersion(bool zipFull)
        {
            var source = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
            var repository = Directory.CreateDirectory(Path.Combine(_tempDir, "repository")).FullName;
            var destination = Directory.CreateDirectory(Path.Combine(_tempDir, "restored")).FullName;
            File.WriteAllText(Path.Combine(source, "keep.txt"), "old");
            File.WriteAllText(Path.Combine(source, "deleted.txt"), "deleted");
            File.WriteAllText(Path.Combine(source, "existing.txt"), "source value");
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            File.WriteAllText(Path.Combine(source, "nested", "file.txt"), "nested value");
            var job = new BackupJob
            {
                Name = "zip-selection",
                SourceDirectories = { source },
                Destination = new DestinationConfig { LocalPath = repository },
                Compression = new CompressionOptions { Enabled = zipFull },
                Integrity = new IntegrityOptions { EnableVss = false },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };
            var backup = new BackupEngine(_configStore);
            var full = await backup.ExecuteBackupAsync(job, BackupType.Full);
            Assert.Equal(JobExecutionStatus.Success, full.Status);
            job.Compression.Enabled = true;
            File.WriteAllText(Path.Combine(source, "keep.txt"), "new version");
            File.Delete(Path.Combine(source, "deleted.txt"));
            var incremental = await backup.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incremental.Status);
            File.WriteAllText(Path.Combine(source, "nested", "file.txt"), "latest nested value");
            var latest = await backup.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, latest.Status);

            var engine = new RestoreEngine(_configStore);
            using (var preview = await engine.PreviewZipAsync(job.Destination, job.Name, latest.BackupSetName, job))
            {
                Assert.Equal(new[] { full.BackupSetName, incremental.BackupSetName, latest.BackupSetName },
                    preview.Catalog.BackupSetIds);
                Assert.Equal(new[] { BackupType.Full, BackupType.Incremental, BackupType.Incremental },
                    preview.Catalog.BackupSets.Select(set => set.BackupType));
                Assert.Contains(preview.Catalog.BackupSets[0].Files, file => file.RelativePath.Replace('\\', '/') == "source/nested/file.txt");
                Assert.Equal("source/keep.txt", Assert.Single(preview.Catalog.BackupSets[1].Files).RelativePath.Replace('\\', '/'));
                Assert.Equal("source/nested/file.txt", Assert.Single(preview.Catalog.BackupSets[2].Files).RelativePath.Replace('\\', '/'));
                Assert.Equal(new[] { "source/existing.txt", "source/keep.txt", "source/nested/file.txt" },
                    preview.Files.Select(f => f.RelativePath.Replace('\\', '/')).OrderBy(path => path));
            }

            var versionedOutput = Path.Combine(_tempDir, "zip-versions");
            var versioned = await engine.RestoreToPointInTimeAsync(job, latest.BackupSetName, new RestoreOptions
            {
                TargetDirectory = versionedOutput,
                SelectedFileVersions = new Dictionary<string, string>
                {
                    ["source\\nested\\file.txt"] = full.BackupSetName,
                    ["source\\keep.txt"] = incremental.BackupSetName
                }
            });
            Assert.True(versioned.Success, versioned.Message);
            Assert.Equal(2, versioned.RestoredFiles);
            Assert.Equal("nested value", File.ReadAllText(Path.Combine(versionedOutput, "source", "nested", "file.txt")));
            Assert.Equal("new version", File.ReadAllText(Path.Combine(versionedOutput, "source", "keep.txt")));

            Directory.CreateDirectory(Path.Combine(destination, "source"));
            File.WriteAllText(Path.Combine(destination, "source", "existing.txt"), "preserve");
            File.WriteAllText(Path.Combine(destination, "source", "deleted.txt"), "unrelated destination file");
            var result = await engine.RestoreToPointInTimeAsync(job, incremental.BackupSetName, new RestoreOptions
            {
                TargetDirectory = destination,
                OverwriteExisting = false,
                SelectedFiles = { "source/keep.txt", "source/existing.txt" }
            });
            Assert.True(result.Success, result.Message);
            Assert.Equal(1, result.RestoredFiles);
            Assert.Equal("new version", File.ReadAllText(Path.Combine(destination, "source", "keep.txt")));
            Assert.Equal("preserve", File.ReadAllText(Path.Combine(destination, "source", "existing.txt")));
            Assert.Equal("unrelated destination file", File.ReadAllText(Path.Combine(destination, "source", "deleted.txt")));
            Assert.False(Directory.Exists(Path.Combine(destination, "source", "nested")));

            var withoutCatalog = new RestoreEngine(new ConfigStore(Path.Combine(_tempDir, "fresh-catalog")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => withoutCatalog.PreviewZipAsync(
                job.Destination, job.Name, incremental.BackupSetName));
        }

        [Fact]
        public async Task FullZipSelection_WithoutJobReusesPreviewAndExtractsOnlySelectedEntry()
        {
            var repository = Directory.CreateDirectory(Path.Combine(_tempDir, "archives")).FullName;
            var source = Directory.CreateDirectory(Path.Combine(_tempDir, "archive-source")).FullName;
            const string setId = "Detached_20261219_120000_FULL";
            const string password = "test-archive-password";
            var archivePath = Path.Combine(repository, setId + ".zip");
            var kept = Path.Combine(source, "kept.txt");
            var skipped = Path.Combine(source, "skipped.txt");
            File.WriteAllText(kept, "file A");
            File.WriteAllText(skipped, "file B");
            ZipArchiveHelper.CreateZipArchive(archivePath, new List<ScannedFile>
            {
                new ScannedFile { FullPath = kept, RelativePath = "nested/kept.txt", SizeBytes = 6 },
                new ScannedFile { FullPath = skipped, RelativePath = "skipped.txt", SizeBytes = 6 }
            }, 5, password);

            var engine = new RestoreEngine(_configStore);
            var destination = new DestinationConfig { LocalPath = repository };
            var output = Path.Combine(_tempDir, "output");
            using (var preview = await engine.PreviewZipAsync(destination, "", setId))
            {
                Assert.True(preview.HasCachedArchive);
                Assert.Equal(2, preview.Files.Count);
                Assert.Equal(setId, Assert.Single(preview.Catalog.BackupSets).BackupSetId);
                File.Delete(archivePath);
                var options = new RestoreOptions { TargetDirectory = output, ZipPassword = "wrong-password",
                    SelectedFiles = { "nested/kept.txt" } };
                await Assert.ThrowsAnyAsync<Exception>(() => engine.RestoreCachedZipAsync(preview, options));
                Assert.False(File.Exists(Path.Combine(output, "nested", "kept.txt")));
                Assert.Empty(Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories));

                options.ZipPassword = password;
                options.OverwriteExisting = true;
                options.SelectedFiles.Clear();
                options.SelectedFileVersions = new Dictionary<string, string> { ["nested\\kept.txt"] = setId };
                File.WriteAllText(Path.Combine(output, "nested", "kept.txt"), "previous content");
                var result = await engine.RestoreCachedZipAsync(preview, options);
                Assert.True(result.Success);
                Assert.Equal(1, result.RestoredFiles);
                Assert.Equal("file A", File.ReadAllText(Path.Combine(output, "nested", "kept.txt")));
                Assert.False(File.Exists(Path.Combine(output, "skipped.txt")));

                var cancelledOutput = Path.Combine(_tempDir, "cancelled-output");
                using (var cancellation = new CancellationTokenSource())
                {
                    var cancelled = new RestoreOptions { TargetDirectory = cancelledOutput,
                        ZipPassword = password, SelectedFiles = { "nested/kept.txt", "skipped.txt" } };
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RestoreCachedZipAsync(
                        preview, cancelled, new CancelRestoreProgress(cancellation), cancellation.Token));
                    Assert.Equal("file A", File.ReadAllText(Path.Combine(cancelledOutput, "nested", "kept.txt")));
                    Assert.Single(Directory.EnumerateFiles(cancelledOutput, "*", SearchOption.AllDirectories));
                }
            }
            Assert.Empty(Directory.GetDirectories(_configStore.TempDirectory, "restore_preview_*"));
        }

        private sealed class CancelRestoreProgress : IProgress<JobProgressInfo>
        {
            private readonly CancellationTokenSource _cancellation;

            public CancelRestoreProgress(CancellationTokenSource cancellation)
            {
                _cancellation = cancellation;
            }

            public void Report(JobProgressInfo value)
            {
                _cancellation.Cancel();
            }
        }

        [Fact]
        public async Task ListAvailableBackupSetsFromDestination_DiscoversSetsWithoutJob()
        {
            // Arrange: create backup folder with Full and Incremental directories
            var backupDir = Path.Combine(_tempDir, "BackupRepo");
            var fullDir = Path.Combine(backupDir, "MyData_20261113_080000_FULL");
            var incr1Dir = Path.Combine(backupDir, "MyData_20261113_090000_INCR");
            var incr2Dir = Path.Combine(backupDir, "MyData_20261113_100000_INCR");

            Directory.CreateDirectory(fullDir);
            Directory.CreateDirectory(incr1Dir);
            Directory.CreateDirectory(incr2Dir);

            File.WriteAllText(Path.Combine(fullDir, "doc.txt"), "Full content");
            File.WriteAllText(Path.Combine(incr1Dir, "doc2.txt"), "Incr 1 content");
            File.WriteAllText(Path.Combine(incr2Dir, "doc3.txt"), "Incr 2 content");

            var destConfig = new DestinationConfig
            {
                Type = DestinationType.LocalOrUnc,
                LocalPath = backupDir
            };

            var engine = new RestoreEngine(_configStore);

            // Act
            var sets = await engine.ListAvailableBackupSetsFromDestinationAsync(destConfig, "");

            // Assert
            Assert.Equal(3, sets.Count);
            // Ordered descending by CreatedUtc
            Assert.Equal("MyData_20261113_100000_INCR", sets[0].BackupSetId);
            Assert.Equal(BackupType.Incremental, sets[0].BackupType);
            Assert.Equal("MyData_20261113_090000_INCR", sets[1].BackupSetId);
            Assert.Equal(BackupType.Incremental, sets[1].BackupType);
            Assert.Equal("MyData_20261113_080000_FULL", sets[2].BackupSetId);
            Assert.Equal(BackupType.Full, sets[2].BackupType);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RestoreFromDestination_ReconstructsIncrementalChainAndRestoresData(bool overwriteExisting)
        {
            // Arrange
            var backupDir = Path.Combine(_tempDir, "BackupRepoChain");
            var fullDir = Path.Combine(backupDir, "TestJob_20261113_080000_FULL");
            var incr1Dir = Path.Combine(backupDir, "TestJob_20261113_090000_INCR");
            var targetRestoreDir = Path.Combine(_tempDir, "RestoredOutput");

            Directory.CreateDirectory(fullDir);
            Directory.CreateDirectory(incr1Dir);

            // Base full has base.txt
            File.WriteAllText(Path.Combine(fullDir, "base.txt"), "Base Full Data");
            File.WriteAllText(Path.Combine(fullDir, "overwrite.txt"), "Original Version");

            // Incremental has updated overwrite.txt and new incr.txt
            File.WriteAllText(Path.Combine(incr1Dir, "overwrite.txt"), "Updated Incremental Version");
            File.WriteAllText(Path.Combine(incr1Dir, "incr.txt"), "Incr 1 Data");

            var destConfig = new DestinationConfig
            {
                Type = DestinationType.LocalOrUnc,
                LocalPath = backupDir
            };

            var engine = new RestoreEngine(_configStore);
            var options = new RestoreOptions
            {
                TargetDirectory = targetRestoreDir,
                OverwriteExisting = overwriteExisting
            };

            // Act: Restore to Incr 1 point
            var result = await engine.RestoreFromDestinationToPointInTimeAsync(
                destConfig,
                "",
                "TestJob_20261113_090000_INCR",
                options);

            // Assert
            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "base.txt")));
            Assert.Equal("Base Full Data", File.ReadAllText(Path.Combine(targetRestoreDir, "base.txt")));
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "incr.txt")));
            Assert.Equal("Incr 1 Data", File.ReadAllText(Path.Combine(targetRestoreDir, "incr.txt")));
            // overwrite.txt should contain updated version from Incremental
            Assert.Equal("Updated Incremental Version", File.ReadAllText(Path.Combine(targetRestoreDir, "overwrite.txt")));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RestoreIncremental_WithoutOverwrite_AppliesChangesAndPreservesExistingTargetFiles(bool zip)
        {
            var source = Directory.CreateDirectory(Path.Combine(_tempDir, "source")).FullName;
            var repository = Directory.CreateDirectory(Path.Combine(_tempDir, "repository")).FullName;
            var target = Directory.CreateDirectory(Path.Combine(_tempDir, "restored")).FullName;
            foreach (var name in new[] { "updated.txt", "preserved-update.txt", "removed.txt", "preserved-delete.txt" })
                File.WriteAllText(Path.Combine(source, name), "Original");

            var job = new BackupJob
            {
                Name = "NoOverwrite",
                SourceDirectories = { source },
                Destination = new DestinationConfig { LocalPath = repository },
                Compression = new CompressionOptions { Enabled = zip },
                Integrity = new IntegrityOptions { EnableVss = false },
                Retention = new RetentionPolicy { Type = RetentionType.KeepAll }
            };
            var backup = new BackupEngine(_configStore);
            Assert.Equal(JobExecutionStatus.Success, (await backup.ExecuteBackupAsync(job, BackupType.Full)).Status);
            File.WriteAllText(Path.Combine(source, "updated.txt"), "Updated from backup");
            File.WriteAllText(Path.Combine(source, "preserved-update.txt"), "New source contents");
            File.Delete(Path.Combine(source, "removed.txt"));
            File.Delete(Path.Combine(source, "preserved-delete.txt"));
            var incremental = await backup.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(JobExecutionStatus.Success, incremental.Status);
            Assert.Equal(2, incremental.BackedUpFiles);
            Assert.Equal(2, incremental.DeletedFiles);

            Directory.CreateDirectory(Path.Combine(target, "source"));
            File.WriteAllText(Path.Combine(target, "source", "preserved-update.txt"), "Existing target file");
            File.WriteAllText(Path.Combine(target, "source", "preserved-delete.txt"), "Existing target file");
            var result = await new RestoreEngine(_configStore).RestoreToPointInTimeAsync(
                job, incremental.BackupSetName, new RestoreOptions { TargetDirectory = target, OverwriteExisting = false });
            Assert.True(result.Success, result.Message);
            Assert.Equal("Updated from backup", File.ReadAllText(Path.Combine(target, "source", "updated.txt")));
            Assert.False(File.Exists(Path.Combine(target, "source", "removed.txt")));
            Assert.Equal("Existing target file", File.ReadAllText(Path.Combine(target, "source", "preserved-update.txt")));
            Assert.Equal("Existing target file", File.ReadAllText(Path.Combine(target, "source", "preserved-delete.txt")));
        }

        [Fact]
        public async Task RestoreFromDestination_SelectiveSubFolderRestore_OnlyRestoresTargetSubFolder()
        {
            // Arrange
            var backupDir = Path.Combine(_tempDir, "BackupRepoSelective");
            var fullDir = Path.Combine(backupDir, "FinanceJob_20261113_080000_FULL");
            var targetRestoreDir = Path.Combine(_tempDir, "RestoredSelectiveOutput");

            var accountingDir = Path.Combine(fullDir, "Accounting");
            var hrDir = Path.Combine(fullDir, "HumanResources");
            Directory.CreateDirectory(accountingDir);
            Directory.CreateDirectory(hrDir);

            File.WriteAllText(Path.Combine(accountingDir, "ledger.xlsx"), "Ledger Data");
            File.WriteAllText(Path.Combine(accountingDir, "taxes.pdf"), "Tax Report");
            File.WriteAllText(Path.Combine(hrDir, "employees.docx"), "Confidential HR");

            var destConfig = new DestinationConfig
            {
                Type = DestinationType.LocalOrUnc,
                LocalPath = backupDir
            };

            var engine = new RestoreEngine(_configStore);
            var options = new RestoreOptions
            {
                TargetDirectory = targetRestoreDir,
                OverwriteExisting = true,
                SelectedSubFolder = "Accounting" // Only restore Accounting!
            };

            // Act
            var result = await engine.RestoreFromDestinationToPointInTimeAsync(
                destConfig,
                "",
                "FinanceJob_20261113_080000_FULL",
                options);

            // Assert
            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "Accounting", "ledger.xlsx")));
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "Accounting", "taxes.pdf")));
            // HumanResources should NOT have been restored!
            Assert.False(Directory.Exists(Path.Combine(targetRestoreDir, "HumanResources")));
            Assert.False(File.Exists(Path.Combine(targetRestoreDir, "HumanResources", "employees.docx")));
        }

        [Fact]
        public void ZipArchive_SelectiveSubFolderExtraction_FiltersEntriesCorrectly()
        {
            // Arrange: create zip with multiple folders
            var srcDir = Path.Combine(_tempDir, "ZipSrc");
            var outDir = Path.Combine(_tempDir, "ZipOut");
            var sub1 = Path.Combine(srcDir, "Docs");
            var sub2 = Path.Combine(srcDir, "Images");
            Directory.CreateDirectory(sub1);
            Directory.CreateDirectory(sub2);

            var docFile = Path.Combine(sub1, "readme.txt");
            var imgFile = Path.Combine(sub2, "photo.jpg");
            File.WriteAllText(docFile, "Documentation Text");
            File.WriteAllText(imgFile, "Fake Image Content");

            var zipPath = Path.Combine(_tempDir, "archive.zip");

            var files = new List<ScannedFile>
            {
                new ScannedFile { FullPath = docFile, RelativePath = @"Docs\readme.txt", SizeBytes = 18, LastWriteTimeUtc = DateTime.UtcNow },
                new ScannedFile { FullPath = imgFile, RelativePath = @"Images\photo.jpg", SizeBytes = 18, LastWriteTimeUtc = DateTime.UtcNow }
            };

            ZipArchiveHelper.CreateZipArchive(zipPath, files, 5);

            // Act: extract ONLY Docs
            ZipArchiveHelper.ExtractZipArchive(zipPath, outDir, null, true, null, default, "Docs");

            // Assert
            Assert.True(File.Exists(Path.Combine(outDir, "Docs", "readme.txt")));
            Assert.False(File.Exists(Path.Combine(outDir, "Images", "photo.jpg")));
        }

        [Fact]
        public async Task ListAvailableBackupSetsFromDestination_DiscoversSetsInJobSubfolder_AndRestoresSuccessfully()
        {
            // Arrange: create root backup folder containing a job subfolder with zip archives
            var repoRoot = Path.Combine(_tempDir, "AllBackups");
            var jobSubfolder = Path.Combine(repoRoot, "FinancialJob");
            Directory.CreateDirectory(jobSubfolder);

            var fileContent = "Secret financial records 2026";
            var srcDir = Path.Combine(_tempDir, "FinSrc");
            Directory.CreateDirectory(srcDir);
            var finFile = Path.Combine(srcDir, "ledger.csv");
            File.WriteAllText(finFile, fileContent);

            var zipPath = Path.Combine(jobSubfolder, "FinancialJob_20261114_120000_FULL.zip");
            var files = new List<ScannedFile>
            {
                new ScannedFile { FullPath = finFile, RelativePath = "ledger.csv", SizeBytes = fileContent.Length, LastWriteTimeUtc = DateTime.UtcNow }
            };
            ZipArchiveHelper.CreateZipArchive(zipPath, files, 5);

            var restoreEngine = new RestoreEngine(_configStore);
            var destConfig = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = repoRoot };

            // Act: Discover sets starting from the root folder (not pointing directly to jobSubfolder)
            var sets = await restoreEngine.ListAvailableBackupSetsFromDestinationAsync(destConfig);

            // Assert: Set should be discovered even though it's inside subfolder
            Assert.NotEmpty(sets);
            var foundSet = sets[0];
            Assert.Equal("FinancialJob_20261114_120000_FULL", foundSet.BackupSetId);
            Assert.Equal("FinancialJob", foundSet.RelativeLocation);

            // Act: Restore the discovered set
            var restoreTarget = Path.Combine(_tempDir, "RestoredFin");
            var restoreResult = await restoreEngine.RestoreFromDestinationToPointInTimeAsync(
                destConfig,
                "",
                foundSet.BackupSetId,
                new RestoreOptions { TargetDirectory = restoreTarget, OverwriteExisting = true });

            // Assert: Restore should succeed and extract file to target
            Assert.True(restoreResult.Success);
            Assert.True(File.Exists(Path.Combine(restoreTarget, "ledger.csv")));
            Assert.Equal(fileContent, File.ReadAllText(Path.Combine(restoreTarget, "ledger.csv")));
        }

        [Fact]
        public void ZipArchive_MultipleSubFoldersExtraction_FiltersEntriesCorrectly()
        {
            // Arrange: create zip with multiple folders
            var srcDir = Path.Combine(_tempDir, "MultiZipSrc");
            var outDir = Path.Combine(_tempDir, "MultiZipOut");
            var sub1 = Path.Combine(srcDir, "Docs");
            var sub2 = Path.Combine(srcDir, "Images");
            var sub3 = Path.Combine(srcDir, "Source");
            Directory.CreateDirectory(sub1);
            Directory.CreateDirectory(sub2);
            Directory.CreateDirectory(sub3);

            var docFile = Path.Combine(sub1, "readme.txt");
            var imgFile = Path.Combine(sub2, "photo.jpg");
            var srcFile = Path.Combine(sub3, "app.cs");
            File.WriteAllText(docFile, "Documentation Text");
            File.WriteAllText(imgFile, "Fake Image Content");
            File.WriteAllText(srcFile, "using System;");

            var zipPath = Path.Combine(_tempDir, "multi_archive.zip");

            var files = new List<ScannedFile>
            {
                new ScannedFile { FullPath = docFile, RelativePath = @"Docs\readme.txt", SizeBytes = new FileInfo(docFile).Length, LastWriteTimeUtc = DateTime.UtcNow },
                new ScannedFile { FullPath = imgFile, RelativePath = @"Images\photo.jpg", SizeBytes = new FileInfo(imgFile).Length, LastWriteTimeUtc = DateTime.UtcNow },
                new ScannedFile { FullPath = srcFile, RelativePath = @"Source\app.cs", SizeBytes = new FileInfo(srcFile).Length, LastWriteTimeUtc = DateTime.UtcNow }
            };

            ZipArchiveHelper.CreateZipArchive(zipPath, files, 5);

            // Act: extract Docs AND Images (multi-folder filter)
            var selectedFolders = new List<string> { "Docs", "Images" };
            ZipArchiveHelper.ExtractZipArchive(zipPath, outDir, null, true, null, default, null, selectedFolders);

            // Assert
            Assert.True(File.Exists(Path.Combine(outDir, "Docs", "readme.txt")));
            Assert.True(File.Exists(Path.Combine(outDir, "Images", "photo.jpg")));
            Assert.False(File.Exists(Path.Combine(outDir, "Source", "app.cs")));
        }

        [Fact]
        public async Task RestoreFromDestination_MultipleSubFoldersRestore_RestoresSelectedFoldersOnly()
        {
            // Arrange
            var repoDir = Path.Combine(_tempDir, "MultiFolderRepo");
            var fullDir = Path.Combine(repoDir, "CorpJob_20261115_100000_FULL");
            Directory.CreateDirectory(Path.Combine(fullDir, "Accounting"));
            Directory.CreateDirectory(Path.Combine(fullDir, "HR"));
            Directory.CreateDirectory(Path.Combine(fullDir, "Sales"));

            File.WriteAllText(Path.Combine(fullDir, "Accounting", "report.xlsx"), "Accounting Data");
            File.WriteAllText(Path.Combine(fullDir, "HR", "employees.csv"), "HR Data");
            File.WriteAllText(Path.Combine(fullDir, "Sales", "leads.txt"), "Sales Leads");

            var destConfig = new DestinationConfig
            {
                Type = DestinationType.LocalOrUnc,
                LocalPath = repoDir
            };

            var restoreEngine = new RestoreEngine(_configStore);
            var targetRestoreDir = Path.Combine(_tempDir, "MultiFolderRestored");

            // Act
            var restoreOpts = new RestoreOptions
            {
                TargetDirectory = targetRestoreDir,
                OverwriteExisting = true,
                SelectedSubFolders = new List<string> { "Accounting", "HR" }
            };

            var result = await restoreEngine.RestoreFromDestinationToPointInTimeAsync(
                destConfig,
                "",
                "CorpJob_20261115_100000_FULL",
                restoreOpts);

            // Assert
            Assert.True(result.Success);
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "Accounting", "report.xlsx")));
            Assert.True(File.Exists(Path.Combine(targetRestoreDir, "HR", "employees.csv")));
            Assert.False(File.Exists(Path.Combine(targetRestoreDir, "Sales", "leads.txt")));
        }

        [Fact]
        public void ZipArchive_ExtractWithStats_HandlesTrailingSeparatorAndSemicolonFolderNames()
        {
            var srcDir = Path.Combine(_tempDir, "SemiSrc");
            var subWithSemi = Path.Combine(srcDir, "Q1;2026");
            var otherSub = Path.Combine(srcDir, "Other");
            Directory.CreateDirectory(subWithSemi);
            Directory.CreateDirectory(otherSub);

            var f1 = Path.Combine(subWithSemi, "report.txt");
            var f2 = Path.Combine(otherSub, "skip.txt");
            File.WriteAllText(f1, "Quarterly Data");
            File.WriteAllText(f2, "Skip Me");

            var zipPath = Path.Combine(_tempDir, "semi.zip");
            var files = new List<ScannedFile>
            {
                new ScannedFile { FullPath = f1, RelativePath = @"Q1;2026\report.txt", SizeBytes = new FileInfo(f1).Length, LastWriteTimeUtc = DateTime.UtcNow },
                new ScannedFile { FullPath = f2, RelativePath = @"Other\skip.txt", SizeBytes = new FileInfo(f2).Length, LastWriteTimeUtc = DateTime.UtcNow }
            };
            ZipArchiveHelper.CreateZipArchive(zipPath, files, 5);

            // Trailing backslash on target directory must NOT trigger false Zip Slip
            var outDirWithSlash = Path.Combine(_tempDir, "SemiOut") + Path.DirectorySeparatorChar;
            var stats = ZipArchiveHelper.ExtractZipArchiveWithStats(
                zipPath,
                outDirWithSlash,
                null,
                true,
                null,
                default,
                null,
                new List<string> { "Q1;2026" });

            Assert.Equal(1, stats.FilesExtracted);
            Assert.True(stats.BytesExtracted > 0);
            Assert.True(File.Exists(Path.Combine(_tempDir, "SemiOut", "Q1;2026", "report.txt")));
            Assert.False(File.Exists(Path.Combine(_tempDir, "SemiOut", "Other", "skip.txt")));
        }

        [Fact]
        public async Task RestoreFromDestination_IsolatesChainsAcrossDifferentJobsInSameRepo()
        {
            // Arrange: two different jobs in sibling subfolders inside the same backup repo
            var repoRoot = Path.Combine(_tempDir, "MultiJobRepo");
            var jobAFull = Path.Combine(repoRoot, "JobA", "JobA_20261113_080000_FULL");
            var jobBFull = Path.Combine(repoRoot, "JobB", "JobB_20261113_083000_FULL");
            var jobAIncr = Path.Combine(repoRoot, "JobA", "JobA_20261113_090000_INCR");
            Directory.CreateDirectory(jobAFull);
            Directory.CreateDirectory(jobBFull);
            Directory.CreateDirectory(jobAIncr);

            File.WriteAllText(Path.Combine(jobAFull, "a_base.txt"), "Job A Base");
            File.WriteAllText(Path.Combine(jobBFull, "b_secret.txt"), "Job B Secret");
            File.WriteAllText(Path.Combine(jobAIncr, "a_incr.txt"), "Job A Incr");

            var destConfig = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = repoRoot };
            var targetDir = Path.Combine(_tempDir, "RestoredJobA");
            var engine = new RestoreEngine(_configStore);

            // Act: restore JobA_INCR — must include JobA_FULL and NEVER pull in JobB_FULL!
            var result = await engine.RestoreFromDestinationToPointInTimeAsync(
                destConfig,
                "",
                "JobA_20261113_090000_INCR",
                new RestoreOptions { TargetDirectory = targetDir, OverwriteExisting = true });

            Assert.True(result.Success, result.Message);
            Assert.True(File.Exists(Path.Combine(targetDir, "a_base.txt")));
            Assert.True(File.Exists(Path.Combine(targetDir, "a_incr.txt")));
            Assert.False(File.Exists(Path.Combine(targetDir, "b_secret.txt")));
        }

        [Fact]
        public async Task RestoreToPointInTime_RejectsPathTraversalInManifestDeletedPaths()
        {
            // Arrange: create a real backup + outside victim file, then tamper local manifest with traversal path
            var repoRoot = Path.Combine(_tempDir, "TraversalRepo");
            var jobFolder = Path.Combine(repoRoot, "SafeJob");
            var fullDir = Path.Combine(jobFolder, "SafeJob_20261113_080000_FULL");
            Directory.CreateDirectory(fullDir);
            File.WriteAllText(Path.Combine(fullDir, "good.txt"), "Good Content");

            var victimFile = Path.Combine(_tempDir, "victim_outside.txt");
            File.WriteAllText(victimFile, "DO NOT DELETE");

            var targetDir = Path.Combine(_tempDir, "SafeTarget");
            Directory.CreateDirectory(targetDir);

            var job = new BackupJob
            {
                Id = "safe-job-id",
                Name = "SafeJob",
                Destination = new DestinationConfig { Type = DestinationType.LocalOrUnc, LocalPath = repoRoot }
            };

            var maliciousManifest = new BackupSetManifest
            {
                BackupSetId = "SafeJob_20261113_080000_FULL",
                JobId = job.Id,
                JobName = job.Name,
                BackupType = BackupType.Full,
                BaseFullBackupSetId = "SafeJob_20261113_080000_FULL",
                CreatedUtc = new DateTime(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc),
                IsCompressed = false,
                RelativeLocation = "SafeJob",
                DeletedRelativePaths = new List<string> { "../victim_outside.txt" }
            };
            _configStore.SaveLocalManifest(maliciousManifest);

            var engine = new RestoreEngine(_configStore);
            var result = await engine.RestoreToPointInTimeAsync(
                job,
                maliciousManifest.BackupSetId,
                new RestoreOptions { TargetDirectory = targetDir, OverwriteExisting = true });

            // Victim file outside target MUST remain untouched!
            Assert.True(File.Exists(victimFile));
            Assert.Equal("DO NOT DELETE", File.ReadAllText(victimFile));
            Assert.False(result.Success);
        }
    }
}

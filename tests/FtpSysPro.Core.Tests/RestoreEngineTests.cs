using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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

        [Fact]
        public async Task RestoreFromDestination_ReconstructsIncrementalChainAndRestoresData()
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
                OverwriteExisting = true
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

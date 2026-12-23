using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class PeriodicFullRotationTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _sourceDir;
        private readonly string _destDir;
        private readonly string _configDir;
        private readonly string _restoreDir;

        public PeriodicFullRotationTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FtpSysPro_AutoFull_" + Guid.NewGuid().ToString("N"));
            _sourceDir = Path.Combine(_tempRoot, "Source");
            _destDir = Path.Combine(_tempRoot, "Dest");
            _configDir = Path.Combine(_tempRoot, "Config");
            _restoreDir = Path.Combine(_tempRoot, "Restore");
            Directory.CreateDirectory(_sourceDir);
            Directory.CreateDirectory(_destDir);
            Directory.CreateDirectory(_configDir);
            Directory.CreateDirectory(_restoreDir);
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

        private BackupJob CreateIncrementalJob(bool autoFull, int everyNIncr, int keepFullCount = 5)
        {
            return new BackupJob
            {
                Id = "job_autofull_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = "AutoFullTestJob",
                BackupType = BackupType.Incremental,
                SourceDirectories = new List<string> { _sourceDir },
                Destination = new DestinationConfig
                {
                    Type = DestinationType.LocalOrUnc,
                    LocalPath = _destDir
                },
                Compression = new CompressionOptions { Enabled = false },
                Integrity = new IntegrityOptions
                {
                    EnableVss = false,
                    CheckFreeDiskSpace = false,
                    VerifySha256Checksum = true
                },
                Retention = new RetentionPolicy
                {
                    Type = RetentionType.KeepFullCount,
                    KeepFullCount = keepFullCount,
                    AutoFullAfterIncrementals = autoFull,
                    FullBackupEveryNIncrementals = everyNIncr
                }
            };
        }

        [Fact]
        public async Task ExecuteBackupAsync_AutoFullAfterNIncrementals_PromotesToFullAfterThresholdAndResetsCounter()
        {
            var store = new ConfigStore(_configDir);
            var engine = new BackupEngine(store);
            var job = CreateIncrementalJob(autoFull: true, everyNIncr: 2, keepFullCount: 5);

            // Run 1: No previous manifest -> Full #1
            File.WriteAllText(Path.Combine(_sourceDir, "a.txt"), "v1");
            var r1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, r1.BackupType);
            Assert.Equal(JobExecutionStatus.Warning, r1.Status); // expected initial no-previous-manifest conversion

            // Run 2: Incremental #1 of Full #1
            File.WriteAllText(Path.Combine(_sourceDir, "b.txt"), "v1");
            var r2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r2.BackupType);
            Assert.Equal(JobExecutionStatus.Success, r2.Status);

            // Run 3: Incremental #2 of Full #1 (reaches threshold = 2)
            File.WriteAllText(Path.Combine(_sourceDir, "c.txt"), "v1");
            var r3 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r3.BackupType);
            Assert.Equal(JobExecutionStatus.Success, r3.Status);

            // Run 4: Next Incremental must auto-promote to Full #2 with clean Success status (even without file changes!)
            var r4 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, r4.BackupType);
            Assert.Equal(JobExecutionStatus.Success, r4.Status);
            Assert.Equal(3, r4.BackedUpFiles);

            // Run 5: Counter reset -> Incremental #1 of Full #2
            File.WriteAllText(Path.Combine(_sourceDir, "d.txt"), "v1");
            var r5 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r5.BackupType);
            Assert.Equal(JobExecutionStatus.Success, r5.Status);
            Assert.Equal(1, r5.BackedUpFiles);

            var manifests = store.LoadLocalManifests(job.Id);
            var latest = manifests.First();
            Assert.Equal(r5.BackupSetName, latest.BackupSetId);
            Assert.Equal(r4.BackupSetName, latest.BaseFullBackupSetId);
        }

        [Fact]
        public async Task ExecuteBackupAsync_AutoFullDisabled_StaysIncrementalIndefinitely()
        {
            var store = new ConfigStore(_configDir);
            var engine = new BackupEngine(store);
            var job = CreateIncrementalJob(autoFull: false, everyNIncr: 1, keepFullCount: 5);

            File.WriteAllText(Path.Combine(_sourceDir, "f1.txt"), "1");
            var r1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, r1.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "f2.txt"), "2");
            var r2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r2.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "f3.txt"), "3");
            var r3 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r3.BackupType);
        }

        [Fact]
        public async Task ExecuteBackupAsync_AutoFullCombinedWithRetention_PrunesOldestChainAutomatically()
        {
            var store = new ConfigStore(_configDir);
            var engine = new BackupEngine(store);
            // Rotate to Full after every 1 Incremental, keep only 2 latest Full+Incr chains
            var job = CreateIncrementalJob(autoFull: true, everyNIncr: 1, keepFullCount: 2);

            // Chain 1: Full #1 + Incr #1
            File.WriteAllText(Path.Combine(_sourceDir, "file.txt"), "chain1-full");
            var full1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, full1.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "file_incr1.txt"), "chain1-incr-delta");
            var incr1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, incr1.BackupType);
            Assert.Equal(1, incr1.BackedUpFiles);

            // Chain 2: Full #2 (auto-promoted) + Incr #2
            File.WriteAllText(Path.Combine(_sourceDir, "file.txt"), "chain2-full-updated");
            var full2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, full2.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "file_incr2.txt"), "chain2-incr-delta");
            var incr2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, incr2.BackupType);
            Assert.Equal(1, incr2.BackedUpFiles);

            // Chain 3: Full #3 (auto-promoted) -> triggers retention (3 chains > KeepFullCount 2) -> Chain 1 deleted!
            File.WriteAllText(Path.Combine(_sourceDir, "file.txt"), "chain3-full-final");
            var full3 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, full3.BackupType);
            Assert.Equal(JobExecutionStatus.Success, full3.Status);

            var jobDestRoot = Path.Combine(_destDir, job.Name);
            var remainingDirs = Directory.GetDirectories(jobDestRoot).Select(Path.GetFileName).ToList();

            // Chain 1 (full1 + incr1) must be pruned
            Assert.DoesNotContain(full1.BackupSetName, remainingDirs);
            Assert.DoesNotContain(incr1.BackupSetName, remainingDirs);

            // Chain 2 (full2 + incr2) and Chain 3 (full3) must remain intact
            Assert.Contains(full2.BackupSetName, remainingDirs);
            Assert.Contains(incr2.BackupSetName, remainingDirs);
            Assert.Contains(full3.BackupSetName, remainingDirs);

            // Verify restore of latest point works cleanly
            var restoreEngine = new RestoreEngine(store);
            var res = await restoreEngine.RestoreToPointInTimeAsync(job, full3.BackupSetName, new RestoreOptions
            {
                TargetDirectory = _restoreDir,
                OverwriteExisting = true
            });
            Assert.True(res.Success);
            var restoredFile = Directory.GetFiles(_restoreDir, "file.txt", SearchOption.AllDirectories).Single();
            Assert.Equal("chain3-full-final", File.ReadAllText(restoredFile));
        }

        [Fact]
        public async Task ExecuteBackupAsync_ZeroIncrementalsThreshold_DisablesAutoFullRotation()
        {
            var store = new ConfigStore(_configDir);
            var engine = new BackupEngine(store);
            var job = CreateIncrementalJob(autoFull: true, everyNIncr: 0, keepFullCount: 5);

            File.WriteAllText(Path.Combine(_sourceDir, "z1.txt"), "1");
            var r1 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Full, r1.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "z2.txt"), "2");
            var r2 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r2.BackupType);

            File.WriteAllText(Path.Combine(_sourceDir, "z3.txt"), "3");
            var r3 = await engine.ExecuteBackupAsync(job, BackupType.Incremental);
            Assert.Equal(BackupType.Incremental, r3.BackupType);
        }

        [Fact]
        public void RetentionPolicy_LegacyJsonWithoutAutoFullFields_DeserializesWithAutoFullEnabledDefault()
        {
            const string legacyJson = "{\"Type\":0,\"KeepFullCount\":6,\"KeepDays\":30}";
            var policy = JsonConvert.DeserializeObject<RetentionPolicy>(legacyJson);

            Assert.NotNull(policy);
            Assert.Equal(RetentionType.KeepFullCount, policy.Type);
            Assert.Equal(6, policy.KeepFullCount);
            Assert.True(policy.AutoFullAfterIncrementals);
            Assert.Equal(6, policy.FullBackupEveryNIncrementals);
        }
    }
}

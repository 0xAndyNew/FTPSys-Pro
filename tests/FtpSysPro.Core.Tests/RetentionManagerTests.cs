using System;
using System.IO;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class RetentionManagerTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly ConfigStore _configStore;

        public RetentionManagerTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FtpSysPro_Retention_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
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
        public async Task KeepFullCount_ZeroPolluteDestination_NeverDeletesActiveBaseFullForIncrementals()
        {
            // Arrange: zero-pollute destination (NO .manifest.json files at destination!)
            // Chain 1 (old): Full1 + Incr1A
            // Chain 2 (active): Full2 + Incr2A + Incr2B + Incr2C
            // KeepFullCount = 1 => MUST keep Chain 2 intact (Full2 + 3 Incrs) and delete ONLY Chain 1 (Full1 + Incr1A)!
            var repo = Path.Combine(_tempRoot, "Repo1");
            var jobDir = Path.Combine(repo, "DailyJob");
            Directory.CreateDirectory(jobDir);

            string full1 = "DailyJob_20261101_020000_FULL.zip";
            string incr1a = "DailyJob_20261102_020000_INCR.zip";
            string full2 = "DailyJob_20261103_020000_FULL.zip";
            string incr2a = "DailyJob_20261104_020000_INCR.zip";
            string incr2b = "DailyJob_20261105_020000_INCR.zip";
            string incr2c = "DailyJob_20261106_020000_INCR.zip";

            foreach (var name in new[] { full1, incr1a, full2, incr2a, incr2b, incr2c })
                File.WriteAllText(Path.Combine(jobDir, name), "zip-placeholder");

            var jobId = "job-ret-1";
            // Also seed local catalog manifests to verify deleted chain manifests are cleaned up locally
            _configStore.SaveLocalManifest(new BackupSetManifest { BackupSetId = Path.GetFileNameWithoutExtension(full1), JobId = jobId, BackupType = BackupType.Full, CreatedUtc = new DateTime(2026, 11, 1, 2, 0, 0, DateTimeKind.Utc) });
            _configStore.SaveLocalManifest(new BackupSetManifest { BackupSetId = Path.GetFileNameWithoutExtension(incr1a), JobId = jobId, BackupType = BackupType.Incremental, BaseFullBackupSetId = Path.GetFileNameWithoutExtension(full1), CreatedUtc = new DateTime(2026, 11, 2, 2, 0, 0, DateTimeKind.Utc) });
            _configStore.SaveLocalManifest(new BackupSetManifest { BackupSetId = Path.GetFileNameWithoutExtension(full2), JobId = jobId, BackupType = BackupType.Full, CreatedUtc = new DateTime(2026, 11, 3, 2, 0, 0, DateTimeKind.Utc) });

            using (var dest = new LocalDestination(repo))
            {
                var manager = new RetentionManager(dest, _configStore, jobId);
                var policy = new RetentionPolicy
                {
                    Type = RetentionType.KeepFullCount,
                    KeepFullCount = 1
                };

                // Act
                int deleted = await manager.ApplyRetentionAsync("DailyJob", policy);

                // Assert: only Chain 1 (2 files) deleted; Full2 + ALL 3 incrementals survive!
                Assert.Equal(2, deleted);
                Assert.False(File.Exists(Path.Combine(jobDir, full1)));
                Assert.False(File.Exists(Path.Combine(jobDir, incr1a)));
                Assert.True(File.Exists(Path.Combine(jobDir, full2)));
                Assert.True(File.Exists(Path.Combine(jobDir, incr2a)));
                Assert.True(File.Exists(Path.Combine(jobDir, incr2b)));
                Assert.True(File.Exists(Path.Combine(jobDir, incr2c)));

                // Verify local catalog stayed in sync (old manifests removed, active Full2 preserved)
                var remainingLocal = _configStore.LoadLocalManifests(jobId);
                Assert.Single(remainingLocal);
                Assert.Equal(Path.GetFileNameWithoutExtension(full2), remainingLocal[0].BackupSetId);
            }
        }

        [Fact]
        public async Task KeepDays_ZeroPolluteDestination_PreservesOldBaseFullWhileRecentIncrementalExists()
        {
            // Arrange:
            // Chain 1: Full (30 days ago) + Incr (25 days ago) => entirely older than KeepDays=7 => DELETE
            // Chain 2: Full (10 days ago) + Incr (1 day ago) => newest in chain is 1 day old => KEEP ENTIRE CHAIN!
            var repo = Path.Combine(_tempRoot, "Repo2");
            var jobDir = Path.Combine(repo, "KeepDaysJob");
            Directory.CreateDirectory(jobDir);

            var now = DateTime.UtcNow;
            string oldFull = $"KeepDaysJob_{now.AddDays(-30):yyyyMMdd_HHmmss}_FULL";
            string oldIncr = $"KeepDaysJob_{now.AddDays(-25):yyyyMMdd_HHmmss}_INCR";
            string activeFull = $"KeepDaysJob_{now.AddDays(-10):yyyyMMdd_HHmmss}_FULL";
            string recentIncr = $"KeepDaysJob_{now.AddDays(-1):yyyyMMdd_HHmmss}_INCR";

            foreach (var dir in new[] { oldFull, oldIncr, activeFull, recentIncr })
            {
                var p = Path.Combine(jobDir, dir);
                Directory.CreateDirectory(p);
                File.WriteAllText(Path.Combine(p, "data.txt"), "payload");
            }

            using (var dest = new LocalDestination(repo))
            {
                var manager = new RetentionManager(dest);
                var policy = new RetentionPolicy
                {
                    Type = RetentionType.KeepDays,
                    KeepDays = 7
                };

                int deleted = await manager.ApplyRetentionAsync("KeepDaysJob", policy);

                Assert.Equal(2, deleted);
                Assert.False(Directory.Exists(Path.Combine(jobDir, oldFull)));
                Assert.False(Directory.Exists(Path.Combine(jobDir, oldIncr)));
                Assert.True(Directory.Exists(Path.Combine(jobDir, activeFull)));
                Assert.True(Directory.Exists(Path.Combine(jobDir, recentIncr)));
            }
        }
    }
}

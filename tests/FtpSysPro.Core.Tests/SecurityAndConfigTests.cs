using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class SecurityAndConfigTests : IDisposable
    {
        private readonly string _tempRoot;

        public SecurityAndConfigTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "FtpSysPro_SecTest_" + Guid.NewGuid().ToString("N"));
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
        public void PipeSecurity_OptionA_AllowsOnlySystemAndAdmins_DeniesNetworkAndAnonymous()
        {
            var sec = PipeServer.BuildPipeSecurity(restrictToAdmins: true);
            var rules = sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<PipeAccessRule>()
                .ToList();

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var authUsersSid = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
            var anonSid = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);

            Assert.Contains(rules, r => r.IdentityReference.Equals(systemSid) && r.AccessControlType == AccessControlType.Allow);
            Assert.Contains(rules, r => r.IdentityReference.Equals(adminsSid) && r.AccessControlType == AccessControlType.Allow);
            Assert.Contains(rules, r => r.IdentityReference.Equals(networkSid) && r.AccessControlType == AccessControlType.Deny);
            Assert.Contains(rules, r => r.IdentityReference.Equals(anonSid) && r.AccessControlType == AccessControlType.Deny);

            // AuthenticatedUsers MUST NOT be granted pipe access under Option A!
            Assert.DoesNotContain(rules, r => r.IdentityReference.Equals(authUsersSid));
        }

        [Fact]
        public void PipeSecurity_AllLocalUsers_AllowsBuiltinUsersReadWrite_AndStillDeniesNetworkAndAnonymous()
        {
            var sec = PipeServer.BuildPipeSecurity(restrictToAdmins: false);
            var rules = sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
                .Cast<PipeAccessRule>()
                .ToList();

            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            var interactiveSid = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
            var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
            var anonSid = new SecurityIdentifier(WellKnownSidType.AnonymousSid, null);

            Assert.Contains(rules, r => r.IdentityReference.Equals(systemSid) && r.AccessControlType == AccessControlType.Allow);
            Assert.Contains(rules, r => r.IdentityReference.Equals(adminsSid) && r.AccessControlType == AccessControlType.Allow);
            Assert.Contains(rules, r => r.IdentityReference.Equals(usersSid) && r.AccessControlType == AccessControlType.Allow && (r.PipeAccessRights & PipeAccessRights.ReadWrite) == PipeAccessRights.ReadWrite && (r.PipeAccessRights & PipeAccessRights.ChangePermissions) == 0);
            Assert.Contains(rules, r => r.IdentityReference.Equals(interactiveSid) && r.AccessControlType == AccessControlType.Allow && (r.PipeAccessRights & PipeAccessRights.ReadWrite) == PipeAccessRights.ReadWrite && (r.PipeAccessRights & PipeAccessRights.ChangePermissions) == 0);
            Assert.Contains(rules, r => r.IdentityReference.Equals(networkSid) && r.AccessControlType == AccessControlType.Deny);
            Assert.Contains(rules, r => r.IdentityReference.Equals(anonSid) && r.AccessControlType == AccessControlType.Deny);
        }

        [Fact]
        public void StartupTaskHelper_BuildAllUsersTaskXml_UsesBuiltinUsersGroupParallelAndNoTimeLimit()
        {
            var xml = StartupTaskHelper.BuildAllUsersTaskXml(@"C:\Program Files\FTPSys Pro\FtpSysPro.Manager.exe", minimized: true);

            Assert.Contains($"<GroupId>{StartupTaskHelper.BuiltinUsersGroupSid}</GroupId>", xml);
            Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml);
            Assert.Contains("<MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>", xml);
            Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
            Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
            Assert.Contains("<Arguments>--minimized</Arguments>", xml);
            Assert.Contains(@"<Command>C:\Program Files\FTPSys Pro\FtpSysPro.Manager.exe</Command>", xml);
            Assert.DoesNotContain("<UserId>", xml);
        }

        [Fact]
        public void StartupTaskHelper_BuildAllUsersTaskXml_OmitsArgumentsWhenNotMinimizedAndEscapesPath()
        {
            var xml = StartupTaskHelper.BuildAllUsersTaskXml(@"C:\Tools\Backup & Restore\FtpSysPro.Manager.exe", minimized: false);

            Assert.DoesNotContain("<Arguments>", xml);
            Assert.Contains(@"<Command>C:\Tools\Backup &amp; Restore\FtpSysPro.Manager.exe</Command>", xml);
            Assert.Contains(@"<WorkingDirectory>C:\Tools\Backup &amp; Restore</WorkingDirectory>", xml);
        }

        [Fact]
        public void SecretProtector_ProtectAndTryUnprotect_RoundTripsAndDetectsCorruption()
        {
            const string secret = "P@ssw0rd!TiếngViệt#2026";
            var cipher = SecretProtector.Protect(secret);
            Assert.NotEqual(secret, cipher);

            Assert.True(SecretProtector.TryUnprotect(cipher, out var plain, out var err));
            Assert.Null(err);
            Assert.Equal(secret, plain);

            // Corrupted ciphertext must return false with error
            Assert.False(SecretProtector.TryUnprotect("not-valid-base64!!!", out var badPlain, out var badErr));
            Assert.NotNull(badErr);
            Assert.Equal(string.Empty, badPlain);
        }

        [Fact]
        public void ConfigStore_Sanitize_BlocksTraversalAndWindowsReservedNames()
        {
            Assert.DoesNotContain("..", ConfigStore.Sanitize("../../Windows/System32"));
            Assert.DoesNotContain("/", ConfigStore.Sanitize("a/b/c"));
            Assert.DoesNotContain("\\", ConfigStore.Sanitize(@"a\b\c"));
            Assert.NotEqual("CON", ConfigStore.Sanitize("CON"), StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("NUL", ConfigStore.Sanitize("NUL"), StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("COM1", ConfigStore.Sanitize("COM1"), StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual("..", ConfigStore.Sanitize(".."));
            Assert.NotEqual(".", ConfigStore.Sanitize("."));
        }

        [Fact]
        public void JsonDeserialization_ListProperties_ReplaceInsteadOfAppendingDefaults()
        {
            // Bug regression: BackupJob.ExcludePatterns and ScheduleDefinition.DaysOfWeek have default items.
            // Deserializing JSON with custom/empty lists must NOT append to default items!
            var original = new BackupJob
            {
                Name = "CustomListJob",
                ExcludePatterns = new List<string> { "*.custom" },
                Schedules = new List<ScheduleDefinition>
                {
                    new ScheduleDefinition
                    {
                        IntervalType = ScheduleIntervalType.Weekly,
                        DaysOfWeek = new List<int> { 2 }
                    }
                }
            };

            var json = JsonConvert.SerializeObject(original);
            var restored = JsonConvert.DeserializeObject<BackupJob>(json);

            Assert.Single(restored.ExcludePatterns);
            Assert.Equal("*.custom", restored.ExcludePatterns[0]);
            Assert.Single(restored.Schedules);
            Assert.Single(restored.Schedules[0].DaysOfWeek);
            Assert.Equal(2, restored.Schedules[0].DaysOfWeek[0]);

            // Empty ExcludePatterns should remain empty after deserialization
            original.ExcludePatterns.Clear();
            var emptyJson = JsonConvert.SerializeObject(original);
            var restoredEmpty = JsonConvert.DeserializeObject<BackupJob>(emptyJson);
            Assert.Empty(restoredEmpty.ExcludePatterns);
        }

        [Fact]
        public async Task ConfigStore_ConcurrentUpdateConfig_PreservesAllUpdatesAtomically()
        {
            var store = new ConfigStore(Path.Combine(_tempRoot, "cfg"));
            var initial = new AppConfig();
            store.SaveConfig(initial);

            // Launch 10 concurrent writers adding distinct jobs via atomic UpdateConfig
            var tasks = Enumerable.Range(1, 10).Select(i => Task.Run(() =>
            {
                store.UpdateConfig(cfg =>
                {
                    cfg.Jobs.Add(new BackupJob { Id = $"job-{i}", Name = $"Job {i}" });
                });
            })).ToArray();

            await Task.WhenAll(tasks);

            var finalCfg = store.LoadConfig();
            Assert.Equal(10, finalCfg.Jobs.Count);
        }

        [Fact]
        public void LocalDestination_ResolvePath_BlocksTraversalAndHandlesBaseRoot()
        {
            var baseDir = Path.Combine(_tempRoot, "LocalDestBase");
            Directory.CreateDirectory(baseDir);

            using (var dest = new LocalDestination(baseDir))
            {
                var valid = dest.ResolvePath("SubJob/file.zip");
                Assert.StartsWith(baseDir, valid, StringComparison.OrdinalIgnoreCase);

                Assert.Throws<UnauthorizedAccessException>(() => dest.ResolvePath("../../outside.txt"));
                Assert.Throws<UnauthorizedAccessException>(() => dest.ResolvePath(@"..\sibling\evil.txt"));
                Assert.Throws<UnauthorizedAccessException>(() => dest.ResolvePath(@"C:\Windows\System32\cmd.exe"));
            }
        }
    }
}

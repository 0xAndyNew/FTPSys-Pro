using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;

namespace FtpSysPro.Core.Config
{
    public class ConfigStore
    {
        private static readonly JsonSerializerSettings DeserializeSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        private const long MaxIndividualLogBytes = 20 * 1024 * 1024; // 20 MB cap before rotating .old

        private readonly string _baseDirectory;
        private readonly string _configFilePath;
        private readonly string _historyDirectory;
        private readonly string _catalogDirectory;
        private readonly string _logsDirectory;
        private readonly string _tempDirectory;
        private readonly string _mutexSuffix;
        private readonly object _syncLock = new object();
        private bool _directoriesInitialized;

        public ConfigStore(string customBaseDirectory = null)
        {
            if (string.IsNullOrEmpty(customBaseDirectory))
            {
                var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                _baseDirectory = Path.GetFullPath(Path.Combine(programData, "FtpSysPro"));
            }
            else
            {
                _baseDirectory = Path.GetFullPath(customBaseDirectory);
            }

            _configFilePath = Path.Combine(_baseDirectory, "config.json");
            _historyDirectory = Path.Combine(_baseDirectory, "history");
            _catalogDirectory = Path.Combine(_baseDirectory, "catalog");
            _logsDirectory = Path.Combine(_baseDirectory, "logs");
            _tempDirectory = Path.Combine(_baseDirectory, "temp");
            _mutexSuffix = ComputeMutexHash(_baseDirectory);

            EnsureDirectories();
        }

        public string BaseDirectory => _baseDirectory;
        public string HistoryDirectory => _historyDirectory;
        public string CatalogDirectory => _catalogDirectory;
        public string LogsDirectory => _logsDirectory;
        public string JobLogsDirectory => Path.Combine(_logsDirectory, "jobs");
        public string TempDirectory => _tempDirectory;

        private static string ComputeMutexHash(string path)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(path.TrimEnd('\\', '/').ToUpperInvariant()));
                return BitConverter.ToString(bytes, 0, 8).Replace("-", "");
            }
        }

        private Mutex AcquireCrossProcessMutex(out bool acquired)
        {
            acquired = false;
            Mutex mutex = null;

            try
            {
                // Prefer Global\ so Service (Session 0) and Manager (any local user session) coordinate cleanly.
                var mutexSec = new MutexSecurity();
                mutexSec.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    MutexRights.FullControl,
                    AccessControlType.Allow));
                mutexSec.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    MutexRights.FullControl,
                    AccessControlType.Allow));
                mutexSec.AddAccessRule(new MutexAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    MutexRights.Modify | MutexRights.Synchronize,
                    AccessControlType.Allow));

                try
                {
                    mutex = MutexAcl.Create(false, "Global\\FtpSysPro_Cfg_" + _mutexSuffix, out _, mutexSec);
                }
                catch (UnauthorizedAccessException)
                {
                    // Fallback to Local\ when running under a restricted/non-admin test runner
                    mutex = new Mutex(false, "Local\\FtpSysPro_Cfg_" + _mutexSuffix);
                }
                catch (PlatformNotSupportedException)
                {
                    mutex = new Mutex(false, "Local\\FtpSysPro_Cfg_" + _mutexSuffix);
                }

                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(15));
                }
                catch (AbandonedMutexException)
                {
                    // Previous owner terminated unexpectedly; we now safely own the mutex
                    acquired = true;
                }
            }
            catch
            {
                mutex?.Dispose();
                mutex = null;
                acquired = false;
            }

            return mutex;
        }

        private T ExecuteWithLock<T>(Func<T> func)
        {
            lock (_syncLock)
            {
                Mutex mutex = null;
                bool acquired = false;
                try
                {
                    mutex = AcquireCrossProcessMutex(out acquired);
                    if (mutex != null && !acquired)
                    {
                        throw new TimeoutException("Timed out waiting for cross-process configuration lock.");
                    }
                    return func();
                }
                finally
                {
                    if (mutex != null)
                    {
                        if (acquired)
                        {
                            try { mutex.ReleaseMutex(); } catch { }
                        }
                        mutex.Dispose();
                    }
                }
            }
        }

        private void ExecuteWithLock(Action action)
        {
            ExecuteWithLock(() =>
            {
                action();
                return true;
            });
        }

        public void EnsureDirectories()
        {
            bool applyAcl = !_directoriesInitialized;
            EnsureDirectoryWithAcl(_baseDirectory, applyAcl);
            EnsureDirectoryWithAcl(_historyDirectory, applyAcl);
            EnsureDirectoryWithAcl(_catalogDirectory, applyAcl);
            EnsureDirectoryWithAcl(_logsDirectory, applyAcl);
            EnsureDirectoryWithAcl(JobLogsDirectory, applyAcl);
            EnsureDirectoryWithAcl(_tempDirectory, applyAcl);
            _directoriesInitialized = true;
        }

        private static void EnsureDirectoryWithAcl(string path, bool applyAclIfProgramData)
        {
            bool created = false;
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                created = true;
            }

            if (!applyAclIfProgramData && !created)
                return;

            try
            {
                var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                bool isProgramData = !string.IsNullOrEmpty(commonData) &&
                                     path.StartsWith(commonData, StringComparison.OrdinalIgnoreCase);

                if (isProgramData)
                {
                    var dInfo = new DirectoryInfo(path);
                    var sec = dInfo.GetAccessControl();

                    // Disable inheritance and strip non-admin rules so standard users cannot read DPAPI config.json
                    sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

                    var existingRules = sec.GetAccessRules(true, true, typeof(SecurityIdentifier));
                    foreach (FileSystemAccessRule rule in existingRules)
                    {
                        sec.RemoveAccessRuleSpecific(rule);
                    }

                    // LocalSystem: FullControl
                    sec.AddAccessRule(new FileSystemAccessRule(
                        new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));

                    // Built-in Administrators: FullControl
                    sec.AddAccessRule(new FileSystemAccessRule(
                        new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                        FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));

                    // Built-in Users: Modify so any local user session can open Manager, view logs/history, and manage jobs
                    sec.AddAccessRule(new FileSystemAccessRule(
                        new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                        FileSystemRights.Modify | FileSystemRights.Synchronize,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));

                    dInfo.SetAccessControl(sec);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Cannot change ACL when not running elevated; do not mask directory creation
            }
            catch
            {
                // Ignore ACL update errors on non-NTFS/unsupported filesystems
            }
        }

        public AppConfig LoadConfig()
        {
            return ExecuteWithLock(LoadConfigUnlocked);
        }

        private AppConfig LoadConfigUnlocked()
        {
            var backup = _configFilePath + ".bak";

            if (!File.Exists(_configFilePath))
            {
                if (File.Exists(backup))
                {
                    var recovered = TryReadConfigFile(backup);
                    if (recovered != null)
                        return recovered;
                }

                var fresh = new AppConfig();
                SaveConfigUnlocked(fresh);
                return fresh;
            }

            Exception lastIoError = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var json = ReadAllTextShared(_configFilePath);
                    var cfg = JsonConvert.DeserializeObject<AppConfig>(json, DeserializeSettings);
                    if (cfg != null)
                        return cfg;

                    // Null JSON ("null" or empty file) -> try backup
                    break;
                }
                catch (JsonException)
                {
                    // File is corrupted JSON -> fall back to .bak
                    break;
                }
                catch (IOException ex)
                {
                    lastIoError = ex;
                    Thread.Sleep(50 * (attempt + 1));
                }
            }

            if (File.Exists(backup))
            {
                var recovered = TryReadConfigFile(backup);
                if (recovered != null)
                    return recovered;
            }

            if (lastIoError != null)
            {
                throw new IOException("Unable to read configuration file due to concurrent access: " + lastIoError.Message, lastIoError);
            }

            throw new InvalidDataException($"Configuration file '{_configFilePath}' and its backup could not be parsed. Refusing to overwrite with an empty configuration.");
        }

        private static AppConfig TryReadConfigFile(string path)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var json = ReadAllTextShared(path);
                    return JsonConvert.DeserializeObject<AppConfig>(json, DeserializeSettings);
                }
                catch (IOException)
                {
                    Thread.Sleep(50 * (attempt + 1));
                }
                catch
                {
                    return null;
                }
            }
            return null;
        }

        public void SaveConfig(AppConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            ExecuteWithLock(() => SaveConfigUnlocked(config));
        }

        private void SaveConfigUnlocked(AppConfig config)
        {
            EnsureDirectories();
            var json = JsonConvert.SerializeObject(config, Formatting.Indented);
            WriteAtomic(_configFilePath, json, createBackup: true);
        }

        /// <summary>
        /// Atomically loads the latest configuration under a cross-process lock, applies a mutation,
        /// and persists the updated configuration without losing concurrent edits.
        /// </summary>
        public AppConfig UpdateConfig(Action<AppConfig> mutator)
        {
            if (mutator == null) throw new ArgumentNullException(nameof(mutator));

            return ExecuteWithLock(() =>
            {
                var cfg = LoadConfigUnlocked();
                mutator(cfg);
                SaveConfigUnlocked(cfg);
                return cfg;
            });
        }

        public void SaveHistoryRecord(BackupRunResult result)
        {
            if (result == null) return;

            ExecuteWithLock(() =>
            {
                EnsureDirectories();
                var jobHistDir = GetSafeChildPath(_historyDirectory, Sanitize(result.JobId));
                if (!Directory.Exists(jobHistDir))
                    Directory.CreateDirectory(jobHistDir);

                var safeRunId = Sanitize(string.IsNullOrEmpty(result.RunId) ? Guid.NewGuid().ToString("N") : result.RunId);
                var file = GetSafeChildPath(jobHistDir, $"{result.StartTimeUtc:yyyyMMdd_HHmmss}_{safeRunId}.json");
                var json = JsonConvert.SerializeObject(result, Formatting.Indented);
                WriteAtomic(file, json, createBackup: false);

                // Enforce KeepHistoryRecords cap so history directory never grows unbounded
                try
                {
                    int maxKeep = 500;
                    if (File.Exists(_configFilePath))
                    {
                        var cfg = TryReadConfigFile(_configFilePath);
                        if (cfg?.Settings != null && cfg.Settings.KeepHistoryRecords > 0)
                            maxKeep = Math.Max(20, cfg.Settings.KeepHistoryRecords);
                    }

                    var allHistFiles = Directory.GetFiles(jobHistDir, "*.json");
                    if (allHistFiles.Length > maxKeep)
                    {
                        Array.Sort(allHistFiles, StringComparer.OrdinalIgnoreCase);
                        int toRemove = allHistFiles.Length - maxKeep;
                        for (int i = 0; i < toRemove; i++)
                        {
                            try { File.Delete(allHistFiles[i]); } catch { }
                        }
                    }
                }
                catch { }
            });
        }

        public List<BackupRunResult> LoadHistoryRecords(string jobId = null, int maxCount = 200)
        {
            var results = new List<BackupRunResult>();
            if (maxCount <= 0) return results;

            return ExecuteWithLock(() =>
            {
                if (!Directory.Exists(_historyDirectory))
                    return results;

                IEnumerable<string> files;
                if (!string.IsNullOrEmpty(jobId))
                {
                    var jobHistDir = GetSafeChildPath(_historyDirectory, Sanitize(jobId));
                    if (!Directory.Exists(jobHistDir))
                        return results;
                    files = Directory.GetFiles(jobHistDir, "*.json");
                }
                else
                {
                    files = Directory.GetFiles(_historyDirectory, "*.json", SearchOption.AllDirectories);
                }

                // Sort by filename (yyyyMMdd_HHmmss_runId.json) descending so global history is truly chronological
                var orderedFiles = files
                    .OrderByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

                foreach (var f in orderedFiles)
                {
                    try
                    {
                        var json = ReadAllTextShared(f);
                        var r = JsonConvert.DeserializeObject<BackupRunResult>(json, DeserializeSettings);
                        if (r != null)
                        {
                            results.Add(r);
                            if (results.Count >= maxCount)
                                break;
                        }
                    }
                    catch
                    {
                        // Ignore corrupt history files
                    }
                }

                return results;
            });
        }

        public void ClearHistory(string jobId = null)
        {
            ExecuteWithLock(() =>
            {
                if (!Directory.Exists(_historyDirectory))
                    return;

                if (!string.IsNullOrEmpty(jobId))
                {
                    var jobHistDir = GetSafeChildPath(_historyDirectory, Sanitize(jobId));
                    if (Directory.Exists(jobHistDir))
                    {
                        try { Directory.Delete(jobHistDir, true); } catch { }
                    }
                }
                else
                {
                    try
                    {
                        var di = new DirectoryInfo(_historyDirectory);
                        foreach (var file in di.GetFiles()) { try { file.Delete(); } catch { } }
                        foreach (var dir in di.GetDirectories()) { try { dir.Delete(true); } catch { } }
                    }
                    catch { }
                }
            });
        }

        public void DeleteJobData(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return;

            ExecuteWithLock(() =>
            {
                var safeId = Sanitize(jobId);

                // 1. Clear history records
                var jobHistDir = GetSafeChildPath(_historyDirectory, safeId);
                if (Directory.Exists(jobHistDir))
                {
                    try { Directory.Delete(jobHistDir, true); } catch { }
                }

                // 2. Clear job-specific log and rotated .old log
                var logPath = GetSafeChildPath(JobLogsDirectory, $"{safeId}.log");
                if (File.Exists(logPath))
                {
                    try { File.Delete(logPath); } catch { }
                }
                var oldLogPath = logPath + ".old";
                if (File.Exists(oldLogPath))
                {
                    try { File.Delete(oldLogPath); } catch { }
                }

                // 3. Clear catalog manifests
                var catDir = GetSafeChildPath(_catalogDirectory, safeId);
                if (Directory.Exists(catDir))
                {
                    try { Directory.Delete(catDir, true); } catch { }
                }
            });
        }

        public void CleanOrphanedJobData(IEnumerable<string> activeJobIds)
        {
            // Never wipe everything if caller passed null (e.g. failed config load)
            if (activeJobIds == null) return;

            var activeSet = new HashSet<string>(
                activeJobIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(Sanitize),
                StringComparer.OrdinalIgnoreCase);

            ExecuteWithLock(() =>
            {
                try
                {
                    if (Directory.Exists(_historyDirectory))
                    {
                        foreach (var dir in Directory.GetDirectories(_historyDirectory))
                        {
                            var dirName = Path.GetFileName(dir);
                            if (!activeSet.Contains(dirName))
                            {
                                try { Directory.Delete(dir, true); } catch { }
                            }
                        }
                    }

                    if (Directory.Exists(_catalogDirectory))
                    {
                        foreach (var dir in Directory.GetDirectories(_catalogDirectory))
                        {
                            var dirName = Path.GetFileName(dir);
                            if (!activeSet.Contains(dirName))
                            {
                                try { Directory.Delete(dir, true); } catch { }
                            }
                        }
                    }

                    if (Directory.Exists(JobLogsDirectory))
                    {
                        foreach (var file in Directory.GetFiles(JobLogsDirectory, "*.log"))
                        {
                            var fileJobId = Path.GetFileNameWithoutExtension(file);
                            if (!activeSet.Contains(fileJobId))
                            {
                                try { File.Delete(file); } catch { }
                            }
                        }
                        foreach (var file in Directory.GetFiles(JobLogsDirectory, "*.log.old"))
                        {
                            var name = Path.GetFileName(file);
                            var fileJobId = name.EndsWith(".log.old", StringComparison.OrdinalIgnoreCase)
                                ? name.Substring(0, name.Length - ".log.old".Length)
                                : Path.GetFileNameWithoutExtension(file);
                            if (!activeSet.Contains(fileJobId))
                            {
                                try { File.Delete(file); } catch { }
                            }
                        }
                    }
                }
                catch { }
            });
        }

        public string GetJobLogFilePath(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return null;
            return GetSafeChildPath(JobLogsDirectory, $"{Sanitize(jobId)}.log");
        }

        public void AppendJobLog(string jobId, string jobName, string level, string message, DateTime? timestampUtc = null)
        {
            if (string.IsNullOrEmpty(jobId)) return;
            try
            {
                EnsureDirectories();
                var filePath = GetJobLogFilePath(jobId);
                var ts = (timestampUtc ?? DateTime.UtcNow).ToLocalTime();
                string tag = string.IsNullOrEmpty(level) ? "INF" : level.Trim().ToUpperInvariant();
                if (tag.Length > 3) tag = tag.Substring(0, 3);
                string line = $"{ts:yyyy-MM-dd HH:mm:ss.fff zzz} [{tag}] [Job '{jobName ?? jobId}'] {message}";

                ExecuteWithLock(() => AppendLineSharedWithRotation(filePath, line));
            }
            catch
            {
                // Silently ignore logging failures to not disrupt operations
            }
        }

        public string RestoreLogFilePath => Path.Combine(LogsDirectory, "restore.log");

        public void AppendRestoreLog(string level, string message, string jobId = null, string jobName = null, string backupSetId = null, string targetDir = null, DateTime? timestampUtc = null)
        {
            try
            {
                EnsureDirectories();
                var ts = (timestampUtc ?? DateTime.UtcNow).ToLocalTime();
                string tag = string.IsNullOrEmpty(level) ? "INF" : level.Trim().ToUpperInvariant();
                if (tag.Length > 3) tag = tag.Substring(0, 3);

                var details = new List<string>();
                if (!string.IsNullOrEmpty(jobName)) details.Add($"Job '{jobName}'");
                if (!string.IsNullOrEmpty(backupSetId)) details.Add($"Set: {backupSetId}");
                if (!string.IsNullOrEmpty(targetDir)) details.Add($"Target: {targetDir}");

                string context = details.Count > 0 ? " [" + string.Join(", ", details) + "]" : "";
                string line = $"{ts:yyyy-MM-dd HH:mm:ss} [{tag}] [RESTORE]{context} {message}";

                ExecuteWithLock(() => AppendLineSharedWithRotation(RestoreLogFilePath, line));
            }
            catch { }
        }

        public string ReadRestoreLog(int maxLines = 1000)
        {
            if (maxLines <= 0) return string.Empty;
            try
            {
                if (!File.Exists(RestoreLogFilePath)) return string.Empty;

                var tail = new Queue<string>(Math.Min(maxLines, 2048));
                using (var fs = new FileStream(RestoreLogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (tail.Count >= maxLines)
                            tail.Dequeue();
                        tail.Enqueue(line);
                    }
                }

                return string.Join(Environment.NewLine, tail);
            }
            catch
            {
                return string.Empty;
            }
        }

        public void ClearJobLog(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return;
            try
            {
                ExecuteWithLock(() =>
                {
                    var filePath = GetJobLogFilePath(jobId);
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                    }
                });
            }
            catch { }
        }

        public void EnsureJobLogPopulated(BackupJob job)
        {
            if (job == null || string.IsNullOrEmpty(job.Id)) return;
            try
            {
                EnsureDirectories();
                var filePath = GetJobLogFilePath(job.Id);

                // Quick non-locking check before taking cross-process lock
                if (File.Exists(filePath) && new FileInfo(filePath).Length > 0)
                    return;

                ExecuteWithLock(() =>
                {
                    if (File.Exists(filePath) && new FileInfo(filePath).Length > 0)
                        return;

                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    var lines = new List<string>();

                    // 1. Synthesize from existing history records
                    var historyRecords = LoadHistoryRecordsUnlocked(job.Id, 500);
                    if (historyRecords.Count > 0)
                    {
                        historyRecords.Reverse(); // Chronological (oldest -> newest)

                        foreach (var rec in historyRecords)
                        {
                            var start = rec.StartTimeUtc.ToLocalTime();
                            var end = rec.EndTimeUtc.ToLocalTime();
                            string modeStr = rec.BackupType == BackupType.Full ? "Full" : "Incremental";

                            AddUniqueLine(lines, seen, $"{start:yyyy-MM-dd HH:mm:ss.fff zzz} [INF] [Job '{job.Name}'] Bắt đầu sao lưu ({modeStr})...");
                            if (!string.IsNullOrEmpty(rec.BackupSetName))
                            {
                                AddUniqueLine(lines, seen, $"{start:yyyy-MM-dd HH:mm:ss.fff zzz} [INF] [Job '{job.Name}'] Bộ sao lưu: {rec.BackupSetName}");
                            }
                            if (rec.Warnings != null)
                            {
                                foreach (var w in rec.Warnings)
                                {
                                    string cleanW = (w ?? string.Empty).Replace("\r\n", " ").Replace("\n", " ");
                                    AddUniqueLine(lines, seen, $"{start:yyyy-MM-dd HH:mm:ss.fff zzz} [WRN] [Job '{job.Name}'] Cảnh báo: {cleanW}");
                                }
                            }
                            if (rec.Errors != null)
                            {
                                foreach (var err in rec.Errors)
                                {
                                    string cleanErr = (err ?? string.Empty).Replace("\r\n", " ").Replace("\n", " ");
                                    AddUniqueLine(lines, seen, $"{end:yyyy-MM-dd HH:mm:ss.fff zzz} [ERR] [Job '{job.Name}'] Lỗi: {cleanErr}");
                                }
                            }

                            string statusTag = rec.Status == JobExecutionStatus.Failed ? "ERR"
                                : rec.Status == JobExecutionStatus.Warning ? "WRN" : "INF";

                            string durStr = rec.Duration.TotalSeconds >= 1
                                ? $"{(int)rec.Duration.TotalMinutes}m {rec.Duration.Seconds}s"
                                : $"{rec.Duration.TotalSeconds:F1}s";

                            AddUniqueLine(lines, seen,
                                $"{end:yyyy-MM-dd HH:mm:ss.fff zzz} [{statusTag}] [Job '{job.Name}'] Hoàn tất với trạng thái {rec.Status}: {rec.Message} (Thời lượng: {durStr}, Đã quét: {rec.ScannedFiles:N0} tệp, Sao lưu: {rec.BackedUpFiles:N0} tệp)");
                        }
                    }

                    // 2. Also pull matching lines from service-*.log using shared read (never locks active Serilog file)
                    try
                    {
                        if (Directory.Exists(_logsDirectory))
                        {
                            var serviceLogs = Directory.GetFiles(_logsDirectory, "service-*.log");
                            Array.Sort(serviceLogs, StringComparer.OrdinalIgnoreCase);
                            foreach (var slog in serviceLogs)
                            {
                                using (var fs = new FileStream(slog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                                using (var reader = new StreamReader(fs, Encoding.UTF8))
                                {
                                    string sline;
                                    while ((sline = reader.ReadLine()) != null)
                                    {
                                        if (sline.IndexOf($"[Job '{job.Name}']", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sline.IndexOf(job.Id, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            sline.IndexOf($"job '{job.Name}'", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            AddUniqueLine(lines, seen, sline);
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    if (lines.Count > 0)
                    {
                        // Transitive key-based stable sort by leading timestamp (InvariantCulture)
                        var ordered = lines
                            .Select((text, index) => new { Text = text, Index = index, Key = TryExtractTimestamp(text) })
                            .OrderBy(x => x.Key)
                            .ThenBy(x => x.Index)
                            .Select(x => x.Text)
                            .ToList();

                        WriteAtomic(filePath, string.Join(Environment.NewLine, ordered) + Environment.NewLine, createBackup: false);
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[ConfigStore] Error ensuring job log: " + ex.Message);
            }
        }

        private List<BackupRunResult> LoadHistoryRecordsUnlocked(string jobId, int maxCount)
        {
            var results = new List<BackupRunResult>();
            var jobHistDir = GetSafeChildPath(_historyDirectory, Sanitize(jobId));
            if (!Directory.Exists(jobHistDir))
                return results;

            var orderedFiles = Directory.GetFiles(jobHistDir, "*.json")
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

            foreach (var f in orderedFiles)
            {
                try
                {
                    var json = ReadAllTextShared(f);
                    var r = JsonConvert.DeserializeObject<BackupRunResult>(json, DeserializeSettings);
                    if (r != null)
                    {
                        results.Add(r);
                        if (results.Count >= maxCount)
                            break;
                    }
                }
                catch { }
            }

            return results;
        }

        private static void AddUniqueLine(List<string> lines, HashSet<string> seen, string line)
        {
            if (seen.Add(line))
                lines.Add(line);
        }

        private static DateTime TryExtractTimestamp(string line)
        {
            if (!string.IsNullOrEmpty(line) && line.Length >= 19 &&
                DateTime.TryParseExact(
                    line.Substring(0, 19),
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var dt))
            {
                return dt;
            }
            return DateTime.MaxValue;
        }

        public void SaveLocalManifest(BackupSetManifest manifest)
        {
            if (manifest == null) return;

            ExecuteWithLock(() =>
            {
                EnsureDirectories();
                var jobCatDir = GetSafeChildPath(_catalogDirectory, Sanitize(manifest.JobId));
                if (!Directory.Exists(jobCatDir))
                    Directory.CreateDirectory(jobCatDir);

                var safeSetId = Sanitize(manifest.BackupSetId);
                var file = GetSafeChildPath(jobCatDir, $"{safeSetId}.manifest.json");
                var json = JsonConvert.SerializeObject(manifest, Formatting.Indented);
                WriteAtomic(file, json, createBackup: false);
            });
        }

        public void DeleteLocalManifest(string jobId, string backupSetId)
        {
            if (string.IsNullOrEmpty(jobId) || string.IsNullOrEmpty(backupSetId)) return;

            ExecuteWithLock(() =>
            {
                var jobCatDir = GetSafeChildPath(_catalogDirectory, Sanitize(jobId));
                if (!Directory.Exists(jobCatDir))
                    return;

                var file = GetSafeChildPath(jobCatDir, $"{Sanitize(backupSetId)}.manifest.json");
                if (File.Exists(file))
                {
                    try { File.Delete(file); } catch { }
                }
            });
        }

        public List<BackupSetManifest> LoadLocalManifests(string jobId)
        {
            return ExecuteWithLock(() => LoadLocalManifestsUnlocked(jobId));
        }

        /// <summary>
        /// Streams local manifest files and skips the large Files/SnapshotFiles/DeletedRelativePaths arrays
        /// so listing restore points for jobs with 500,000+ files stays instant and low-memory.
        /// </summary>
        public List<BackupSetManifest> LoadLocalManifestSummaries(string jobId)
        {
            return ExecuteWithLock(() => LoadLocalManifestSummariesUnlocked(jobId));
        }

        private List<BackupSetManifest> LoadLocalManifestSummariesUnlocked(string jobId)
        {
            var list = new List<BackupSetManifest>();
            if (string.IsNullOrEmpty(jobId))
                return list;

            var jobCatDir = GetSafeChildPath(_catalogDirectory, Sanitize(jobId));
            if (!Directory.Exists(jobCatDir))
                return list;

            var files = Directory.GetFiles(jobCatDir, "*.manifest.json");
            foreach (var f in files)
            {
                try
                {
                    var summary = ReadManifestSummaryStreaming(f);
                    if (summary != null)
                        list.Add(summary);
                }
                catch
                {
                    // Ignore corrupt manifest files
                }
            }

            return list.OrderByDescending(m => m.CreatedUtc).ToList();
        }

        private static BackupSetManifest ReadManifestSummaryStreaming(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            using (var reader = new JsonTextReader(sr))
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                    return null;

                var m = new BackupSetManifest();
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.EndObject)
                        break;

                    if (reader.TokenType != JsonToken.PropertyName)
                        continue;

                    var prop = reader.Value as string;
                    if (!reader.Read()) break;

                    if (string.Equals(prop, nameof(BackupSetManifest.Files), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop, nameof(BackupSetManifest.SnapshotFiles), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(prop, nameof(BackupSetManifest.DeletedRelativePaths), StringComparison.OrdinalIgnoreCase))
                    {
                        reader.Skip();
                        continue;
                    }

                    if (reader.TokenType == JsonToken.Null)
                        continue;

                    switch (prop)
                    {
                        case nameof(BackupSetManifest.ManifestVersion):
                            m.ManifestVersion = Convert.ToInt32(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case nameof(BackupSetManifest.BackupSetId):
                            m.BackupSetId = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.JobId):
                            m.JobId = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.JobName):
                            m.JobName = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.BackupType):
                            if (reader.Value is string btStr && Enum.TryParse<BackupType>(btStr, true, out var btParsed))
                                m.BackupType = btParsed;
                            else
                                m.BackupType = (BackupType)Convert.ToInt32(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case nameof(BackupSetManifest.CreatedUtc):
                            if (reader.Value is DateTime dt)
                                m.CreatedUtc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
                            else if (DateTime.TryParse(Convert.ToString(reader.Value, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsedDt))
                                m.CreatedUtc = parsedDt;
                            break;
                        case nameof(BackupSetManifest.BaseFullBackupSetId):
                            m.BaseFullBackupSetId = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.PreviousBackupSetId):
                            m.PreviousBackupSetId = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.IsCompressed):
                            m.IsCompressed = Convert.ToBoolean(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case nameof(BackupSetManifest.ArchiveFileName):
                            m.ArchiveFileName = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.IsEncrypted):
                            m.IsEncrypted = Convert.ToBoolean(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case nameof(BackupSetManifest.RelativeLocation):
                            m.RelativeLocation = Convert.ToString(reader.Value, CultureInfo.InvariantCulture) ?? string.Empty;
                            break;
                        case nameof(BackupSetManifest.TotalSizeBytes):
                            m.TotalSizeBytes = Convert.ToInt64(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        case nameof(BackupSetManifest.FileCount):
                            m.FileCount = Convert.ToInt32(reader.Value, CultureInfo.InvariantCulture);
                            break;
                        default:
                            reader.Skip();
                            break;
                    }
                }

                return m;
            }
        }

        private List<BackupSetManifest> LoadLocalManifestsUnlocked(string jobId)
        {
            var list = new List<BackupSetManifest>();
            if (string.IsNullOrEmpty(jobId))
                return list;

            var jobCatDir = GetSafeChildPath(_catalogDirectory, Sanitize(jobId));
            if (!Directory.Exists(jobCatDir))
                return list;

            var files = Directory.GetFiles(jobCatDir, "*.manifest.json");
            foreach (var f in files)
            {
                try
                {
                    var json = ReadAllTextShared(f);
                    var m = JsonConvert.DeserializeObject<BackupSetManifest>(json, DeserializeSettings);
                    if (m != null)
                        list.Add(m);
                }
                catch
                {
                    // Ignore corrupt manifest files
                }
            }

            return list.OrderByDescending(m => m.CreatedUtc).ToList();
        }

        public BackupSetManifest LoadLatestLocalManifest(string jobId, BackupType? typeFilter = null)
        {
            return ExecuteWithLock(() =>
            {
                var manifests = LoadLocalManifestsUnlocked(jobId);
                if (typeFilter == null)
                    return manifests.FirstOrDefault();

                return manifests.FirstOrDefault(m => m.BackupType == typeFilter.Value);
            });
        }

        private static void AppendLineSharedWithRotation(string filePath, string line)
        {
            try
            {
                if (File.Exists(filePath) && new FileInfo(filePath).Length >= MaxIndividualLogBytes)
                {
                    var oldPath = filePath + ".old";
                    if (File.Exists(oldPath))
                    {
                        try { File.Delete(oldPath); } catch { }
                    }
                    try { File.Move(filePath, oldPath); } catch { }
                }
            }
            catch { }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    using (var writer = new StreamWriter(fs, Utf8NoBom))
                    {
                        writer.WriteLine(line);
                    }
                    return;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(30 * (attempt + 1));
                }
            }
        }

        private static string ReadAllTextShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static void WriteAtomic(string path, string content, bool createBackup)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var backup = createBackup ? path + ".bak" : null;

            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(fs, Utf8NoBom))
                {
                    writer.Write(content);
                    writer.Flush();
                    fs.Flush(true);
                }

                if (File.Exists(path))
                {
                    Exception lastEx = null;
                    for (int attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            File.Replace(temp, path, backup, ignoreMetadataErrors: true);
                            return;
                        }
                        catch (PlatformNotSupportedException)
                        {
                            break;
                        }
                        catch (IOException ex)
                        {
                            lastEx = ex;
                            Thread.Sleep(50 * (attempt + 1));
                        }
                    }

                    // Fallback only if File.Replace is unsupported; keep .bak intact before replacing
                    if (createBackup)
                    {
                        try { File.Copy(path, backup, true); } catch { }
                    }
                    if (lastEx != null)
                    {
                        // Retry copy-overwrite rather than deleting path and leaving a zero-file gap
                        File.Copy(temp, path, true);
                        try { File.Delete(temp); } catch { }
                        return;
                    }

                    File.Copy(temp, path, true);
                    try { File.Delete(temp); } catch { }
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(temp))
                        File.Delete(temp);
                }
                catch { }
                throw;
            }
        }

        private static string GetSafeChildPath(string parentDirectory, string childName)
        {
            var fullParent = Path.GetFullPath(parentDirectory);
            var fullParentWithSep = fullParent.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? fullParent
                : fullParent + Path.DirectorySeparatorChar;

            var combined = Path.GetFullPath(Path.Combine(fullParent, childName));
            if (!combined.StartsWith(fullParentWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException($"Path traversal blocked: '{childName}' escapes '{parentDirectory}'.");
            }

            return combined;
        }

        public static string Sanitize(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "default";

            var sb = new StringBuilder(input.Length);
            var invalidChars = Path.GetInvalidFileNameChars();
            foreach (var c in input)
            {
                if (Array.IndexOf(invalidChars, c) >= 0 || c == '/' || c == '\\' || c == ':')
                    sb.Append('_');
                else
                    sb.Append(c);
            }

            var cleaned = sb.ToString();
            // Eliminate any path-traversal dot sequences
            while (cleaned.Contains(".."))
                cleaned = cleaned.Replace("..", "_");

            cleaned = cleaned.Trim(' ', '.');
            if (string.IsNullOrEmpty(cleaned))
                return "default";

            var baseName = Path.GetFileNameWithoutExtension(cleaned);
            if (WindowsReservedNames.Contains(cleaned) || WindowsReservedNames.Contains(baseName))
                cleaned = "_" + cleaned;

            return cleaned;
        }

        internal static bool IsWindowsReservedName(string name)
        {
            int extensionStart = name.IndexOf('.');
            return WindowsReservedNames.Contains(extensionStart < 0 ? name : name.Substring(0, extensionStart).TrimEnd(' '));
        }
    }
}

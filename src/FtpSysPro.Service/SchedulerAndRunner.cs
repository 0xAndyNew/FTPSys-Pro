using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Notification;
using FtpSysPro.Core.Scheduling;
using Serilog;

namespace FtpSysPro.Service
{
    /// <summary>
    /// Thread-safe, dynamically resizable async concurrency gate that supports clean cancellation
    /// while waiting in queue without leaking permits.
    /// </summary>
    internal sealed class AsyncConcurrencyGate
    {
        private readonly object _gateLock = new object();
        private readonly LinkedList<TaskCompletionSource<bool>> _waiters = new LinkedList<TaskCompletionSource<bool>>();
        private int _maxConcurrency;
        private int _currentCount;

        public AsyncConcurrencyGate(int maxConcurrency)
        {
            _maxConcurrency = Math.Max(1, maxConcurrency);
        }

        public void SetMaxConcurrency(int newMax)
        {
            var toRelease = new List<TaskCompletionSource<bool>>();
            lock (_gateLock)
            {
                _maxConcurrency = Math.Max(1, newMax);
                while (_currentCount < _maxConcurrency && _waiters.Count > 0)
                {
                    var node = _waiters.First;
                    _waiters.RemoveFirst();
                    if (!node.Value.Task.IsCompleted)
                    {
                        _currentCount++;
                        toRelease.Add(node.Value);
                    }
                }
            }

            foreach (var tcs in toRelease)
            {
                tcs.TrySetResult(true);
            }
        }

        public Task WaitAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);

            TaskCompletionSource<bool> tcs;
            LinkedListNode<TaskCompletionSource<bool>> node;

            lock (_gateLock)
            {
                if (_currentCount < _maxConcurrency)
                {
                    _currentCount++;
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                node = _waiters.AddLast(tcs);
            }

            if (cancellationToken.CanBeCanceled)
            {
                var reg = cancellationToken.Register(() =>
                {
                    bool removed = false;
                    lock (_gateLock)
                    {
                        if (node.List == _waiters)
                        {
                            _waiters.Remove(node);
                            removed = true;
                        }
                    }

                    if (removed)
                    {
                        tcs.TrySetCanceled(cancellationToken);
                    }
                });

                return WaitAndDisposeRegistrationAsync(tcs.Task, reg);
            }

            return tcs.Task;
        }

        private static async Task WaitAndDisposeRegistrationAsync(Task waitTask, CancellationTokenRegistration reg)
        {
            using (reg)
            {
                await waitTask.ConfigureAwait(false);
            }
        }

        public void Release()
        {
            TaskCompletionSource<bool> nextWaiter = null;
            lock (_gateLock)
            {
                if (_currentCount > _maxConcurrency)
                {
                    // Concurrency limit was lowered while jobs were running: release slot without dropping queued waiters
                    _currentCount--;
                    return;
                }

                while (_waiters.Count > 0)
                {
                    var node = _waiters.First;
                    _waiters.RemoveFirst();
                    if (!node.Value.Task.IsCompleted)
                    {
                        // Transfer slot directly to next waiter (_currentCount stays unchanged)
                        nextWaiter = node.Value;
                        break;
                    }
                }

                if (nextWaiter == null && _currentCount > 0)
                {
                    _currentCount--;
                }
            }

            nextWaiter?.TrySetResult(true);
        }
    }

    public class JobRunner
    {
        private readonly ConfigStore _configStore;
        private readonly AsyncConcurrencyGate _concurrencyGate;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _runningJobs = new ConcurrentDictionary<string, CancellationTokenSource>();
        private readonly ConcurrentDictionary<string, Task> _activeTasks = new ConcurrentDictionary<string, Task>();
        private readonly ConcurrentDictionary<string, JobProgressInfo> _jobProgress = new ConcurrentDictionary<string, JobProgressInfo>();
        private const int RecentCompletionLimit = 128;
        private readonly Queue<BackupCompletion> _recentCompletions = new Queue<BackupCompletion>();

        public List<BackupCompletion> GetBackupCompletions(string afterRunId)
        {
            lock (_recentCompletions)
            {
                var recent = _recentCompletions.ToList();
                int lastSeen = recent.FindIndex(run => string.Equals(run.RunId, afterRunId, StringComparison.Ordinal));
                return recent.GetRange(lastSeen + 1, recent.Count - lastSeen - 1);
            }
        }

        public JobRunner(ConfigStore configStore, int maxConcurrentJobs = 2)
        {
            _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
            _concurrencyGate = new AsyncConcurrencyGate(Math.Max(1, maxConcurrentJobs));
        }

        public void UpdateMaxConcurrency(int maxConcurrentJobs)
        {
            _concurrencyGate.SetMaxConcurrency(Math.Max(1, maxConcurrentJobs));
        }

        public bool IsJobRunning(string jobId) => !string.IsNullOrEmpty(jobId) && _runningJobs.ContainsKey(jobId);

        public IEnumerable<string> GetRunningJobIds() => _runningJobs.Keys.ToList();

        public JobProgressInfo GetProgress(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return null;
            return _jobProgress.TryGetValue(jobId, out var info) ? info : null;
        }

        public bool CancelJob(string jobId)
        {
            if (string.IsNullOrEmpty(jobId)) return false;

            if (_runningJobs.TryGetValue(jobId, out var cts))
            {
                try
                {
                    cts.Cancel();
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }
            return false;
        }

        public async Task CancelAllAndWaitAsync(TimeSpan timeout)
        {
            foreach (var kvp in _runningJobs.ToArray())
            {
                try { kvp.Value.Cancel(); } catch (ObjectDisposedException) { } catch { }
            }

            var tasks = _activeTasks.Values.ToArray();
            if (tasks.Length == 0)
                return;

            try
            {
                var all = Task.WhenAll(tasks);
                await Task.WhenAny(all, Task.Delay(timeout)).ConfigureAwait(false);
            }
            catch { }
        }

        public Task<BackupRunResult> RunJobAsync(BackupJob job, BackupType backupType)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            var cts = new CancellationTokenSource();
            if (!_runningJobs.TryAdd(job.Id, cts))
            {
                cts.Dispose();
                return Task.FromResult(new BackupRunResult
                {
                    JobId = job.Id,
                    JobName = job.Name,
                    Status = JobExecutionStatus.Failed,
                    Message = "Job is already running."
                });
            }

            // Publish initial Queued progress immediately so GetRunningJobs never returns empty before first callback
            _jobProgress[job.Id] = new JobProgressInfo
            {
                JobId = job.Id,
                JobName = job.Name,
                BackupType = backupType,
                CurrentPhase = "Queued",
                PercentComplete = 0
            };

            var taskRef = new Task[1];
            var runTask = ExecuteJobInternalAsync(job, backupType, cts, taskRef);
            taskRef[0] = runTask;
            _activeTasks[job.Id] = runTask;
            return runTask;
        }

        private async Task<BackupRunResult> ExecuteJobInternalAsync(BackupJob job, BackupType backupType, CancellationTokenSource cts, Task[] selfTaskRef)
        {
            bool acquired = false;
            BackupRunResult completion = null;
            try
            {
                await _concurrencyGate.WaitAsync(cts.Token).ConfigureAwait(false);
                acquired = true;

                Log.Information("[Job '{JobName}'] Bắt đầu sao lưu ({Type})...", job.Name, backupType);
                _configStore.AppendJobLog(job.Id, job.Name, "INF", $"Bắt đầu sao lưu ({backupType})...");

                var progress = new Progress<JobProgressInfo>(p =>
                {
                    if (p != null)
                        _jobProgress[job.Id] = p;
                });

                var engine = new BackupEngine(_configStore);
                var result = await engine.ExecuteBackupAsync(job, backupType, progress, cts.Token).ConfigureAwait(false);

                // Atomically persist updated runtime metadata (including SourceSizeBytes & UTC NextRunUtc)
                AppConfig updatedCfg = null;
                try
                {
                    updatedCfg = _configStore.UpdateConfig(cfg =>
                    {
                        var existingJob = cfg.Jobs?.FirstOrDefault(j => j.Id == job.Id);
                        if (existingJob != null)
                        {
                            existingJob.LastRunUtc = job.LastRunUtc;
                            existingJob.LastStatus = job.LastStatus;
                            existingJob.LastMessage = job.LastMessage;
                            existingJob.LastSizeBytes = job.LastSizeBytes;
                            existingJob.LastFileCount = job.LastFileCount;
                            existingJob.SourceSizeBytes = job.SourceSizeBytes;
                            existingJob.SourceFileCount = job.SourceFileCount;
                            existingJob.NextRunUtc = ScheduleCalculator.GetNextJobRun(existingJob, DateTime.Now)?.ToUniversalTime();
                        }
                    });
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[Job '{JobName}'] Không thể cập nhật trạng thái Job vào config.json", job.Name);
                }

                // Log warnings if any
                if (result.Warnings != null && result.Warnings.Count > 0)
                {
                    foreach (var w in result.Warnings)
                    {
                        Log.Warning("[Job '{JobName}'] Cảnh báo: {Warning}", job.Name, w);
                        _configStore.AppendJobLog(job.Id, job.Name, "WRN", $"Cảnh báo: {w}");
                    }
                }

                // Send email notification (bounded timeout so service shutdown is never stalled by SMTP)
                if (result.Status != JobExecutionStatus.Cancelled || !cts.IsCancellationRequested)
                {
                    try
                    {
                        var smtp = updatedCfg?.Settings?.Smtp ?? _configStore.LoadConfig().Settings?.Smtp;
                        if (smtp != null && smtp.Enabled && job.Notification != null && job.Notification.Enabled)
                        {
                            using (var mailCts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                            {
                                var notifier = new EmailNotifier(smtp);
                                await notifier.SendJobNotificationAsync(job, result, mailCts.Token).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "[Job '{JobName}'] Không thể gửi email thông báo", job.Name);
                    }
                }

                if (result.Status == JobExecutionStatus.Failed)
                {
                    Log.Error("[Job '{JobName}'] Thất bại: {Message}", job.Name, result.Message);
                    _configStore.AppendJobLog(job.Id, job.Name, "ERR", $"Thất bại: {result.Message}");
                }
                else if (result.Status == JobExecutionStatus.Cancelled)
                {
                    Log.Warning("[Job '{JobName}'] Đã hủy: {Message}", job.Name, result.Message);
                    _configStore.AppendJobLog(job.Id, job.Name, "WRN", $"Đã hủy: {result.Message}");
                }
                else
                {
                    Log.Information("[Job '{JobName}'] Hoàn tất với trạng thái {Status}: {Message} (Sao lưu: {Files} tệp, {Size} bytes)",
                        job.Name, result.Status, result.Message, result.BackedUpFiles, result.BackedUpBytes);
                    string statusTag = result.Status == JobExecutionStatus.Warning ? "WRN" : "INF";
                    _configStore.AppendJobLog(job.Id, job.Name, statusTag,
                        $"Hoàn tất với trạng thái {result.Status}: {result.Message} (Sao lưu: {result.BackedUpFiles} tệp, {result.BackedUpBytes:N0} bytes)");
                }
                completion = result;
                return result;
            }
            catch (OperationCanceledException)
            {
                var cancelResult = new BackupRunResult
                {
                    JobId = job.Id,
                    JobName = job.Name,
                    BackupType = backupType,
                    StartTimeUtc = DateTime.UtcNow,
                    EndTimeUtc = DateTime.UtcNow,
                    Status = JobExecutionStatus.Cancelled,
                    Message = "Backup was cancelled while queued."
                };
                completion = cancelResult;
                Log.Warning("[Job '{JobName}'] Đã hủy khi đang chờ hàng đợi.", job.Name);
                _configStore.AppendJobLog(job.Id, job.Name, "WRN", "Đã hủy khi đang chờ hàng đợi.");
                return cancelResult;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[Job '{JobName}'] Lỗi không mong muốn khi thực thi tác vụ", job.Name);
                completion = new BackupRunResult
                {
                    JobId = job.Id,
                    JobName = job.Name,
                    BackupType = backupType,
                    StartTimeUtc = DateTime.UtcNow,
                    EndTimeUtc = DateTime.UtcNow,
                    Status = JobExecutionStatus.Failed,
                    Message = "Unexpected error: " + ex.Message
                };
                return completion;
            }
            finally
            {
                if (acquired)
                {
                    _concurrencyGate.Release();
                }
                if (completion != null)
                {
                    lock (_recentCompletions)
                    {
                        if (_recentCompletions.Count == RecentCompletionLimit)
                            _recentCompletions.Dequeue();
                        _recentCompletions.Enqueue(new BackupCompletion
                        {
                            RunId = completion.RunId,
                            JobName = completion.JobName,
                            Status = completion.Status,
                            CompletedUtc = DateTime.UtcNow,
                            BackedUpFiles = completion.BackedUpFiles,
                            BackedUpBytes = completion.BackedUpBytes
                        });
                    }
                }
                if (selfTaskRef != null && selfTaskRef[0] != null)
                {
                    ((ICollection<KeyValuePair<string, Task>>)_activeTasks).Remove(
                        new KeyValuePair<string, Task>(job.Id, selfTaskRef[0]));
                }
                else
                {
                    _activeTasks.TryRemove(job.Id, out _);
                }
                _jobProgress.TryRemove(job.Id, out _);
                _runningJobs.TryRemove(job.Id, out _);
                try { cts.Dispose(); } catch { }
            }
        }
    }

    public class SchedulerHost : IDisposable
    {
        private readonly ConfigStore _configStore;
        private readonly JobRunner _runner;
        private readonly ConcurrentDictionary<string, DateTime> _lastFiredOccurrence = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private System.Threading.Timer _timer;
        private int _isChecking;
        private DateTime _lastCheckLocal;
        private volatile bool _stopped;
        private bool _disposed;

        public SchedulerHost(ConfigStore configStore, JobRunner runner)
        {
            _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
            _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        }

        public void Start()
        {
            _stopped = false;
            _lastCheckLocal = DateTime.Now;
            RefreshNextRunTimes();
            TriggerMissedCatchUpRuns();

            // Poll every 15 seconds using exact (lastCheck, now] interval + per-occurrence deduplication
            _timer = new System.Threading.Timer(OnTimerTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15));
            Log.Information("Scheduler host started");
        }

        public void Stop()
        {
            _stopped = true;
            var timer = Interlocked.Exchange(ref _timer, null);
            if (timer != null)
            {
                try
                {
                    using (var waitHandle = new ManualResetEvent(false))
                    {
                        if (timer.Dispose(waitHandle))
                        {
                            waitHandle.WaitOne(TimeSpan.FromSeconds(3));
                        }
                    }
                }
                catch
                {
                    try { timer.Dispose(); } catch { }
                }
            }
            Log.Information("Scheduler host stopped");
        }

        public void RefreshNextRunTimes()
        {
            try
            {
                var now = DateTime.Now;
                _configStore.UpdateConfig(cfg =>
                {
                    if (cfg?.Jobs == null) return;
                    foreach (var job in cfg.Jobs)
                    {
                        job.NextRunUtc = ScheduleCalculator.GetNextJobRun(job, now)?.ToUniversalTime();
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to refresh NextRunUtc values");
            }
        }

        private void TriggerMissedCatchUpRuns()
        {
            try
            {
                var cfg = _configStore.LoadConfig();
                if (cfg?.Jobs == null) return;

                var now = DateTime.Now;
                foreach (var job in cfg.Jobs.Where(j => j != null && j.Enabled))
                {
                    if (_runner.IsJobRunning(job.Id) || job.Schedules == null || !job.LastRunUtc.HasValue)
                        continue;

                    var lastRunLocal = job.LastRunUtc.Value.ToLocalTime();
                    // Cap lookback window to 7 days to avoid firing ancient stale schedules
                    var lookbackStart = (now - lastRunLocal).TotalDays > 7 ? now.AddDays(-7) : lastRunLocal;

                    foreach (var s in job.Schedules.Where(s => s != null && s.Enabled && s.MissedRunCatchUp))
                    {
                        var missedOccurrence = ScheduleCalculator.GetNextRun(s, lookbackStart);
                        if (missedOccurrence.HasValue && missedOccurrence.Value < now)
                        {
                            var key = $"{job.Id}|{s.Id}";
                            _lastFiredOccurrence[key] = missedOccurrence.Value;
                            Log.Information("[Job '{JobName}'] Chạy bù lịch bị lỡ '{ScheduleName}' (mốc {ScheduledTime:yyyy-MM-dd HH:mm})",
                                job.Name, s.Name, missedOccurrence.Value);
                            _configStore.AppendJobLog(job.Id, job.Name, "INF",
                                $"Chạy bù lịch bị lỡ '{s.Name}' (mốc {missedOccurrence.Value:yyyy-MM-dd HH:mm})");
                            FireJobSafely(job, job.BackupType);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Error checking missed catch-up runs on startup");
            }
        }

        private void OnTimerTick(object state)
        {
            if (_stopped) return;
            if (Interlocked.Exchange(ref _isChecking, 1) == 1)
                return;

            try
            {
                if (_stopped) return;

                var now = DateTime.Now;
                var checkFrom = _lastCheckLocal;

                // Handle backwards clock adjustment cleanly
                if (checkFrom > now)
                {
                    checkFrom = now.AddSeconds(-15);
                }

                // If system resumed from sleep/hibernate (gap > 2 min), allow catch-up for schedules with MissedRunCatchUp
                bool wasLargeGap = (now - checkFrom).TotalMinutes > 2;

                var cfg = _configStore.LoadConfig();
                if (cfg?.Jobs != null)
                {
                    var activeScheduleKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var job in cfg.Jobs.Where(j => j != null))
                    {
                        if (job.Schedules != null)
                        {
                            foreach (var sched in job.Schedules.Where(s => s != null))
                                activeScheduleKeys.Add($"{job.Id}|{sched.Id}");
                        }
                    }

                    foreach (var existingKey in _lastFiredOccurrence.Keys)
                    {
                        if (!activeScheduleKeys.Contains(existingKey))
                            _lastFiredOccurrence.TryRemove(existingKey, out _);
                    }

                    foreach (var job in cfg.Jobs.Where(j => j != null && j.Enabled))
                    {
                        if (_stopped) break;
                        if (_runner.IsJobRunning(job.Id) || job.Schedules == null)
                            continue;

                        foreach (var s in job.Schedules.Where(s => s != null && s.Enabled))
                        {
                            var effectiveFrom = (wasLargeGap && !s.MissedRunCatchUp)
                                ? now.AddSeconds(-20)
                                : checkFrom;

                            var next = ScheduleCalculator.GetNextRun(s, effectiveFrom);
                            if (!next.HasValue || next.Value > now)
                                continue;

                            var key = $"{job.Id}|{s.Id}";
                            if (_lastFiredOccurrence.TryGetValue(key, out var lastFired) && lastFired == next.Value)
                                continue;

                            _lastFiredOccurrence[key] = next.Value;
                            Log.Information("[Job '{JobName}'] Lịch chạy '{ScheduleName}' được kích hoạt (Chế độ: {BackupType}, mốc {Scheduled:HH:mm:ss})",
                                job.Name, s.Name, job.BackupType, next.Value);
                            FireJobSafely(job, job.BackupType);
                            break;
                        }
                    }
                }

                _lastCheckLocal = now;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during scheduler tick");
            }
            finally
            {
                Interlocked.Exchange(ref _isChecking, 0);
            }
        }

        private void FireJobSafely(BackupJob job, BackupType backupType)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _runner.RunJobAsync(job, backupType).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Job '{JobName}'] Unhandled error in scheduled job execution", job?.Name);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _timer?.Dispose();
        }
    }
}

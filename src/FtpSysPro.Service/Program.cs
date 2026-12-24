using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Notification;
using Newtonsoft.Json;
using Serilog;

namespace FtpSysPro.Service
{
    public class FtpSysProWindowsService : ServiceBase
    {
        public const string ServiceNameConst = "FtpSysProService";
        public const string DisplayNameConst = "FtpSysPro Backup Service";

        private static readonly JsonSerializerSettings ReplaceCollectionSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private ConfigStore _configStore;
        private JobRunner _runner;
        private SchedulerHost _scheduler;
        private PipeServer _pipeServer;
        private CancellationTokenSource _serviceStopCts;
        private int _stopped;

        public FtpSysProWindowsService()
        {
            ServiceName = ServiceNameConst;
            CanStop = true;
            CanPauseAndContinue = false;
            CanShutdown = true;
        }

        public void StartConsole(string[] args)
        {
            OnStart(args);
            Console.WriteLine("FtpSysPro Service is running in console mode. Press Ctrl+C to exit.");
            using (var resetEvent = new ManualResetEvent(false))
            {
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    resetEvent.Set();
                };
                resetEvent.WaitOne();
            }
            OnStop();
        }

        protected override void OnStart(string[] args)
        {
            Interlocked.Exchange(ref _stopped, 0);
            try
            {
                // Bootstrap fallback logger before LoadConfig() so early startup errors are never lost
                var bootstrapLogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FtpSysPro", "logs");
                try
                {
                    Directory.CreateDirectory(bootstrapLogDir);
                    Log.Logger = new LoggerConfiguration()
                        .MinimumLevel.Information()
                        .WriteTo.File(Path.Combine(bootstrapLogDir, "service-.log"), rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true, fileSizeLimitBytes: 100L * 1024 * 1024, retainedFileCountLimit: 30, shared: true)
                        .CreateLogger();
                }
                catch { }

                _configStore = new ConfigStore();
                var cfg = _configStore.LoadConfig();
                int keepLogDays = Math.Max(1, Math.Min(3650, cfg.Settings?.KeepLogsDays ?? 30));

                var logFile = Path.Combine(_configStore.LogsDirectory, "service-.log");
                var logCfg = new LoggerConfiguration()
                    .MinimumLevel.Information()
                    .WriteTo.File(logFile, rollingInterval: RollingInterval.Day, rollOnFileSizeLimit: true, fileSizeLimitBytes: 100L * 1024 * 1024, retainedFileCountLimit: keepLogDays, shared: true);

                if (Environment.UserInteractive)
                {
                    logCfg = logCfg.WriteTo.Console();
                }

                Log.Logger = logCfg.CreateLogger();
                Log.Information("Starting FtpSysPro Windows Service (64-bit: {Is64Bit})...", Environment.Is64BitProcess);

                // Clean up orphaned staging temp directories left behind by unexpected power loss / crashes
                CleanupOrphanedTempDirectories(_configStore.TempDirectory);

                // Self-heal auto-start scheduled task if Settings changed while service was offline
                SyncAllUsersStartupTask(cfg.Settings);

                _serviceStopCts = new CancellationTokenSource();
                _runner = new JobRunner(_configStore, cfg.Settings?.MaxConcurrentJobs ?? 2);
                _scheduler = new SchedulerHost(_configStore, _runner);
                _scheduler.Start();

                _pipeServer = new PipeServer(HandleIpcRequestAsync);
                _pipeServer.Start();

                Log.Information("FtpSysPro Windows Service started successfully.");
            }
            catch (Exception ex)
            {
                try { _pipeServer?.Dispose(); } catch { }
                try { _scheduler?.Dispose(); } catch { }
                try { _serviceStopCts?.Dispose(); } catch { }
                Log.Fatal(ex, "Failed to start FtpSysPro Windows Service");
                Log.CloseAndFlush();
                throw;
            }
        }

        protected override void OnStop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
                return;

            Log.Information("Stopping FtpSysPro Windows Service...");

            if (!Environment.UserInteractive)
            {
                try { RequestAdditionalTime(30000); } catch { }
            }

            try { _serviceStopCts?.Cancel(); } catch { }
            try { _scheduler?.Stop(); } catch { }
            try { _pipeServer?.Stop(); } catch { }

            // Gracefully cancel active backup jobs and wait for VSS snapshots / temp files cleanup
            if (_runner != null)
            {
                try
                {
                    _runner.CancelAllAndWaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Error waiting for active jobs to cancel during service stop");
                }
            }

            try { _pipeServer?.Dispose(); } catch { }
            try { _scheduler?.Dispose(); } catch { }
            try { _serviceStopCts?.Dispose(); } catch { }

            Log.Information("FtpSysPro Windows Service stopped.");
            Log.CloseAndFlush();
        }

        protected override void OnShutdown()
        {
            Log.Information("OS shutdown detected. Stopping FtpSysPro Windows Service cleanly...");
            OnStop();
            base.OnShutdown();
        }

        private async Task<IpcResponse> HandleIpcRequestAsync(IpcMessage msg)
        {
            if (msg == null) return IpcResponse.Fail("unknown", "Null message");
            var msgId = msg.MessageId ?? "unknown";
            var stopToken = _serviceStopCts?.Token ?? CancellationToken.None;

            switch (msg.Action)
            {
                case IpcActions.Ping:
                    return IpcResponse.Ok(msgId, "Pong");

                case IpcActions.GetConfig:
                    var cfg = _configStore.LoadConfig();
                    return IpcResponse.Ok(msgId, cfg);

                case IpcActions.SaveConfig:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Empty config payload");

                    var newCfg = JsonConvert.DeserializeObject<AppConfig>(msg.PayloadJson, ReplaceCollectionSettings);
                    if (newCfg == null)
                        return IpcResponse.Fail(msgId, "Invalid config payload");

                    _configStore.SaveConfig(newCfg);
                    _runner?.UpdateMaxConcurrency(newCfg.Settings?.MaxConcurrentJobs ?? 2);
                    _scheduler?.RefreshNextRunTimes();
                    SyncAllUsersStartupTask(newCfg.Settings);
                    return IpcResponse.Ok(msgId, true);

                case IpcActions.RunJob:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Empty RunJob payload");

                    var runReq = JsonConvert.DeserializeObject<RunJobRequest>(msg.PayloadJson, ReplaceCollectionSettings);
                    if (runReq == null || string.IsNullOrWhiteSpace(runReq.JobId))
                        return IpcResponse.Fail(msgId, "Invalid RunJob request");

                    var currentCfg = _configStore.LoadConfig();
                    var jobToRun = currentCfg.Jobs?.FirstOrDefault(j => j.Id == runReq.JobId);
                    if (jobToRun == null)
                        return IpcResponse.Fail(msgId, "Job not found: " + runReq.JobId);

                    if (_runner.IsJobRunning(jobToRun.Id))
                        return IpcResponse.Fail(msgId, "Job is already running.");

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await _runner.RunJobAsync(jobToRun, runReq.BackupType).ConfigureAwait(false);
                        }
                        catch (Exception ex)
                        {
                            Log.Error(ex, "[Job '{JobName}'] Unhandled error running job via IPC", jobToRun.Name);
                        }
                    });
                    return IpcResponse.Ok(msgId, "Job started");

                case IpcActions.StopJob:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Missing JobId");

                    var jobIdToStop = msg.PayloadJson.Trim('"', ' ');
                    var cancelled = _runner.CancelJob(jobIdToStop);
                    return IpcResponse.Ok(msgId, cancelled);

                case IpcActions.TestConnection:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Empty destination config");

                    var destCfg = JsonConvert.DeserializeObject<DestinationConfig>(msg.PayloadJson, ReplaceCollectionSettings);
                    if (destCfg == null)
                        return IpcResponse.Fail(msgId, "Invalid destination config");

                    using (var dest = BackupEngine.CreateDestination(destCfg))
                    {
                        var ok = await dest.TestConnectionAsync(stopToken).ConfigureAwait(false);
                        return IpcResponse.Ok(msgId, ok);
                    }

                case IpcActions.SendTestEmail:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Empty email test request");

                    var emailReq = JsonConvert.DeserializeObject<TestEmailRequest>(msg.PayloadJson, ReplaceCollectionSettings);
                    if (emailReq == null || emailReq.Settings == null || string.IsNullOrWhiteSpace(emailReq.Recipient))
                        return IpcResponse.Fail(msgId, "Invalid email test request");

                    var notifier = new EmailNotifier(emailReq.Settings);
                    var sent = await notifier.SendTestEmailAsync(emailReq.Recipient, stopToken).ConfigureAwait(false);
                    return IpcResponse.Ok(msgId, sent);

                case IpcActions.GetHistory:
                    var histJobId = string.IsNullOrWhiteSpace(msg.PayloadJson) ? null : msg.PayloadJson.Trim('"', ' ');
                    var history = _configStore.LoadHistoryRecords(histJobId, 200)
                        .Select(r => r.ToIpcSummary())
                        .ToList();
                    return IpcResponse.Ok(msgId, history);

                case IpcActions.ListBackupSets:
                    var restoreEngine = new RestoreEngine(_configStore);

                    ListBackupSetsRequest listReq = null;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(msg.PayloadJson) && msg.PayloadJson.TrimStart().StartsWith("{"))
                        {
                            listReq = JsonConvert.DeserializeObject<ListBackupSetsRequest>(msg.PayloadJson, ReplaceCollectionSettings);
                        }
                    }
                    catch { }

                    if (listReq != null && listReq.CustomDestination != null)
                    {
                        var customSets = (await restoreEngine.ListAvailableBackupSetsFromDestinationAsync(
                            listReq.CustomDestination, listReq.RemoteRoot ?? "", stopToken).ConfigureAwait(false))
                            .Select(s => s.ToIpcSummary())
                            .ToList();
                        return IpcResponse.Ok(msgId, customSets);
                    }

                    var targetJobId = (listReq != null && !string.IsNullOrEmpty(listReq.JobId))
                        ? listReq.JobId
                        : msg.PayloadJson?.Trim('"', ' ');

                    if (string.IsNullOrWhiteSpace(targetJobId))
                        return IpcResponse.Fail(msgId, "JobId is required");

                    var configForList = _configStore.LoadConfig();
                    var jobForList = configForList.Jobs?.FirstOrDefault(j => j.Id == targetJobId);
                    if (jobForList == null)
                        return IpcResponse.Fail(msgId, "Job not found");

                    var sets = (await restoreEngine.ListAvailableBackupSetsAsync(jobForList, stopToken).ConfigureAwait(false))
                        .Select(s => s.ToIpcSummary())
                        .ToList();
                    return IpcResponse.Ok(msgId, sets);

                case IpcActions.Restore:
                    if (string.IsNullOrWhiteSpace(msg.PayloadJson))
                        return IpcResponse.Fail(msgId, "Empty Restore request");

                    var restoreReq = JsonConvert.DeserializeObject<RestoreRequest>(msg.PayloadJson, ReplaceCollectionSettings);
                    if (restoreReq == null || string.IsNullOrWhiteSpace(restoreReq.BackupSetId) || string.IsNullOrWhiteSpace(restoreReq.TargetDirectory))
                        return IpcResponse.Fail(msgId, "Invalid Restore request");

                    var effectiveZipPass = !string.IsNullOrEmpty(restoreReq.ZipPasswordProtected)
                        ? SecretProtector.Unprotect(restoreReq.ZipPasswordProtected)
                        : restoreReq.ZipPassword;

                    var restoreEng = new RestoreEngine(_configStore);
                    var restoreOpts = new RestoreOptions
                    {
                        TargetDirectory = restoreReq.TargetDirectory,
                        OverwriteExisting = restoreReq.OverwriteExisting,
                        ZipPassword = effectiveZipPass,
                        SelectedSubFolder = restoreReq.SelectedSubFolder,
                        SelectedSubFolders = restoreReq.SelectedSubFolders ?? new List<string>()
                    };

                    var allFilters = restoreOpts.GetAllSubFolderFilters();
                    string subFolderLog = allFilters.Count > 0 ? string.Join(", ", allFilters) : "Toàn bộ";
                    _configStore.AppendRestoreLog("INF",
                        $"[Service] Bắt đầu phục hồi bản sao lưu '{restoreReq.BackupSetId}' đến '{restoreReq.TargetDirectory}' (Mục: {subFolderLog})",
                        restoreReq.JobId, null, restoreReq.BackupSetId, restoreReq.TargetDirectory);

                    RestoreResult res;
                    string resJobName = null;
                    if (restoreReq.CustomDestination != null)
                    {
                        res = await restoreEng.RestoreFromDestinationToPointInTimeAsync(
                            restoreReq.CustomDestination,
                            restoreReq.RemoteRoot ?? "",
                            restoreReq.BackupSetId,
                            restoreOpts,
                            effectiveZipPass,
                            null,
                            stopToken).ConfigureAwait(false);
                    }
                    else
                    {
                        var configForRestore = _configStore.LoadConfig();
                        var jobForRestore = configForRestore.Jobs?.FirstOrDefault(j => j.Id == restoreReq.JobId);
                        if (jobForRestore == null)
                        {
                            _configStore.AppendRestoreLog("ERR", $"[Service] Không tìm thấy Job ID '{restoreReq.JobId}' để phục hồi", restoreReq.JobId, null, restoreReq.BackupSetId, restoreReq.TargetDirectory);
                            return IpcResponse.Fail(msgId, "Job not found");
                        }
                        resJobName = jobForRestore.Name;
                        res = await restoreEng.RestoreToPointInTimeAsync(jobForRestore, restoreReq.BackupSetId, restoreOpts, null, stopToken).ConfigureAwait(false);
                    }

                    if (res != null && res.Success)
                    {
                        _configStore.AppendRestoreLog("INF",
                            $"[Service] Phục hồi THÀNH CÔNG: {res.RestoredFiles:N0} tệp ({res.RestoredBytes:N0} bytes). {res.Message}",
                            restoreReq.JobId, resJobName, restoreReq.BackupSetId, restoreReq.TargetDirectory);
                    }
                    else
                    {
                        var err = res?.Message ?? (res?.Errors != null ? string.Join("; ", res.Errors) : "Unknown error");
                        _configStore.AppendRestoreLog("ERR", $"[Service] Phục hồi THẤT BÀI: {err}", restoreReq.JobId, resJobName, restoreReq.BackupSetId, restoreReq.TargetDirectory);
                    }

                    return IpcResponse.Ok(msgId, res);

                case IpcActions.GetRunningJobs:
                    var running = _runner.GetRunningJobIds();
                    var progressList = new List<JobProgressInfo>();
                    foreach (var id in running)
                    {
                        var p = _runner.GetProgress(id);
                        if (p != null) progressList.Add(p);
                    }
                    var runningResponse = IpcResponse.Ok(msgId, progressList);
                    if (!string.IsNullOrEmpty(msg.PayloadJson))
                    {
                        var afterRunId = JsonConvert.DeserializeObject<string>(msg.PayloadJson);
                        runningResponse.BackupCompletions = _runner.GetBackupCompletions(afterRunId);
                    }
                    return runningResponse;

                default:
                    return IpcResponse.Fail(msgId, "Unknown action: " + msg.Action);
            }
        }

        private static void CleanupOrphanedTempDirectories(string tempDirectory)
        {
            try
            {
                if (string.IsNullOrEmpty(tempDirectory) || !Directory.Exists(tempDirectory))
                    return;

                foreach (var dir in Directory.GetDirectories(tempDirectory))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith("run_", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("restore_", StringComparison.OrdinalIgnoreCase))
                    {
                        try { Directory.Delete(dir, true); } catch { }
                    }
                }
            }
            catch { }
        }

        internal static void SyncAllUsersStartupTask(AppSettings settings)
        {
            try
            {
                bool enable = settings?.StartWithWindows ?? true;
                bool minimized = settings?.StartMinimizedToTray ?? true;
                if (!enable)
                {
                    StartupTaskHelper.DeleteStartupTasks();
                    return;
                }

                var managerExe = StartupTaskHelper.ResolveSiblingManagerExePath();
                if (!string.IsNullOrEmpty(managerExe))
                {
                    StartupTaskHelper.ConfigureAllUsersStartupTask(managerExe, enable: true, minimized: minimized);
                }
            }
            catch (Exception ex)
            {
                try { Log.Warning(ex, "Failed to sync all-users Manager startup task"); } catch { }
            }
        }
    }

    internal static class Program
    {
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                try { Log.Fatal(ex, "Unhandled AppDomain exception (IsTerminating={IsTerminating})", e.IsTerminating); } catch { }
                try { Log.CloseAndFlush(); } catch { }
            };

            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                try { Log.Error(e.Exception, "Unobserved Task exception"); } catch { }
                e.SetObserved();
            };

            if (args != null && args.Length > 0)
            {
                var arg = args[0].ToLowerInvariant();
                if (arg == "--console" || arg == "-c")
                {
                    var service = new FtpSysProWindowsService();
                    service.StartConsole(args);
                    return 0;
                }
                if (arg == "--install" || arg == "-i")
                {
                    return InstallOrUpdateService();
                }
                if (arg == "--uninstall" || arg == "-u")
                {
                    return UninstallService();
                }
            }

            ServiceBase.Run(new FtpSysProWindowsService());
            return 0;
        }

        private static bool IsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static int InstallOrUpdateService()
        {
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("Administrator privileges are required to install the Windows Service.");
                return 5;
            }

            try
            {
                var exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    using (var currentProc = Process.GetCurrentProcess())
                    {
                        exePath = currentProc.MainModule?.FileName;
                    }
                }
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    Console.Error.WriteLine("Unable to resolve service executable path.");
                    return 1;
                }
                var scPath = Path.Combine(Environment.SystemDirectory, "sc.exe");
                bool exists = ServiceController.GetServices()
                    .Any(s => string.Equals(s.ServiceName, FtpSysProWindowsService.ServiceNameConst, StringComparison.OrdinalIgnoreCase));

                int code;
                if (exists)
                {
                    code = RunSc(scPath, $"config {FtpSysProWindowsService.ServiceNameConst} binPath= \"\\\"{exePath}\\\"\" start= auto DisplayName= \"{FtpSysProWindowsService.DisplayNameConst}\"");
                }
                else
                {
                    code = RunSc(scPath, $"create {FtpSysProWindowsService.ServiceNameConst} binPath= \"\\\"{exePath}\\\"\" start= auto DisplayName= \"{FtpSysProWindowsService.DisplayNameConst}\" obj= LocalSystem");
                }

                if (code != 0)
                    return code;

                RunSc(scPath, $"description {FtpSysProWindowsService.ServiceNameConst} \"FtpSysPro automated folder backup service with FTP, SFTP and Local support.\"");
                // Configure automatic service recovery on unexpected crash (restart after 60s)
                RunSc(scPath, $"failure {FtpSysProWindowsService.ServiceNameConst} reset= 86400 actions= restart/60000/restart/60000/restart/60000");

                // Register machine-wide all-users startup task for Manager (survives user deletion)
                try
                {
                    var cfg = new ConfigStore().LoadConfig();
                    FtpSysProWindowsService.SyncAllUsersStartupTask(cfg?.Settings);
                }
                catch { }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed to install service: " + ex.Message);
                return 1;
            }
        }

        private static int UninstallService()
        {
            if (!IsAdministrator())
            {
                Console.Error.WriteLine("Administrator privileges are required to uninstall the Windows Service.");
                return 5;
            }

            try
            {
                var existing = ServiceController.GetServices()
                    .FirstOrDefault(s => string.Equals(s.ServiceName, FtpSysProWindowsService.ServiceNameConst, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                    return 0;

                using (existing)
                {
                    if (existing.Status != ServiceControllerStatus.Stopped && existing.Status != ServiceControllerStatus.StopPending)
                    {
                        try { existing.Stop(); } catch { }
                    }
                    try { existing.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)); } catch { }
                }

                var scPath = Path.Combine(Environment.SystemDirectory, "sc.exe");
                try { StartupTaskHelper.DeleteStartupTasks(); } catch { }
                return RunSc(scPath, $"delete {FtpSysProWindowsService.ServiceNameConst}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Failed to uninstall service: " + ex.Message);
                return 1;
            }
        }

        private static int RunSc(string scPath, string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = scPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return -1;
                if (!p.WaitForExit(30000))
                {
                    try { p.Kill(); } catch { }
                    return -1;
                }
                return p.ExitCode;
            }
        }
    }
}

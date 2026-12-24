using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Compression;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;

namespace FtpSysPro.Core.Engine
{
    public class BackupEngine
    {
        internal const string StagingDirectoryPrefix = ".ftpsyspro-incomplete-";
        private readonly ConfigStore _configStore;
        private readonly Func<DestinationConfig, IDestination> _destinationFactory;

        public BackupEngine(ConfigStore configStore, Func<DestinationConfig, IDestination> destinationFactory = null)
        {
            _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
            _destinationFactory = destinationFactory ?? CreateDestination;
        }

        private static string UnprotectRequiredSecret(string protectedValue, string secretLabel)
        {
            if (string.IsNullOrEmpty(protectedValue))
                return string.Empty;

            if (!SecretProtector.TryUnprotect(protectedValue, out var plain, out var err))
            {
                throw new InvalidOperationException(
                    $"Không thể giải mã {secretLabel} (DPAPI). Vui lòng mở cấu hình Job và nhập lại mật khẩu." +
                    (err != null ? $" ({err.Message})" : string.Empty));
            }
            return plain;
        }

        public static IDestination CreateDestination(DestinationConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            switch (config.Type)
            {
                case DestinationType.LocalOrUnc:
                    var uncPass = UnprotectRequiredSecret(config.UncPasswordProtected, "mật khẩu UNC");
                    return new LocalDestination(config.LocalPath, config.UncUsername, uncPass);

                case DestinationType.Ftp:
                    var ftpPass = UnprotectRequiredSecret(config.FtpPasswordProtected, "mật khẩu FTP");
                    return new FtpDestination(config, ftpPass);

                case DestinationType.Sftp:
                    var sftpPass = UnprotectRequiredSecret(config.SftpPasswordProtected, "mật khẩu SFTP");
                    var keyPass = UnprotectRequiredSecret(config.SftpPrivateKeyPassphraseProtected, "mật khẩu SFTP Private Key");
                    return new SftpDestination(config, sftpPass, keyPass);

                default:
                    throw new NotSupportedException($"Destination type {config.Type} is not supported");
            }
        }

        public async Task<BackupRunResult> ExecuteBackupAsync(
            BackupJob job,
            BackupType requestedType,
            IProgress<JobProgressInfo> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            var stopwatch = Stopwatch.StartNew();
            var result = new BackupRunResult
            {
                JobId = job.Id,
                JobName = job.Name,
                BackupType = requestedType,
                StartTimeUtc = DateTime.UtcNow,
                Status = JobExecutionStatus.Running
            };

            var progressInfo = new JobProgressInfo
            {
                JobId = job.Id,
                JobName = job.Name,
                BackupType = requestedType,
                CurrentPhase = "Initializing"
            };
            ReportProgress(progress, progressInfo, stopwatch);

            IDestination destination = null;
            string tempDirForRun = null;
            string stagingRemoteDir = null;
            VssSnapshotContext vssContext = null;

            try
            {
                var baseTemp = string.IsNullOrEmpty(_configStore.TempDirectory)
                    ? Path.Combine(_configStore.BaseDirectory, "temp")
                    : _configStore.TempDirectory;
                tempDirForRun = Path.Combine(baseTemp, $"run_{result.RunId}");
                Directory.CreateDirectory(tempDirForRun);

                destination = _destinationFactory(job.Destination);

                // Step 0: VSS Snapshot (if enabled)
                if (job.Integrity != null && job.Integrity.EnableVss)
                {
                    progressInfo.CurrentPhase = "VSS Snapshot";
                    ReportProgress(progress, progressInfo, stopwatch);
                    try
                    {
                        vssContext = new VssSnapshotContext(baseTemp);
                        vssContext.TryInitializeForDirectories(job.SourceDirectories);
                        result.Warnings.AddRange(vssContext.Warnings);
                    }
                    catch (Exception ex)
                    {
                        result.Warnings.Add("VSS: Không thể khởi tạo snapshot (" + ex.Message + "). Sẽ đọc file trực tiếp.");
                    }
                }

                // Step 1: Scan sources (directly through VSS shadow mount when active for point-in-time consistency)
                progressInfo.CurrentPhase = "Scanning";
                ReportProgress(progress, progressInfo, stopwatch);

                Func<string, string> shadowMapper = (vssContext != null && vssContext.IsActive)
                    ? (Func<string, string>)vssContext.MapPathToShadow
                    : null;

                var scanResult = FileScanner.Scan(job.SourceDirectories, job.ExcludePatterns, cancellationToken, shadowMapper);
                if (scanResult.MissingSourceDirectories.Count > 0)
                {
                    throw new DirectoryNotFoundException(
                        "Thư mục nguồn không tồn tại hoặc đã bị ngắt kết nối (đã dừng sao lưu để bảo vệ dữ liệu và chuỗi bản cũ): " +
                        string.Join("; ", scanResult.MissingSourceDirectories));
                }

                result.ScannedFiles = scanResult.Files.Count;
                result.ScannedBytes = scanResult.TotalSizeBytes;
                result.Warnings.AddRange(scanResult.Warnings);

                job.SourceSizeBytes = scanResult.TotalSizeBytes;
                job.SourceFileCount = scanResult.Files.Count;
                _configStore.AppendJobLog(job.Id, job.Name, "INF", $"Quét nguồn hoàn tất: {scanResult.Files.Count:N0} tệp ({FormatBytes(scanResult.TotalSizeBytes)})");

                var jobRemoteRoot = SanitizeName(job.Name);

                // Step 2: Determine actual backup type (Incremental -> Full if no previous full exists on destination)
                var effectiveType = requestedType;
                BackupSetManifest previousManifest = null;
                string baseFullSetId = null;

                if (effectiveType == BackupType.Incremental)
                {
                    previousManifest = _configStore.LoadLatestLocalManifest(job.Id);
                    if (previousManifest == null)
                    {
                        effectiveType = BackupType.Full;
                        result.Warnings.Add("No previous backup manifest found. Converting Incremental backup to Full backup.");
                    }
                    else
                    {
                        baseFullSetId = string.IsNullOrEmpty(previousManifest.BaseFullBackupSetId)
                            ? previousManifest.BackupSetId
                            : previousManifest.BaseFullBackupSetId;

                        // Verify that BOTH base Full AND latest previous backup still exist on destination
                        // so we never produce orphan or broken incremental chains
                        bool baseFullExists = await VerifyBackupSetExistsOnDestinationAsync(
                            destination, jobRemoteRoot, baseFullSetId, cancellationToken);
                        bool previousExists = baseFullExists &&
                            (string.Equals(previousManifest.BackupSetId, baseFullSetId, StringComparison.OrdinalIgnoreCase) ||
                             await VerifyBackupSetExistsOnDestinationAsync(destination, jobRemoteRoot, previousManifest.BackupSetId, cancellationToken));

                        if (!baseFullExists || !previousExists)
                        {
                            effectiveType = BackupType.Full;
                            previousManifest = null;
                            baseFullSetId = null;
                            result.Warnings.Add(!baseFullExists
                                ? "Base Full backup set is missing on destination. Converting Incremental backup to Full backup."
                                : "Previous Incremental backup set is missing on destination. Converting Incremental backup to Full backup.");
                        }
                        else if (job.Retention != null &&
                                 job.Retention.AutoFullAfterIncrementals &&
                                 job.Retention.FullBackupEveryNIncrementals > 0)
                        {
                            var localManifests = _configStore.LoadLocalManifestSummaries(job.Id);
                            int incrCount = CountIncrementalsInCurrentChain(localManifests, baseFullSetId);
                            if (incrCount >= job.Retention.FullBackupEveryNIncrementals)
                            {
                                effectiveType = BackupType.Full;
                                previousManifest = null;
                                baseFullSetId = null;
                                _configStore.AppendJobLog(job.Id, job.Name, "INF",
                                    $"Đã đạt {incrCount} bản Incremental trong chuỗi hiện tại (ngưỡng {job.Retention.FullBackupEveryNIncrementals}). Tự động chuyển sang chạy bản Full mới.");
                            }
                        }
                    }
                }

                result.BackupType = effectiveType;
                progressInfo.BackupType = effectiveType;

                // Step 3: Change detection against cumulative snapshot state
                var changes = ChangeDetector.Detect(scanResult.Files, effectiveType == BackupType.Full ? null : previousManifest);
                var filesToBackup = changes.FilesToBackup;

                result.BackedUpFiles = filesToBackup.Count;
                result.BackedUpBytes = changes.TotalBytesToBackup;
                result.DeletedFiles = changes.DeletedRelativePaths.Count;

                progressInfo.TotalFiles = filesToBackup.Count;
                progressInfo.TotalBytes = changes.TotalBytesToBackup;
                ReportProgress(progress, progressInfo, stopwatch);
                _configStore.AppendJobLog(job.Id, job.Name, "INF", $"Phát hiện thay đổi: {filesToBackup.Count:N0} tệp cần sao lưu ({FormatBytes(changes.TotalBytesToBackup)}), {changes.DeletedRelativePaths.Count} tệp đã xóa");

                // Early exit if incremental and zero changes
                if (filesToBackup.Count == 0 && changes.DeletedRelativePaths.Count == 0 && effectiveType == BackupType.Incremental)
                {
                    progressInfo.CurrentPhase = "Completed";
                    progressInfo.PercentComplete = 100.0;
                    ReportProgress(progress, progressInfo, stopwatch);
                    result.Status = result.Warnings.Count > 0 ? JobExecutionStatus.Warning : JobExecutionStatus.Success;
                    result.Message = "No changes detected since previous backup.";
                    return result;
                }

                // Step 3.5: Pre-flight disk space check (if enabled)
                bool checkDiskSpace = job.Integrity?.CheckFreeDiskSpace ?? true;
                if (checkDiskSpace && changes.TotalBytesToBackup > 0)
                {
                    progressInfo.CurrentPhase = "Checking Disk Space";
                    ReportProgress(progress, progressInfo, stopwatch);

                    if (job.Compression.Enabled)
                    {
                        var tempCheck = DiskSpaceChecker.CheckFreeSpace(tempDirForRun, changes.TotalBytesToBackup, 0.05);
                        if (!tempCheck.IsSufficient)
                        {
                            throw new IOException("Không đủ dung lượng ổ đĩa tạm (Temp): " + tempCheck.ErrorMessage);
                        }
                    }

                    if (job.Destination.Type == DestinationType.LocalOrUnc && !string.IsNullOrWhiteSpace(job.Destination.LocalPath))
                    {
                        var destCheck = DiskSpaceChecker.CheckFreeSpace(job.Destination.LocalPath, changes.TotalBytesToBackup, 0.0);
                        if (!destCheck.IsSufficient)
                        {
                            throw new IOException("Không đủ dung lượng ổ đĩa đích: " + destCheck.ErrorMessage);
                        }
                    }
                }

                // Step 4: Prepare unique backup set name and remote folder
                await destination.EnsureDirectoryAsync(jobRemoteRoot, cancellationToken);

                var createdUtc = DateTime.UtcNow;
                var timestamp = createdUtc.ToString("yyyyMMdd_HHmmss");
                var typeSuffix = effectiveType == BackupType.Full ? "FULL" : "INCR";
                var backupSetName = await ResolveUniqueBackupSetNameAsync(
                    destination, jobRemoteRoot, SanitizeName(job.Name), timestamp, typeSuffix, job.Compression.Enabled, cancellationToken);

                result.BackupSetName = backupSetName;
                _configStore.AppendJobLog(job.Id, job.Name, "INF", $"Bộ sao lưu: {backupSetName}");

                var setRemoteDir = $"{jobRemoteRoot}/{backupSetName}";

                // Build manifest (Files = delta in this set; SnapshotFiles = cumulative full snapshot)
                var manifest = new BackupSetManifest
                {
                    ManifestVersion = 2,
                    BackupSetId = backupSetName,
                    JobId = job.Id,
                    JobName = job.Name,
                    BackupType = effectiveType,
                    CreatedUtc = createdUtc,
                    BaseFullBackupSetId = effectiveType == BackupType.Full ? backupSetName : baseFullSetId,
                    PreviousBackupSetId = previousManifest?.BackupSetId ?? string.Empty,
                    IsCompressed = job.Compression.Enabled,
                    IsEncrypted = job.Compression.Enabled && job.Compression.EncryptWithPassword,
                    DeletedRelativePaths = changes.DeletedRelativePaths,
                    TotalSizeBytes = changes.TotalBytesToBackup,
                    FileCount = filesToBackup.Count
                };

                int retryCount = Math.Max(1, job.Integrity?.NetworkRetryCount ?? 3);
                bool verifySha = job.Integrity?.VerifySha256Checksum ?? true;

                foreach (var f in filesToBackup)
                {
                    manifest.Files.Add(new ManifestFileEntry
                    {
                        SourceRoot = f.SourceRoot,
                        RelativePath = f.RelativePath,
                        SizeBytes = f.SizeBytes,
                        LastWriteTimeUtc = f.LastWriteTimeUtc,
                        StoredRelativePath = f.RelativePath,
                        Sha256 = string.Empty
                    });
                }

                progressInfo.CurrentPhase = job.Compression.Enabled ? "Compressing" : "Uploading";
                progressInfo.PercentComplete = 0.0;
                ReportProgress(progress, progressInfo, stopwatch);

                // Step 5: Transfer / Compress with Retry and Checksum
                if (job.Compression.Enabled)
                {
                    await ExecuteCompressedBackupAsync(
                        job,
                        filesToBackup,
                        tempDirForRun,
                        destination,
                        jobRemoteRoot,
                        backupSetName,
                        manifest,
                        result.Warnings,
                        progressInfo,
                        progress,
                        stopwatch,
                        retryCount,
                        verifySha,
                        cancellationToken);
                }
                else
                {
                    // A folder with the final set name is discoverable even without a catalog manifest.
                    stagingRemoteDir = $"{jobRemoteRoot}/{StagingDirectoryPrefix}{Guid.NewGuid():N}";
                    await ExecuteUncompressedBackupAsync(
                        job.Name,
                        filesToBackup,
                        destination,
                        stagingRemoteDir,
                        manifest,
                        result.Warnings,
                        progressInfo,
                        progress,
                        stopwatch,
                        retryCount,
                        verifySha,
                        cancellationToken);
                }

                // Guard: never publish an empty backup set or trigger retention pruning when all files failed to transfer
                if (filesToBackup.Count > 0 && manifest.Files.Count == 0)
                {
                    throw new IOException(
                        $"Không thể sao lưu bất kỳ tệp nào trong số {filesToBackup.Count:N0} tệp cần sao lưu. Đã hủy bản sao lưu để bảo vệ các bản cũ.");
                }

                // Update actual backed-up counts after skipping any failed single files
                result.BackedUpFiles = manifest.Files.Count;
                result.BackedUpBytes = manifest.Files.Sum(x => x.SizeBytes);
                manifest.FileCount = manifest.Files.Count;
                manifest.TotalSizeBytes = result.BackedUpBytes;

                // Build cumulative SnapshotFiles so subsequent Incremental backups detect changes accurately
                var snapshotMap = new Dictionary<string, ManifestFileEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var unchanged in changes.UnchangedFiles)
                {
                    snapshotMap[unchanged.RelativePath] = new ManifestFileEntry
                    {
                        SourceRoot = unchanged.SourceRoot,
                        RelativePath = unchanged.RelativePath,
                        SizeBytes = unchanged.SizeBytes,
                        LastWriteTimeUtc = unchanged.LastWriteTimeUtc,
                        StoredRelativePath = unchanged.RelativePath
                    };
                }
                foreach (var backedUp in manifest.Files)
                {
                    snapshotMap[backedUp.RelativePath] = backedUp;
                }
                manifest.SnapshotFiles = snapshotMap.Values.ToList();

                // Step 6: Commit backup manifest locally only (Zero-pollute destination per Option A)
                progressInfo.CurrentPhase = "Finalizing";
                ReportProgress(progress, progressInfo, stopwatch);

                if (stagingRemoteDir != null)
                {
                    if (await destination.DirectoryExistsAsync(setRemoteDir, cancellationToken)
                        || await destination.FileExistsAsync(setRemoteDir, cancellationToken))
                    {
                        throw new IOException($"Backup set already exists: '{setRemoteDir}'.");
                    }
                    // Finish publication and commit the manifest if cancellation arrives during the rename.
                    cancellationToken.ThrowIfCancellationRequested();
                    await destination.RenameAsync(stagingRemoteDir, setRemoteDir, CancellationToken.None);
                    stagingRemoteDir = null;
                }
                _configStore.SaveLocalManifest(manifest);

                result.ManifestPathOnDestination = string.Empty;

                // Step 7: Apply retention (passing ConfigStore + jobId so local catalog stays synced)
                progressInfo.CurrentPhase = "Applying Retention";
                ReportProgress(progress, progressInfo, stopwatch);

                try
                {
                    var retention = new RetentionManager(destination, _configStore, job.Id);
                    var pruned = await retention.ApplyRetentionAsync(jobRemoteRoot, job.Retention, cancellationToken);
                    if (pruned > 0)
                    {
                        Debug.WriteLine($"[BackupEngine] Retention: pruned {pruned} old backup set(s).");
                        _configStore.AppendJobLog(job.Id, job.Name, "INF", $"Chính sách lưu giữ đã dọn dẹp {pruned} điểm sao lưu cũ.");
                    }
                }
                catch (Exception ex)
                {
                    result.Warnings.Add($"Retention failed: {ex.Message}");
                }

                progressInfo.CurrentPhase = "Completed";
                progressInfo.PercentComplete = 100.0;
                ReportProgress(progress, progressInfo, stopwatch);

                result.Status = result.Warnings.Count > 0 ? JobExecutionStatus.Warning : JobExecutionStatus.Success;
                result.Message = $"Backup completed successfully. {result.BackedUpFiles} files ({FormatBytes(result.BackedUpBytes)}).";
            }
            catch (OperationCanceledException)
            {
                result.Status = JobExecutionStatus.Cancelled;
                result.Message = "Backup was cancelled by user.";
            }
            catch (Exception ex)
            {
                result.Status = JobExecutionStatus.Failed;
                result.Message = "Backup failed: " + ex.Message;
                result.Errors.Add(ex.ToString());
            }
            finally
            {
                result.EndTimeUtc = DateTime.UtcNow;
                if (stagingRemoteDir != null)
                {
                    try
                    {
                        await destination.DeleteDirectoryAsync(stagingRemoteDir, true, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        result.Warnings.Add($"Unable to remove incomplete backup '{stagingRemoteDir}': {ex.Message}");
                    }
                }
                result.WarningCount = result.Warnings.Count;
                result.ErrorCount = result.Errors.Count;
                destination?.Dispose();
                vssContext?.Dispose();

                if (tempDirForRun != null && Directory.Exists(tempDirForRun))
                {
                    try { Directory.Delete(tempDirForRun, true); } catch { }
                }

                _configStore.SaveHistoryRecord(result);

                job.LastRunUtc = result.StartTimeUtc;
                job.LastStatus = result.Status;
                job.LastMessage = result.Message;
                job.LastSizeBytes = result.BackedUpBytes;
                job.LastFileCount = result.BackedUpFiles;
            }

            return result;
        }

        internal static int CountIncrementalsInCurrentChain(
            IEnumerable<BackupSetManifest> localManifests,
            string baseFullSetId)
        {
            if (localManifests == null || string.IsNullOrEmpty(baseFullSetId))
                return 0;

            var chronological = localManifests
                .Where(m => m != null && !string.IsNullOrEmpty(m.BackupSetId))
                .OrderBy(m => m.CreatedUtc)
                .ThenBy(m => m.BackupType == BackupType.Full ? 0 : 1)
                .ThenBy(m => m.BackupSetId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            int count = 0;
            bool inCurrentChain = false;
            foreach (var m in chronological)
            {
                if (m.BackupType == BackupType.Full)
                {
                    inCurrentChain = string.Equals(m.BackupSetId, baseFullSetId, StringComparison.OrdinalIgnoreCase);
                    if (inCurrentChain)
                        count = 0;
                    continue;
                }

                if (string.Equals(m.BaseFullBackupSetId, baseFullSetId, StringComparison.OrdinalIgnoreCase) ||
                    (string.IsNullOrEmpty(m.BaseFullBackupSetId) && inCurrentChain))
                {
                    count++;
                }
            }

            return count;
        }

        private static async Task<bool> VerifyBackupSetExistsOnDestinationAsync(
            IDestination destination,
            string jobRemoteRoot,
            string backupSetId,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(backupSetId))
                return false;

            try
            {
                if (await destination.FileExistsAsync($"{jobRemoteRoot}/{backupSetId}.zip", cancellationToken))
                    return true;
                if (await destination.DirectoryExistsAsync($"{jobRemoteRoot}/{backupSetId}", cancellationToken))
                    return true;
            }
            catch { }

            return false;
        }

        private static async Task<string> ResolveUniqueBackupSetNameAsync(
            IDestination destination,
            string jobRemoteRoot,
            string sanitizedJobName,
            string timestamp,
            string typeSuffix,
            bool isCompressed,
            CancellationToken cancellationToken)
        {
            string candidate = $"{sanitizedJobName}_{timestamp}_{typeSuffix}";
            for (int seq = 2; seq <= 20; seq++)
            {
                bool exists = isCompressed
                    ? await destination.FileExistsAsync($"{jobRemoteRoot}/{candidate}.zip", cancellationToken)
                    : await destination.DirectoryExistsAsync($"{jobRemoteRoot}/{candidate}", cancellationToken);

                if (!exists)
                    return candidate;

                candidate = $"{sanitizedJobName}_{timestamp}_{seq}_{typeSuffix}";
            }
            return $"{sanitizedJobName}_{timestamp}_{Guid.NewGuid().ToString("N").Substring(0, 4)}_{typeSuffix}";
        }

        private static async Task ExecuteCompressedBackupAsync(
            BackupJob job,
            List<ScannedFile> files,
            string tempDir,
            IDestination destination,
            string jobRemoteRoot,
            string backupSetName,
            BackupSetManifest manifest,
            List<string> warnings,
            JobProgressInfo progressInfo,
            IProgress<JobProgressInfo> progress,
            Stopwatch stopwatch,
            int retryCount,
            bool verifySha256,
            CancellationToken cancellationToken)
        {
            var zipFileName = $"{backupSetName}.zip";
            var localZipPath = Path.Combine(tempDir, zipFileName);
            var remoteZipFinal = $"{jobRemoteRoot}/{zipFileName}";
            var remoteZipPartial = $"{jobRemoteRoot}/{zipFileName}.partial";

            manifest.ArchiveFileName = zipFileName;

            progressInfo.CurrentPhase = "Compressing";
            ReportProgress(progress, progressInfo, stopwatch);

            string password = null;
            if (job.Compression.EncryptWithPassword)
            {
                if (!SecretProtector.TryUnprotect(job.Compression.PasswordProtected, out password, out var decryptErr) ||
                    string.IsNullOrEmpty(password))
                {
                    throw new InvalidOperationException("ZIP encryption is enabled but password is missing or could not be decrypted." +
                        (decryptErr != null ? " (" + decryptErr.Message + ")" : ""));
                }
            }

            long lastCompressReportMs = 0;
            var compressProgress = new Progress<long>(bytes =>
            {
                var nowMs = stopwatch.ElapsedMilliseconds;
                if (nowMs - lastCompressReportMs < 150 && bytes < progressInfo.TotalBytes) return;
                lastCompressReportMs = nowMs;

                var snap = progressInfo.Clone();
                snap.ProcessedBytes = bytes;
                if (snap.TotalBytes > 0)
                    snap.PercentComplete = Math.Min(50.0, (double)bytes / snap.TotalBytes * 50.0);
                snap.Elapsed = stopwatch.Elapsed;
                progress?.Report(snap);
            });

            var zipCreateResult = await Task.Run(() =>
            {
                return ZipArchiveHelper.CreateZipArchiveWithStats(
                    localZipPath,
                    files,
                    (int)job.Compression.Level,
                    password,
                    compressProgress,
                    cancellationToken,
                    warnings);
            }, cancellationToken);

            // Sync manifest.Files with the exact files archived (remove skipped locked files & update live sizes)
            if (manifest != null)
            {
                manifest.Files.RemoveAll(entry => !zipCreateResult.ArchivedFileSizes.ContainsKey(entry.RelativePath));
                foreach (var entry in manifest.Files)
                {
                    if (zipCreateResult.ArchivedFileSizes.TryGetValue(entry.RelativePath, out var actualSize))
                    {
                        entry.SizeBytes = actualSize;
                    }
                }
            }

            if (files.Count > 0 && zipCreateResult.ArchivedFileSizes.Count == 0)
            {
                try { if (File.Exists(localZipPath)) File.Delete(localZipPath); } catch { }
                throw new IOException($"Không thể nén bất kỳ tệp nào trong số {files.Count:N0} tệp (tất cả đều bị khóa hoặc không đọc được).");
            }

            // Compute local SHA-256 before upload
            string localSha = string.Empty;
            if (verifySha256)
            {
                progressInfo.CurrentPhase = "Calculating Checksum";
                ReportProgress(progress, progressInfo, stopwatch);
                localSha = await Task.Run(() => ChecksumVerifier.ComputeSha256(localZipPath, cancellationToken), cancellationToken);
            }

            // Upload zip file with retry; clean up partial on any failure
            progressInfo.CurrentPhase = "Uploading";
            var zipSize = new FileInfo(localZipPath).Length;
            progressInfo.TotalBytes = zipSize;
            progressInfo.ProcessedBytes = 0;
            progressInfo.PercentComplete = 50.0;
            ReportProgress(progress, progressInfo, stopwatch);

            long lastUploadReportMs = 0;
            var uploadProgress = new Progress<long>(bytes =>
            {
                var nowMs = stopwatch.ElapsedMilliseconds;
                if (nowMs - lastUploadReportMs < 150 && bytes < zipSize) return;
                lastUploadReportMs = nowMs;

                var snap = progressInfo.Clone();
                snap.ProcessedBytes = bytes;
                if (zipSize > 0)
                    snap.PercentComplete = Math.Min(99.0, 50.0 + ((double)bytes / zipSize * 50.0));
                snap.Elapsed = stopwatch.Elapsed;
                progress?.Report(snap);
            });

            try
            {
                await RetryHelper.ExecuteWithRetryAsync(
                    () => destination.UploadFileAsync(localZipPath, remoteZipPartial, uploadProgress, cancellationToken),
                    retryCount,
                    3000,
                    null,
                    cancellationToken);

                if (verifySha256 && !string.IsNullOrEmpty(localSha))
                {
                    progressInfo.CurrentPhase = "Verifying Checksum";
                    ReportProgress(progress, progressInfo, stopwatch);

                    using (var remoteStream = await destination.OpenReadStreamAsync(remoteZipPartial, cancellationToken))
                    {
                        var remoteSha = await ChecksumVerifier.ComputeSha256Async(remoteStream, cancellationToken);
                        if (!ChecksumVerifier.VerifyChecksum(localSha, remoteSha))
                        {
                            throw new InvalidOperationException($"Checksum verification failed for '{zipFileName}'. " +
                                $"Nguồn ({localSha}) không khớp với đích ({remoteSha}). Dữ liệu có thể bị lỗi đường truyền.");
                        }
                    }
                }

                await RetryHelper.ExecuteWithRetryAsync(
                    () => destination.RenameAsync(remoteZipPartial, remoteZipFinal, cancellationToken),
                    retryCount,
                    2000,
                    null,
                    cancellationToken);
            }
            catch
            {
                try
                {
                    await destination.DeleteFileAsync(remoteZipPartial, CancellationToken.None);
                }
                catch { }
                throw;
            }
        }

        private static async Task ExecuteUncompressedBackupAsync(
            string jobName,
            List<ScannedFile> files,
            IDestination destination,
            string setRemoteDir,
            BackupSetManifest manifest,
            List<string> warnings,
            JobProgressInfo progressInfo,
            IProgress<JobProgressInfo> progress,
            Stopwatch stopwatch,
            int retryCount,
            bool verifySha256,
            CancellationToken cancellationToken)
        {
            await destination.EnsureDirectoryAsync(setRemoteDir, cancellationToken);

            progressInfo.CurrentPhase = "Uploading";
            long totalBytesUploaded = 0;
            int fileIndex = 0;
            long lastReportMs = 0;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                fileIndex++;
                progressInfo.CurrentFile = file.RelativePath;
                progressInfo.ProcessedFiles = fileIndex;
                progressInfo.CurrentPhase = "Uploading";
                progressInfo.ProcessedBytes = totalBytesUploaded;
                if (progressInfo.TotalBytes > 0)
                    progressInfo.PercentComplete = Math.Min(100.0, (double)totalBytesUploaded / progressInfo.TotalBytes * 100.0);

                var nowMs = stopwatch.ElapsedMilliseconds;
                if (nowMs - lastReportMs >= 150 || fileIndex == 1 || fileIndex == files.Count)
                {
                    lastReportMs = nowMs;
                    ReportProgress(progress, progressInfo, stopwatch);
                }

                var remoteFilePath = $"{setRemoteDir}/{file.RelativePath.Replace('\\', '/')}";
                var remotePartialPath = remoteFilePath + ".partial";
                long baseOffset = totalBytesUploaded;
                long lastFileProgressMs = 0;

                var fileProgress = new Progress<long>(bytes =>
                {
                    var curMs = stopwatch.ElapsedMilliseconds;
                    if (curMs - lastFileProgressMs < 150) return;
                    lastFileProgressMs = curMs;

                    var snap = progressInfo.Clone();
                    var currentTotal = baseOffset + bytes;
                    snap.ProcessedBytes = currentTotal;
                    if (snap.TotalBytes > 0)
                        snap.PercentComplete = Math.Min(100.0, (double)currentTotal / snap.TotalBytes * 100.0);
                    snap.Elapsed = stopwatch.Elapsed;
                    progress?.Report(snap);
                });

                try
                {
                    string localSha = null;
                    if (verifySha256)
                    {
                        localSha = await Task.Run(() => ChecksumVerifier.ComputeSha256(file.FullPath, cancellationToken), cancellationToken);
                    }

                    await RetryHelper.ExecuteWithRetryAsync(
                        () => destination.UploadFileAsync(file.FullPath, remotePartialPath, fileProgress, cancellationToken),
                        retryCount,
                        2000,
                        null,
                        cancellationToken);

                    long actualUploadedBytes = file.SizeBytes;
                    try { actualUploadedBytes = new FileInfo(file.FullPath).Length; } catch { }

                    var manifestEntry = manifest?.Files.Find(x => x.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));
                    if (manifestEntry != null)
                    {
                        manifestEntry.SizeBytes = actualUploadedBytes;
                        if (verifySha256 && !string.IsNullOrEmpty(localSha))
                            manifestEntry.Sha256 = localSha;
                    }

                    if (verifySha256 && !string.IsNullOrEmpty(localSha))
                    {
                        using (var remoteStream = await destination.OpenReadStreamAsync(remotePartialPath, cancellationToken))
                        {
                            var remoteSha = await ChecksumVerifier.ComputeSha256Async(remoteStream, cancellationToken);
                            if (!ChecksumVerifier.VerifyChecksum(localSha, remoteSha))
                            {
                                throw new InvalidOperationException($"Checksum verification failed for '{file.RelativePath}'. " +
                                    $"Nguồn ({localSha}) không khớp với đích ({remoteSha}).");
                            }
                        }
                    }

                    await RetryHelper.ExecuteWithRetryAsync(
                        () => destination.RenameAsync(remotePartialPath, remoteFilePath, cancellationToken),
                        retryCount,
                        2000,
                        null,
                        cancellationToken);

                    totalBytesUploaded += actualUploadedBytes;
                }
                catch (OperationCanceledException)
                {
                    try { await destination.DeleteFileAsync(remotePartialPath, CancellationToken.None); } catch { }
                    throw;
                }
                catch (Exception ex)
                {
                    try { await destination.DeleteFileAsync(remotePartialPath, CancellationToken.None); } catch { }

                    if (RetryHelper.IsDiskFull(ex))
                    {
                        throw new IOException("Ổ đĩa đích đã đầy (Disk Full). Đã dừng tác vụ sao lưu.", ex);
                    }

                    Serilog.Log.Warning("[BackupEngine] [Job '{JobName}'] Cảnh báo: Lỗi sao lưu tệp '{FilePath}': {Message}. Bỏ qua tệp này và tiếp tục sao lưu.", jobName, file.RelativePath, ex.Message);
                    warnings?.Add($"Lỗi sao lưu '{file.RelativePath}': {ex.Message}");
                    manifest?.Files.RemoveAll(x => x.RelativePath.Equals(file.RelativePath, StringComparison.OrdinalIgnoreCase));
                }
            }

            progressInfo.ProcessedBytes = totalBytesUploaded;
            progressInfo.PercentComplete = 100.0;
            ReportProgress(progress, progressInfo, stopwatch);
        }

        private static void ReportProgress(IProgress<JobProgressInfo> progress, JobProgressInfo info, Stopwatch stopwatch)
        {
            if (progress == null) return;
            var snap = info.Clone();
            snap.Elapsed = stopwatch.Elapsed;
            progress.Report(snap);
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Job";
            return ConfigStore.Sanitize(name);
        }

        private static string FormatBytes(long bytes)
        {
            return SubFolderStats.FormatSizeBytes(bytes);
        }
    }
}

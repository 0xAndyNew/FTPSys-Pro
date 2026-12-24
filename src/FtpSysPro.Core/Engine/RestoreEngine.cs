using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Compression;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;
using Newtonsoft.Json;

namespace FtpSysPro.Core.Engine
{
    public class RestoreOptions
    {
        public string TargetDirectory { get; set; } = string.Empty;
        public bool OverwriteExisting { get; set; } = true;
        public string ZipPassword { get; set; } = string.Empty;
        public string SelectedSubFolder { get; set; } = string.Empty;
        public List<string> SelectedSubFolders { get; set; } = new List<string>();
        public List<string> SelectedFiles { get; set; } = new List<string>();
        public Dictionary<string, string> SelectedFileVersions { get; set; }
        public Dictionary<string, string> SelectedRawFileVersions
        {
            get => SelectedFileVersions;
            set => SelectedFileVersions = value;
        }

        public List<string> GetAllSubFolderFilters()
        {
            var list = new List<string>();
            if (SelectedSubFolders != null && SelectedSubFolders.Count > 0)
            {
                // Preserve exact folder names (including legal ';' characters) when structured list is provided
                list.AddRange(SelectedSubFolders.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            else if (!string.IsNullOrWhiteSpace(SelectedSubFolder))
            {
                var parts = SelectedSubFolder.Split(new[] { '\r', '\n', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
                list.AddRange(parts.Select(x => x.Trim()).Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public class RestoreResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int RestoredFiles { get; set; }
        public long RestoredBytes { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
        public List<string> Errors { get; set; } = new List<string>();
    }

    public partial class RestoreEngine
    {
        private static readonly Regex DirSetPattern = new Regex(
            @"^(.*?)(?:_|^)(\d{8}_\d{6})(?:_\d+)?_(FULL|INCR)$",
            RegexOptions.IgnoreCase);

        private static readonly Regex ZipSetPattern = new Regex(
            @"^(.*?)(?:_|^)(\d{8}_\d{6})(?:_\d+)?_(FULL|INCR)\.zip$",
            RegexOptions.IgnoreCase);

        private readonly ConfigStore _configStore;

        public RestoreEngine(ConfigStore configStore)
        {
            _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        }

        public async Task<List<BackupSetManifest>> ListAvailableBackupSetsAsync(
            BackupJob job,
            CancellationToken cancellationToken = default)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            using (var destination = BackupEngine.CreateDestination(job.Destination))
            {
                var jobRemoteRoot = SanitizeName(job.Name);
                var sets = await ListAvailableBackupSetsInternalAsync(destination, jobRemoteRoot, job, cancellationToken, summaryOnly: true);
                return sets.Select(s => s.ToIpcSummary()).ToList();
            }
        }

        public async Task<List<BackupSetManifest>> ListAvailableBackupSetsFromDestinationAsync(
            DestinationConfig destinationConfig,
            string remoteRoot = "",
            CancellationToken cancellationToken = default)
        {
            if (destinationConfig == null) throw new ArgumentNullException(nameof(destinationConfig));

            using (var destination = BackupEngine.CreateDestination(destinationConfig))
            {
                var sets = await ListAvailableBackupSetsInternalAsync(destination, remoteRoot ?? "", null, cancellationToken, summaryOnly: true);
                return sets.Select(s => s.ToIpcSummary()).ToList();
            }
        }

        private async Task<List<BackupSetManifest>> ListAvailableBackupSetsInternalAsync(
            IDestination destination,
            string remoteRoot,
            BackupJob job,
            CancellationToken cancellationToken,
            bool summaryOnly = false)
        {
            // 1. Discover actual backup sets present on the destination first so pruned/deleted sets never show as phantom items
            var discovered = new List<BackupSetManifest>();
            await ScanDestinationForBackupSetsAsync(destination, remoteRoot ?? "", job, discovered, cancellationToken);

            // 2. Enrich discovered sets with local catalog metadata (summary-only streaming when just listing sets)
            if (_configStore != null && job != null && !string.IsNullOrEmpty(job.Id))
            {
                var localManifests = summaryOnly
                    ? _configStore.LoadLocalManifestSummaries(job.Id)
                    : _configStore.LoadLocalManifests(job.Id);
                var localSets = localManifests
                    .ToDictionary(s => s.BackupSetId, StringComparer.OrdinalIgnoreCase);

                for (int i = 0; i < discovered.Count; i++)
                {
                    var d = discovered[i];
                    if (localSets.TryGetValue(d.BackupSetId, out var local))
                    {
                        local.HasStoredFileCatalog = true;
                        local.RelativeLocation = d.RelativeLocation;
                        if (string.IsNullOrEmpty(local.ArchiveFileName) && !string.IsNullOrEmpty(d.ArchiveFileName))
                            local.ArchiveFileName = d.ArchiveFileName;
                        if (local.TotalSizeBytes <= 0 && d.TotalSizeBytes > 0)
                            local.TotalSizeBytes = d.TotalSizeBytes;
                        discovered[i] = local;
                    }
                }
            }

            return discovered.OrderByDescending(m => m.CreatedUtc).ToList();
        }

        private static async Task ScanDestinationForBackupSetsAsync(
            IDestination destination,
            string remotePath,
            BackupJob job,
            List<BackupSetManifest> list,
            CancellationToken cancellationToken)
        {
            var items = await destination.ListAsync(remotePath, cancellationToken);

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (item.IsDirectory && item.Name.StartsWith(BackupEngine.StagingDirectoryPrefix, StringComparison.Ordinal))
                    continue;

                if (item.Name.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using (var stream = await destination.OpenReadStreamAsync(item.FullPath, cancellationToken))
                        using (var reader = new StreamReader(stream))
                        {
                            var json = await reader.ReadToEndAsync();
                            var m = JsonConvert.DeserializeObject<BackupSetManifest>(json);
                            if (m != null && !list.Any(x => x.BackupSetId.Equals(m.BackupSetId, StringComparison.OrdinalIgnoreCase)))
                            {
                                m.HasStoredFileCatalog = true;
                                m.RelativeLocation = remotePath ?? string.Empty;
                                if (string.IsNullOrEmpty(m.ArchiveFileName) && m.IsCompressed)
                                    m.ArchiveFileName = $"{m.BackupSetId}.zip";
                                list.Add(m);
                            }
                        }
                    }
                    catch { }
                }
                else if (item.IsDirectory)
                {
                    var subManifestPath = string.IsNullOrEmpty(remotePath)
                        ? $"{item.Name}/manifest.json"
                        : $"{remotePath}/{item.Name}/manifest.json";

                    bool loaded = false;
                    if (await destination.FileExistsAsync(subManifestPath, cancellationToken))
                    {
                        try
                        {
                            using (var stream = await destination.OpenReadStreamAsync(subManifestPath, cancellationToken))
                            using (var reader = new StreamReader(stream))
                            {
                                var json = await reader.ReadToEndAsync();
                                var m = JsonConvert.DeserializeObject<BackupSetManifest>(json);
                                if (m != null && string.Equals(m.BackupSetId, item.Name, StringComparison.OrdinalIgnoreCase)
                                    && !list.Any(x => x.BackupSetId.Equals(m.BackupSetId, StringComparison.OrdinalIgnoreCase)))
                                {
                                    m.HasStoredFileCatalog = true;
                                    m.RelativeLocation = remotePath ?? string.Empty;
                                    list.Add(m);
                                    loaded = true;
                                }
                            }
                        }
                        catch { }
                    }

                    if (!loaded && !list.Any(x => x.BackupSetId.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        var match = DirSetPattern.Match(item.Name);
                        if (match.Success)
                        {
                            string prefix = match.Groups[1].Value;
                            string dateStr = match.Groups[2].Value;
                            string typeStr = match.Groups[3].Value.ToUpperInvariant();
                            var dateStyle = string.IsNullOrEmpty(prefix)
                                ? (DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal)
                                : (DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                            if (DateTime.TryParseExact(dateStr, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                    dateStyle, out var dt))
                            {
                                string inferredJobName = !string.IsNullOrEmpty(prefix)
                                    ? prefix
                                    : (!string.IsNullOrEmpty(remotePath) ? Path.GetFileName(remotePath.TrimEnd('/', '\\')) : item.Name);
                                list.Add(new BackupSetManifest
                                {
                                    BackupSetId = item.Name,
                                    JobId = job?.Id ?? string.Empty,
                                    JobName = job?.Name ?? inferredJobName,
                                    CreatedUtc = dt,
                                    BackupType = typeStr == "FULL" ? BackupType.Full : BackupType.Incremental,
                                    BaseFullBackupSetId = typeStr == "FULL" ? item.Name : string.Empty,
                                    IsCompressed = false,
                                    RelativeLocation = remotePath ?? string.Empty
                                });
                            }
                        }
                    }
                }
                else if (item.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var setId = Path.GetFileNameWithoutExtension(item.Name);
                    if (!list.Any(x => x.BackupSetId.Equals(setId, StringComparison.OrdinalIgnoreCase)))
                    {
                        var match = ZipSetPattern.Match(item.Name);
                        if (match.Success)
                        {
                            string prefix = match.Groups[1].Value;
                            string dateStr = match.Groups[2].Value;
                            string typeStr = match.Groups[3].Value.ToUpperInvariant();
                            var dateStyle = string.IsNullOrEmpty(prefix)
                                ? (DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal)
                                : (DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                            if (DateTime.TryParseExact(dateStr, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                                    dateStyle, out var dt))
                            {
                                string inferredJobName = !string.IsNullOrEmpty(prefix)
                                    ? prefix
                                    : (!string.IsNullOrEmpty(remotePath) ? Path.GetFileName(remotePath.TrimEnd('/', '\\')) : setId);
                                list.Add(new BackupSetManifest
                                {
                                    BackupSetId = setId,
                                    JobId = job?.Id ?? string.Empty,
                                    JobName = job?.Name ?? inferredJobName,
                                    CreatedUtc = dt,
                                    BackupType = typeStr == "FULL" ? BackupType.Full : BackupType.Incremental,
                                    BaseFullBackupSetId = typeStr == "FULL" ? setId : string.Empty,
                                    IsCompressed = true,
                                    ArchiveFileName = item.Name,
                                    TotalSizeBytes = item.SizeBytes,
                                    RelativeLocation = remotePath ?? string.Empty
                                });
                            }
                        }
                    }
                }
            }

            // Check one level of job subdirectories when scanning root
            if (string.IsNullOrEmpty(remotePath))
            {
                foreach (var dir in items.Where(i => i.IsDirectory && !DirSetPattern.IsMatch(i.Name)
                    && !i.Name.StartsWith(BackupEngine.StagingDirectoryPrefix, StringComparison.Ordinal)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await ScanDestinationForBackupSetsAsync(destination, dir.Name, job, list, cancellationToken);
                }
            }
        }

        public async Task<RestoreResult> RestoreToPointInTimeAsync(
            BackupJob job,
            string targetBackupSetId,
            RestoreOptions options,
            IProgress<JobProgressInfo> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            using (var destination = BackupEngine.CreateDestination(job.Destination))
            {
                var jobRemoteRoot = SanitizeName(job.Name);
                var defaultPassword = job.Compression?.EncryptWithPassword == true
                    ? SecretProtector.Unprotect(job.Compression.PasswordProtected)
                    : null;

                return await RestoreFromDestinationInternalAsync(
                    destination,
                    jobRemoteRoot,
                    targetBackupSetId,
                    options,
                    defaultPassword,
                    job,
                    progress,
                    cancellationToken);
            }
        }

        public async Task<RestoreResult> RestoreFromDestinationToPointInTimeAsync(
            DestinationConfig destinationConfig,
            string remoteRoot,
            string targetBackupSetId,
            RestoreOptions options,
            string defaultPassword = null,
            IProgress<JobProgressInfo> progress = null,
            CancellationToken cancellationToken = default)
        {
            if (destinationConfig == null) throw new ArgumentNullException(nameof(destinationConfig));

            using (var destination = BackupEngine.CreateDestination(destinationConfig))
            {
                return await RestoreFromDestinationInternalAsync(
                    destination,
                    remoteRoot ?? "",
                    targetBackupSetId,
                    options,
                    defaultPassword,
                    null,
                    progress,
                    cancellationToken);
            }
        }

        private static void ValidateSafeRestoreTarget(string canonicalTargetDir)
        {
            var normalized = canonicalTargetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var protectedRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (var root in protectedRoots)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                var cleanRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (normalized.Equals(cleanRoot, StringComparison.OrdinalIgnoreCase) ||
                    normalized.StartsWith(cleanRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UnauthorizedAccessException(
                        $"Không cho phép phục hồi dữ liệu trực tiếp vào thư mục hệ thống '{cleanRoot}'. Vui lòng chọn thư mục đích khác.");
                }
            }
        }

        private async Task<RestoreResult> RestoreFromDestinationInternalAsync(
            IDestination destination,
            string remoteRoot,
            string targetBackupSetId,
            RestoreOptions options,
            string defaultPassword,
            BackupJob job,
            IProgress<JobProgressInfo> progress,
            CancellationToken cancellationToken)
        {
            var result = new RestoreResult();

            if (options == null || string.IsNullOrWhiteSpace(options.TargetDirectory))
            {
                result.Success = false;
                result.Message = "Target restore directory must be specified";
                result.Errors.Add(result.Message);
                return result;
            }

            var canonicalTargetDir = Path.GetFullPath(options.TargetDirectory);
            try
            {
                ValidateSafeRestoreTarget(canonicalTargetDir);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                result.Errors.Add(ex.Message);
                return result;
            }
            bool selectsVersions = options.SelectedFileVersions?.Count > 0;
            if (!selectsVersions && (options.SelectedFiles?.Count ?? 0) == 0 && !Directory.Exists(canonicalTargetDir))
            {
                Directory.CreateDirectory(canonicalTargetDir);
            }

            var baseTemp = _configStore?.TempDirectory ?? Path.Combine(_configStore?.BaseDirectory ?? AppDomain.CurrentDomain.BaseDirectory, "temp");
            var tempDir = Path.Combine(baseTemp, "restore_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                var allSets = await ListAvailableBackupSetsInternalAsync(destination, remoteRoot, job, cancellationToken);
                var targetSet = allSets.FirstOrDefault(s => s.BackupSetId.Equals(targetBackupSetId, StringComparison.OrdinalIgnoreCase));
                if (targetSet == null)
                {
                    result.Success = false;
                    result.Message = $"Backup set '{targetBackupSetId}' not found";
                    result.Errors.Add(result.Message);
                    return result;
                }

                if (selectsVersions || options.SelectedFiles?.Count > 0)
                {
                    if (selectsVersions && options.SelectedFiles?.Count > 0
                        || (selectsVersions || targetSet.IsCompressed) && options.GetAllSubFolderFilters().Count > 0)
                        throw new InvalidOperationException("Choose files by path or by backup version.");

                    var selectedChain = targetSet.IsCompressed && targetSet.BackupType == BackupType.Incremental
                        ? ResolveZipRestoreChain(allSets, targetSet)
                        : ResolveRestoreChain(allSets, targetSet, result.Warnings);
                    return await RestoreSelectedSetFilesAsync(destination, remoteRoot, selectedChain, options, defaultPassword,
                        canonicalTargetDir, tempDir, result, progress, cancellationToken);
                }

                var chain = ResolveRestoreChain(allSets, targetSet, result.Warnings);

                var activeFilters = options.GetAllSubFolderFilters();
                // Incremental sets may replace files written earlier in this restore.
                var restoredPaths = !options.OverwriteExisting && chain.Count > 1
                    ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    : null;
                int setIndex = 0;

                foreach (var set in chain)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    setIndex++;

                    progress?.Report(new JobProgressInfo
                    {
                        JobId = job?.Id ?? string.Empty,
                        JobName = set.JobName,
                        BackupType = set.BackupType,
                        CurrentPhase = "Restoring",
                        CurrentFile = set.BackupSetId,
                        ProcessedFiles = result.RestoredFiles,
                        ProcessedBytes = result.RestoredBytes,
                        PercentComplete = chain.Count > 0 ? ((double)(setIndex - 1) / chain.Count * 100.0) : 0
                    });

                    var effectivePassword = string.IsNullOrEmpty(options.ZipPassword)
                        ? defaultPassword
                        : options.ZipPassword;

                    if (set.IsCompressed)
                    {
                        var archiveName = string.IsNullOrEmpty(set.ArchiveFileName)
                            ? $"{set.BackupSetId}.zip"
                            : set.ArchiveFileName;

                        var candidatePaths = new List<string>();
                        if (!string.IsNullOrEmpty(set.RelativeLocation))
                        {
                            candidatePaths.Add($"{set.RelativeLocation.TrimEnd('/')}/{archiveName}");
                        }
                        if (!string.IsNullOrEmpty(remoteRoot))
                        {
                            var rootCandidate = $"{remoteRoot.TrimEnd('/')}/{archiveName}";
                            if (!candidatePaths.Contains(rootCandidate, StringComparer.OrdinalIgnoreCase))
                                candidatePaths.Add(rootCandidate);
                        }
                        if (!candidatePaths.Contains(archiveName, StringComparer.OrdinalIgnoreCase))
                            candidatePaths.Add(archiveName);

                        string remoteZip = null;
                        foreach (var path in candidatePaths)
                        {
                            if (await destination.FileExistsAsync(path, cancellationToken))
                            {
                                remoteZip = path;
                                break;
                            }
                        }
                        if (remoteZip == null) remoteZip = candidatePaths[0];

                        var localZip = Path.Combine(tempDir, ConfigStore.Sanitize(Path.GetFileName(archiveName)));

                        await RetryHelper.ExecuteWithRetryAsync(
                            () => destination.DownloadFileAsync(remoteZip, localZip, null, cancellationToken),
                            3,
                            2000,
                            null,
                            cancellationToken);

                        var extractStats = ZipArchiveHelper.ExtractZipArchiveWithStats(
                            localZip,
                            canonicalTargetDir,
                            effectivePassword,
                            options.OverwriteExisting,
                            null,
                            cancellationToken,
                            activeFilters.Count == 0 ? options.SelectedSubFolder : null,
                            activeFilters,
                            restoredPaths);

                        result.RestoredFiles += extractStats.FilesExtracted;
                        result.RestoredBytes += extractStats.BytesExtracted;

                        try { File.Delete(localZip); } catch { }
                    }
                    else
                    {
                        var remoteDir = GetRawSetDirectory(set);

                        if (set.Files != null && set.Files.Count > 0)
                        {
                            foreach (var f in set.Files)
                            {
                                cancellationToken.ThrowIfCancellationRequested();

                                if (!MatchesAnySubFolder(f.RelativePath, activeFilters))
                                    continue;

                                var localFile = EnsureWithinTargetDirectory(canonicalTargetDir, f.RelativePath);
                                EnsureNoRestoreLinks(canonicalTargetDir, localFile);
                                var remoteFile = $"{remoteDir}/{f.RelativePath.Replace('\\', '/')}";

                                if (!options.OverwriteExisting && File.Exists(localFile)
                                    && restoredPaths?.Contains(localFile) != true)
                                    continue;

                                var localParent = Path.GetDirectoryName(localFile);
                                if (!string.IsNullOrEmpty(localParent) && !Directory.Exists(localParent))
                                    Directory.CreateDirectory(localParent);

                                var stagedFile = Path.Combine(localParent, ".ftpsyspro-restore-" + Guid.NewGuid().ToString("N"));
                                try
                                {
                                    await RetryHelper.ExecuteWithRetryAsync(
                                        () => destination.DownloadFileAsync(remoteFile, stagedFile, null, cancellationToken),
                                        3,
                                        2000,
                                        null,
                                        cancellationToken);

                                    if (!string.IsNullOrEmpty(f.Sha256))
                                    {
                                        var actualSha = ChecksumVerifier.ComputeSha256(stagedFile, cancellationToken);
                                        if (!ChecksumVerifier.VerifyChecksum(f.Sha256, actualSha))
                                            throw new InvalidDataException($"SHA-256 verification failed for '{f.RelativePath}'.");
                                    }

                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (File.Exists(localFile))
                                    {
                                        ZipArchiveHelper.ClearReadOnlyAttribute(localFile);
                                        File.Replace(stagedFile, localFile, null, ignoreMetadataErrors: true);
                                    }
                                    else
                                    {
                                        File.Move(stagedFile, localFile);
                                    }
                                }
                                finally
                                {
                                    try { if (File.Exists(stagedFile)) File.Delete(stagedFile); } catch { }
                                }

                                restoredPaths?.Add(localFile);
                                result.RestoredFiles++;
                                result.RestoredBytes += f.SizeBytes;
                            }
                        }
                        else
                        {
                            await DownloadRemoteDirectoryRecursiveAsync(
                                destination,
                                remoteDir,
                                "",
                                canonicalTargetDir,
                                options.OverwriteExisting,
                                cancellationToken,
                                activeFilters,
                                result,
                                restoredPaths);
                        }
                    }

                    // Apply file deletions recorded in incremental manifest (strictly sandboxed inside canonicalTargetDir)
                    if (set.DeletedRelativePaths != null)
                    {
                        foreach (var deletedRel in set.DeletedRelativePaths)
                        {
                            if (!MatchesAnySubFolder(deletedRel, activeFilters))
                                continue;

                            var deletedFull = EnsureWithinTargetDirectory(canonicalTargetDir, deletedRel);
                            EnsureNoRestoreLinks(canonicalTargetDir, deletedFull);
                            if (File.Exists(deletedFull) && (options.OverwriteExisting || restoredPaths?.Contains(deletedFull) == true))
                            {
                                try
                                {
                                    File.Delete(deletedFull);
                                    restoredPaths?.Remove(deletedFull);
                                }
                                catch { }
                            }
                        }
                    }
                }

                progress?.Report(new JobProgressInfo
                {
                    JobId = job?.Id ?? string.Empty,
                    JobName = targetSet.JobName,
                    BackupType = targetSet.BackupType,
                    CurrentPhase = "Completed",
                    ProcessedFiles = result.RestoredFiles,
                    ProcessedBytes = result.RestoredBytes,
                    PercentComplete = 100.0
                });

                result.Success = true;
                string subFolderNote = "";
                if (activeFilters.Count == 1)
                {
                    subFolderNote = $" [Thư mục con: '{activeFilters[0]}']";
                }
                else if (activeFilters.Count > 1)
                {
                    subFolderNote = $" [{activeFilters.Count} thư mục con: '{string.Join("; ", activeFilters)}']";
                }
                result.Message = $"Phục hồi dữ liệu thành công từ {chain.Count} điểm sao lưu (chuỗi Full + Incremental){subFolderNote}.";
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.Message = "Phục hồi dữ liệu đã bị hủy bởi người dùng.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Lỗi khi phục hồi dữ liệu: " + ex.Message;
                result.Errors.Add(ex.ToString());
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                        Directory.Delete(tempDir, true);
                }
                catch { }
            }

            return result;
        }

        private static List<BackupSetManifest> ResolveRestoreChain(List<BackupSetManifest> allSets,
            BackupSetManifest targetSet, List<string> warnings = null)
        {
            if (targetSet.BackupType == BackupType.Full)
                return new List<BackupSetManifest> { targetSet };

            var sameJobSets = FilterSetsForSameJob(allSets, targetSet);
            var baseFullId = targetSet.BaseFullBackupSetId;
            if (!string.IsNullOrEmpty(targetSet.PreviousBackupSetId))
            {
                var available = sameJobSets.ToDictionary(s => s.BackupSetId, StringComparer.OrdinalIgnoreCase);
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var chain = new Stack<BackupSetManifest>();
                var current = targetSet;
                while (visited.Add(current.BackupSetId))
                {
                    chain.Push(current);
                    if (current.BackupType == BackupType.Full)
                    {
                        if (string.IsNullOrEmpty(baseFullId)
                            || string.Equals(baseFullId, current.BackupSetId, StringComparison.OrdinalIgnoreCase))
                            return chain.ToList();
                        throw new InvalidDataException($"The required Full backup '{baseFullId}' is missing from the chain.");
                    }
                    if (string.IsNullOrEmpty(current.PreviousBackupSetId))
                    {
                        // An older backup can be the last linked point with only dates available before it.
                        var prefix = ResolveRestoreChain(sameJobSets.Where(s => !visited.Contains(s.BackupSetId)
                            || ReferenceEquals(s, current)).ToList(), current, warnings);
                        if (!string.IsNullOrEmpty(baseFullId)
                            && !string.Equals(prefix[0].BackupSetId, baseFullId, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"The required Full backup '{baseFullId}' is missing from the chain.");
                        return prefix.Concat(chain.Skip(1)).ToList();
                    }
                    var previousId = current.PreviousBackupSetId;
                    if (!available.TryGetValue(previousId, out current))
                        throw new InvalidDataException($"Previous backup '{previousId}' is unavailable.");
                }
                throw new InvalidDataException($"The backup chain for '{targetSet.BackupSetId}' contains a cycle.");
            }

            var candidates = sameJobSets.Where(s => s.CreatedUtc <= targetSet.CreatedUtc);
            var baseFull = candidates.Where(s => s.BackupType == BackupType.Full)
                .OrderByDescending(s => s.CreatedUtc).FirstOrDefault(s => string.IsNullOrEmpty(baseFullId)
                    || string.Equals(s.BackupSetId, baseFullId, StringComparison.OrdinalIgnoreCase));
            if (baseFull != null)
            {
                candidates = candidates.Where(s => ReferenceEquals(s, baseFull)
                    || (s.BackupType == BackupType.Incremental && s.CreatedUtc >= baseFull.CreatedUtc
                        && (string.IsNullOrEmpty(s.BaseFullBackupSetId)
                            || string.Equals(s.BaseFullBackupSetId, baseFull.BackupSetId, StringComparison.OrdinalIgnoreCase))));
            }
            else if (!string.IsNullOrEmpty(baseFullId))
                throw new InvalidDataException($"The required Full backup '{baseFullId}' is unavailable.");
            else
                warnings?.Add($"Base Full backup for '{targetSet.BackupSetId}' was not found; restoring available incremental set(s) only.");

            return candidates.Where(s => !ReferenceEquals(s, targetSet)).OrderBy(s => s.CreatedUtc)
                .ThenBy(s => s.BackupType == BackupType.Full ? 0 : 1).Concat(new[] { targetSet }).ToList();
        }

        private static List<BackupSetManifest> FilterSetsForSameJob(List<BackupSetManifest> allSets, BackupSetManifest targetSet)
        {
            var targetLoc = (targetSet.RelativeLocation ?? string.Empty).Replace('\\', '/').Trim('/');
            var targetPrefix = ExtractJobPrefix(targetSet.BackupSetId);

            return allSets.Where(s =>
            {
                var loc = (s.RelativeLocation ?? string.Empty).Replace('\\', '/').Trim('/');
                if (!string.Equals(loc, targetLoc, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!string.IsNullOrEmpty(targetSet.JobId) && !string.IsNullOrEmpty(s.JobId))
                    return string.Equals(s.JobId, targetSet.JobId, StringComparison.OrdinalIgnoreCase);

                var prefix = ExtractJobPrefix(s.BackupSetId);
                return string.Equals(prefix, targetPrefix, StringComparison.OrdinalIgnoreCase);
            }).ToList();
        }

        private static string ExtractJobPrefix(string backupSetId)
        {
            if (string.IsNullOrEmpty(backupSetId)) return string.Empty;
            var match = DirSetPattern.Match(backupSetId);
            return match.Success ? match.Groups[1].Value : backupSetId;
        }

        internal static string EnsureWithinTargetDirectory(string targetDirectory, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new InvalidOperationException("Restore entry path cannot be empty.");

            var normalizedRel = relativePath.Replace('/', '\\');
            if (Path.IsPathRooted(normalizedRel))
            {
                throw new UnauthorizedAccessException($"Path traversal blocked: rooted path '{relativePath}' is not allowed during restore.");
            }

            var fullTargetDir = Path.GetFullPath(targetDirectory);
            if (!fullTargetDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                fullTargetDir += Path.DirectorySeparatorChar;

            var combined = Path.GetFullPath(Path.Combine(fullTargetDir, normalizedRel));
            if (!combined.StartsWith(fullTargetDir, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException($"Path traversal blocked: '{relativePath}' escapes target directory '{targetDirectory}'.");
            }

            return combined;
        }

        private static bool MatchesAnySubFolder(string relativePath, List<string> subFolderFilters)
        {
            if (subFolderFilters == null || subFolderFilters.Count == 0)
                return true;

            var normRel = (relativePath ?? string.Empty).Replace('\\', '/').Trim('/');

            foreach (var filter in subFolderFilters)
            {
                if (string.IsNullOrWhiteSpace(filter)) return true;
                var normFilter = filter.Replace('\\', '/').Trim('/');
                if (normRel.StartsWith(normFilter + "/", StringComparison.OrdinalIgnoreCase) ||
                    normRel.Equals(normFilter, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static async Task DownloadRemoteDirectoryRecursiveAsync(
            IDestination destination,
            string remoteBaseDir,
            string relativePath,
            string targetDir,
            bool overwriteExisting,
            CancellationToken cancellationToken,
            List<string> subFolderFilters,
            RestoreResult result,
            HashSet<string> restoredPaths)
        {
            var currentRemote = string.IsNullOrEmpty(relativePath) ? remoteBaseDir : $"{remoteBaseDir}/{relativePath}";
            var items = await destination.ListAsync(currentRemote, cancellationToken);

            var normFilters = (subFolderFilters != null && subFolderFilters.Count > 0)
                ? subFolderFilters.Select(f => f.Replace('\\', '/').Trim('/')).Where(f => !string.IsNullOrEmpty(f)).ToList()
                : null;

            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Reject suspicious remote entry names containing traversal separators
                if (string.IsNullOrEmpty(item.Name) || item.Name == "." || item.Name == ".." ||
                    item.Name.Contains("/") || item.Name.Contains("\\"))
                {
                    throw new UnauthorizedAccessException($"Invalid remote entry name '{item.Name}' during restore.");
                }

                var childRel = string.IsNullOrEmpty(relativePath) ? item.Name : $"{relativePath}/{item.Name}";
                var normChild = childRel.Replace('\\', '/').Trim('/');

                if (item.IsDirectory)
                {
                    if (normFilters != null && normFilters.Count > 0)
                    {
                        bool isAncestor = normFilters.Any(f => f.StartsWith(normChild + "/", StringComparison.OrdinalIgnoreCase));
                        bool isDescendantOrSelf = normFilters.Any(f =>
                            normChild.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase) ||
                            normChild.Equals(f, StringComparison.OrdinalIgnoreCase));

                        if (!isAncestor && !isDescendantOrSelf)
                            continue;
                    }

                    await DownloadRemoteDirectoryRecursiveAsync(
                        destination,
                        remoteBaseDir,
                        childRel,
                        targetDir,
                        overwriteExisting,
                        cancellationToken,
                        subFolderFilters,
                        result,
                        restoredPaths);
                }
                else
                {
                    if (normFilters != null && normFilters.Count > 0)
                    {
                        bool matched = normFilters.Any(f => normChild.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase) ||
                                                            normChild.Equals(f, StringComparison.OrdinalIgnoreCase));
                        if (!matched)
                            continue;
                    }

                    var localTarget = EnsureWithinTargetDirectory(targetDir, childRel.Replace('/', '\\'));
                    EnsureNoRestoreLinks(targetDir, localTarget);
                    if (!overwriteExisting && File.Exists(localTarget) && restoredPaths?.Contains(localTarget) != true)
                        continue;

                    var localParent = Path.GetDirectoryName(localTarget);
                    if (!string.IsNullOrEmpty(localParent) && !Directory.Exists(localParent))
                        Directory.CreateDirectory(localParent);

                    var stagedTarget = Path.Combine(localParent, ".ftpsyspro-restore-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        await RetryHelper.ExecuteWithRetryAsync(
                            () => destination.DownloadFileAsync(item.FullPath, stagedTarget, null, cancellationToken),
                            3,
                            2000,
                            null,
                            cancellationToken);

                        cancellationToken.ThrowIfCancellationRequested();
                        if (File.Exists(localTarget))
                        {
                            ZipArchiveHelper.ClearReadOnlyAttribute(localTarget);
                            File.Replace(stagedTarget, localTarget, null, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(stagedTarget, localTarget);
                        }
                    }
                    finally
                    {
                        try { if (File.Exists(stagedTarget)) File.Delete(stagedTarget); } catch { }
                    }

                    restoredPaths?.Add(localTarget);
                    result.RestoredFiles++;
                    result.RestoredBytes += item.SizeBytes;
                }
            }
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Job";
            return ConfigStore.Sanitize(name);
        }
    }
}

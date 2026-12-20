using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;

namespace FtpSysPro.Core.Engine
{
    public partial class RestoreEngine
    {
        public async Task<IReadOnlyList<ManifestFileEntry>> PreviewRawFilesAsync(DestinationConfig config,
            string remoteRoot, string backupSetId, BackupJob job = null, CancellationToken cancellationToken = default)
        {
            using (var destination = BackupEngine.CreateDestination(config))
            {
                var sets = await ListAvailableBackupSetsInternalAsync(destination, remoteRoot, job, cancellationToken)
                    .ConfigureAwait(false);
                var target = sets.FirstOrDefault(set => string.Equals(set.BackupSetId, backupSetId, StringComparison.OrdinalIgnoreCase));
                if (target == null || target.IsCompressed)
                    throw new InvalidOperationException("The raw backup point is unavailable.");

                using (var preview = new ZipRestorePreview
                {
                    CacheDirectory = Path.Combine(_configStore.TempDirectory, "restore_preview_" + Guid.NewGuid().ToString("N"))
                })
                {
                    var index = await BuildRawFileIndexAsync(destination, remoteRoot, ResolveRestoreChain(sets, target),
                        preview.CacheDirectory, new Dictionary<BackupSetManifest, string>(), cancellationToken).ConfigureAwait(false);
                    return index.Values.Select(file => file.Entry).ToList();
                }
            }
        }

        private static async Task<Dictionary<string, (BackupSetManifest Set, ManifestFileEntry Entry)>> BuildRawFileIndexAsync(
            IDestination destination, string remoteRoot, List<BackupSetManifest> chain, string tempDirectory,
            Dictionary<BackupSetManifest, string> downloadedArchives, CancellationToken token)
        {
            var index = new Dictionary<string, (BackupSetManifest, ManifestFileEntry)>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in chain)
            {
                token.ThrowIfCancellationRequested();
                var entries = set.Files;
                if (!HasCompleteCatalog(set))
                {
                    if (set.IsCompressed)
                    {
                        Directory.CreateDirectory(tempDirectory);
                        var archive = await DownloadSelectionArchiveAsync(destination, remoteRoot, set, tempDirectory, token)
                            .ConfigureAwait(false);
                        downloadedArchives.Add(set, archive);
                        entries = ReadArchiveEntries(archive, token);
                    }
                    else
                    {
                        var remoteDirectory = GetRawSetDirectory(set);
                        if (!await destination.DirectoryExistsAsync(remoteDirectory, token).ConfigureAwait(false))
                            throw new DirectoryNotFoundException($"The backup folder '{remoteDirectory}' is unavailable.");
                        entries = await ListRawFilesAsync(destination, remoteDirectory, token).ConfigureAwait(false);
                    }
                }
                foreach (var removed in set.DeletedRelativePaths ?? Enumerable.Empty<string>())
                    index.Remove(NormalizeRestoreFilePath(removed));
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    index[NormalizeRestoreFilePath(entry.RelativePath)] = (set, entry);
                }
            }
            return index;
        }

        private static string GetRawSetDirectory(BackupSetManifest set)
        {
            var location = set.RelativeLocation?.TrimEnd('/', '\\');
            return string.IsNullOrEmpty(location) ? set.BackupSetId : $"{location}/{set.BackupSetId}";
        }

        private static async Task<List<ManifestFileEntry>> ListRawFilesAsync(IDestination destination,
            string remoteDirectory, CancellationToken token)
        {
            var files = new List<ManifestFileEntry>();
            var pending = new Stack<string>();
            pending.Push(string.Empty);
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var relativeDirectory = pending.Pop();
                var path = relativeDirectory.Length == 0 ? remoteDirectory : $"{remoteDirectory}/{relativeDirectory}";
                foreach (var item in await destination.ListAsync(path, token).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    if (string.IsNullOrEmpty(item.Name) || item.Name.Contains("/") || item.Name.Contains("\\"))
                        throw new InvalidDataException($"Invalid backup entry name '{item.Name}'.");

                    var name = NormalizeRestoreFilePath(item.Name);
                    var relativePath = relativeDirectory.Length == 0 ? name : $"{relativeDirectory}/{name}";
                    if (item.IsDirectory)
                        pending.Push(relativePath);
                    else
                        files.Add(new ManifestFileEntry { RelativePath = relativePath, SizeBytes = item.SizeBytes });
                }
            }
            return files;
        }

        private static async Task<RestoreResult> RestoreSelectedRawFilesAsync(IDestination destination, string remoteRoot,
            List<BackupSetManifest> chain, RestoreOptions options, string defaultPassword, string targetDirectory,
            string tempDirectory, RestoreResult result, IProgress<JobProgressInfo> progress, CancellationToken token)
        {
            var downloadedArchives = new Dictionary<BackupSetManifest, string>();
            var index = await BuildRawFileIndexAsync(destination, remoteRoot, chain, tempDirectory, downloadedArchives, token)
                .ConfigureAwait(false);
            var selected = new HashSet<string>(options.SelectedFiles.Select(NormalizeRestoreFilePath), StringComparer.OrdinalIgnoreCase);
            foreach (var path in selected)
            {
                if (!index.ContainsKey(path))
                    throw new InvalidOperationException($"File '{path}' is unavailable at the selected restore point.");
            }
            var folderFilters = options.GetAllSubFolderFilters();
            if (folderFilters.Count > 0)
            {
                selected.UnionWith(index.Keys.Where(path => MatchesAnySubFolder(path, folderFilters)));
            }

            var selectedEntries = selected.Select(path => index[path]).ToList();
            var password = string.IsNullOrEmpty(options.ZipPassword) ? defaultPassword : options.ZipPassword;
            var zipEntries = selectedEntries.Where(file => file.Set.IsCompressed).GroupBy(file => file.Set);
            int processed = 0;
            foreach (var group in zipEntries)
            {
                token.ThrowIfCancellationRequested();
                if (!downloadedArchives.TryGetValue(group.Key, out var archive))
                    archive = await DownloadSelectionArchiveAsync(destination, remoteRoot, group.Key, tempDirectory, token)
                        .ConfigureAwait(false);
                ExtractSelectedEntries(archive, group.Select(file => file.Entry), targetDirectory, password,
                    options.OverwriteExisting, result, progress, token);
                processed += group.Count();
                File.Delete(archive);
            }

            foreach (var (set, entry) in selectedEntries.Where(file => !file.Set.IsCompressed))
            {
                token.ThrowIfCancellationRequested();
                var path = NormalizeRestoreFilePath(entry.RelativePath);
                var target = EnsureWithinTargetDirectory(targetDirectory, entry.RelativePath);
                EnsureNoRestoreLinks(target);
                if (options.OverwriteExisting || !File.Exists(target))
                {
                    var storedPath = string.IsNullOrEmpty(entry.StoredRelativePath)
                        ? path : NormalizeRestoreFilePath(entry.StoredRelativePath);
                    var remotePath = $"{GetRawSetDirectory(set)}/{storedPath}";
                    var parent = Path.GetDirectoryName(target);
                    Directory.CreateDirectory(parent);
                    CheckSelectionSpace(parent, entry.SizeBytes);
                    var staged = Path.Combine(parent, ".ftpsyspro-restore-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        await RetryHelper.ExecuteWithRetryAsync(
                            () => destination.DownloadFileAsync(remotePath, staged, null, token),
                            3, 2000, null, token).ConfigureAwait(false);
                        if (new FileInfo(staged).Length != entry.SizeBytes)
                            throw new InvalidDataException($"Incomplete backup file '{path}'.");
                        if (!string.IsNullOrEmpty(entry.Sha256) && !ChecksumVerifier.VerifyChecksum(entry.Sha256,
                            ChecksumVerifier.ComputeSha256(staged, token)))
                            throw new InvalidDataException($"SHA-256 verification failed for '{path}'.");

                        token.ThrowIfCancellationRequested();
                        if (options.OverwriteExisting && File.Exists(target))
                            File.Replace(staged, target, null);
                        else
                            File.Move(staged, target);
                        result.RestoredFiles++;
                        result.RestoredBytes += entry.SizeBytes;
                    }
                    finally
                    {
                        if (File.Exists(staged)) File.Delete(staged);
                    }
                }
                progress?.Report(new JobProgressInfo
                {
                    CurrentPhase = "Restoring", CurrentFile = path, ProcessedFiles = result.RestoredFiles,
                    ProcessedBytes = result.RestoredBytes, PercentComplete = ++processed * 100.0 / selected.Count
                });
            }
            CompleteSelection(result);
            return result;
        }
    }
}

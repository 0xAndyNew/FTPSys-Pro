using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;
using ICSharpCode.SharpZipLib.Checksum;
using ICSharpCode.SharpZipLib.Zip;

namespace FtpSysPro.Core.Engine
{
    public sealed class ZipRestorePreview : IDisposable
    {
        internal ZipRestorePreview() { }
        internal string CacheDirectory { get; set; }
        internal string ArchivePath { get; set; }
        public IReadOnlyList<ManifestFileEntry> Files { get; internal set; }
        public bool HasCachedArchive => ArchivePath != null;

        public void Dispose()
        {
            ArchivePath = null;
            if (CacheDirectory == null) return;
            try { Directory.Delete(CacheDirectory, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            CacheDirectory = null;
        }
    }

    public partial class RestoreEngine
    {
        public async Task<ZipRestorePreview> PreviewZipAsync(DestinationConfig config, string remoteRoot,
            string backupSetId, BackupJob job = null, CancellationToken cancellationToken = default)
        {
            using (var destination = BackupEngine.CreateDestination(config))
            {
                var sets = await ListAvailableBackupSetsInternalAsync(destination, remoteRoot, job, cancellationToken);
                var set = sets.SingleOrDefault(item => string.Equals(item.BackupSetId, backupSetId, StringComparison.OrdinalIgnoreCase));
                if (set == null || !set.IsCompressed)
                    throw new InvalidOperationException("The ZIP backup point is unavailable.");

                if (HasCompleteCatalog(set) || set.BackupType == BackupType.Incremental)
                    return new ZipRestorePreview { Files = BuildZipFileIndex(sets, set).Values.Select(f => f.Entry).ToList() };

                var cacheDirectory = Path.Combine(_configStore.TempDirectory, "restore_preview_" + Guid.NewGuid().ToString("N"));
                var preview = new ZipRestorePreview { CacheDirectory = cacheDirectory };
                Directory.CreateDirectory(cacheDirectory);
                try
                {
                    preview.ArchivePath = await DownloadSelectionArchiveAsync(destination, remoteRoot, set,
                        cacheDirectory, cancellationToken);
                    preview.Files = await Task.Run(() => ReadArchiveEntries(preview.ArchivePath, cancellationToken),
                        cancellationToken);
                    return preview;
                }
                catch
                {
                    preview.Dispose();
                    throw;
                }
            }
        }

        public Task<RestoreResult> RestoreCachedZipAsync(ZipRestorePreview preview, RestoreOptions options,
            IProgress<JobProgressInfo> progress = null, CancellationToken cancellationToken = default)
        {
            if (preview == null || !preview.HasCachedArchive || (options?.SelectedFiles?.Count ?? 0) == 0)
                throw new ArgumentException("Choose at least one file from the preview.");
            var available = preview.Files.ToDictionary(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase);
            var selected = options.SelectedFiles.Select(NormalizeRestoreFilePath).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => available.TryGetValue(path, out var entry) ? entry
                    : throw new InvalidOperationException($"File '{path}' is no longer available. Refresh the ZIP preview.")).ToList();
            return Task.Run(() =>
            {
                var result = new RestoreResult();
                ExtractSelectedEntries(preview.ArchivePath, selected, Path.GetFullPath(options.TargetDirectory),
                    options.ZipPassword, options.OverwriteExisting, result, progress, cancellationToken);
                CompleteSelection(result);
                return result;
            }, cancellationToken);
        }

        private static async Task<RestoreResult> RestoreSelectedZipFilesAsync(IDestination destination, string remoteRoot,
            List<BackupSetManifest> sets, BackupSetManifest set, RestoreOptions options, string defaultPassword,
            string targetDirectory, string tempDirectory, IProgress<JobProgressInfo> progress, CancellationToken token)
        {
            var password = string.IsNullOrEmpty(options.ZipPassword) ? defaultPassword : options.ZipPassword;
            var result = new RestoreResult();
            if (!set.IsCompressed || options.GetAllSubFolderFilters().Count > 0)
                throw new InvalidOperationException("File selection requires a ZIP backup and an explicit file list.");
            if (!HasCompleteCatalog(set) && set.BackupType == BackupType.Full)
            {
                progress?.Report(new JobProgressInfo { CurrentPhase = "Downloading ZIP", CurrentFile = set.BackupSetId });
                var archive = await DownloadSelectionArchiveAsync(destination, remoteRoot, set, tempDirectory, token);
                var available = ReadArchiveEntries(archive, token).ToDictionary(f => f.RelativePath,
                    StringComparer.OrdinalIgnoreCase);
                var requested = options.SelectedFiles.Select(NormalizeRestoreFilePath).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(path => available.TryGetValue(path, out var entry) ? entry
                        : throw new InvalidOperationException($"File '{path}' is unavailable. Refresh the ZIP preview.")).ToList();
                ExtractSelectedEntries(archive, requested, targetDirectory, password, options.OverwriteExisting,
                    result, progress, token);
            }
            else
            {
                var index = BuildZipFileIndex(sets, set);
                var selected = options.SelectedFiles.Select(NormalizeRestoreFilePath).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(path => index.TryGetValue(path, out var entry) ? entry
                        : throw new InvalidOperationException($"File '{path}' is unavailable at the selected restore point.")).ToList();
                foreach (var group in selected.GroupBy(file => file.Set))
                {
                    progress?.Report(new JobProgressInfo { CurrentPhase = "Downloading ZIP", CurrentFile = group.Key.BackupSetId });
                    var archive = await DownloadSelectionArchiveAsync(destination, remoteRoot, group.Key, tempDirectory, token);
                    ExtractSelectedEntries(archive, group.Select(f => f.Entry), targetDirectory, password,
                        options.OverwriteExisting, result, progress, token);
                    File.Delete(archive);
                }
            }
            CompleteSelection(result);
            return result;
        }

        private static Dictionary<string, (BackupSetManifest Set, ManifestFileEntry Entry)> BuildZipFileIndex(
            List<BackupSetManifest> sets, BackupSetManifest target)
        {
            var available = FilterSetsForSameJob(sets, target).ToDictionary(s => s.BackupSetId, StringComparer.OrdinalIgnoreCase);
            var chain = new Stack<BackupSetManifest>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var current = target;
            while (true)
            {
                if (!current.IsCompressed || !HasCompleteCatalog(current) || !visited.Add(current.BackupSetId))
                    throw new InvalidOperationException("The ZIP chain is missing a complete file catalog.");
                chain.Push(current);
                if (current.BackupType == BackupType.Full)
                {
                    if (target.BackupType == BackupType.Incremental
                        && !string.Equals(target.BaseFullBackupSetId, current.BackupSetId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The Full backup required by the selected point is unavailable.");
                    break;
                }
                if (current.DeletedRelativePaths == null || string.IsNullOrEmpty(current.PreviousBackupSetId)
                    || !available.TryGetValue(current.PreviousBackupSetId, out current))
                    throw new InvalidOperationException("The selected Incremental point is missing a previous backup or catalog.");
            }

            var index = new Dictionary<string, (BackupSetManifest, ManifestFileEntry)>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in chain)
            {
                foreach (var removed in set.DeletedRelativePaths ?? Enumerable.Empty<string>())
                    index.Remove(NormalizeRestoreFilePath(removed));
                foreach (var entry in set.Files)
                    index[NormalizeRestoreFilePath(entry.RelativePath)] = (set, entry);
            }
            return index;
        }

        private static bool HasCompleteCatalog(BackupSetManifest set)
        {
            return set.HasStoredFileCatalog && set.Files != null && set.Files.Count == set.FileCount;
        }

        private static async Task<string> DownloadSelectionArchiveAsync(IDestination destination, string root,
            BackupSetManifest set, string tempDirectory, CancellationToken token)
        {
            var archive = string.IsNullOrEmpty(set.ArchiveFileName) ? set.BackupSetId + ".zip" : set.ArchiveFileName;
            if (!string.Equals(archive, Path.GetFileName(archive), StringComparison.Ordinal))
                throw new InvalidDataException("Invalid ZIP archive name.");
            var folder = string.IsNullOrEmpty(set.RelativeLocation) ? root : set.RelativeLocation;
            var remote = string.IsNullOrEmpty(folder) ? archive : folder.TrimEnd('/', '\\') + "/" + archive;
            var local = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N") + ".zip");
            if (!set.HasStoredFileCatalog && set.TotalSizeBytes > 0)
                CheckSelectionSpace(tempDirectory, set.TotalSizeBytes);
            await RetryHelper.ExecuteWithRetryAsync(
                () => destination.DownloadFileAsync(remote, local, null, token), 3, 2000, null, token);
            return local;
        }

        private static List<ManifestFileEntry> ReadArchiveEntries(string archive, CancellationToken token)
        {
            using (var stream = File.OpenRead(archive))
            using (var zip = new ZipFile(stream))
            {
                return IndexArchiveEntries(zip, token).Select(item => new ManifestFileEntry
                {
                    RelativePath = item.Key,
                    StoredRelativePath = item.Value.Name,
                    SizeBytes = item.Value.Size
                }).ToList();
            }
        }

        private static Dictionary<string, ZipEntry> IndexArchiveEntries(ZipFile zip, CancellationToken token)
        {
            var entries = new Dictionary<string, ZipEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipEntry entry in zip)
            {
                token.ThrowIfCancellationRequested();
                if (!entry.IsFile) continue;
                var path = NormalizeRestoreFilePath(entry.Name);
                if (entries.ContainsKey(path)) throw new InvalidDataException($"Duplicate ZIP path '{path}'.");
                entries.Add(path, entry);
            }
            return entries;
        }

        private static void ExtractSelectedEntries(string archive, IEnumerable<ManifestFileEntry> files,
            string targetDirectory, string password, bool overwrite, RestoreResult result,
            IProgress<JobProgressInfo> progress, CancellationToken token)
        {
            using (var stream = File.OpenRead(archive))
            using (var zip = new ZipFile(stream))
            {
                if (!string.IsNullOrEmpty(password)) zip.Password = password;
                var buffer = new byte[81920];
                var entries = IndexArchiveEntries(zip, token);
                foreach (var file in files)
                {
                    token.ThrowIfCancellationRequested();
                    var relativePath = NormalizeRestoreFilePath(file.RelativePath);
                    var entryPath = NormalizeRestoreFilePath(string.IsNullOrEmpty(file.StoredRelativePath) ? relativePath : file.StoredRelativePath);
                    if (!entries.TryGetValue(entryPath, out var entry) || entry.Size != file.SizeBytes)
                        throw new InvalidDataException($"The selected file '{relativePath}' does not match its ZIP entry.");

                    var target = EnsureWithinTargetDirectory(targetDirectory, relativePath.Replace('/', '\\'));
                    EnsureNoRestoreLinks(target);
                    if (!overwrite && File.Exists(target)) continue;
                    var parent = Path.GetDirectoryName(target);
                    Directory.CreateDirectory(parent);
                    CheckSelectionSpace(parent, entry.Size);
                    var staged = Path.Combine(parent, ".ftpsyspro-restore-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        using (var input = zip.GetInputStream(entry))
                        using (var output = new FileStream(staged, FileMode.CreateNew))
                        {
                            var checksum = new Crc32();
                            int count;
                            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                token.ThrowIfCancellationRequested();
                                output.Write(buffer, 0, count);
                                checksum.Update(new ArraySegment<byte>(buffer, 0, count));
                            }
                            if (output.Length != entry.Size || (entry.Crc > 0 && checksum.Value != entry.Crc))
                                throw new InvalidDataException($"Incomplete ZIP entry '{relativePath}'.");
                        }
                        if (!string.IsNullOrEmpty(file.Sha256) && !ChecksumVerifier.VerifyChecksum(file.Sha256,
                            ChecksumVerifier.ComputeSha256(staged, token)))
                            throw new InvalidDataException($"SHA-256 verification failed for '{relativePath}'.");
                        File.SetLastWriteTimeUtc(staged, file.LastWriteTimeUtc != default
                            ? file.LastWriteTimeUtc : entry.DateTime.ToUniversalTime());
                        token.ThrowIfCancellationRequested();
                        if (overwrite && File.Exists(target))
                            File.Replace(staged, target, null);
                        else
                            File.Move(staged, target);
                        result.RestoredFiles++;
                        result.RestoredBytes += entry.Size;
                        progress?.Report(new JobProgressInfo { CurrentPhase = "Restoring", CurrentFile = relativePath,
                            ProcessedFiles = result.RestoredFiles, ProcessedBytes = result.RestoredBytes });
                    }
                    finally
                    {
                        if (File.Exists(staged)) File.Delete(staged);
                    }
                }
            }
        }

        private static void CompleteSelection(RestoreResult result)
        {
            result.Success = true;
            result.Message = $"Đã khôi phục {result.RestoredFiles:N0} tệp đã chọn.";
        }

        private static void CheckSelectionSpace(string directory, long size)
        {
            var space = DiskSpaceChecker.CheckFreeSpace(directory, size);
            if (!space.IsSufficient)
                throw new IOException(space.ErrorMessage);
        }

        private static string NormalizeRestoreFilePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("A backup entry has an empty path.");
            var parts = path.Replace('\\', '/').Split('/');
            if (parts.Any(part => string.IsNullOrWhiteSpace(part) || part == "." || part == ".."
                || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)
                || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Config.ConfigStore.IsWindowsReservedName(part)))
                throw new InvalidDataException($"Invalid backup path '{path}'.");
            return string.Join("/", parts);
        }

        private static void EnsureNoRestoreLinks(string path)
        {
            for (var current = path; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
            {
                if ((File.Exists(current) || Directory.Exists(current))
                    && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Cannot restore through a linked path '{current}'.");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ICSharpCode.SharpZipLib.Zip;

namespace FtpSysPro.Core.Compression
{
    public class ZipExtractResult
    {
        public int FilesExtracted { get; set; }
        public long BytesExtracted { get; set; }
    }

    public class ZipCreateResult
    {
        public Dictionary<string, long> ArchivedFileSizes { get; } = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public long TotalUncompressedBytes { get; set; }
    }

    public static class ZipArchiveHelper
    {
        static ZipArchiveHelper()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }

        private const long ProgressReportByteThreshold = 1024 * 1024; // 1 MB
        private const long ProgressReportIntervalMs = 150;

        public static void CreateZipArchive(
            string outputZipPath,
            IEnumerable<Engine.ScannedFile> files,
            int compressionLevel = 5,
            string password = null,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default,
            List<string> warnings = null)
        {
            CreateZipArchiveWithStats(outputZipPath, files, compressionLevel, password, progress, cancellationToken, warnings);
        }

        public static ZipCreateResult CreateZipArchiveWithStats(
            string outputZipPath,
            IEnumerable<Engine.ScannedFile> files,
            int compressionLevel = 5,
            string password = null,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default,
            List<string> warnings = null)
        {
            var createResult = new ZipCreateResult();
            var dir = Path.GetDirectoryName(outputZipPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            using (var fs = new FileStream(outputZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zipStream = new ZipOutputStream(fs))
            {
                zipStream.SetLevel(Math.Max(0, Math.Min(9, compressionLevel)));

                if (!string.IsNullOrEmpty(password))
                {
                    zipStream.Password = password;
                }

                byte[] buffer = new byte[81920];
                long totalBytesWritten = 0;
                long lastReportedBytes = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Open source file BEFORE calling PutNextEntry so an unreadable/locked file never corrupts the ZIP stream
                    FileStream fileStream = null;
                    try
                    {
                        fileStream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        var warn = $"Không thể nén tệp '{file.RelativePath}': {ex.Message}. Đã bỏ qua.";
                        Serilog.Log.Warning("[ZipArchiveHelper] {Warning}", warn);
                        warnings?.Add(warn);
                        continue;
                    }

                    using (fileStream)
                    {
                        var entryName = ZipEntry.CleanName(file.RelativePath.Replace('\\', '/'));
                        // Do NOT hardcode Size = file.SizeBytes because active files without VSS may change length
                        // between scanning and reading, which causes SharpZipLib to throw a fatal ZipException.
                        var newEntry = new ZipEntry(entryName)
                        {
                            DateTime = file.LastWriteTimeUtc.ToLocalTime()
                        };

                        if (!string.IsNullOrEmpty(password))
                        {
                            // AES-256 encryption via SharpZipLib
                            newEntry.AESKeySize = 256;
                        }

                        zipStream.PutNextEntry(newEntry);
                        long entryBytesWritten = 0;
                        int bytesRead;
                        while ((bytesRead = fileStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            zipStream.Write(buffer, 0, bytesRead);
                            entryBytesWritten += bytesRead;
                            totalBytesWritten += bytesRead;

                            if (progress != null &&
                                (totalBytesWritten - lastReportedBytes >= ProgressReportByteThreshold ||
                                 sw.ElapsedMilliseconds - lastReportMs >= ProgressReportIntervalMs))
                            {
                                lastReportedBytes = totalBytesWritten;
                                lastReportMs = sw.ElapsedMilliseconds;
                                progress.Report(totalBytesWritten);
                            }
                        }
                        zipStream.CloseEntry();
                        createResult.ArchivedFileSizes[file.RelativePath] = entryBytesWritten;
                    }
                }

                if (progress != null && totalBytesWritten != lastReportedBytes)
                {
                    progress.Report(totalBytesWritten);
                }

                zipStream.IsStreamOwner = true;
                zipStream.Finish();
                createResult.TotalUncompressedBytes = totalBytesWritten;
            }

            return createResult;
        }

        public static void ExtractZipArchive(
            string zipPath,
            string targetDirectory,
            string password = null,
            bool overwriteExisting = true,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default,
            string subFolderFilter = null,
            IEnumerable<string> subFolderFilters = null)
        {
            ExtractZipArchiveWithStats(
                zipPath,
                targetDirectory,
                password,
                overwriteExisting,
                progress,
                cancellationToken,
                subFolderFilter,
                subFolderFilters);
        }

        public static ZipExtractResult ExtractZipArchiveWithStats(
            string zipPath,
            string targetDirectory,
            string password = null,
            bool overwriteExisting = true,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default,
            string subFolderFilter = null,
            IEnumerable<string> subFolderFilters = null)
        {
            return ExtractZipArchiveWithStats(zipPath, targetDirectory, password, overwriteExisting, progress,
                cancellationToken, subFolderFilter, subFolderFilters, null);
        }

        internal static ZipExtractResult ExtractZipArchiveWithStats(
            string zipPath,
            string targetDirectory,
            string password,
            bool overwriteExisting,
            IProgress<long> progress,
            CancellationToken cancellationToken,
            string subFolderFilter,
            IEnumerable<string> subFolderFilters,
            ISet<string> restoredPaths)
        {
            var stats = new ZipExtractResult();

            if (!File.Exists(zipPath))
                throw new FileNotFoundException("ZIP archive not found", zipPath);

            if (!Directory.Exists(targetDirectory))
                Directory.CreateDirectory(targetDirectory);

            var filterList = new List<string>();
            if (subFolderFilters != null)
            {
                filterList.AddRange(subFolderFilters.Where(x => !string.IsNullOrWhiteSpace(x)));
            }
            // Only split legacy string filter when explicit list is not provided (preserves legal ';' in folder names)
            if (filterList.Count == 0 && !string.IsNullOrWhiteSpace(subFolderFilter))
            {
                var parts = subFolderFilter.Split(new[] { '\r', '\n', ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
                filterList.AddRange(parts.Where(x => !string.IsNullOrWhiteSpace(x)));
            }

            var normFilters = filterList
                .Select(f => f.Trim().Replace('/', '\\').Trim('\\'))
                .Where(f => !string.IsNullOrEmpty(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var fullTargetDir = Path.GetFullPath(targetDirectory);
            if (!fullTargetDir.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                fullTargetDir += Path.DirectorySeparatorChar;

            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zipFile = new ZipFile(fs))
            {
                if (!string.IsNullOrEmpty(password))
                {
                    zipFile.Password = password;
                }

                byte[] buffer = new byte[81920];
                long totalExtracted = 0;
                long lastReported = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                foreach (ZipEntry entry in zipFile)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!entry.IsFile)
                        continue;

                    var entryPath = entry.Name.Replace('/', '\\');

                    // Reject absolute or rooted ZIP entries explicitly
                    if (Path.IsPathRooted(entryPath))
                    {
                        throw new InvalidOperationException($"Zip Slip detected in rooted entry '{entry.Name}'");
                    }

                    if (normFilters.Count > 0)
                    {
                        var normEntry = entryPath.TrimStart('\\');
                        bool matched = false;
                        foreach (var filter in normFilters)
                        {
                            if (normEntry.StartsWith(filter + "\\", StringComparison.OrdinalIgnoreCase) ||
                                normEntry.Equals(filter, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                break;
                            }
                        }
                        if (!matched)
                            continue;
                    }

                    var fullDestPath = Path.GetFullPath(Path.Combine(fullTargetDir, entryPath));
                    if (!fullDestPath.StartsWith(fullTargetDir, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Zip Slip detected in entry '{entry.Name}'");
                    }

                    EnsureNoReparsePointsUnderTarget(fullTargetDir, fullDestPath);

                    if (!overwriteExisting && File.Exists(fullDestPath) && restoredPaths?.Contains(fullDestPath) != true)
                        continue;

                    var entryDir = Path.GetDirectoryName(fullDestPath);
                    if (!string.IsNullOrEmpty(entryDir) && !Directory.Exists(entryDir))
                        Directory.CreateDirectory(entryDir);

                    var stagedPath = Path.Combine(entryDir, ".ftpsyspro-extract-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        using (var zipStream = zipFile.GetInputStream(entry))
                        using (var outFs = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            int bytesRead;
                            while ((bytesRead = zipStream.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                outFs.Write(buffer, 0, bytesRead);
                                totalExtracted += bytesRead;

                                if (progress != null &&
                                    (totalExtracted - lastReported >= ProgressReportByteThreshold ||
                                     sw.ElapsedMilliseconds - lastReportMs >= ProgressReportIntervalMs))
                                {
                                    lastReported = totalExtracted;
                                    lastReportMs = sw.ElapsedMilliseconds;
                                    progress.Report(totalExtracted);
                                }
                            }
                        }

                        try
                        {
                            File.SetLastWriteTimeUtc(stagedPath, entry.DateTime.ToUniversalTime());
                        }
                        catch { }

                        cancellationToken.ThrowIfCancellationRequested();
                        if (File.Exists(fullDestPath))
                        {
                            ClearReadOnlyAttribute(fullDestPath);
                            File.Replace(stagedPath, fullDestPath, null, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(stagedPath, fullDestPath);
                        }
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(stagedPath))
                                File.Delete(stagedPath);
                        }
                        catch { }
                    }

                    restoredPaths?.Add(fullDestPath);
                    stats.FilesExtracted++;
                    stats.BytesExtracted = totalExtracted;
                }

                if (progress != null && totalExtracted != lastReported)
                {
                    progress.Report(totalExtracted);
                }
            }

            return stats;
        }

        internal static void EnsureNoReparsePointsUnderTarget(string canonicalTargetDirWithSep, string candidateFullPath)
        {
            var rootNoSep = canonicalTargetDirWithSep.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var current = Path.GetFullPath(candidateFullPath);
            while (!string.IsNullOrEmpty(current) &&
                   !current.Equals(rootNoSep, StringComparison.OrdinalIgnoreCase) &&
                   current.StartsWith(canonicalTargetDirWithSep, StringComparison.OrdinalIgnoreCase))
            {
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException($"Cannot restore through a linked path '{current}'.");
                }
                current = Path.GetDirectoryName(current);
            }
        }

        internal static void ClearReadOnlyAttribute(string filePath)
        {
            try
            {
                var attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }
    }
}

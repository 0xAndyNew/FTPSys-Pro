using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;

namespace FtpSysPro.Core.Engine
{
    public class ScannedFile
    {
        public string SourceRoot { get; set; } = string.Empty;
        public string FullPath { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty; // relative to SourceRoot
        public long SizeBytes { get; set; }
        public DateTime LastWriteTimeUtc { get; set; }
    }

    public class ScanResult
    {
        public List<ScannedFile> Files { get; set; } = new List<ScannedFile>();
        public List<string> Warnings { get; set; } = new List<string>();
        public List<string> MissingSourceDirectories { get; set; } = new List<string>();
        public long TotalSizeBytes { get; set; }
    }

    public static class FileScanner
    {
        // Cloud placeholder attributes (OneDrive Files On-Demand)
        private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
        private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

        private static readonly HashSet<string> DefaultSystemFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$RECYCLE.BIN",
            "$Recycle.Bin",
            "System Volume Information",
            "Recovery",
            "$WinREAgent",
            "Config.Msi"
        };

        private static readonly HashSet<string> DefaultSystemFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pagefile.sys",
            "swapfile.sys",
            "hiberfil.sys",
            "DumpStack.log",
            "DumpStack.log.tmp"
        };

        public static ScanResult Scan(
            IEnumerable<string> sourceDirectories,
            IEnumerable<string> excludePatterns,
            CancellationToken cancellationToken = default,
            Func<string, string> shadowDirectoryMapper = null)
        {
            var result = new ScanResult();
            var compiledPatterns = CompilePatterns(excludePatterns);

            var validRoots = new List<string>();
            var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (sourceDirectories != null)
            {
                foreach (var dir in sourceDirectories)
                {
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    var trimmed = dir.Trim();
                    string dedupKey;
                    try
                    {
                        dedupKey = Path.GetFullPath(trimmed).TrimEnd('\\', '/');
                    }
                    catch
                    {
                        dedupKey = trimmed.TrimEnd('\\', '/');
                    }
                    if (seenRoots.Add(dedupKey))
                    {
                        validRoots.Add(trimmed);
                    }
                }
            }

            bool multiSource = validRoots.Count > 1;
            var rootFolderNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (multiSource)
            {
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in validRoots)
                {
                    var clean = r.TrimEnd('\\', '/');
                    var name = Path.GetFileName(clean);
                    if (string.IsNullOrEmpty(name))
                    {
                        // Drive root e.g. D: -> D_Drive
                        name = clean.Replace(":", "_Drive").Replace("\\", "").Replace("/", "");
                    }
                    var uniqueName = name;
                    int counter = 2;
                    while (usedNames.Contains(uniqueName))
                    {
                        uniqueName = $"{name}_{counter++}";
                    }
                    usedNames.Add(uniqueName);
                    rootFolderNames[r] = uniqueName;
                }
            }

            foreach (var root in validRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string scanRoot = root;
                if (shadowDirectoryMapper != null)
                {
                    try
                    {
                        var mapped = shadowDirectoryMapper(root);
                        if (!string.IsNullOrEmpty(mapped) && Directory.Exists(mapped))
                        {
                            scanRoot = mapped;
                        }
                    }
                    catch { }
                }

                if (!Directory.Exists(scanRoot))
                {
                    result.MissingSourceDirectories.Add(root);
                    result.Warnings.Add($"Source directory does not exist or is inaccessible: {root}");
                    continue;
                }

                string folderPrefix = null;
                if (multiSource && rootFolderNames.TryGetValue(root, out var prefix))
                {
                    folderPrefix = prefix;
                }

                ScanDirectoryRecursive(root, scanRoot, scanRoot, folderPrefix, compiledPatterns, result, cancellationToken);
            }

            return result;
        }

        private static void ScanDirectoryRecursive(
            string originalRoot,
            string scanRoot,
            string currentDir,
            string folderPrefix,
            List<(Regex Regex, bool MatchRelativePath)> excludePatterns,
            ScanResult result,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool isRootDir = string.Equals(currentDir, scanRoot, StringComparison.OrdinalIgnoreCase);

            // Skip reparse points (junctions, directory symbolic links) beneath root to prevent infinite loops
            if (!isRootDir)
            {
                try
                {
                    var di = new DirectoryInfo(currentDir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
                    {
                        return;
                    }
                }
                catch
                {
                    return;
                }

                // Only apply directory exclusions to subdirectories, NEVER to the explicitly selected source root itself
                var dirName = Path.GetFileName(currentDir.TrimEnd('\\', '/'));
                var dirRel = GetRelativePath(scanRoot, currentDir).Replace('\\', '/');
                if (!string.IsNullOrEmpty(dirName) &&
                    (DefaultSystemFolders.Contains(dirName) || IsExcluded(dirName, dirRel, excludePatterns)))
                {
                    return;
                }
            }

            string[] subDirs = null;
            string[] files = null;

            try
            {
                subDirs = Directory.GetDirectories(currentDir);
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Cannot enumerate subdirectories in '{currentDir}': {ex.Message}");
            }

            try
            {
                files = Directory.GetFiles(currentDir);
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Cannot enumerate files in '{currentDir}': {ex.Message}");
            }

            if (files != null)
            {
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var fileName = Path.GetFileName(file);
                    var relPathWithoutPrefix = GetRelativePath(scanRoot, file);
                    var normRelForMatch = relPathWithoutPrefix.Replace('\\', '/');

                    if (DefaultSystemFiles.Contains(fileName) || IsExcluded(fileName, normRelForMatch, excludePatterns))
                        continue;

                    try
                    {
                        var fi = new FileInfo(file);
                        var attrs = fi.Attributes;

                        // Skip cloud-only OneDrive placeholders to prevent triggering unexpected cloud downloads/timeouts
                        if ((attrs & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) != 0)
                        {
                            result.Warnings.Add($"Skipped cloud-only/offline placeholder file '{relPathWithoutPrefix}'.");
                            continue;
                        }

                        var relPath = !string.IsNullOrEmpty(folderPrefix)
                            ? Path.Combine(folderPrefix, relPathWithoutPrefix)
                            : relPathWithoutPrefix;

                        result.Files.Add(new ScannedFile
                        {
                            SourceRoot = originalRoot,
                            FullPath = file,
                            RelativePath = relPath,
                            SizeBytes = fi.Length,
                            LastWriteTimeUtc = fi.LastWriteTimeUtc
                        });
                        result.TotalSizeBytes += fi.Length;
                    }
                    catch (Exception ex)
                    {
                        result.Warnings.Add($"Cannot access file '{file}': {ex.Message}");
                    }
                }
            }

            if (subDirs != null)
            {
                foreach (var subDir in subDirs)
                {
                    ScanDirectoryRecursive(originalRoot, scanRoot, subDir, folderPrefix, excludePatterns, result, cancellationToken);
                }
            }
        }

        private static string GetRelativePath(string root, string fullPath)
        {
            var cleanRoot = root.TrimEnd('\\', '/');
            if (fullPath.StartsWith(cleanRoot, StringComparison.OrdinalIgnoreCase))
            {
                var remainder = fullPath.Substring(cleanRoot.Length);
                if (remainder.Length == 0 || remainder[0] == '\\' || remainder[0] == '/')
                {
                    return remainder.TrimStart('\\', '/');
                }
            }
            return Path.GetFileName(fullPath);
        }

        private static bool IsExcluded(string name, string relativePathForwardSlash, List<(Regex Regex, bool MatchRelativePath)> patterns)
        {
            foreach (var p in patterns)
            {
                if (p.MatchRelativePath)
                {
                    if (p.Regex.IsMatch(relativePathForwardSlash))
                        return true;
                }
                else
                {
                    if (p.Regex.IsMatch(name))
                        return true;
                }
            }
            return false;
        }

        private static List<(Regex Regex, bool MatchRelativePath)> CompilePatterns(IEnumerable<string> patterns)
        {
            var list = new List<(Regex, bool)>();
            if (patterns == null) return list;

            foreach (var p in patterns)
            {
                if (string.IsNullOrWhiteSpace(p)) continue;
                var trimmed = p.Trim().Replace('\\', '/').TrimStart('/');
                bool matchRelativePath = trimmed.Contains("/");

                // Avoid RegexOptions.Compiled to prevent permanent Dynamic IL assembly leaks in long-running service
                var regexPattern = "^" + Regex.Escape(trimmed)
                    .Replace(@"\*", ".*")
                    .Replace(@"\?", ".") + "$";
                list.Add((new Regex(regexPattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2)), matchRelativePath));
            }
            return list;
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace FtpSysPro.Core.Destinations
{
    public class LocalDestination : IDestination
    {
        // Process-wide UNC share ref-count so concurrent jobs sharing the same UNC share
        // never tear down each other's active SMB session on Dispose().
        private static readonly object SharedUncLock = new object();
        private static readonly Dictionary<string, int> SharedUncRefCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private readonly string _basePath;
        private readonly string _basePathWithSep;
        private readonly string _uncUsername;
        private readonly string _uncPassword;
        private readonly string _uncShareRoot;
        private readonly object _uncLock = new object();
        private volatile bool _uncConnected;
        private bool _uncOwnedByUs;
        private int _disposed;

        public LocalDestination(string basePath, string uncUsername = null, string uncPassword = null)
        {
            if (string.IsNullOrWhiteSpace(basePath))
                throw new ArgumentException("Base path cannot be empty", nameof(basePath));

            var full = Path.GetFullPath(basePath.Trim());
            var root = Path.GetPathRoot(full);
            bool isRoot = !string.IsNullOrEmpty(root) &&
                          string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

            _basePath = isRoot ? root : full.TrimEnd('\\');
            _basePathWithSep = _basePath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? _basePath
                : _basePath + Path.DirectorySeparatorChar;

            _uncUsername = uncUsername;
            _uncPassword = uncPassword;
            _uncShareRoot = ExtractUncShareRoot(_basePath);
        }

        private static string ExtractUncShareRoot(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(@"\\", StringComparison.Ordinal))
                return null;

            var parts = path.TrimStart('\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
                return @"\\" + parts[0] + @"\" + parts[1];
            return path;
        }

        private void EnsureUncConnection()
        {
            if (_uncConnected) return;
            if (string.IsNullOrEmpty(_uncUsername)) return;
            if (string.IsNullOrEmpty(_uncShareRoot)) return;

            lock (_uncLock)
            {
                if (_uncConnected) return;

                lock (SharedUncLock)
                {
                    if (SharedUncRefCounts.TryGetValue(_uncShareRoot, out int existingRefs) && existingRefs > 0)
                    {
                        SharedUncRefCounts[_uncShareRoot] = existingRefs + 1;
                        _uncConnected = true;
                        _uncOwnedByUs = true;
                        return;
                    }

                    var nr = new NETRESOURCE
                    {
                        dwType = RESOURCETYPE_DISK,
                        lpRemoteName = _uncShareRoot
                    };

                    int result = WNetAddConnection2(ref nr, _uncPassword, _uncUsername, 0);
                    if (result == 0)
                    {
                        SharedUncRefCounts[_uncShareRoot] = 1;
                        _uncConnected = true;
                        _uncOwnedByUs = true;
                    }
                    else if (result == 1219)
                    {
                        throw new Win32Exception(result,
                            $"Cannot connect to UNC share '{_uncShareRoot}' with the provided credentials because an existing Windows session to the same server is already open (Error 1219). Disconnect existing shares to this server first.");
                    }
                    else
                    {
                        throw new Win32Exception(result, $"Failed to connect to UNC share '{_uncShareRoot}' (Win32 error {result}).");
                    }
                }
            }
        }

        internal string ResolvePath(string relativeOrFullPath)
        {
            if (string.IsNullOrWhiteSpace(relativeOrFullPath))
                return _basePath;

            var normalized = relativeOrFullPath.Replace('/', '\\');
            string resolved;

            if (Path.IsPathFullyQualified(normalized))
            {
                resolved = Path.GetFullPath(normalized);
            }
            else
            {
                var rel = normalized.TrimStart('\\');
                resolved = Path.GetFullPath(Path.Combine(_basePathWithSep, rel));
            }

            if (!resolved.Equals(_basePath, StringComparison.OrdinalIgnoreCase) &&
                !resolved.StartsWith(_basePathWithSep, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException(
                    $"Path traversal blocked: '{relativeOrFullPath}' resolves outside destination root '{_basePath}'.");
            }

            return resolved;
        }

        private static void ClearReadOnlyIfExists(string filePath)
        {
            if (!File.Exists(filePath)) return;
            try
            {
                var attrs = File.GetAttributes(filePath);
                if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                {
                    File.SetAttributes(filePath, attrs & ~FileAttributes.ReadOnly);
                }
            }
            catch { }
        }

        private static void ClearReadOnlyRecursive(string dirPath)
        {
            try
            {
                var di = new DirectoryInfo(dirPath);
                if (!di.Exists) return;
                if ((di.Attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                    di.Attributes &= ~FileAttributes.ReadOnly;

                foreach (var file in di.GetFiles())
                {
                    try
                    {
                        if ((file.Attributes & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                            file.Attributes &= ~FileAttributes.ReadOnly;
                    }
                    catch { }
                }

                foreach (var sub in di.GetDirectories())
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != FileAttributes.ReparsePoint)
                        ClearReadOnlyRecursive(sub.FullName);
                }
            }
            catch { }
        }

        public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                if (!Directory.Exists(_basePath))
                {
                    Directory.CreateDirectory(_basePath);
                }

                var testFile = Path.Combine(_basePathWithSep, ".ftpsyspro_test_" + Guid.NewGuid().ToString("N"));
                try
                {
                    File.WriteAllText(testFile, "test");
                    return true;
                }
                finally
                {
                    try
                    {
                        if (File.Exists(testFile))
                            File.Delete(testFile);
                    }
                    catch { }
                }
            }, cancellationToken);
        }

        public Task EnsureDirectoryAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remotePath);
                if (!Directory.Exists(target))
                {
                    Directory.CreateDirectory(target);
                }
            }, cancellationToken);
        }

        public Task UploadFileAsync(
            string localFilePath,
            string remoteFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remoteFilePath);
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                ClearReadOnlyIfExists(target);

                try
                {
                    using (var source = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 262144, FileOptions.SequentialScan))
                    using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 262144, FileOptions.SequentialScan))
                    {
                        CopyStreamWithProgress(source, dest, progress, cancellationToken);
                    }

                    try
                    {
                        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(localFilePath));
                    }
                    catch { }
                }
                catch
                {
                    // Remove partial destination file on failure or cancellation
                    try
                    {
                        if (File.Exists(target))
                            File.Delete(target);
                    }
                    catch { }
                    throw;
                }
            }, cancellationToken);
        }

        public Task UploadStreamAsync(
            Stream sourceStream,
            string remoteFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remoteFilePath);
                var dir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                ClearReadOnlyIfExists(target);

                try
                {
                    using (var dest = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 262144, FileOptions.SequentialScan))
                    {
                        CopyStreamWithProgress(sourceStream, dest, progress, cancellationToken);
                    }
                }
                catch
                {
                    try
                    {
                        if (File.Exists(target))
                            File.Delete(target);
                    }
                    catch { }
                    throw;
                }
            }, cancellationToken);
        }

        public Task DownloadFileAsync(
            string remoteFilePath,
            string localFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var source = ResolvePath(remoteFilePath);
                var dir = Path.GetDirectoryName(localFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                ClearReadOnlyIfExists(localFilePath);

                try
                {
                    using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 262144, FileOptions.SequentialScan))
                    using (var dest = new FileStream(localFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 262144, FileOptions.SequentialScan))
                    {
                        CopyStreamWithProgress(src, dest, progress, cancellationToken);
                    }

                    try
                    {
                        File.SetLastWriteTimeUtc(localFilePath, File.GetLastWriteTimeUtc(source));
                    }
                    catch { }
                }
                catch
                {
                    try
                    {
                        if (File.Exists(localFilePath))
                            File.Delete(localFilePath);
                    }
                    catch { }
                    throw;
                }
            }, cancellationToken);
        }

        public Task<Stream> OpenReadStreamAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            return Task.Run<Stream>(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var source = ResolvePath(remoteFilePath);
                return new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 262144, FileOptions.SequentialScan);
            }, cancellationToken);
        }

        public Task<List<RemoteFileInfo>> ListAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remotePath);
                var list = new List<RemoteFileInfo>();

                if (!Directory.Exists(target))
                    return list;

                var dirInfo = new DirectoryInfo(target);
                foreach (var d in dirInfo.GetDirectories())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add(new RemoteFileInfo
                    {
                        FullPath = d.FullName,
                        Name = d.Name,
                        IsDirectory = true,
                        SizeBytes = 0,
                        LastWriteTimeUtc = d.LastWriteTimeUtc
                    });
                }

                foreach (var f in dirInfo.GetFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add(new RemoteFileInfo
                    {
                        FullPath = f.FullName,
                        Name = f.Name,
                        IsDirectory = false,
                        SizeBytes = f.Length,
                        LastWriteTimeUtc = f.LastWriteTimeUtc
                    });
                }

                return list;
            }, cancellationToken);
        }

        public Task DeleteFileAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remoteFilePath);
                if (File.Exists(target))
                {
                    ClearReadOnlyIfExists(target);
                    File.Delete(target);
                }
            }, cancellationToken);
        }

        public Task DeleteDirectoryAsync(string remotePath, bool recursive, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var target = ResolvePath(remotePath);

                // Never allow deleting the base root directory itself
                if (string.Equals(target, _basePath, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("Cannot delete the destination root directory itself.");

                if (Directory.Exists(target))
                {
                    if (recursive) ClearReadOnlyRecursive(target);
                    Directory.Delete(target, recursive);
                }
            }, cancellationToken);
        }

        public Task RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                var oldTarget = ResolvePath(oldPath);
                var newTarget = ResolvePath(newPath);

                if (string.Equals(oldTarget, newTarget, StringComparison.OrdinalIgnoreCase))
                    return;

                var newParent = Path.GetDirectoryName(newTarget);
                if (!string.IsNullOrEmpty(newParent) && !Directory.Exists(newParent))
                    Directory.CreateDirectory(newParent);

                if (File.Exists(oldTarget))
                {
                    if (File.Exists(newTarget))
                    {
                        ClearReadOnlyIfExists(newTarget);
                    }
                    File.Move(oldTarget, newTarget, overwrite: true);
                }
                else if (Directory.Exists(oldTarget))
                {
                    if (Directory.Exists(newTarget))
                    {
                        ClearReadOnlyRecursive(newTarget);
                        Directory.Delete(newTarget, true);
                    }
                    Directory.Move(oldTarget, newTarget);
                }
                else
                {
                    throw new FileNotFoundException($"Source path not found for rename: '{oldPath}'", oldTarget);
                }
            }, cancellationToken);
        }

        public Task<bool> FileExistsAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                return File.Exists(ResolvePath(remoteFilePath));
            }, cancellationToken);
        }

        public Task<bool> DirectoryExistsAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureUncConnection();
                return Directory.Exists(ResolvePath(remotePath));
            }, cancellationToken);
        }

        private static void CopyStreamWithProgress(
            Stream source,
            Stream destination,
            IProgress<long> progress,
            CancellationToken cancellationToken)
        {
            if (source.CanSeek && source.Length == 0)
            {
                progress?.Report(0);
                return;
            }

            // 64 KB buffer stays safely below the 85 KB LOH threshold to prevent Gen2 GC / LOH fragmentation
            byte[] buffer = new byte[65536];
            long totalRead = 0;
            int bytesRead;
            long lastReported = 0;

            while ((bytesRead = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, bytesRead);
                totalRead += bytesRead;

                if (progress != null && totalRead - lastReported >= 2 * 1024 * 1024)
                {
                    lastReported = totalRead;
                    progress.Report(totalRead);
                }
            }

            if (progress != null && totalRead != lastReported)
            {
                progress.Report(totalRead);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            lock (_uncLock)
            {
                if (_uncOwnedByUs && !string.IsNullOrEmpty(_uncShareRoot))
                {
                    lock (SharedUncLock)
                    {
                        if (SharedUncRefCounts.TryGetValue(_uncShareRoot, out int remaining) && remaining > 1)
                        {
                            SharedUncRefCounts[_uncShareRoot] = remaining - 1;
                        }
                        else
                        {
                            SharedUncRefCounts.Remove(_uncShareRoot);
                            try
                            {
                                WNetCancelConnection2(_uncShareRoot, 0, false);
                            }
                            catch { }
                        }
                    }
                    _uncOwnedByUs = false;
                    _uncConnected = false;
                }
            }
        }

        #region Win32 P/Invoke for UNC
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct NETRESOURCE
        {
            public uint dwScope;
            public uint dwType;
            public uint dwDisplayType;
            public uint dwUsage;
            public string lpLocalName;
            public string lpRemoteName;
            public string lpComment;
            public string lpProvider;
        }

        private const uint RESOURCETYPE_DISK = 0x00000001;

        [DllImport("mpr.dll", CharSet = CharSet.Auto)]
        private static extern int WNetAddConnection2(
            ref NETRESOURCE lpNetResource,
            string lpPassword,
            string lpUsername,
            uint dwFlags);

        [DllImport("mpr.dll", CharSet = CharSet.Auto)]
        private static extern int WNetCancelConnection2(
            string lpName,
            uint dwFlags,
            [MarshalAs(UnmanagedType.Bool)] bool fForce);
        #endregion
    }
}

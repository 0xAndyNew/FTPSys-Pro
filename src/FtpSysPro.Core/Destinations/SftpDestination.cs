using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FtpSysPro.Core.Destinations
{
    public class SftpDestination : IDestination
    {
        private readonly DestinationConfig _config;
        private readonly string _plainPassword;
        private readonly string _plainKeyPassphrase;
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> _createdDirectories = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<IDisposable> _clientResources = new List<IDisposable>();
        private SftpClient _client;
        private int _disposed;

        /// <summary>
        /// Captures the server's SHA-256 host key fingerprint observed on last connect (for UI pinning).
        /// </summary>
        public string ObservedServerFingerprintSha256 { get; private set; } = string.Empty;

        public SftpDestination(DestinationConfig config, string plainPassword, string plainKeyPassphrase = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _plainPassword = plainPassword ?? string.Empty;
            _plainKeyPassphrase = plainKeyPassphrase ?? string.Empty;
        }

        private SftpClient CreateConfiguredClient(List<IDisposable> resourcesToTrack)
        {
            var authMethods = new List<AuthenticationMethod>();

            if (!string.IsNullOrEmpty(_plainPassword))
            {
                var passAuth = new PasswordAuthenticationMethod(_config.SftpUsername, _plainPassword);
                authMethods.Add(passAuth);
                resourcesToTrack.Add(passAuth);
            }

            if (!string.IsNullOrWhiteSpace(_config.SftpPrivateKeyPath))
            {
                if (!File.Exists(_config.SftpPrivateKeyPath))
                {
                    throw new FileNotFoundException(
                        $"Configured SFTP private key file not found: '{_config.SftpPrivateKeyPath}'.",
                        _config.SftpPrivateKeyPath);
                }

                PrivateKeyFile keyFile = !string.IsNullOrEmpty(_plainKeyPassphrase)
                    ? new PrivateKeyFile(_config.SftpPrivateKeyPath, _plainKeyPassphrase)
                    : new PrivateKeyFile(_config.SftpPrivateKeyPath);

                resourcesToTrack.Add(keyFile);
                var keyAuth = new PrivateKeyAuthenticationMethod(_config.SftpUsername, keyFile);
                authMethods.Add(keyAuth);
                resourcesToTrack.Add(keyAuth);
            }

            if (authMethods.Count == 0)
            {
                throw new InvalidOperationException("No authentication method configured for SFTP (password or private key required).");
            }

            var connInfo = new ConnectionInfo(
                _config.SftpHost,
                _config.SftpPort,
                _config.SftpUsername,
                authMethods.ToArray())
            {
                Timeout = TimeSpan.FromSeconds(30)
            };

            var client = new SftpClient(connInfo)
            {
                KeepAliveInterval = TimeSpan.FromSeconds(30),
                OperationTimeout = TimeSpan.FromSeconds(60)
            };

            client.HostKeyReceived += (sender, e) =>
            {
                var sha256 = e.FingerPrintSHA256 ?? string.Empty;
                var md5Hex = e.FingerPrint != null
                    ? BitConverter.ToString(e.FingerPrint).Replace("-", ":").ToLowerInvariant()
                    : string.Empty;

                ObservedServerFingerprintSha256 = !string.IsNullOrEmpty(sha256) ? "SHA256:" + sha256 : md5Hex;

                var expected = (_config.SftpTrustedFingerprint ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(expected))
                {
                    var normalizedExpected = expected.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)
                        ? expected.Substring("SHA256:".Length)
                        : expected;

                    bool shaMatch = !string.IsNullOrEmpty(sha256) &&
                                    string.Equals(normalizedExpected, sha256, StringComparison.Ordinal);
                    bool legacyMd5Match = !string.IsNullOrEmpty(md5Hex) &&
                                          string.Equals(expected, md5Hex, StringComparison.OrdinalIgnoreCase);

                    e.CanTrust = shaMatch || legacyMd5Match;
                    if (!e.CanTrust)
                    {
                        Serilog.Log.Warning("[SftpDestination] Host key mismatch for {Host}:{Port}. Expected '{Expected}', received '{Received}'.",
                            _config.SftpHost, _config.SftpPort, expected, ObservedServerFingerprintSha256);
                    }
                }
                else
                {
                    // Pin automatically on first trust in-memory for this session and warn user to configure pinning
                    e.CanTrust = true;
                    if (!string.IsNullOrEmpty(ObservedServerFingerprintSha256))
                    {
                        _config.SftpTrustedFingerprint = ObservedServerFingerprintSha256;
                        Serilog.Log.Warning("[SftpDestination] No trusted SFTP host key configured for {Host}:{Port}. Pinned '{Fingerprint}' for session (save job config to persist).",
                            _config.SftpHost, _config.SftpPort, ObservedServerFingerprintSha256);
                    }
                }
            };

            return client;
        }

        private void DisposeClientResourcesLocked()
        {
            if (_client != null)
            {
                try { if (_client.IsConnected) _client.Disconnect(); } catch { }
                try { _client.Dispose(); } catch { }
                _client = null;
            }

            foreach (var r in _clientResources)
            {
                try { r.Dispose(); } catch { }
            }
            _clientResources.Clear();
            _createdDirectories.Clear();
        }

        private async Task<SftpClient> EnsureConnectedLockedAsync(CancellationToken cancellationToken)
        {
            if (_client != null && _client.IsConnected)
                return _client;

            DisposeClientResourcesLocked();

            var tempResources = new List<IDisposable>();
            SftpClient client = null;
            try
            {
                client = CreateConfiguredClient(tempResources);
                await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
                _client = client;
                _clientResources.AddRange(tempResources);
                return _client;
            }
            catch
            {
                try { client?.Dispose(); } catch { }
                foreach (var r in tempResources) { try { r.Dispose(); } catch { } }
                throw;
            }
        }

        private async Task ExecuteLockedAsync(Func<SftpClient, Task> action, CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var client = await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
                await action(client).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportException(ex))
            {
                DisposeClientResourcesLocked();
                throw;
            }
            finally
            {
                _semaphore.Release();
            }
        }

        private async Task<T> ExecuteLockedAsync<T>(Func<SftpClient, Task<T>> action, CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var client = await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
                return await action(client).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportException(ex))
            {
                DisposeClientResourcesLocked();
                throw;
            }
            finally
            {
                _semaphore.Release();
            }
        }

        private static bool IsTransportException(Exception ex)
        {
            if (ex is OperationCanceledException) return false;
            if (ex is SftpPathNotFoundException || ex is SftpPermissionDeniedException) return false;
            return ex is SshException || ex is IOException || ex is System.Net.Sockets.SocketException || ex is ObjectDisposedException;
        }

        internal string ResolveRemotePath(string path)
        {
            var baseRemote = (_config.SftpRemotePath ?? "/").Replace('\\', '/').TrimEnd('/');
            var baseSegments = baseRemote.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in baseSegments)
            {
                if (seg == "..")
                    throw new UnauthorizedAccessException($"Path traversal blocked in SFTP remote path '{_config.SftpRemotePath}'.");
            }
            if (string.IsNullOrEmpty(baseRemote) || baseRemote == "/") baseRemote = "";
            else if (!baseRemote.StartsWith("/", StringComparison.Ordinal)) baseRemote = "/" + baseRemote;

            var raw = (path ?? string.Empty).Replace('\\', '/');
            var rawSegments = raw.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in rawSegments)
            {
                if (seg == "..")
                    throw new UnauthorizedAccessException($"Path traversal blocked in SFTP path '{path}'.");
            }

            // Prevent double-prefixing if path is already resolved under baseRemote (e.g. from ListAsync item.FullPath)
            if (!string.IsNullOrEmpty(baseRemote) &&
                (raw.Equals(baseRemote, StringComparison.Ordinal) ||
                 raw.StartsWith(baseRemote + "/", StringComparison.Ordinal)))
            {
                return raw;
            }

            var clean = raw.TrimStart('/');
            if (string.IsNullOrEmpty(clean))
                return string.IsNullOrEmpty(baseRemote) ? "/" : baseRemote;

            return string.IsNullOrEmpty(baseRemote) ? "/" + clean : baseRemote + "/" + clean;
        }

        private void EnsureDirectoryResolvedLocked(SftpClient client, string resolvedDir, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(resolvedDir) || resolvedDir == "/")
                return;

            if (_createdDirectories.Contains(resolvedDir))
                return;

            var segments = resolvedDir.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var current = "";
            foreach (var seg in segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                current += "/" + seg;
                if (_createdDirectories.Contains(current))
                    continue;

                if (!client.Exists(current))
                {
                    try
                    {
                        client.CreateDirectory(current);
                    }
                    catch (SftpPathNotFoundException)
                    {
                        throw;
                    }
                    catch (SftpPermissionDeniedException)
                    {
                        throw;
                    }
                    catch
                    {
                        if (!client.Exists(current))
                            throw;
                    }
                }
                _createdDirectories.Add(current);
            }
        }

        public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteLockedAsync(client => Task.FromResult(client.IsConnected), cancellationToken);
        }

        public Task EnsureDirectoryAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(
                client => Task.Run(() => EnsureDirectoryResolvedLocked(client, resolved, cancellationToken), cancellationToken),
                cancellationToken);
        }

        public Task UploadFileAsync(
            string localFilePath,
            string remoteFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            var parentDir = GetParentDirectory(resolved);

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                EnsureDirectoryResolvedLocked(client, parentDir, cancellationToken);

                try
                {
                    using (var src = new FileStream(localFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
                    using (var dest = client.Create(resolved))
                    {
                        CopyWithCancellationAndProgress(src, dest, progress, cancellationToken);
                    }
                }
                catch
                {
                    try { if (client.IsConnected && client.Exists(resolved)) client.DeleteFile(resolved); } catch { }
                    throw;
                }
            }, cancellationToken), cancellationToken);
        }

        public Task UploadStreamAsync(
            Stream sourceStream,
            string remoteFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            var parentDir = GetParentDirectory(resolved);

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                EnsureDirectoryResolvedLocked(client, parentDir, cancellationToken);

                try
                {
                    using (var dest = client.Create(resolved))
                    {
                        CopyWithCancellationAndProgress(sourceStream, dest, progress, cancellationToken);
                    }
                }
                catch
                {
                    try { if (client.IsConnected && client.Exists(resolved)) client.DeleteFile(resolved); } catch { }
                    throw;
                }
            }, cancellationToken), cancellationToken);
        }

        public Task DownloadFileAsync(
            string remoteFilePath,
            string localFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);

            var dir = Path.GetDirectoryName(localFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                try
                {
                    using (var src = client.OpenRead(resolved))
                    using (var dest = new FileStream(localFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan))
                    {
                        CopyWithCancellationAndProgress(src, dest, progress, cancellationToken);
                    }
                }
                catch
                {
                    try { if (File.Exists(localFilePath)) File.Delete(localFilePath); } catch { }
                    throw;
                }
            }, cancellationToken), cancellationToken);
        }

        public async Task<Stream> OpenReadStreamAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);

            // Stream directly from a dedicated SftpClient instead of buffering entire file into MemoryStream (prevents OOM > 2 GB)
            var resources = new List<IDisposable>();
            SftpClient dedicatedClient = null;
            try
            {
                dedicatedClient = CreateConfiguredClient(resources);
                await dedicatedClient.ConnectAsync(cancellationToken).ConfigureAwait(false);
                var sftpStream = dedicatedClient.OpenRead(resolved);
                return new SftpManagedReadStream(dedicatedClient, resources, sftpStream);
            }
            catch
            {
                try { dedicatedClient?.Dispose(); } catch { }
                foreach (var r in resources) { try { r.Dispose(); } catch { } }
                throw;
            }
        }

        public Task<List<RemoteFileInfo>> ListAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                var list = new List<RemoteFileInfo>();
                if (!client.Exists(resolved)) return list;

                var items = client.ListDirectory(resolved);
                foreach (var item in items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (item.Name == "." || item.Name == "..") continue;

                    list.Add(new RemoteFileInfo
                    {
                        FullPath = item.FullName,
                        Name = item.Name,
                        IsDirectory = item.IsDirectory && !item.IsSymbolicLink,
                        SizeBytes = item.Length,
                        LastWriteTimeUtc = item.LastWriteTimeUtc
                    });
                }
                return list;
            }, cancellationToken), cancellationToken);
        }

        public Task DeleteFileAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                if (client.Exists(resolved))
                    client.DeleteFile(resolved);
            }, cancellationToken), cancellationToken);
        }

        public Task DeleteDirectoryAsync(string remotePath, bool recursive, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                if (!client.Exists(resolved)) return;
                if (recursive)
                {
                    DeleteDirectoryRecursive(client, resolved, cancellationToken);
                }
                else
                {
                    client.DeleteDirectory(resolved);
                }
                InvalidateDirectoryCacheLocked(resolved);
            }, cancellationToken), cancellationToken);
        }

        private void InvalidateDirectoryCacheLocked(string resolvedPath)
        {
            if (string.IsNullOrEmpty(resolvedPath)) return;
            var prefix = resolvedPath.TrimEnd('/') + "/";
            _createdDirectories.RemoveWhere(d =>
                string.Equals(d, resolvedPath, StringComparison.Ordinal) ||
                d.StartsWith(prefix, StringComparison.Ordinal));
        }

        private static void DeleteDirectoryRecursive(SftpClient client, string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = client.ListDirectory(path);
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.Name == "." || item.Name == "..") continue;

                // NEVER recurse into symbolic links — unlink only so external server folders cannot be wiped
                if (item.IsSymbolicLink)
                {
                    client.DeleteFile(item.FullName);
                }
                else if (item.IsDirectory)
                {
                    DeleteDirectoryRecursive(client, item.FullName, cancellationToken);
                }
                else
                {
                    client.DeleteFile(item.FullName);
                }
            }
            client.DeleteDirectory(path);
        }

        public Task RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            var resolvedOld = ResolveRemotePath(oldPath);
            var resolvedNew = ResolveRemotePath(newPath);

            if (string.Equals(resolvedOld, resolvedNew, StringComparison.Ordinal))
                return Task.CompletedTask;

            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                var parentDir = GetParentDirectory(resolvedNew);
                EnsureDirectoryResolvedLocked(client, parentDir, cancellationToken);

                if (client.Exists(resolvedNew))
                    client.DeleteFile(resolvedNew);

                client.RenameFile(resolvedOld, resolvedNew);
                InvalidateDirectoryCacheLocked(resolvedOld);
            }, cancellationToken), cancellationToken);
        }

        public Task<bool> FileExistsAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                try
                {
                    var attrs = client.GetAttributes(resolved);
                    return attrs != null && !attrs.IsDirectory;
                }
                catch (SftpPathNotFoundException)
                {
                    return false;
                }
            }, cancellationToken), cancellationToken);
        }

        public Task<bool> DirectoryExistsAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(client => Task.Run(() =>
            {
                try
                {
                    var attrs = client.GetAttributes(resolved);
                    return attrs != null && attrs.IsDirectory;
                }
                catch (SftpPathNotFoundException)
                {
                    return false;
                }
            }, cancellationToken), cancellationToken);
        }

        private static void CopyWithCancellationAndProgress(
            Stream source,
            Stream destination,
            IProgress<long> progress,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[65536];
            long total = 0;
            long lastReported = 0;
            int read;

            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                destination.Write(buffer, 0, read);
                total += read;

                if (progress != null && total - lastReported >= 512 * 1024)
                {
                    lastReported = total;
                    progress.Report(total);
                }
            }

            if (progress != null && total != lastReported)
            {
                progress.Report(total);
            }
        }

        private static string GetParentDirectory(string path)
        {
            var idx = path.LastIndexOf('/');
            if (idx > 0) return path.Substring(0, idx);
            return "/";
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            DisposeClientResourcesLocked();
            _semaphore.Dispose();
        }

        private sealed class SftpManagedReadStream : Stream
        {
            private readonly SftpClient _client;
            private readonly List<IDisposable> _resources;
            private readonly Stream _inner;
            private int _disposed;

            public SftpManagedReadStream(SftpClient client, List<IDisposable> resources, Stream inner)
            {
                _client = client;
                _resources = resources;
                _inner = inner;
            }

            public override bool CanRead => _inner.CanRead;
            public override bool CanSeek => _inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => _inner.Length;
            public override long Position { get => _inner.Position; set => _inner.Position = value; }
            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                _inner.ReadAsync(buffer, offset, count, cancellationToken);
            public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0 && disposing)
                {
                    try { _inner.Dispose(); } catch { }
                    try { if (_client.IsConnected) _client.Disconnect(); } catch { }
                    try { _client.Dispose(); } catch { }
                    foreach (var r in _resources) { try { r.Dispose(); } catch { } }
                }
                base.Dispose(disposing);
            }
        }
    }
}

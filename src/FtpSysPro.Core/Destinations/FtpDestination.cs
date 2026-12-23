using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using FluentFTP;
using FtpSysPro.Core.Models;

namespace FtpSysPro.Core.Destinations
{
    public sealed class FtpConnectionTestResult
    {
        public bool Success { get; set; }
        public string WorkingDirectory { get; set; } = string.Empty;
        public string ResolvedRemotePath { get; set; } = string.Empty;
        public bool RemotePathExists { get; set; }
        public bool DataChannelVerified { get; set; }
        public int ListedItemCount { get; set; }
        public long ElapsedMs { get; set; }
        public string ErrorMessage { get; set; } = string.Empty;
    }

    public class FtpDestination : IDestination
    {
        private readonly DestinationConfig _config;
        private readonly string _plainPassword;
        private readonly SemaphoreSlim _semaphore = new SemaphoreSlim(1, 1);
        private readonly HashSet<string> _createdDirectories = new HashSet<string>(StringComparer.Ordinal);
        private AsyncFtpClient _client;
        private int _disposed;

        public FtpDestination(DestinationConfig config, string plainPassword)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _plainPassword = plainPassword ?? string.Empty;
        }

        private AsyncFtpClient CreateConfiguredClient()
        {
            var clientConfig = new FtpConfig
            {
                DataConnectionType = _config.FtpPassiveMode ? FtpDataConnectionType.AutoPassive : FtpDataConnectionType.AutoActive,
                ConnectTimeout = 15000,
                ReadTimeout = 30000,
                DataConnectionConnectTimeout = 15000,
                DataConnectionReadTimeout = 30000,
                RetryAttempts = 1
            };

            if (!_config.FtpValidateCertificate)
            {
                clientConfig.ValidateAnyCertificate = true;
            }

            var client = new AsyncFtpClient(
                _config.FtpHost,
                new NetworkCredential(_config.FtpUsername, _plainPassword),
                _config.FtpPort,
                clientConfig);

            switch (_config.FtpEncryption)
            {
                case Models.FtpEncryptionMode.Explicit:
                    client.Config.EncryptionMode = FluentFTP.FtpEncryptionMode.Explicit;
                    // SslProtocols.None lets Windows Schannel negotiate TLS 1.2/1.3 (never forces TLS 1.0/1.1)
                    client.Config.SslProtocols = SslProtocols.None;
                    break;
                case Models.FtpEncryptionMode.Implicit:
                    client.Config.EncryptionMode = FluentFTP.FtpEncryptionMode.Implicit;
                    client.Config.SslProtocols = SslProtocols.None;
                    break;
                default:
                    client.Config.EncryptionMode = FluentFTP.FtpEncryptionMode.None;
                    break;
            }

            return client;
        }

        private async Task<AsyncFtpClient> EnsureConnectedLockedAsync(CancellationToken cancellationToken)
        {
            if (_client != null && _client.IsConnected)
                return _client;

            _createdDirectories.Clear();
            _client?.Dispose();
            _client = null;

            var client = CreateConfiguredClient();
            try
            {
                // Use Connect() (NOT AutoConnect()) so explicit EncryptionMode and PassiveMode are strictly enforced
                await client.Connect(cancellationToken).ConfigureAwait(false);
                _client = client;
                return _client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }

        private void ResetClientLocked()
        {
            _createdDirectories.Clear();
            try { _client?.Dispose(); } catch { }
            _client = null;
        }

        private static bool IsTransportException(Exception ex)
        {
            if (ex is OperationCanceledException) return false;
            return ex is IOException || ex is FluentFTP.Exceptions.FtpException || ex is System.Net.Sockets.SocketException || ex is ObjectDisposedException;
        }

        private async Task ExecuteLockedAsync(Func<AsyncFtpClient, Task> action, CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var client = await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
                await action(client).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportException(ex))
            {
                ResetClientLocked();
                throw;
            }
            finally
            {
                _semaphore.Release();
            }
        }

        private async Task<T> ExecuteLockedAsync<T>(Func<AsyncFtpClient, Task<T>> action, CancellationToken cancellationToken)
        {
            await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var client = await EnsureConnectedLockedAsync(cancellationToken).ConfigureAwait(false);
                return await action(client).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportException(ex))
            {
                ResetClientLocked();
                throw;
            }
            finally
            {
                _semaphore.Release();
            }
        }

        internal string ResolveRemotePath(string path)
        {
            if ((_config.FtpRemotePath ?? string.Empty).IndexOfAny(new[] { '\r', '\n' }) >= 0 ||
                (path ?? string.Empty).IndexOfAny(new[] { '\r', '\n' }) >= 0)
            {
                throw new ArgumentException("FTP path cannot contain CR or LF characters.");
            }

            var baseRemote = (_config.FtpRemotePath ?? "/").Replace('\\', '/').TrimEnd('/');
            var baseSegments = baseRemote.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in baseSegments)
            {
                if (seg == "..")
                    throw new UnauthorizedAccessException($"Path traversal blocked in FTP remote path '{_config.FtpRemotePath}'.");
            }

            if (string.IsNullOrEmpty(baseRemote) || baseRemote == "/") baseRemote = "";
            else if (!baseRemote.StartsWith("/", StringComparison.Ordinal)) baseRemote = "/" + baseRemote;

            var raw = (path ?? string.Empty).Replace('\\', '/');
            var rawSegments = raw.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in rawSegments)
            {
                if (seg == "..")
                    throw new UnauthorizedAccessException($"Path traversal blocked in FTP path '{path}'.");
            }

            // Avoid double-prefixing if path was returned by ListAsync as an already-resolved full path under baseRemote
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

        private async Task EnsureDirectoryResolvedLockedAsync(AsyncFtpClient client, string resolvedDir, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(resolvedDir) || resolvedDir == "/")
                return;

            if (_createdDirectories.Contains(resolvedDir))
                return;

            await client.CreateDirectory(resolvedDir, cancellationToken).ConfigureAwait(false);
            _createdDirectories.Add(resolvedDir);
        }

        public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            return ExecuteLockedAsync(client => Task.FromResult(client.IsConnected), cancellationToken);
        }

        public async Task<FtpConnectionTestResult> TestConnectionDetailedAsync(CancellationToken cancellationToken = default)
        {
            var sw = Stopwatch.StartNew();
            var result = new FtpConnectionTestResult();

            if (string.IsNullOrWhiteSpace(_config.FtpHost))
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.ErrorMessage = "FTP host is not configured.";
                return result;
            }

            try
            {
                result.ResolvedRemotePath = ResolveRemotePath(string.Empty);

                await ExecuteLockedAsync(async client =>
                {
                    if (!client.IsConnected)
                    {
                        throw new IOException("FTP client is not connected.");
                    }

                    try
                    {
                        result.WorkingDirectory = await client.GetWorkingDirectory(cancellationToken).ConfigureAwait(false) ?? "/";
                    }
                    catch
                    {
                        result.WorkingDirectory = "/";
                    }

                    result.RemotePathExists = await client.DirectoryExists(result.ResolvedRemotePath, cancellationToken).ConfigureAwait(false);

                    // Exercise the actual data channel (Passive/Active mode) via directory listing
                    // so firewall/PASV/NAT misconfigurations are detected during connection testing.
                    var listTarget = result.RemotePathExists
                        ? result.ResolvedRemotePath
                        : (string.IsNullOrEmpty(result.WorkingDirectory) ? "/" : result.WorkingDirectory);

                    var listing = await client.GetListing(listTarget, cancellationToken).ConfigureAwait(false);
                    result.DataChannelVerified = true;
                    result.ListedItemCount = listing?.Length ?? 0;
                    result.Success = true;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ExtractReadableError(ex);
            }
            finally
            {
                sw.Stop();
                result.ElapsedMs = sw.ElapsedMilliseconds;
            }

            return result;
        }

        private static string ExtractReadableError(Exception ex)
        {
            if (ex == null) return "Unknown error";
            if (ex.InnerException != null &&
                !string.IsNullOrWhiteSpace(ex.InnerException.Message) &&
                !ex.Message.Contains(ex.InnerException.Message, StringComparison.OrdinalIgnoreCase))
            {
                return $"{ex.Message} ({ex.InnerException.Message})";
            }
            return ex.Message;
        }

        public Task EnsureDirectoryAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(
                client => EnsureDirectoryResolvedLockedAsync(client, resolved, cancellationToken),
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

            return ExecuteLockedAsync(async client =>
            {
                await EnsureDirectoryResolvedLockedAsync(client, parentDir, cancellationToken).ConfigureAwait(false);

                IProgress<FtpProgress> p = progress != null
                    ? new Progress<FtpProgress>(ftpProg => progress.Report(ftpProg.TransferredBytes))
                    : null;

                var status = await client.UploadFile(
                    localFilePath,
                    resolved,
                    FtpRemoteExists.Overwrite,
                    createRemoteDir: false,
                    progress: p,
                    token: cancellationToken).ConfigureAwait(false);

                if (status != FtpStatus.Success)
                {
                    throw new IOException($"FTP upload failed for '{resolved}' (status: {status}).");
                }
            }, cancellationToken);
        }

        public Task UploadStreamAsync(
            Stream sourceStream,
            string remoteFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            var parentDir = GetParentDirectory(resolved);

            return ExecuteLockedAsync(async client =>
            {
                await EnsureDirectoryResolvedLockedAsync(client, parentDir, cancellationToken).ConfigureAwait(false);

                IProgress<FtpProgress> p = progress != null
                    ? new Progress<FtpProgress>(ftpProg => progress.Report(ftpProg.TransferredBytes))
                    : null;

                var status = await client.UploadStream(
                    sourceStream,
                    resolved,
                    FtpRemoteExists.Overwrite,
                    createRemoteDir: false,
                    progress: p,
                    token: cancellationToken).ConfigureAwait(false);

                if (status != FtpStatus.Success)
                {
                    throw new IOException($"FTP stream upload failed for '{resolved}' (status: {status}).");
                }
            }, cancellationToken);
        }

        public Task DownloadFileAsync(
            string remoteFilePath,
            string localFilePath,
            IProgress<long> progress = null,
            CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);

            var localDir = Path.GetDirectoryName(localFilePath);
            if (!string.IsNullOrEmpty(localDir) && !Directory.Exists(localDir))
                Directory.CreateDirectory(localDir);

            return ExecuteLockedAsync(async client =>
            {
                IProgress<FtpProgress> p = progress != null
                    ? new Progress<FtpProgress>(ftpProg => progress.Report(ftpProg.TransferredBytes))
                    : null;

                var status = await client.DownloadFile(
                    localFilePath,
                    resolved,
                    FtpLocalExists.Overwrite,
                    progress: p,
                    token: cancellationToken).ConfigureAwait(false);

                if (status != FtpStatus.Success)
                {
                    try { if (File.Exists(localFilePath)) File.Delete(localFilePath); } catch { }
                    throw new IOException($"FTP download failed for '{resolved}' (status: {status}).");
                }
            }, cancellationToken);
        }

        public async Task<Stream> OpenReadStreamAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);

            // Use a dedicated FTP client for streaming reads so the control channel stays isolated and
            // GetReply() + Disconnect() are cleanly called on stream disposal.
            var dedicatedClient = CreateConfiguredClient();
            try
            {
                await dedicatedClient.Connect(cancellationToken).ConfigureAwait(false);
                var dataStream = await dedicatedClient.OpenRead(resolved, token: cancellationToken).ConfigureAwait(false);
                return new FtpManagedReadStream(dedicatedClient, dataStream);
            }
            catch
            {
                dedicatedClient.Dispose();
                throw;
            }
        }

        public Task<List<RemoteFileInfo>> ListAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(async client =>
            {
                var list = new List<RemoteFileInfo>();
                if (!await client.DirectoryExists(resolved, cancellationToken).ConfigureAwait(false))
                    return list;

                var items = await client.GetListing(resolved, cancellationToken).ConfigureAwait(false);
                foreach (var item in items)
                {
                    var modUtc = item.Modified.Kind == DateTimeKind.Utc
                        ? item.Modified
                        : item.Modified.Kind == DateTimeKind.Local
                            ? item.Modified.ToUniversalTime()
                            : DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc);

                    list.Add(new RemoteFileInfo
                    {
                        FullPath = item.FullName,
                        Name = item.Name,
                        IsDirectory = item.Type == FtpObjectType.Directory,
                        SizeBytes = item.Size,
                        LastWriteTimeUtc = modUtc
                    });
                }

                return list;
            }, cancellationToken);
        }

        public Task DeleteFileAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            return ExecuteLockedAsync(async client =>
            {
                if (await client.FileExists(resolved, cancellationToken).ConfigureAwait(false))
                    await client.DeleteFile(resolved, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
        }

        public Task DeleteDirectoryAsync(string remotePath, bool recursive, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(async client =>
            {
                if (!await client.DirectoryExists(resolved, cancellationToken).ConfigureAwait(false))
                    return;

                if (!recursive)
                {
                    var listing = await client.GetListing(resolved, cancellationToken).ConfigureAwait(false);
                    if (listing != null && listing.Length > 0)
                        throw new IOException($"Remote FTP directory '{resolved}' is not empty.");

                    var reply = await client.Execute("RMD " + resolved, cancellationToken).ConfigureAwait(false);
                    if (!reply.Success)
                        throw new IOException($"Failed to delete remote FTP directory '{resolved}': {reply.Code} {reply.Message}");
                }
                else
                {
                    await client.DeleteDirectory(resolved, FtpListOption.AllFiles, cancellationToken).ConfigureAwait(false);
                }

                InvalidateDirectoryCacheLocked(resolved);
            }, cancellationToken);
        }

        private void InvalidateDirectoryCacheLocked(string resolvedPath)
        {
            if (string.IsNullOrEmpty(resolvedPath)) return;
            var prefix = resolvedPath.TrimEnd('/') + "/";
            _createdDirectories.RemoveWhere(d =>
                string.Equals(d, resolvedPath, StringComparison.Ordinal) ||
                d.StartsWith(prefix, StringComparison.Ordinal));
        }

        public Task RenameAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            var resolvedOld = ResolveRemotePath(oldPath);
            var resolvedNew = ResolveRemotePath(newPath);

            if (string.Equals(resolvedOld, resolvedNew, StringComparison.Ordinal))
                return Task.CompletedTask;

            return ExecuteLockedAsync(async client =>
            {
                var parentDir = GetParentDirectory(resolvedNew);
                await EnsureDirectoryResolvedLockedAsync(client, parentDir, cancellationToken).ConfigureAwait(false);

                if (await client.FileExists(resolvedNew, cancellationToken).ConfigureAwait(false))
                    await client.DeleteFile(resolvedNew, cancellationToken).ConfigureAwait(false);

                await client.Rename(resolvedOld, resolvedNew, cancellationToken).ConfigureAwait(false);
                InvalidateDirectoryCacheLocked(resolvedOld);
            }, cancellationToken);
        }

        public Task<bool> FileExistsAsync(string remoteFilePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remoteFilePath);
            return ExecuteLockedAsync(
                client => client.FileExists(resolved, cancellationToken),
                cancellationToken);
        }

        public Task<bool> DirectoryExistsAsync(string remotePath, CancellationToken cancellationToken = default)
        {
            var resolved = ResolveRemotePath(remotePath);
            return ExecuteLockedAsync(
                client => client.DirectoryExists(resolved, cancellationToken),
                cancellationToken);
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

            var client = _client;
            _client = null;
            if (client != null)
            {
                try
                {
                    if (client.IsConnected)
                    {
                        // Offload disconnect to threadpool with bounded timeout to prevent WinForms UI deadlock
                        Task.Run(() => client.Disconnect()).Wait(2000);
                    }
                }
                catch { }
                try { client.Dispose(); } catch { }
            }

            _semaphore.Dispose();
        }

        private sealed class FtpManagedReadStream : Stream
        {
            private readonly AsyncFtpClient _client;
            private readonly Stream _inner;
            private int _disposed;

            public FtpManagedReadStream(AsyncFtpClient client, Stream inner)
            {
                _client = client;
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
                    try { Task.Run(() => _client.GetReply()).Wait(2000); } catch { }
                    try { Task.Run(() => _client.Disconnect()).Wait(2000); } catch { }
                    try { _client.Dispose(); } catch { }
                }
                base.Dispose(disposing);
            }
        }
    }
}

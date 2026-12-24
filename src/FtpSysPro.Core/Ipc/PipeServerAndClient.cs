using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Serilog;

namespace FtpSysPro.Core.Ipc
{
    internal static class PipeLineProtocol
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static async Task WriteLineAsync(Stream stream, string line, CancellationToken ct)
        {
            var payload = (line ?? string.Empty).Replace("\r", "").Replace("\n", "") + "\n";
            var bytes = Utf8NoBom.GetBytes(payload);
            if (bytes.Length > IpcConstants.MaxMessageChars)
                throw new InvalidOperationException($"IPC message exceeds maximum allowed size ({IpcConstants.MaxMessageChars:N0} bytes).");

            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
    }

    internal sealed class BufferedPipeLineReader
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[8192];
        private int _offset;
        private int _count;

        public BufferedPipeLineReader(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        public async Task<string> ReadLineAsync(int maxBytes, CancellationToken ct)
        {
            using (var ms = new MemoryStream())
            {
                while (true)
                {
                    if (_offset < _count)
                    {
                        int nlIndex = Array.IndexOf(_buffer, (byte)'\n', _offset, _count - _offset);
                        if (nlIndex >= 0)
                        {
                            int chunkLen = nlIndex - _offset;
                            if (ms.Length + chunkLen > maxBytes)
                                throw new InvalidDataException($"IPC message exceeded maximum allowed length of {maxBytes:N0} bytes.");

                            if (chunkLen > 0)
                                ms.Write(_buffer, _offset, chunkLen);

                            _offset = nlIndex + 1;

                            int len = (int)ms.Length;
                            if (len > 0 && ms.GetBuffer()[len - 1] == (byte)'\r')
                                len--;
                            return Utf8NoBom.GetString(ms.GetBuffer(), 0, len);
                        }
                        else
                        {
                            int remaining = _count - _offset;
                            if (ms.Length + remaining > maxBytes)
                                throw new InvalidDataException($"IPC message exceeded maximum allowed length of {maxBytes:N0} bytes.");

                            ms.Write(_buffer, _offset, remaining);
                            _offset = 0;
                            _count = 0;
                        }
                    }

                    ct.ThrowIfCancellationRequested();
                    _count = await _stream.ReadAsync(_buffer, 0, _buffer.Length, ct).ConfigureAwait(false);
                    _offset = 0;

                    if (_count == 0)
                    {
                        if (ms.Length == 0) return null;
                        throw new EndOfStreamException("IPC stream closed unexpectedly before message delimiter.");
                    }
                }
            }
        }
    }

    public class PipeServer : IDisposable
    {
        private static readonly JsonSerializerSettings DeserializeSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private readonly string _pipeName;
        private readonly Func<IpcMessage, Task<IpcResponse>> _handler;
        private readonly bool _restrictToAdmins;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task> _activeClientTasks =
            new System.Collections.Concurrent.ConcurrentDictionary<int, Task>();
        private int _nextClientId;
        private CancellationTokenSource _cts;
        private Task _listenTask;
        private bool _disposed;

        public PipeServer(Func<IpcMessage, Task<IpcResponse>> handler, string pipeName = IpcConstants.PipeName)
            : this(handler, pipeName, restrictToAdmins: false)
        {
        }

        internal PipeServer(Func<IpcMessage, Task<IpcResponse>> handler, string pipeName, bool restrictToAdmins)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.PipeName : pipeName;
            _restrictToAdmins = restrictToAdmins;
        }

        public void Start()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PipeServer));
            _cts = new CancellationTokenSource();
            _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        }

        public void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listenTask?.Wait(3000); } catch { }
            try
            {
                var running = _activeClientTasks.Values;
                if (running.Count > 0)
                {
                    Task.WaitAll(System.Linq.Enumerable.ToArray(running), 3000);
                }
            }
            catch { }
        }

        private async Task ListenLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
                    pipe = CreateServerPipe();
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                    // Handle connection in background so server can accept next client.
                    // Track client tasks so Stop() drains them cleanly before disposing _cts.
                    var clientPipe = pipe;
                    pipe = null;
                    int clientId = Interlocked.Increment(ref _nextClientId);
                    var clientTask = Task.Run(async () =>
                    {
                        try
                        {
                            await HandleClientAsync(clientPipe, cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            _activeClientTasks.TryRemove(clientId, out _);
                        }
                    });
                    _activeClientTasks[clientId] = clientTask;
                }
                catch (OperationCanceledException)
                {
                    pipe?.Dispose();
                    break;
                }
                catch (Exception ex)
                {
                    pipe?.Dispose();
                    if (cancellationToken.IsCancellationRequested)
                        break;

                    Log.Warning(ex, "[PipeServer] Error accepting pipe connection on '{PipeName}'", _pipeName);
                    try
                    {
                        await Task.Delay(500, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }

        internal static PipeSecurity BuildPipeSecurity(bool restrictToAdmins)
        {
            var pipeSecurity = new PipeSecurity();

            // Deny remote network and anonymous access explicitly (blocks SMB \\host\pipe\... access)
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Deny));

            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AnonymousSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Deny));

            // SYSTEM: FullControl
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));

            // Builtin Administrators: FullControl
            pipeSecurity.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));

            if (!restrictToAdmins)
            {
                // Allow all local interactive/standard users to communicate with the local backup service
                // (NetworkSid and AnonymousSid remain explicitly denied above, blocking remote SMB pipe access).
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));

                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
                    PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));

                using (var identity = WindowsIdentity.GetCurrent())
                {
                    if (identity?.User != null)
                    {
                        pipeSecurity.AddAccessRule(new PipeAccessRule(
                            identity.User,
                            PipeAccessRights.FullControl,
                            AccessControlType.Allow));
                    }
                }
            }

            return pipeSecurity;
        }

        private NamedPipeServerStream CreateServerPipe()
        {
            // Never fail-open without PipeSecurity: always enforce strict ACL.
            var pipeSecurity = BuildPipeSecurity(_restrictToAdmins);

            return NamedPipeServerStreamAcl.Create(
                _pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                8192,
                8192,
                pipeSecurity);
        }

        private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
        {
            using (pipe)
            {
                var lineReader = new BufferedPipeLineReader(pipe);
                try
                {
                    while (pipe.IsConnected && !cancellationToken.IsCancellationRequested)
                    {
                        string line;
                        using (var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
                            using (readTimeoutCts.Token.Register(() => { try { pipe.Dispose(); } catch { } }))
                            {
                                line = await lineReader.ReadLineAsync(IpcConstants.MaxMessageChars, readTimeoutCts.Token).ConfigureAwait(false);
                            }
                        }

                        if (line == null) break;

                        IpcMessage msg;
                        try
                        {
                            msg = JsonConvert.DeserializeObject<IpcMessage>(line, DeserializeSettings);
                        }
                        catch (Exception ex)
                        {
                            var errResp = IpcResponse.Fail("unknown", "Malformed request: " + ex.Message);
                            await WriteLineWithTimeoutAsync(pipe, JsonConvert.SerializeObject(errResp), cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        if (msg == null)
                        {
                            var nullResp = IpcResponse.Fail("unknown", "Empty or null request");
                            await WriteLineWithTimeoutAsync(pipe, JsonConvert.SerializeObject(nullResp), cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        var msgId = msg.MessageId ?? "unknown";
                        IpcResponse resp;
                        try
                        {
                            resp = await _handler(msg).ConfigureAwait(false)
                                   ?? IpcResponse.Fail(msgId, "Handler returned empty response");
                        }
                        catch (Exception ex)
                        {
                            resp = IpcResponse.Fail(msgId, ex.Message);
                        }

                        var respJson = JsonConvert.SerializeObject(resp);
                        try
                        {
                            await WriteLineWithTimeoutAsync(pipe, respJson, cancellationToken).ConfigureAwait(false);
                        }
                        catch (InvalidOperationException ex)
                        {
                            Log.Warning("[PipeServer] IPC response for action '{Action}' exceeded size limit: {Message}", msg.Action, ex.Message);
                            var fallbackResp = IpcResponse.Fail(msgId, ex.Message);
                            await WriteLineWithTimeoutAsync(pipe, JsonConvert.SerializeObject(fallbackResp), cancellationToken).ConfigureAwait(false);
                        }
                    }
                }
                catch (InvalidDataException ex)
                {
                    Log.Warning("[PipeServer] Rejected oversized IPC payload: {Message}", ex.Message);
                }
                catch (OperationCanceledException)
                {
                    // Normal cancellation or idle timeout
                }
                catch (ObjectDisposedException)
                {
                    // Pipe closed during read/write
                }
                catch (IOException)
                {
                    // Client disconnected
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[PipeServer] Unexpected error handling IPC client");
                }
            }
        }

        private static async Task WriteLineWithTimeoutAsync(NamedPipeServerStream pipe, string text, CancellationToken serverStopToken)
        {
            using (var writeTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(serverStopToken))
            {
                writeTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
                using (writeTimeoutCts.Token.Register(() => { try { pipe.Dispose(); } catch { } }))
                {
                    await PipeLineProtocol.WriteLineAsync(pipe, text, writeTimeoutCts.Token).ConfigureAwait(false);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _cts?.Dispose();
        }
    }

    public class PipeClient : IDisposable
    {
        private static readonly JsonSerializerSettings DeserializeSettings = new JsonSerializerSettings
        {
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        private readonly string _pipeName;

        public PipeClient(string pipeName = IpcConstants.PipeName)
        {
            _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.PipeName : pipeName;
        }

        public Task<IpcResponse> SendAsync(IpcMessage message, int timeoutMs = IpcConstants.DefaultTimeoutMs)
        {
            return SendAsync(message, timeoutMs, CancellationToken.None);
        }

        public async Task<IpcResponse> SendAsync(IpcMessage message, int timeoutMs, CancellationToken cancellationToken)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (timeoutMs <= 0) timeoutMs = IpcConstants.DefaultTimeoutMs;

            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                linkedCts.CancelAfter(timeoutMs);
                var ct = linkedCts.Token;

                using (var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    try
                    {
                        await pipe.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new TimeoutException($"Timed out connecting to IPC pipe '{_pipeName}' after {timeoutMs}ms.");
                    }

                    using (ct.Register(() => { try { pipe.Dispose(); } catch { } }))
                    {
                        try
                        {
                            var reqJson = JsonConvert.SerializeObject(message);
                            await PipeLineProtocol.WriteLineAsync(pipe, reqJson, ct).ConfigureAwait(false);

                            var lineReader = new BufferedPipeLineReader(pipe);
                            var respJson = await lineReader.ReadLineAsync(IpcConstants.MaxMessageChars, ct).ConfigureAwait(false);
                            if (string.IsNullOrEmpty(respJson))
                                throw new IOException("Empty response from service");

                            return JsonConvert.DeserializeObject<IpcResponse>(respJson, DeserializeSettings);
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException($"IPC request '{message.Action}' timed out after {timeoutMs}ms.");
                        }
                        catch (ObjectDisposedException) when (linkedCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException($"IPC request '{message.Action}' timed out after {timeoutMs}ms.");
                        }
                        catch (IOException) when (linkedCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        {
                            throw new TimeoutException($"IPC request '{message.Action}' timed out after {timeoutMs}ms.");
                        }
                    }
                }
            }
        }

        public async Task<bool> IsServiceAvailableAsync(int timeoutMs = 1000)
        {
            try
            {
                var resp = await SendAsync(new IpcMessage { Action = IpcActions.Ping }, timeoutMs).ConfigureAwait(false);
                return resp != null && resp.Success;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose() { }
    }
}

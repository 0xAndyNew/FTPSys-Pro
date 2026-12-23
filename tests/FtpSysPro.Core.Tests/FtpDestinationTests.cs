using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Models;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class FtpDestinationTests
    {
        [Fact]
        public async Task TestConnectionDetailedAsync_EmptyHost_ReturnsFailureWithoutThrowing()
        {
            var cfg = new DestinationConfig
            {
                Type = DestinationType.Ftp,
                FtpHost = "   ",
                FtpPort = 21,
                FtpRemotePath = "/"
            };

            using (var dest = new FtpDestination(cfg, string.Empty))
            {
                var result = await dest.TestConnectionDetailedAsync();
                Assert.False(result.Success);
                Assert.False(result.DataChannelVerified);
                Assert.Contains("host", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task TestConnectionDetailedAsync_PathTraversalInRemotePath_ReturnsFailure()
        {
            var cfg = new DestinationConfig
            {
                Type = DestinationType.Ftp,
                FtpHost = "127.0.0.1",
                FtpPort = 21,
                FtpRemotePath = "/backups/../secret"
            };

            using (var dest = new FtpDestination(cfg, "pass"))
            {
                var result = await dest.TestConnectionDetailedAsync();
                Assert.False(result.Success);
                Assert.Contains("traversal", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public async Task TestConnectionDetailedAsync_UnreachablePort_ReturnsFailureWithDiagnostics()
        {
            // Grab a free ephemeral port and immediately close it so connection is reliably refused
            int closedPort;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                closedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            var cfg = new DestinationConfig
            {
                Type = DestinationType.Ftp,
                FtpHost = "127.0.0.1",
                FtpPort = closedPort,
                FtpUsername = "testuser",
                FtpRemotePath = "/backup",
                FtpEncryption = FtpEncryptionMode.None,
                FtpPassiveMode = true
            };

            using (var dest = new FtpDestination(cfg, "testpass"))
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                var result = await dest.TestConnectionDetailedAsync(cts.Token);
                Assert.False(result.Success);
                Assert.False(result.DataChannelVerified);
                Assert.Equal("/backup", result.ResolvedRemotePath);
                Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
                Assert.True(result.ElapsedMs >= 0);
            }
        }

        [Fact]
        public async Task TestConnectionDetailedAsync_PreCancelledToken_ThrowsOperationCanceled()
        {
            var cfg = new DestinationConfig
            {
                Type = DestinationType.Ftp,
                FtpHost = "127.0.0.1",
                FtpPort = 21,
                FtpRemotePath = "/"
            };

            using (var dest = new FtpDestination(cfg, "pass"))
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dest.TestConnectionDetailedAsync(cts.Token));
            }
        }
    }
}

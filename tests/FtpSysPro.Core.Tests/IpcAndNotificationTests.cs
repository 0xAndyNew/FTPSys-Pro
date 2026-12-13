using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Notification;
using Xunit;

namespace FtpSysPro.Core.Tests
{
    public class IpcAndNotificationTests
    {
        [Fact]
        public async Task PipeServerAndClient_LoopbackRoundTrip_ReturnsExpectedResponse()
        {
            var pipeName = "FtpSysPro.TestPipe." + Guid.NewGuid().ToString("N");

            using (var server = new PipeServer(
                msg =>
                {
                    if (msg.Action == IpcActions.Ping)
                        return Task.FromResult(IpcResponse.Ok(msg.MessageId, new { Pong = true, Echo = msg.PayloadJson }));
                    return Task.FromResult(IpcResponse.Fail(msg.MessageId, "Unknown"));
                },
                pipeName,
                restrictToAdmins: false))
            {
                server.Start();

                var client = new PipeClient(pipeName);
                var resp = await client.SendAsync(
                    new IpcMessage { Action = IpcActions.Ping, PayloadJson = "{\"Hello\":\"World\"}" },
                    timeoutMs: 5000);

                Assert.NotNull(resp);
                Assert.True(resp.Success, resp.ErrorMessage);
                Assert.Contains("Pong", resp.PayloadJson);
            }
        }

        [Fact]
        public async Task PipeClient_RespectsCancellationToken_WhenServerDoesNotExist()
        {
            var missingPipe = "FtpSysPro.NonExistent." + Guid.NewGuid().ToString("N");
            var client = new PipeClient(missingPipe);

            using (var cts = new CancellationTokenSource(200))
            {
                await Assert.ThrowsAnyAsync<Exception>(async () =>
                    await client.SendAsync(new IpcMessage { Action = IpcActions.Ping }, 5000, cts.Token));
            }
        }

        [Fact]
        public void EmailNotifier_BuildHtmlReport_EncodesJobNameAndHandlesOver24HourDuration()
        {
            var job = new BackupJob
            {
                Name = "<script>alert('xss')</script> & Finance"
            };
            var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            var result = new BackupRunResult
            {
                JobName = job.Name,
                BackupType = BackupType.Full,
                Status = JobExecutionStatus.Cancelled,
                StartTimeUtc = start,
                EndTimeUtc = start.AddHours(27).AddMinutes(15).AddSeconds(9),
                Message = "Cancelled <b>by user</b>"
            };

            var html = EmailNotifier.BuildHtmlReport(job, result);

            Assert.DoesNotContain("<script>", html);
            Assert.Contains("&lt;script&gt;alert(&#39;xss&#39;)&lt;/script&gt; &amp; Finance", html);
            Assert.Contains("27:15:09", html);
            Assert.Contains("#6c757d", html); // Cancelled neutral gray banner
            Assert.DoesNotContain("<b>by user</b>", html);
        }

        [Theory]
        [InlineData(NotificationCondition.Always, JobExecutionStatus.Success, true)]
        [InlineData(NotificationCondition.Always, JobExecutionStatus.Failed, true)]
        [InlineData(NotificationCondition.OnFailureOnly, JobExecutionStatus.Success, false)]
        [InlineData(NotificationCondition.OnFailureOnly, JobExecutionStatus.Warning, true)]
        [InlineData(NotificationCondition.OnFailureOnly, JobExecutionStatus.Failed, true)]
        [InlineData(NotificationCondition.OnSuccessOnly, JobExecutionStatus.Success, true)]
        [InlineData(NotificationCondition.OnSuccessOnly, JobExecutionStatus.Failed, false)]
        [InlineData(NotificationCondition.Never, JobExecutionStatus.Failed, false)]
        public void EmailNotifier_ShouldSendNotification_RespectsCondition(
            NotificationCondition condition,
            JobExecutionStatus status,
            bool expected)
        {
            var opts = new NotificationOptions
            {
                Enabled = true,
                Condition = condition,
                Recipients = new List<string> { "admin@example.com" }
            };

            Assert.Equal(expected, EmailNotifier.ShouldSendNotification(opts, status));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Models;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace FtpSysPro.Core.Notification
{
    public class EmailNotifier
    {
        private readonly SmtpSettings _settings;

        public EmailNotifier(SmtpSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        public async Task<bool> SendTestEmailAsync(string recipientEmail, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_settings.Host))
                throw new InvalidOperationException("SMTP host is not configured.");
            if (string.IsNullOrWhiteSpace(_settings.FromAddress) || !MailboxAddress.TryParse(_settings.FromAddress.Trim(), out var fromAddr))
                throw new InvalidOperationException("SMTP From address is missing or invalid.");
            if (string.IsNullOrWhiteSpace(recipientEmail) || !MailboxAddress.TryParse(recipientEmail.Trim(), out var toAddr))
                throw new ArgumentException("Recipient email address is missing or invalid.", nameof(recipientEmail));

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromDisplayName ?? "FtpSysPro Backup", fromAddr.Address));
            message.To.Add(toAddr);
            message.Subject = "[FtpSysPro] Báo cáo kiểm tra kết nối Email / Test Email Report";

            var body = new BodyBuilder
            {
                TextBody = "FTPSys Pro Enterprise Backup - SMTP Service Test Succeeded.\n" +
                           "The automated alert notification system has been successfully configured and tested.",
                HtmlBody = @"
<h2>FTPSys Pro Enterprise Backup - Kiểm tra dịch vụ gửi thư SMTP</h2>
<p>Hệ thống gửi thư cảnh báo tự động của <b>FTPSys Pro Enterprise Backup</b> đã được thiết lập và kiểm tra kết nối thành công.</p>
<p>Máy chủ SMTP đã sẵn sàng gửi báo cáo kết quả và cảnh báo vận hành sau mỗi lần Job sao lưu thực thi.</p>
<hr/>
<h2>FTPSys Pro Enterprise Backup - SMTP Service Test Succeeded</h2>
<p>The automated alert notification system of <b>FTPSys Pro Enterprise Backup</b> has been successfully configured and tested.</p>"
            };

            message.Body = body.ToMessageBody();

            return await SendMessageAsync(message, cancellationToken);
        }

        public async Task<bool> SendJobNotificationAsync(
            BackupJob job,
            BackupRunResult result,
            CancellationToken cancellationToken = default)
        {
            if (job == null || result == null) return false;
            if (!_settings.Enabled) return false;
            if (!ShouldSendNotification(job.Notification, result.Status)) return false;

            if (string.IsNullOrWhiteSpace(_settings.Host) ||
                string.IsNullOrWhiteSpace(_settings.FromAddress) ||
                !MailboxAddress.TryParse(_settings.FromAddress.Trim(), out var fromAddr))
            {
                return false;
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromDisplayName ?? "FtpSysPro Backup", fromAddr.Address));

            foreach (var r in job.Notification.Recipients)
            {
                if (!string.IsNullOrWhiteSpace(r) && MailboxAddress.TryParse(r.Trim(), out var parsed))
                {
                    message.To.Add(parsed);
                }
            }

            if (message.To.Count == 0) return false;

            var prefix = string.IsNullOrEmpty(job.Notification.CustomSubjectPrefix)
                ? "[FtpSysPro]"
                : job.Notification.CustomSubjectPrefix.Trim();

            var statusText = GetStatusBannerText(result.Status);
            var backupModeStr = result.BackupType == BackupType.Full ? "Full Backup" : "Incremental Backup";
            message.Subject = $"{prefix} [{statusText}] {job.Name} ({backupModeStr})";

            var body = new BodyBuilder
            {
                TextBody = BuildPlainTextReport(job, result),
                HtmlBody = BuildHtmlReport(job, result)
            };
            message.Body = body.ToMessageBody();

            return await SendMessageAsync(message, cancellationToken);
        }

        internal static bool ShouldSendNotification(NotificationOptions notification, JobExecutionStatus status)
        {
            if (notification == null || !notification.Enabled) return false;
            if (notification.Recipients == null || notification.Recipients.Count == 0) return false;

            switch (notification.Condition)
            {
                case NotificationCondition.Never:
                    return false;
                case NotificationCondition.OnFailureOnly:
                    return status == JobExecutionStatus.Failed || status == JobExecutionStatus.Warning;
                case NotificationCondition.OnSuccessOnly:
                    return status == JobExecutionStatus.Success;
                case NotificationCondition.Always:
                default:
                    return true;
            }
        }

        private static string GetStatusBannerText(JobExecutionStatus status)
        {
            switch (status)
            {
                case JobExecutionStatus.Success: return "SUCCESS / THÀNH CÔNG";
                case JobExecutionStatus.Warning: return "WARNING / CÓ CẢNH BÁO";
                case JobExecutionStatus.Cancelled: return "CANCELLED / ĐÃ HỦY";
                default: return "FAILED / PHÁT SINH LỖI";
            }
        }

        internal static string FormatDuration(TimeSpan duration)
        {
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            return $"{(int)duration.TotalHours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}";
        }

        private async Task<bool> SendMessageAsync(MimeMessage message, CancellationToken cancellationToken)
        {
            using (var client = new SmtpClient { Timeout = 30000 })
            {
                SecureSocketOptions socketOptions;
                if (_settings.UseSsl)
                {
                    socketOptions = SecureSocketOptions.SslOnConnect;
                }
                else if (_settings.UseStartTls)
                {
                    // Mandatory STARTTLS (never silently downgrade to cleartext)
                    socketOptions = SecureSocketOptions.StartTls;
                }
                else
                {
                    socketOptions = SecureSocketOptions.None;
                }

                await client.ConnectAsync(_settings.Host.Trim(), _settings.Port, socketOptions, cancellationToken);

                if (!string.IsNullOrEmpty(_settings.Username))
                {
                    string plainPass = string.Empty;
                    if (!string.IsNullOrEmpty(_settings.PasswordProtected))
                    {
                        if (!SecretProtector.TryUnprotect(_settings.PasswordProtected, out plainPass, out var decryptErr))
                        {
                            throw new InvalidOperationException(
                                "Failed to decrypt SMTP password (DPAPI). Re-enter SMTP password in Settings." +
                                (decryptErr != null ? $" ({decryptErr.Message})" : string.Empty));
                        }
                    }
                    await client.AuthenticateAsync(_settings.Username, plainPass, cancellationToken);
                }

                await client.SendAsync(message, cancellationToken);
                try { await client.DisconnectAsync(true, CancellationToken.None); } catch { }
                return true;
            }
        }

        internal static string BuildPlainTextReport(BackupJob job, BackupRunResult result)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"FTPSys Pro Backup Report - {job.Name}");
            sb.AppendLine($"Status: {result.Status}");
            sb.AppendLine($"Mode: {(result.BackupType == BackupType.Full ? "Full Backup" : "Incremental Backup")}");
            sb.AppendLine($"Start (UTC): {result.StartTimeUtc:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"End (UTC): {result.EndTimeUtc:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Duration: {FormatDuration(result.Duration)}");
            sb.AppendLine($"Scanned: {result.ScannedFiles:N0} files ({SubFolderStats.FormatSizeBytes(result.ScannedBytes)})");
            sb.AppendLine($"Backed Up: {result.BackedUpFiles:N0} files ({SubFolderStats.FormatSizeBytes(result.BackedUpBytes)})");
            sb.AppendLine($"Restore Point: {result.BackupSetName}");
            sb.AppendLine($"Message: {result.Message}");
            return sb.ToString();
        }

        internal static string BuildHtmlReport(BackupJob job, BackupRunResult result)
        {
            var statusColor = result.Status == JobExecutionStatus.Success ? "#28a745"
                : result.Status == JobExecutionStatus.Warning ? "#ffc107"
                : result.Status == JobExecutionStatus.Cancelled ? "#6c757d"
                : "#dc3545";

            var modeVietnamese = result.BackupType == BackupType.Full
                ? "Sao lưu toàn phần (Full Backup)"
                : "Sao lưu gia tăng (Incremental Backup)";

            var encodedJobName = WebUtility.HtmlEncode(job?.Name ?? string.Empty);

            var sb = new StringBuilder();
            sb.Append("<html><body style='font-family: Arial, sans-serif; color: #333; line-height: 1.5;'>");
            sb.Append($"<div style='background-color: {statusColor}; color: white; padding: 15px; border-radius: 4px;'>");
            sb.Append($"<h2 style='margin: 0;'>Báo cáo vận hành Job sao lưu: {encodedJobName}</h2>");
            sb.Append($"<p style='margin: 5px 0 0 0;'>Kết quả vận hành / Status: <b>{result.Status}</b></p>");
            sb.Append("</div>");

            sb.Append("<table style='width: 100%; border-collapse: collapse; margin-top: 20px;'>");
            AddRow(sb, "Tên Job sao lưu / Backup Job", job?.Name);
            AddRow(sb, "Chế độ sao lưu / Backup Mode", modeVietnamese);
            AddRow(sb, "Thời điểm bắt đầu / Start Time (UTC)", result.StartTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"));
            AddRow(sb, "Thời điểm kết thúc / End Time (UTC)", result.EndTimeUtc.ToString("yyyy-MM-dd HH:mm:ss"));
            AddRow(sb, "Thời lượng thực thi / Duration", FormatDuration(result.Duration));
            AddRow(sb, "Tổng dữ liệu nguồn quét / Scanned", $"{result.ScannedFiles:N0} tệp ({SubFolderStats.FormatSizeBytes(result.ScannedBytes)})");
            AddRow(sb, "Dữ liệu đã sao lưu / Backed Up", $"{result.BackedUpFiles:N0} tệp ({SubFolderStats.FormatSizeBytes(result.BackedUpBytes)})");
            AddRow(sb, "Điểm phục hồi / Restore Point", result.BackupSetName);
            AddRow(sb, "Thông điệp vận hành / Message", result.Message);
            sb.Append("</table>");

            if (result.Warnings != null && result.Warnings.Count > 0)
            {
                sb.Append("<h3 style='color: #856404; margin-top: 20px;'>Chi tiết cảnh báo / Warnings:</h3><ul>");
                foreach (var w in result.Warnings)
                {
                    sb.Append($"<li>{WebUtility.HtmlEncode(w ?? string.Empty)}</li>");
                }
                sb.Append("</ul>");
            }

            if (result.Errors != null && result.Errors.Count > 0)
            {
                sb.Append("<h3 style='color: #721c24; margin-top: 20px;'>Chi tiết lỗi vận hành / Execution Errors:</h3><ul>");
                foreach (var e in result.Errors)
                {
                    sb.Append($"<li><pre style='background:#f8d7da; padding: 5px;'>{WebUtility.HtmlEncode(e ?? string.Empty)}</pre></li>");
                }
                sb.Append("</ul>");
            }

            sb.Append("<hr style='margin-top: 30px;'/>");
            sb.Append("<p style='font-size: 12px; color: #777;'>Email được gửi tự động bởi dịch vụ hệ thống FtpSysProService (FTPSys Pro Enterprise Backup Solution).</p>");
            sb.Append("</body></html>");

            return sb.ToString();
        }

        private static void AddRow(StringBuilder sb, string label, string value)
        {
            sb.Append("<tr style='border-bottom: 1px solid #ddd;'>");
            sb.Append($"<td style='padding: 8px; font-weight: bold; width: 35%; background: #f8f9fa;'>{label}</td>");
            sb.Append($"<td style='padding: 8px;'>{WebUtility.HtmlEncode(value ?? string.Empty)}</td>");
            sb.Append("</tr>");
        }
    }
}

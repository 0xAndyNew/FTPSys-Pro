using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class HistoryDetailDialog : Form
    {
        private const int MaxRenderedMessages = 500;

        private readonly BackupRunResult _record;
        private Font _uiFont;
        private Font _headerFont;
        private Font _subFont;
        private Font _monoFont;

        public Action<DateTime, string> OnViewLogRequested { get; set; }

        public HistoryDetailDialog(BackupRunResult record)
        {
            _record = record ?? new BackupRunResult();
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            _uiFont = new Font("Segoe UI", 9F);
            _headerFont = new Font("Segoe UI", 12F, FontStyle.Bold);
            _subFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _monoFont = new Font("Consolas", 9.5F);

            Text = Strings.HistoryDetailTitle + " - " + (_record.JobName ?? _record.JobId ?? "");
            Size = new Size(680, 520);
            MinimumSize = new Size(540, 400);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(248, 250, 252);
            Font = _uiFont;
            ShowIcon = false;
            ShowInTaskbar = false;

            var pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 60,
                BackColor = Color.FromArgb(242, 246, 251),
                Padding = new Padding(16, 10, 16, 10)
            };

            var lblHeader = new Label
            {
                Text = "⏰ " + (_record.JobName ?? Strings.DefaultNewJobName(1)) + " (" + (_record.BackupType == BackupType.Full ? Strings.ModeFull : Strings.ModeIncremental) + ")",
                Font = _headerFont,
                ForeColor = Color.FromArgb(12, 35, 75),
                Dock = DockStyle.Top,
                AutoSize = true
            };

            string statusText = _record.Status == JobExecutionStatus.Success ? Strings.StatusSuccess
                : _record.Status == JobExecutionStatus.Warning ? Strings.StatusWarning
                : _record.Status == JobExecutionStatus.Failed ? Strings.StatusFailed
                : _record.Status == JobExecutionStatus.Cancelled ? Strings.StatusCancelled
                : _record.Status.ToString();

            Color statusColor = _record.Status == JobExecutionStatus.Success ? Color.FromArgb(30, 120, 50)
                : _record.Status == JobExecutionStatus.Warning ? Color.FromArgb(190, 120, 20)
                : _record.Status == JobExecutionStatus.Cancelled ? Color.FromArgb(100, 108, 120)
                : Color.FromArgb(190, 30, 30);

            string startStr = FormatLocalTimestamp(_record.StartTimeUtc);
            string endStr = FormatLocalTimestamp(_record.EndTimeUtc);

            var lblSub = new Label
            {
                Text = $"{Strings.ColStatus}: {statusText}  •  {Strings.ColHistStartTime}: {startStr}  •  {Strings.ColHistDuration}: {FormatDuration(_record.Duration)}",
                Font = _subFont,
                ForeColor = statusColor,
                Dock = DockStyle.Bottom,
                AutoSize = true
            };

            pnlTop.Controls.Add(lblSub);
            pnlTop.Controls.Add(lblHeader);

            var txtContent = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(36, 41, 47),
                Font = _monoFont,
                BorderStyle = BorderStyle.None
            };

            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine($"  {Strings.HistoryDetailTitle.ToUpper()}");
            sb.AppendLine("================================================================================");
            sb.AppendLine($"  {Strings.PropTaskName,-28}: {_record.JobName ?? "-"}");
            sb.AppendLine($"  {Strings.PropTaskId,-28}: {_record.JobId ?? "-"}");
            sb.AppendLine($"  {Strings.DetailRunId,-28}: {_record.RunId ?? "-"}");
            sb.AppendLine($"  {Strings.PropBackupType,-28}: {(_record.BackupType == BackupType.Full ? Strings.ModeFull : Strings.ModeIncremental)}");
            sb.AppendLine($"  {Strings.ColStatus,-28}: {statusText}");
            sb.AppendLine($"  {Strings.ColHistStartTime,-28}: {startStr}");
            sb.AppendLine($"  {Strings.DetailEndTime,-28}: {endStr}");
            sb.AppendLine($"  {Strings.ColHistDuration,-28}: {FormatDuration(_record.Duration)}");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  {Strings.DetailScannedFiles,-28}: {_record.ScannedFiles:N0} ({JobViewModel.FormatBytes(_record.ScannedBytes)})");
            sb.AppendLine($"  {Strings.ColHistFiles,-28}: {_record.BackedUpFiles:N0} ({JobViewModel.FormatBytes(_record.BackedUpBytes)})");
            sb.AppendLine($"  {Strings.DetailDeletedFiles,-28}: {_record.DeletedFiles:N0}");
            sb.AppendLine($"  {Strings.DetailErrorsWarnings,-28}: {_record.ErrorCount} / {_record.WarningCount}");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  {Strings.ColHistMessage}:");
            sb.AppendLine($"  {_record.Message ?? "-"}");

            if (_record.Warnings != null && _record.Warnings.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("================================================================================");
                sb.AppendLine($"  {Strings.WarningDetailsHeader} ({_record.Warnings.Count:N0})");
                sb.AppendLine("================================================================================");
                int shown = Math.Min(_record.Warnings.Count, MaxRenderedMessages);
                for (int i = 0; i < shown; i++)
                {
                    sb.AppendLine($"  ⚠️  {_record.Warnings[i]}");
                }
                if (_record.Warnings.Count > shown)
                {
                    sb.AppendLine($"  ... (+{_record.Warnings.Count - shown:N0} more warnings omitted)");
                }
            }

            if (_record.Errors != null && _record.Errors.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("================================================================================");
                sb.AppendLine($"  {Strings.ErrorDetailsHeader} ({_record.Errors.Count:N0})");
                sb.AppendLine("================================================================================");
                int shown = Math.Min(_record.Errors.Count, MaxRenderedMessages);
                for (int i = 0; i < shown; i++)
                {
                    sb.AppendLine($"  ❌  {_record.Errors[i]}");
                }
                if (_record.Errors.Count > shown)
                {
                    sb.AppendLine($"  ... (+{_record.Errors.Count - shown:N0} more errors omitted)");
                }
            }

            sb.AppendLine("================================================================================");
            txtContent.Text = sb.ToString();

            var pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 48,
                BackColor = Color.FromArgb(242, 246, 251),
                Padding = new Padding(12, 8, 12, 8)
            };

            var btnCopy = new Button
            {
                Text = "📋 " + Strings.CopyToClipboard,
                Size = new Size(165, 30),
                Location = new Point(12, 9),
                BackColor = Color.White,
                FlatStyle = FlatStyle.System
            };
            btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(txtContent.Text);
                    MessageBox.Show(this, Strings.CopiedToClipboard, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, (Strings.IsVi ? "Không thể sao chép vào clipboard: " : "Could not copy to clipboard: ") + ex.Message,
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };

            var btnViewLog = new Button
            {
                Text = Strings.ViewLogForRun,
                Size = new Size(165, 30),
                Location = new Point(185, 9),
                BackColor = Color.White,
                FlatStyle = FlatStyle.System
            };
            btnViewLog.Click += (s, e) =>
            {
                OnViewLogRequested?.Invoke(_record.StartTimeUtc, _record.JobId);
                Close();
            };

            var btnClose = new Button
            {
                Text = Strings.Close,
                Size = new Size(95, 30),
                Dock = DockStyle.Right,
                BackColor = Color.White,
                FlatStyle = FlatStyle.System,
                DialogResult = DialogResult.Cancel
            };

            pnlBottom.Controls.Add(btnCopy);
            pnlBottom.Controls.Add(btnViewLog);
            pnlBottom.Controls.Add(btnClose);
            AcceptButton = btnClose;
            CancelButton = btnClose;

            Controls.Add(txtContent);
            Controls.Add(pnlBottom);
            Controls.Add(pnlTop);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiFont?.Dispose();
                _headerFont?.Dispose();
                _subFont?.Dispose();
                _monoFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string FormatLocalTimestamp(DateTime utc)
        {
            if (utc == DateTime.MinValue || utc.Year < 1900)
                return "-";
            return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        }

        private static string FormatDuration(TimeSpan d)
        {
            if (d <= TimeSpan.Zero) return "-";
            if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes}m {d.Seconds}s";
            if (d.TotalMinutes >= 1) return $"{d.Minutes}m {d.Seconds}s";
            if (d.TotalSeconds < 1) return $"{d.TotalSeconds:0.0}s";
            return $"{d.Seconds}s";
        }
    }
}

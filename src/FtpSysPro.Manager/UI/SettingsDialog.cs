using System;
using System.Drawing;
using System.Net.Mail;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class SettingsDialog : Form
    {
        private readonly AppSettings _settings;
        private readonly PipeClient _pipeClient;
        private readonly string _originalSmtpPasswordProtected;
        private bool _smtpPasswordModified;
        private bool _isLoading;

        private Font _uiFont;
        private Font _boldFont;

        private ComboBox cboLanguage;
        private NumericUpDown numMaxConcurrent;
        private NumericUpDown numKeepLogsDays;
        private CheckBox chkStartWithWindows;
        private CheckBox chkStartMinimized;
        private CheckBox chkMinimizeOnClose;

        // SMTP
        private GroupBox grpSmtp;
        private CheckBox chkSmtpEnabled;
        private TextBox txtSmtpHost;
        private NumericUpDown numSmtpPort;
        private CheckBox chkSmtpSsl;
        private CheckBox chkSmtpStartTls;
        private TextBox txtSmtpUser;
        private TextBox txtSmtpPass;
        private TextBox txtSmtpFrom;
        private TextBox txtSmtpDisplayName;
        private Button btnTestEmail;

        public AppSettings ResultSettings => _settings;

        public SettingsDialog(AppSettings settings, PipeClient pipeClient)
        {
            _settings = settings != null ? settings.Clone() : new AppSettings();
            _originalSmtpPasswordProtected = _settings.Smtp?.PasswordProtected ?? string.Empty;
            _pipeClient = pipeClient;

            InitializeComponents();
            LoadData();
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);

            Text = Strings.AppName + " - " + Strings.Settings;
            Size = new Size(650, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = _uiFont;

            var tabControl = new TabControl { Dock = DockStyle.Fill };

            // General Tab
            var pageGeneral = new TabPage(Strings.TabGeneral) { Padding = new Padding(15) };

            var lblLang = new Label
            {
                Text = Strings.IsVi ? "Ngôn ngữ giao diện:" : "User Interface Language:",
                Location = new Point(15, 20),
                AutoSize = true
            };
            cboLanguage = new ComboBox
            {
                Location = new Point(260, 17),
                Width = 200,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            cboLanguage.Items.AddRange(new object[] { "English (Default)", "Tiếng Việt" });
            cboLanguage.SelectedIndex = 0;

            var lblConcurrent = new Label
            {
                Text = Strings.IsVi ? "Giới hạn số Job chạy đồng thời:" : "Maximum concurrent jobs:",
                Location = new Point(15, 60),
                AutoSize = true
            };
            numMaxConcurrent = new NumericUpDown
            {
                Location = new Point(260, 58),
                Width = 80,
                Minimum = 1,
                Maximum = 10,
                Value = 2
            };

            var lblKeepLogs = new Label
            {
                Text = Strings.IsVi ? "Thời hạn lưu trữ nhật ký (ngày):" : "Keep logs duration (days):",
                Location = new Point(15, 100),
                AutoSize = true
            };
            numKeepLogsDays = new NumericUpDown
            {
                Location = new Point(260, 98),
                Width = 80,
                Minimum = 1,
                Maximum = 365,
                Value = 30
            };

            chkStartWithWindows = new CheckBox
            {
                Text = Strings.SettingStartWithWindows,
                Location = new Point(15, 140),
                AutoSize = true,
                Font = _boldFont
            };

            chkStartMinimized = new CheckBox
            {
                Text = Strings.SettingStartMinimized,
                Location = new Point(36, 168),
                AutoSize = true,
                Checked = true
            };

            chkMinimizeOnClose = new CheckBox
            {
                Text = Strings.SettingMinimizeOnClose,
                Location = new Point(15, 202),
                AutoSize = true,
                Checked = true
            };

            chkStartWithWindows.CheckedChanged += (s, e) =>
            {
                chkStartMinimized.Enabled = chkStartWithWindows.Checked;
            };

            pageGeneral.Controls.AddRange(new Control[] {
                lblLang, cboLanguage,
                lblConcurrent, numMaxConcurrent,
                lblKeepLogs, numKeepLogsDays,
                chkStartWithWindows, chkStartMinimized, chkMinimizeOnClose
            });

            // SMTP Tab
            var pageSmtp = new TabPage(Strings.IsVi ? "Máy chủ Email (SMTP)" : "Email Server (SMTP)") { Padding = new Padding(15) };

            chkSmtpEnabled = new CheckBox
            {
                Text = Strings.IsVi ? "Kích hoạt dịch vụ thông báo & cảnh báo qua Email" : "Enable email notifications & alerts",
                Location = new Point(15, 15),
                AutoSize = true
            };

            grpSmtp = new GroupBox
            {
                Text = Strings.IsVi ? "Cấu hình máy chủ gửi thư SMTP" : "SMTP Server Configuration",
                Location = new Point(15, 45),
                Size = new Size(590, 350)
            };

            var lblHost = new Label { Text = Strings.IsVi ? "Máy chủ SMTP:" : "SMTP Host:", Location = new Point(15, 28), AutoSize = true };
            txtSmtpHost = new TextBox { Location = new Point(205, 25), Width = 230 };
            var lblPort = new Label { Text = Strings.FtpPort, Location = new Point(445, 28), AutoSize = true };
            numSmtpPort = new NumericUpDown { Location = new Point(500, 25), Width = 70, Minimum = 1, Maximum = 65535, Value = 587 };

            // Stack SSL and STARTTLS vertically so labels never overlap or clip at high DPI
            chkSmtpSsl = new CheckBox
            {
                Text = Strings.IsVi ? "SSL trực tiếp (Cổng 465)" : "Direct SSL (Port 465)",
                Location = new Point(205, 58),
                AutoSize = true
            };
            chkSmtpStartTls = new CheckBox
            {
                Text = Strings.IsVi ? "STARTTLS (Khuyến nghị - Cổng 587)" : "STARTTLS (Recommended - Port 587)",
                Location = new Point(205, 84),
                AutoSize = true,
                Checked = true
            };

            chkSmtpSsl.CheckedChanged += (s, e) =>
            {
                if (_isLoading) return;
                if (chkSmtpSsl.Checked)
                {
                    chkSmtpStartTls.Checked = false;
                    if (numSmtpPort.Value == 587 || numSmtpPort.Value == 25) numSmtpPort.Value = 465;
                }
            };
            chkSmtpStartTls.CheckedChanged += (s, e) =>
            {
                if (_isLoading) return;
                if (chkSmtpStartTls.Checked)
                {
                    chkSmtpSsl.Checked = false;
                    if (numSmtpPort.Value == 465 || numSmtpPort.Value == 25) numSmtpPort.Value = 587;
                }
            };

            var lblUser = new Label { Text = Strings.Username, Location = new Point(15, 120), AutoSize = true };
            txtSmtpUser = new TextBox { Location = new Point(205, 117), Width = 365 };

            var lblPass = new Label { Text = Strings.Password, Location = new Point(15, 155), AutoSize = true };
            txtSmtpPass = new TextBox { Location = new Point(205, 152), Width = 365, UseSystemPasswordChar = true };
            txtSmtpPass.TextChanged += (s, e) => { if (!_isLoading) _smtpPasswordModified = true; };

            var lblFrom = new Label { Text = Strings.IsVi ? "Email người gửi (From):" : "Sender Email (From):", Location = new Point(15, 190), AutoSize = true };
            txtSmtpFrom = new TextBox { Location = new Point(205, 187), Width = 365 };

            var lblDisplayName = new Label { Text = Strings.IsVi ? "Tên hiển thị người gửi:" : "Sender Display Name:", Location = new Point(15, 225), AutoSize = true };
            txtSmtpDisplayName = new TextBox { Location = new Point(205, 222), Width = 365, Text = new SmtpSettings().FromDisplayName };

            btnTestEmail = new Button { Text = Strings.SendTestEmail + "...", Location = new Point(205, 270), Size = new Size(180, 32) };
            btnTestEmail.Click += async (s, e) =>
            {
                if (!ValidateSmtp(out var validationErr))
                {
                    MessageBox.Show(this, validationErr, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (_pipeClient == null)
                {
                    MessageBox.Show(this,
                        Strings.IsVi ? "Không thể gửi thử vì chưa kết nối dịch vụ." : "Cannot test email because service client is unavailable.",
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                var recipient = PromptForEmail(this,
                    Strings.IsVi ? "Nhập địa chỉ email nhận báo cáo thử nghiệm:" : "Enter recipient email address for test message:",
                    Strings.IsVi ? "Gửi email kiểm tra hệ thống" : "Send Test Email",
                    txtSmtpFrom.Text);
                if (string.IsNullOrWhiteSpace(recipient)) return;

                btnTestEmail.Enabled = false;
                btnTestEmail.Text = Strings.IsVi ? "Đang gửi..." : "Sending...";
                try
                {
                    var testSettings = GetSmtpSettingsFromUi();
                    var req = new TestEmailRequest { Settings = testSettings, Recipient = recipient };
                    var resp = await _pipeClient.SendAsync(new IpcMessage
                    {
                        Action = IpcActions.SendTestEmail,
                        PayloadJson = Newtonsoft.Json.JsonConvert.SerializeObject(req)
                    });

                    if (IsDisposed || Disposing) return;

                    if (resp != null && resp.Success)
                    {
                        MessageBox.Show(this,
                            Strings.IsVi ? "Email thử nghiệm hệ thống đã được gửi thành công! Máy chủ SMTP sẵn sàng." : "Test email sent successfully! SMTP server is ready.",
                            Strings.IsVi ? "Thông báo thành công" : "Success",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show(this,
                            (Strings.IsVi ? "Gửi email thử nghiệm thất bại: " : "Failed to send test email: ") + (resp?.ErrorMessage ?? "Unknown error"),
                            Strings.IsVi ? "Lỗi kết nối SMTP" : "SMTP Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
                catch (Exception ex)
                {
                    if (IsDisposed || Disposing) return;
                    MessageBox.Show(this,
                        (Strings.IsVi ? "Lỗi: " : "Error: ") + ex.Message,
                        Strings.IsVi ? "Lỗi kết nối" : "Connection Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    if (!IsDisposed && !Disposing)
                    {
                        btnTestEmail.Enabled = true;
                        btnTestEmail.Text = Strings.SendTestEmail + "...";
                    }
                }
            };

            chkSmtpEnabled.CheckedChanged += (s, e) => grpSmtp.Enabled = chkSmtpEnabled.Checked;

            grpSmtp.Controls.AddRange(new Control[] {
                lblHost, txtSmtpHost, lblPort, numSmtpPort,
                chkSmtpSsl, chkSmtpStartTls,
                lblUser, txtSmtpUser, lblPass, txtSmtpPass,
                lblFrom, txtSmtpFrom, lblDisplayName, txtSmtpDisplayName,
                btnTestEmail
            });

            pageSmtp.Controls.AddRange(new Control[] { chkSmtpEnabled, grpSmtp });

            tabControl.TabPages.Add(pageGeneral);
            tabControl.TabPages.Add(pageSmtp);

            var pnlBottom = new Panel { Dock = DockStyle.Bottom, Height = 50 };
            var btnOk = new Button
            {
                Text = "💾 " + Strings.Save,
                Location = new Point(435, 10),
                Size = new Size(100, 30),
                BackColor = Color.FromArgb(0, 120, 215),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = _boldFont
            };
            var btnCancel = new Button
            {
                Text = Strings.Cancel,
                DialogResult = DialogResult.Cancel,
                Location = new Point(545, 10),
                Size = new Size(80, 30)
            };

            btnOk.Click += (s, e) =>
            {
                if (chkSmtpEnabled.Checked && !ValidateSmtp(out var err))
                {
                    MessageBox.Show(this, err, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                SaveData();
                DialogResult = DialogResult.OK;
                Close();
            };

            pnlBottom.Controls.Add(btnOk);
            pnlBottom.Controls.Add(btnCancel);

            Controls.Add(tabControl);
            Controls.Add(pnlBottom);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private static decimal ClampNumeric(int value, NumericUpDown control)
        {
            if (value < (int)control.Minimum) return control.Minimum;
            if (value > (int)control.Maximum) return control.Maximum;
            return value;
        }

        private void LoadData()
        {
            _isLoading = true;
            try
            {
                cboLanguage.SelectedIndex = !string.IsNullOrWhiteSpace(_settings.Language) &&
                                            _settings.Language.Trim().StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                numMaxConcurrent.Value = ClampNumeric(_settings.MaxConcurrentJobs, numMaxConcurrent);
                numKeepLogsDays.Value = ClampNumeric(_settings.KeepLogsDays, numKeepLogsDays);
                chkStartWithWindows.Checked = _settings.StartWithWindows;
                chkStartMinimized.Checked = _settings.StartMinimizedToTray;
                chkStartMinimized.Enabled = chkStartWithWindows.Checked;
                chkMinimizeOnClose.Checked = _settings.MinimizeToTrayOnClose;

                var smtp = _settings.Smtp ?? new SmtpSettings();
                chkSmtpEnabled.Checked = smtp.Enabled;
                grpSmtp.Enabled = smtp.Enabled;
                txtSmtpHost.Text = smtp.Host ?? string.Empty;
                numSmtpPort.Value = ClampNumeric(smtp.Port > 0 ? smtp.Port : 587, numSmtpPort);
                chkSmtpSsl.Checked = smtp.UseSsl;
                chkSmtpStartTls.Checked = !smtp.UseSsl && smtp.UseStartTls;
                txtSmtpUser.Text = smtp.Username ?? string.Empty;

                if (SecretProtector.TryUnprotect(smtp.PasswordProtected, out var plainSmtpPass, out _))
                {
                    txtSmtpPass.Text = plainSmtpPass;
                }
                else
                {
                    txtSmtpPass.Text = string.Empty;
                }
                _smtpPasswordModified = false;

                txtSmtpFrom.Text = smtp.FromAddress ?? string.Empty;
                txtSmtpDisplayName.Text = smtp.FromDisplayName ?? new SmtpSettings().FromDisplayName;
            }
            finally
            {
                _isLoading = false;
            }
        }

        private bool ValidateSmtp(out string errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(txtSmtpHost.Text))
            {
                errorMessage = Strings.IsVi ? "Vui lòng nhập địa chỉ máy chủ SMTP." : "Please enter the SMTP host address.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(txtSmtpFrom.Text))
            {
                errorMessage = Strings.IsVi ? "Vui lòng nhập địa chỉ email gửi (From)." : "Please enter the sender email address (From).";
                return false;
            }

            try
            {
                var _ = new MailAddress(txtSmtpFrom.Text.Trim());
            }
            catch
            {
                errorMessage = Strings.IsVi ? "Địa chỉ email gửi (From) không hợp lệ." : "Sender email address (From) is invalid.";
                return false;
            }

            if (chkSmtpSsl.Checked && chkSmtpStartTls.Checked)
            {
                errorMessage = Strings.IsVi ? "Chỉ được chọn một trong hai: SSL trực tiếp hoặc STARTTLS." : "Select either Direct SSL or STARTTLS, not both.";
                return false;
            }

            return true;
        }

        private SmtpSettings GetSmtpSettingsFromUi()
        {
            string passwordProtected = (!_smtpPasswordModified && !string.IsNullOrEmpty(_originalSmtpPasswordProtected))
                ? _originalSmtpPasswordProtected
                : SecretProtector.Protect(txtSmtpPass.Text);

            return new SmtpSettings
            {
                Enabled = chkSmtpEnabled.Checked,
                Host = txtSmtpHost.Text.Trim(),
                Port = (int)numSmtpPort.Value,
                UseSsl = chkSmtpSsl.Checked,
                UseStartTls = chkSmtpStartTls.Checked && !chkSmtpSsl.Checked,
                Username = txtSmtpUser.Text.Trim(),
                PasswordProtected = passwordProtected,
                FromAddress = txtSmtpFrom.Text.Trim(),
                FromDisplayName = txtSmtpDisplayName.Text.Trim()
            };
        }

        private void SaveData()
        {
            _settings.Language = cboLanguage.SelectedIndex == 1 ? "vi" : "en";
            _settings.MaxConcurrentJobs = (int)numMaxConcurrent.Value;
            _settings.KeepLogsDays = (int)numKeepLogsDays.Value;
            _settings.StartWithWindows = chkStartWithWindows.Checked;
            _settings.StartMinimizedToTray = chkStartMinimized.Checked;
            _settings.MinimizeToTrayOnClose = chkMinimizeOnClose.Checked;
            _settings.Smtp = GetSmtpSettingsFromUi();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _uiFont?.Dispose();
                _boldFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string PromptForEmail(IWin32Window owner, string prompt, string title, string defaultResponse)
        {
            using (var dlgFont = new Font("Segoe UI", 9F))
            using (var form = new Form
            {
                Text = title,
                Width = 420,
                Height = 160,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false,
                Font = dlgFont
            })
            {
                var lbl = new Label { Left = 20, Top = 15, Text = prompt, AutoSize = true };
                var txt = new TextBox { Left = 20, Top = 40, Width = 360, Text = defaultResponse ?? "" };
                var btnOk = new Button { Text = "OK", Left = 200, Top = 75, Width = 85, DialogResult = DialogResult.OK };
                var btnCancel = new Button { Text = Strings.Cancel, Left = 295, Top = 75, Width = 85, DialogResult = DialogResult.Cancel };
                form.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnCancel });
                form.AcceptButton = btnOk;
                form.CancelButton = btnCancel;
                return form.ShowDialog(owner) == DialogResult.OK ? txt.Text.Trim() : null;
            }
        }
    }
}

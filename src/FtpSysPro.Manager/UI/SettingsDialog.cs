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
        private Panel grpSmtp;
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
            _uiFont = new Font("Segoe UI", 9.5F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);

            Text = Strings.AppName + " - " + Strings.Settings;
            Size = new Size(660, 560);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = _uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;

            var tabControl = new TabControl { Dock = DockStyle.Fill };

            // General Tab
            var pageGeneral = new TabPage(Strings.TabGeneral) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardGeneral = UiTheme.CreateCard(18, 16, 600, 184);
            var lblGenTitle = UiTheme.CreateSectionTitle(Strings.IsVi ? "Cấu hình chung" : "General Preferences", 20, 14, _boldFont);
            var divGen = UiTheme.CreateDivider(20, 42, 560);

            var lblLang = UiTheme.CreateFieldLabel(Strings.IsVi ? "Ngôn ngữ giao diện:" : "User Interface Language:", 20, 58, _uiFont, 215);
            cboLanguage = new ComboBox
            {
                Location = new Point(242, 56),
                Width = 240,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            cboLanguage.Items.AddRange(new object[] { "English (Default)", "Tiếng Việt" });
            cboLanguage.SelectedIndex = 0;

            var lblConcurrent = UiTheme.CreateFieldLabel(Strings.IsVi ? "Giới hạn số Job chạy đồng thời:" : "Maximum concurrent jobs:", 20, 98, _uiFont, 215);
            numMaxConcurrent = new NumericUpDown
            {
                Location = new Point(242, 96),
                Width = 80,
                Minimum = 1,
                Maximum = 10,
                Value = 2
            };

            var lblKeepLogs = UiTheme.CreateFieldLabel(Strings.IsVi ? "Thời hạn lưu trữ nhật ký (ngày):" : "Keep logs duration (days):", 20, 138, _uiFont, 215);
            numKeepLogsDays = new NumericUpDown
            {
                Location = new Point(242, 136),
                Width = 80,
                Minimum = 1,
                Maximum = 365,
                Value = 30
            };

            cardGeneral.Controls.AddRange(new Control[] {
                lblGenTitle, divGen,
                lblLang, cboLanguage,
                lblConcurrent, numMaxConcurrent,
                lblKeepLogs, numKeepLogsDays
            });

            var cardStartup = UiTheme.CreateCard(18, 214, 600, 152);
            var lblStartupTitle = UiTheme.CreateSectionTitle(Strings.IsVi ? "Khởi động & Khay hệ thống" : "Startup & System Tray", 20, 14, _boldFont);
            var divStartup = UiTheme.CreateDivider(20, 42, 560);

            chkStartWithWindows = new CheckBox
            {
                Text = Strings.SettingStartWithWindows,
                Location = new Point(20, 54),
                AutoSize = true,
                Font = _boldFont,
                ForeColor = UiTheme.TextPrimary
            };

            chkStartMinimized = new CheckBox
            {
                Text = Strings.SettingStartMinimized,
                Location = new Point(42, 84),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            chkMinimizeOnClose = new CheckBox
            {
                Text = Strings.SettingMinimizeOnClose,
                Location = new Point(20, 114),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            chkStartWithWindows.CheckedChanged += (s, e) =>
            {
                chkStartMinimized.Enabled = chkStartWithWindows.Checked;
            };

            cardStartup.Controls.AddRange(new Control[] {
                lblStartupTitle, divStartup,
                chkStartWithWindows, chkStartMinimized, chkMinimizeOnClose
            });

            pageGeneral.Controls.AddRange(new Control[] { cardGeneral, cardStartup });

            // SMTP Tab
            var pageSmtp = new TabPage(Strings.IsVi ? "Máy chủ Email (SMTP)" : "Email Server (SMTP)") { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardSmtp = UiTheme.CreateCard(18, 16, 600, 396);

            chkSmtpEnabled = new CheckBox
            {
                Text = Strings.IsVi ? "Kích hoạt dịch vụ thông báo & cảnh báo qua Email" : "Enable email notifications & alerts",
                Location = new Point(20, 13),
                AutoSize = true,
                Font = _boldFont,
                ForeColor = UiTheme.TextPrimary
            };
            var divSmtp = UiTheme.CreateDivider(20, 44, 560);

            grpSmtp = new Panel
            {
                Location = new Point(1, 46),
                Size = new Size(598, 348),
                BackColor = UiTheme.CardBack
            };

            var lblHost = UiTheme.CreateFieldLabel(Strings.IsVi ? "Máy chủ SMTP:" : "SMTP Host:", 19, 18, _uiFont, 175);
            txtSmtpHost = new TextBox { Location = new Point(200, 16), Width = 250 };
            var lblPort = UiTheme.CreateFieldLabel(Strings.FtpPort, 460, 18, _uiFont, 40);
            numSmtpPort = new NumericUpDown { Location = new Point(504, 16), Width = 74, Minimum = 1, Maximum = 65535, Value = 587 };

            // Stack SSL and STARTTLS vertically so labels never overlap or clip at high DPI
            chkSmtpSsl = new CheckBox
            {
                Text = Strings.IsVi ? "SSL trực tiếp (Cổng 465)" : "Direct SSL (Port 465)",
                Location = new Point(200, 52),
                AutoSize = true,
                ForeColor = UiTheme.TextPrimary
            };
            chkSmtpStartTls = new CheckBox
            {
                Text = Strings.IsVi ? "STARTTLS (Khuyến nghị - Cổng 587)" : "STARTTLS (Recommended - Port 587)",
                Location = new Point(200, 78),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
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

            var divSmtpAuth = UiTheme.CreateDivider(19, 112, 560);

            var lblUser = UiTheme.CreateFieldLabel(Strings.Username, 19, 128, _uiFont, 175);
            txtSmtpUser = new TextBox { Location = new Point(200, 126), Width = 378 };

            var lblPass = UiTheme.CreateFieldLabel(Strings.Password, 19, 166, _uiFont, 175);
            txtSmtpPass = new TextBox { Location = new Point(200, 164), Width = 378, UseSystemPasswordChar = true };
            txtSmtpPass.TextChanged += (s, e) => { if (!_isLoading) _smtpPasswordModified = true; };

            var lblFrom = UiTheme.CreateFieldLabel(Strings.IsVi ? "Email người gửi (From):" : "Sender Email (From):", 19, 204, _uiFont, 175);
            txtSmtpFrom = new TextBox { Location = new Point(200, 202), Width = 378 };

            var lblDisplayName = UiTheme.CreateFieldLabel(Strings.IsVi ? "Tên hiển thị người gửi:" : "Sender Display Name:", 19, 242, _uiFont, 175);
            txtSmtpDisplayName = new TextBox { Location = new Point(200, 240), Width = 378, Text = new SmtpSettings().FromDisplayName };

            btnTestEmail = new Button { Text = Strings.SendTestEmail + "...", Location = new Point(200, 288), Size = new Size(185, 32) };
            UiTheme.StyleAccentOutlineButton(btnTestEmail, _boldFont);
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
                    }, timeoutMs: 35000);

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
                chkSmtpSsl, chkSmtpStartTls, divSmtpAuth,
                lblUser, txtSmtpUser, lblPass, txtSmtpPass,
                lblFrom, txtSmtpFrom, lblDisplayName, txtSmtpDisplayName,
                btnTestEmail
            });

            cardSmtp.Controls.AddRange(new Control[] { chkSmtpEnabled, divSmtp, grpSmtp });
            pageSmtp.Controls.Add(cardSmtp);

            tabControl.TabPages.Add(pageGeneral);
            tabControl.TabPages.Add(pageSmtp);

            var pnlBottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = UiTheme.HeaderBack };
            pnlBottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, pnlBottom.Width, 0);
                }
            };
            var btnOk = new Button
            {
                Text = Strings.Save,
                Location = new Point(422, 12),
                Size = new Size(112, 32)
            };
            UiTheme.StylePrimaryButton(btnOk, _boldFont);
            var btnCancel = new Button
            {
                Text = Strings.Cancel,
                DialogResult = DialogResult.Cancel,
                Location = new Point(542, 12),
                Size = new Size(88, 32)
            };
            UiTheme.StyleSecondaryButton(btnCancel, _uiFont);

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

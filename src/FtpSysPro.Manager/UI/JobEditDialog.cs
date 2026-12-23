using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Destinations;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class JobEditDialog : Form
    {
        private readonly BackupJob _job;
        private readonly bool _isNew;

        private TabControl tabControl;
        private TextBox txtName;
        private TextBox txtDescription;
        private CheckBox chkEnabled;
        private RadioButton rbModeIncremental;
        private RadioButton rbModeFull;

        // Stepper Navigation
        private Panel pnlStepHeader;
        private Button[] _stepButtons;
        private Label lblStepCounter;
        private Button btnBack;
        private Button btnNext;
        private Button btnSave;
        private Button btnCancel;

        private static string[] GetStepNames() => new[]
        {
            Strings.TabGeneral,
            Strings.TabSources,
            Strings.TabDestination,
            Strings.TabOptions,
            Strings.TabSchedule,
            Strings.TabRetention,
            Strings.TabNotification
        };

        private static string[] GetStepDescriptions() => new[]
        {
            Strings.StepTitle1,
            Strings.StepTitle2,
            Strings.StepTitle3,
            Strings.StepTitle4,
            Strings.StepTitle5,
            Strings.StepTitle6,
            Strings.StepTitle7
        };

        // Sources
        private ListView lvSources;
        private TextBox txtExcludePatterns;
        private Label lblSourceSummary;
        private System.Threading.CancellationTokenSource _sourceScanCts;
        private Timer _debounceTimer;
        private long _lastCalculatedSize = 0;
        private int _lastCalculatedFiles = 0;
        private bool _sourceScanCompleted;
        private bool _isLoading;

        // Track original protected credentials so DPAPI failures / unedited fields never wipe passwords
        private readonly string _origUncPassProtected;
        private readonly string _origFtpPassProtected;
        private readonly string _origSftpPassProtected;
        private readonly string _origSftpKeyPassProtected;
        private readonly string _origZipPassProtected;
        private bool _uncPassModified;
        private bool _ftpPassModified;
        private bool _sftpPassModified;
        private bool _sftpKeyPassModified;
        private bool _zipPassModified;

        // Cached fonts to avoid GDI handle leaks on step switching
        private Font _uiFont;
        private Font _stepBoldFont;
        private Font _stepRegularFont;
        private Font _finishBoldFont;

        // Destination
        private ComboBox cboDestType;
        private Panel pnlLocal;
        private Panel pnlFtp;
        private Panel pnlSftp;

        private TextBox txtLocalPath;
        private TextBox txtUncUser;
        private TextBox txtUncPass;

        private TextBox txtFtpHost;
        private NumericUpDown numFtpPort;
        private TextBox txtFtpUser;
        private TextBox txtFtpPass;
        private TextBox txtFtpRemotePath;
        private ComboBox cboFtpEncryption;
        private CheckBox chkFtpPassive;
        private Button btnTestFtp;
        private Label lblFtpTestStatus;
        private System.Threading.CancellationTokenSource _ftpTestCts;

        private TextBox txtSftpHost;
        private NumericUpDown numSftpPort;
        private TextBox txtSftpUser;
        private TextBox txtSftpPass;
        private TextBox txtSftpKeyPath;
        private TextBox txtSftpKeyPass;
        private TextBox txtSftpRemotePath;

        // Compression
        private CheckBox chkCompressionEnabled;
        private Panel grpZip;
        private ComboBox cboCompressionLevel;
        private CheckBox chkEncryptZip;
        private TextBox txtZipPassword;

        // Integrity & Reliability
        private CheckBox chkEnableVss;
        private CheckBox chkCheckDiskSpace;
        private CheckBox chkVerifyChecksum;
        private NumericUpDown numNetworkRetry;

        // Schedules
        private ListView lvSchedules;

        // Retention
        private Panel pnlRetentionModeBanner;
        private Label lblRetentionModeTitle;
        private Panel grpRetention;
        private RadioButton rbKeepFullCount;
        private NumericUpDown numKeepFullCount;
        private Label lblKeepFullCountSuffix;
        private RadioButton rbKeepDays;
        private NumericUpDown numKeepDays;
        private Label lblKeepDaysSuffix;
        private RadioButton rbKeepAll;
        private Panel grpAutoFull;
        private Label lblAutoFullAfterIncr;
        private NumericUpDown numFullEveryNIncr;
        private Label lblFullEveryNIncrSuffix;
        private Label lblAutoFullHint;

        // Notification
        private CheckBox chkNotificationEnabled;
        private ComboBox cboNotificationCondition;
        private TextBox txtNotificationRecipients;
        private TextBox txtNotificationSubject;

        public BackupJob ResultJob => _job;

        public JobEditDialog(BackupJob job, bool isNew = false)
        {
            if (job == null)
            {
                _job = new BackupJob();
            }
            else if (isNew)
            {
                _job = job.DeepCopyForEdit();
            }
            else
            {
                // Preserve LastRunUtc, LastStatus, LastMessage, NextRunUtc, SourceSizeBytes when editing an existing job
                _job = job.DeepCopyForEdit();
            }

            _isNew = isNew;
            _lastCalculatedSize = _job.SourceSizeBytes;
            _lastCalculatedFiles = _job.SourceFileCount;

            _origUncPassProtected = _job.Destination?.UncPasswordProtected ?? string.Empty;
            _origFtpPassProtected = _job.Destination?.FtpPasswordProtected ?? string.Empty;
            _origSftpPassProtected = _job.Destination?.SftpPasswordProtected ?? string.Empty;
            _origSftpKeyPassProtected = _job.Destination?.SftpPrivateKeyPassphraseProtected ?? string.Empty;
            _origZipPassProtected = _job.Compression?.PasswordProtected ?? string.Empty;

            InitializeComponents();
            LoadData();
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9.5F);
            _stepBoldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _stepRegularFont = new Font("Segoe UI", 8.5F, FontStyle.Regular);
            _finishBoldFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);

            Text = _isNew ? (Strings.AppName + " - " + Strings.Add) : (Strings.AppName + " - " + Strings.Edit);
            Size = new Size(760, 610);
            MinimumSize = new Size(760, 610);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = _uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;

            // Stepper top banner
            pnlStepHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 48,
                BackColor = UiTheme.HeaderBack,
                Padding = new Padding(10, 6, 10, 6)
            };
            pnlStepHeader.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, pnlStepHeader.Height - 1, pnlStepHeader.Width, pnlStepHeader.Height - 1);
                }
            };

            var stepNames = GetStepNames();
            var tblSteps = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 7,
                RowCount = 1,
                Margin = new Padding(0),
                BackColor = UiTheme.HeaderBack
            };
            for (int i = 0; i < 7; i++)
            {
                tblSteps.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 7f));
            }

            _stepButtons = new Button[7];
            for (int i = 0; i < 7; i++)
            {
                int stepIdx = i;
                _stepButtons[i] = new Button
                {
                    Text = stepNames[i],
                    Dock = DockStyle.Fill,
                    FlatStyle = FlatStyle.Flat,
                    Cursor = Cursors.Hand,
                    Margin = new Padding(2, 1, 2, 1)
                };
                _stepButtons[i].FlatAppearance.BorderSize = 1;
                _stepButtons[i].FlatAppearance.BorderColor = UiTheme.CardBorder;
                _stepButtons[i].Click += (s, e) => GoToStep(stepIdx);
                tblSteps.Controls.Add(_stepButtons[i], i, 0);
            }
            pnlStepHeader.Controls.Add(tblSteps);

            // TabControl (tab headers hidden, controlled via Stepper)
            tabControl = new TabControl
            {
                Dock = DockStyle.Fill,
                Appearance = TabAppearance.Buttons,
                ItemSize = new Size(0, 1),
                SizeMode = TabSizeMode.Fixed
            };

            tabControl.TabPages.Add(CreateGeneralTab());
            tabControl.TabPages.Add(CreateSourcesTab());
            tabControl.TabPages.Add(CreateDestinationTab());
            tabControl.TabPages.Add(CreateOptionsTab());
            tabControl.TabPages.Add(CreateScheduleTab());
            tabControl.TabPages.Add(CreateRetentionTab());
            tabControl.TabPages.Add(CreateNotificationTab());

            // Bottom navigation panel
            var pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 58,
                BackColor = UiTheme.HeaderBack,
                Padding = new Padding(20, 0, 20, 0)
            };
            pnlBottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, pnlBottom.Width, 0);
                }
            };

            lblStepCounter = new Label
            {
                Text = Strings.StepIndicator(0, 7) + ": " + GetStepDescriptions()[0],
                Location = new Point(20, 19),
                AutoSize = true,
                Font = _stepBoldFont,
                ForeColor = UiTheme.TextPrimary
            };

            var pnlActionButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 12, 8, 0),
                BackColor = UiTheme.HeaderBack
            };

            btnBack = new Button
            {
                Text = Strings.Back,
                Size = new Size(96, 34),
                Enabled = false,
                Margin = new Padding(0, 0, 8, 0)
            };
            UiTheme.StyleSecondaryButton(btnBack, _uiFont);
            btnBack.Click += (s, e) =>
            {
                if (tabControl.SelectedIndex > 0)
                    GoToStep(tabControl.SelectedIndex - 1);
            };

            btnNext = new Button
            {
                Text = Strings.Next,
                Size = new Size(108, 34),
                Margin = new Padding(0, 0, 8, 0)
            };
            UiTheme.StylePrimaryButton(btnNext, _stepBoldFont);
            btnNext.Click += (s, e) =>
            {
                int current = tabControl.SelectedIndex;
                if (ValidateCurrentStep(current, true))
                {
                    if (current < tabControl.TabPages.Count - 1)
                        GoToStep(current + 1);
                }
            };

            btnSave = new Button
            {
                Text = Strings.Save,
                Size = new Size(104, 34),
                Margin = new Padding(0, 0, 8, 0)
            };
            UiTheme.StyleAccentOutlineButton(btnSave, _stepBoldFont);
            btnSave.Click += (s, e) =>
            {
                if (SaveData())
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };

            btnCancel = new Button
            {
                Text = Strings.Cancel,
                DialogResult = DialogResult.Cancel,
                Size = new Size(88, 34),
                Margin = new Padding(0)
            };
            UiTheme.StyleSecondaryButton(btnCancel, _uiFont);

            pnlActionButtons.Controls.Add(btnBack);
            pnlActionButtons.Controls.Add(btnNext);
            pnlActionButtons.Controls.Add(btnSave);
            pnlActionButtons.Controls.Add(btnCancel);

            pnlBottom.Controls.Add(lblStepCounter);
            pnlBottom.Controls.Add(pnlActionButtons);

            Controls.Add(tabControl);
            Controls.Add(pnlStepHeader);
            Controls.Add(pnlBottom);

            CancelButton = btnCancel;
            UpdateStepUI();
        }

        private bool ValidateCurrentStep(int stepIndex, bool showWarning = true)
        {
            if (stepIndex == 0)
            {
                if (string.IsNullOrWhiteSpace(txtName.Text))
                {
                    if (showWarning)
                    {
                        MessageBox.Show(this,
                            Strings.IsVi ? "Vui lòng nhập tên Job sao lưu." : "Please enter a backup job name.",
                            Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        txtName.Focus();
                    }
                    return false;
                }
            }
            else if (stepIndex == 1)
            {
                if (lvSources.Items.Count == 0)
                {
                    if (showWarning)
                    {
                        MessageBox.Show(this,
                            Strings.IsVi ? "Vui lòng chọn ít nhất một thư mục hoặc ổ đĩa nguồn cần sao lưu." : "Please select at least one source folder or drive to back up.",
                            Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return false;
                }
            }
            else if (stepIndex == 2)
            {
                if (cboDestType.SelectedIndex == 0)
                {
                    if (string.IsNullOrWhiteSpace(txtLocalPath.Text))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập hoặc chọn đường dẫn kho lưu trữ đích." : "Please specify or browse to a destination repository path.",
                                Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtLocalPath.Focus();
                        }
                        return false;
                    }

                    // Validate canonical local/UNC destination path and prevent relative paths or self-backup recursion
                    var rawDest = NormalizeLocalOrDrivePath(txtLocalPath.Text);
                    if (!Path.IsPathFullyQualified(rawDest))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi
                                    ? "Đường dẫn kho lưu trữ đích phải là đường dẫn đầy đủ (vd: D:\\Backups hoặc \\\\server\\share)."
                                    : "Destination path must be a fully qualified path (e.g., D:\\Backups or \\\\server\\share).",
                                Strings.IsVi ? "Đường dẫn không hợp lệ" : "Invalid Path",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtLocalPath.Focus();
                        }
                        return false;
                    }
                    string canonicalDest;
                    try
                    {
                        canonicalDest = Path.GetFullPath(rawDest);
                    }
                    catch (Exception ex)
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                (Strings.IsVi ? "Đường dẫn kho lưu trữ đích không hợp lệ: " : "Destination path is invalid: ") + ex.Message,
                                Strings.IsVi ? "Đường dẫn không hợp lệ" : "Invalid Path",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtLocalPath.Focus();
                        }
                        return false;
                    }

                    foreach (ListViewItem srcItem in lvSources.Items)
                    {
                        try
                        {
                            var canonicalSrc = Path.GetFullPath(NormalizeLocalOrDrivePath(srcItem.Text));
                            var srcWithSep = EnsureTrailingSeparator(canonicalSrc);
                            var destWithSep = EnsureTrailingSeparator(canonicalDest);

                            if (string.Equals(canonicalDest.TrimEnd('\\'), canonicalSrc.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                                destWithSep.StartsWith(srcWithSep, StringComparison.OrdinalIgnoreCase))
                            {
                                if (showWarning)
                                {
                                    MessageBox.Show(this,
                                        Strings.IsVi
                                            ? $"NGUY HIỂM: Thư mục đích '{canonicalDest}' trùng hoặc nằm bên trong thư mục nguồn '{canonicalSrc}'.\n\nCấu hình này sẽ gây sao lưu đệ quy vô hạn và làm đầy ổ đĩa. Vui lòng chọn thư mục đích khác!"
                                            : $"DANGEROUS: Destination path '{canonicalDest}' equals or is inside source directory '{canonicalSrc}'.\n\nThis would cause infinite recursive backups until the disk is full. Please choose a different destination!",
                                        Strings.IsVi ? "Cảnh báo đệ quy sao lưu" : "Recursive Backup Blocked",
                                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                                    txtLocalPath.Focus();
                                }
                                return false;
                            }
                        }
                        catch { }
                    }
                }
                else if (cboDestType.SelectedIndex == 1)
                {
                    if (string.IsNullOrWhiteSpace(txtFtpHost.Text))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập địa chỉ máy chủ FTP." : "Please enter the FTP server host.",
                                Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtFtpHost.Focus();
                        }
                        return false;
                    }
                }
                else if (cboDestType.SelectedIndex == 2)
                {
                    if (string.IsNullOrWhiteSpace(txtSftpHost.Text))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập địa chỉ máy chủ SFTP." : "Please enter the SFTP server host.",
                                Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtSftpHost.Focus();
                        }
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(txtSftpUser.Text))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập tên đăng nhập SFTP." : "Please enter the SFTP username.",
                                Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtSftpUser.Focus();
                        }
                        return false;
                    }

                    bool hasPassword = !string.IsNullOrEmpty(txtSftpPass.Text) || (!_sftpPassModified && !string.IsNullOrEmpty(_origSftpPassProtected));
                    bool hasKey = !string.IsNullOrWhiteSpace(txtSftpKeyPath.Text);
                    if (!hasPassword && !hasKey)
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập mật khẩu hoặc chọn tệp Private Key cho SFTP." : "Please specify either a password or a Private Key file for SFTP.",
                                Strings.IsVi ? "Thiếu thông tin xác thực" : "Missing Credentials",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtSftpPass.Focus();
                        }
                        return false;
                    }

                    if (hasKey && !File.Exists(txtSftpKeyPath.Text.Trim()))
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Tệp SFTP Private Key không tồn tại: " + txtSftpKeyPath.Text.Trim() : "SFTP Private Key file does not exist: " + txtSftpKeyPath.Text.Trim(),
                                Strings.IsVi ? "Tệp không tồn tại" : "File Not Found",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtSftpKeyPath.Focus();
                        }
                        return false;
                    }
                }
            }
            else if (stepIndex == 3)
            {
                if (chkCompressionEnabled.Checked && chkEncryptZip.Checked)
                {
                    bool hasZipPass = !string.IsNullOrEmpty(txtZipPassword.Text) || (!_zipPassModified && !string.IsNullOrEmpty(_origZipPassProtected));
                    if (!hasZipPass)
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập mật khẩu mã hóa AES-256 cho tệp nén ZIP." : "Please enter an AES-256 encryption password for the ZIP archive.",
                                Strings.IsVi ? "Thiếu mật khẩu mã hóa" : "Missing Encryption Password",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtZipPassword.Focus();
                        }
                        return false;
                    }
                }
            }
            else if (stepIndex == 6)
            {
                if (chkNotificationEnabled.Checked)
                {
                    var recipients = txtNotificationRecipients.Text
                        .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(r => r.Trim())
                        .Where(r => !string.IsNullOrEmpty(r))
                        .ToList();

                    if (recipients.Count == 0)
                    {
                        if (showWarning)
                        {
                            MessageBox.Show(this,
                                Strings.IsVi ? "Vui lòng nhập ít nhất một địa chỉ email người nhận khi bật cảnh báo Email." : "Please enter at least one recipient email address when Email Alerts are enabled.",
                                Strings.IsVi ? "Thiếu người nhận" : "Missing Recipients",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            txtNotificationRecipients.Focus();
                        }
                        return false;
                    }

                    foreach (var email in recipients)
                    {
                        try
                        {
                            var _ = new System.Net.Mail.MailAddress(email);
                        }
                        catch
                        {
                            if (showWarning)
                            {
                                MessageBox.Show(this,
                                    (Strings.IsVi ? "Địa chỉ email không hợp lệ: " : "Invalid email address: ") + email,
                                    Strings.IsVi ? "Email không hợp lệ" : "Invalid Email",
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                txtNotificationRecipients.Focus();
                            }
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        private static string NormalizeLocalOrDrivePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            var trimmed = path.Trim();
            if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                return trimmed + "\\";
            return trimmed;
        }

        private static string EnsureTrailingSeparator(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            return path.EndsWith("\\", StringComparison.Ordinal) ? path : path + "\\";
        }

        private void GoToStep(int targetIndex)
        {
            if (targetIndex < 0 || targetIndex >= tabControl.TabPages.Count) return;

            int current = tabControl.SelectedIndex;
            if (targetIndex > current)
            {
                for (int i = current; i < targetIndex; i++)
                {
                    if (!ValidateCurrentStep(i, true))
                    {
                        tabControl.SelectedIndex = i;
                        UpdateStepUI();
                        return;
                    }
                }
            }

            tabControl.SelectedIndex = targetIndex;
            UpdateStepUI();
        }

        private void UpdateStepUI()
        {
            int current = tabControl.SelectedIndex;
            if (_stepButtons != null)
            {
                for (int i = 0; i < _stepButtons.Length; i++)
                {
                    if (i == current)
                    {
                        _stepButtons[i].BackColor = UiTheme.AccentBlue;
                        _stepButtons[i].ForeColor = Color.White;
                        _stepButtons[i].Font = _stepBoldFont;
                        _stepButtons[i].FlatAppearance.BorderColor = UiTheme.AccentBlue;
                    }
                    else if (i < current)
                    {
                        _stepButtons[i].BackColor = UiTheme.SuccessSoft;
                        _stepButtons[i].ForeColor = UiTheme.SuccessGreen;
                        _stepButtons[i].Font = _stepRegularFont;
                        _stepButtons[i].FlatAppearance.BorderColor = UiTheme.SuccessBorder;
                    }
                    else
                    {
                        _stepButtons[i].BackColor = UiTheme.CanvasBack;
                        _stepButtons[i].ForeColor = UiTheme.TextMuted;
                        _stepButtons[i].Font = _stepRegularFont;
                        _stepButtons[i].FlatAppearance.BorderColor = UiTheme.CardBorder;
                    }
                }
            }

            var descriptions = GetStepDescriptions();
            if (lblStepCounter != null && current >= 0 && current < descriptions.Length)
            {
                lblStepCounter.Text = Strings.StepIndicator(current, descriptions.Length) + ": " + descriptions[current];
            }

            bool isLastStep = (current == tabControl.TabPages.Count - 1);

            if (btnBack != null)
            {
                btnBack.Enabled = (current > 0);
            }

            if (btnNext != null)
            {
                btnNext.Visible = !isLastStep;
                btnNext.Text = Strings.Next;
            }

            if (btnSave != null)
            {
                if (isLastStep)
                {
                    btnSave.Text = "✓ " + Strings.Finish;
                    btnSave.Size = new Size(132, 34);
                    btnSave.BackColor = UiTheme.SuccessGreen;
                    btnSave.ForeColor = Color.White;
                    btnSave.Font = _finishBoldFont;
                    btnSave.FlatAppearance.BorderSize = 0;
                    btnSave.FlatAppearance.MouseOverBackColor = Color.FromArgb(18, 112, 48);
                }
                else
                {
                    btnSave.Text = Strings.Save;
                    btnSave.Size = new Size(104, 34);
                    UiTheme.StyleAccentOutlineButton(btnSave, _stepBoldFont);
                }
            }

            AcceptButton = isLastStep ? btnSave : btnNext;
            UpdateRetentionUI();
        }

        private TabPage CreateGeneralTab()
        {
            var page = new TabPage(Strings.TabGeneral) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardInfo = UiTheme.CreateCard(20, 16, 696, 198);
            var lblInfoTitle = UiTheme.CreateSectionTitle(Strings.IsVi ? "Thông tin chung" : "General Information", 20, 14, _stepBoldFont);
            var divInfo = UiTheme.CreateDivider(20, 42, 656);

            var lblName = UiTheme.CreateFieldLabel(Strings.JobName, 20, 58, _uiFont, 150);
            txtName = new TextBox { Location = new Point(178, 56), Width = 498 };

            var lblDesc = UiTheme.CreateFieldLabel(Strings.JobDescription, 20, 96, _uiFont, 150);
            txtDescription = new TextBox { Location = new Point(178, 94), Width = 498, Height = 62, Multiline = true, ScrollBars = ScrollBars.Vertical };

            chkEnabled = new CheckBox
            {
                Text = Strings.JobEnabled,
                Location = new Point(178, 166),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            cardInfo.Controls.AddRange(new Control[] { lblInfoTitle, divInfo, lblName, txtName, lblDesc, txtDescription, chkEnabled });

            var cardMode = UiTheme.CreateCard(20, 228, 696, 120);
            var lblModeTitle = UiTheme.CreateSectionTitle(Strings.BackupMode, 20, 14, _stepBoldFont);
            var divMode = UiTheme.CreateDivider(20, 42, 656);

            rbModeIncremental = new RadioButton
            {
                Text = Strings.ModeIncremental,
                Location = new Point(20, 54),
                AutoSize = true,
                Checked = true,
                Font = _uiFont,
                ForeColor = UiTheme.TextPrimary
            };

            rbModeFull = new RadioButton
            {
                Text = Strings.ModeFull,
                Location = new Point(20, 84),
                AutoSize = true,
                Font = _uiFont,
                ForeColor = UiTheme.TextPrimary
            };

            rbModeIncremental.CheckedChanged += (s, e) => { if (rbModeIncremental.Checked) UpdateRetentionUI(); };
            rbModeFull.CheckedChanged += (s, e) => { if (rbModeFull.Checked) UpdateRetentionUI(); };

            cardMode.Controls.AddRange(new Control[] { lblModeTitle, divMode, rbModeIncremental, rbModeFull });

            page.Controls.AddRange(new Control[] { cardInfo, cardMode });
            return page;
        }

        private TabPage CreateSourcesTab()
        {
            var page = new TabPage(Strings.TabSources) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var card = UiTheme.CreateCard(20, 16, 696, 366);

            var lblSources = UiTheme.CreateSectionTitle(
                Strings.IsVi
                    ? "Danh sách dữ liệu nguồn cần sao lưu (Thư mục, Ổ đĩa hoặc Mạng UNC)"
                    : "Backup sources to protect (Directories, Drives, or UNC Network Shares)",
                20, 14, _stepBoldFont);

            lvSources = new ListView
            {
                Location = new Point(20, 44),
                Size = new Size(498, 202),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle,
                HeaderStyle = ColumnHeaderStyle.Nonclickable
            };
            lvSources.Columns.Add(Strings.IsVi ? "Đường dẫn nguồn" : "Source Path", 356);
            lvSources.Columns.Add(Strings.IsVi ? "Dung lượng" : "Size", 136);

            var btnAddFolder = new Button { Text = "+ " + (Strings.IsVi ? "Thêm thư mục..." : "Add Folder..."), Location = new Point(530, 44), Size = new Size(146, 32) };
            var btnAddDrive = new Button { Text = "+ " + (Strings.IsVi ? "Thêm ổ đĩa..." : "Add Drive..."), Location = new Point(530, 84), Size = new Size(146, 32) };
            var btnAddPath = new Button { Text = Strings.IsVi ? "Nhập đường dẫn..." : "Enter Path...", Location = new Point(530, 124), Size = new Size(146, 32) };
            var btnRemove = new Button { Text = Strings.IsVi ? "Xóa mục chọn" : "Remove Selected", Location = new Point(530, 164), Size = new Size(146, 32) };
            var btnClear = new Button { Text = Strings.IsVi ? "Xóa tất cả" : "Clear All", Location = new Point(530, 204), Size = new Size(146, 32) };

            UiTheme.StyleAccentOutlineButton(btnAddFolder, _uiFont);
            UiTheme.StyleSecondaryButton(btnAddDrive, _uiFont);
            UiTheme.StyleSecondaryButton(btnAddPath, _uiFont);
            UiTheme.StyleSecondaryButton(btnRemove, _uiFont);
            UiTheme.StyleSecondaryButton(btnClear, _uiFont);

            lblSourceSummary = new Label
            {
                Text = Strings.TotalSourceSize + $" 0 B (0 {Strings.FilesUnit})",
                Location = new Point(20, 256),
                AutoSize = true,
                Font = _stepBoldFont,
                ForeColor = UiTheme.AccentBlue
            };

            btnAddFolder.Click += (s, e) =>
            {
                var folder = FolderBrowserEx.SelectFolder(this, null, Strings.IsVi ? "Chọn thư mục nguồn cần sao lưu" : "Select source folder to back up");
                if (!string.IsNullOrEmpty(folder))
                {
                    AddSourceItem(folder);
                    UpdateSourceSummary();
                }
            };

            btnAddDrive.Click += async (s, e) =>
            {
                btnAddDrive.Enabled = false;
                Cursor = Cursors.WaitCursor;
                try
                {
                    string freeUnit = Strings.IsVi ? "trống" : "free";
                    var driveItems = await Task.Run(() =>
                    {
                        var list = new List<(string Label, string Path)>();
                        try
                        {
                            foreach (var d in DriveInfo.GetDrives())
                            {
                                try
                                {
                                    if (!d.IsReady) continue;
                                    string vol = "";
                                    try { vol = d.VolumeLabel; } catch { }
                                    string lbl = !string.IsNullOrEmpty(vol)
                                        ? $"{d.Name} ({vol}) - {FormatBytes(d.AvailableFreeSpace)} {freeUnit}"
                                        : $"{d.Name} [{d.DriveType}] - {FormatBytes(d.AvailableFreeSpace)} {freeUnit}";
                                    list.Add((lbl, d.RootDirectory.FullName));
                                }
                                catch { }
                            }
                        }
                        catch { }
                        return list;
                    });

                    if (IsDisposed || Disposing) return;

                    if (driveItems.Count > 0)
                    {
                        var driveMenu = new ContextMenuStrip();
                        driveMenu.Closed += (ms, me) => BeginInvoke(new Action(() => driveMenu.Dispose()));
                        foreach (var di in driveItems)
                        {
                            string drivePath = di.Path;
                            driveMenu.Items.Add(new ToolStripMenuItem(di.Label, null, (s2, e2) =>
                            {
                                AddSourceItem(drivePath);
                                UpdateSourceSummary();
                            }));
                        }
                        driveMenu.Show(btnAddDrive, new Point(0, btnAddDrive.Height));
                    }
                    else
                    {
                        MessageBox.Show(this,
                            Strings.IsVi ? "Không tìm thấy ổ đĩa cục bộ sẵn sàng." : "No ready local drives found.",
                            Strings.IsVi ? "Thông báo" : "Notice",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing)
                    {
                        MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    if (!IsDisposed && !Disposing)
                    {
                        btnAddDrive.Enabled = true;
                        Cursor = Cursors.Default;
                    }
                }
            };

            btnAddPath.Click += (s, e) =>
            {
                using (var prompt = new Form
                {
                    Text = Strings.IsVi ? "Nhập đường dẫn dữ liệu nguồn sao lưu" : "Enter Backup Source Path",
                    Size = new Size(520, 175),
                    StartPosition = FormStartPosition.CenterParent,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
                    Font = _uiFont
                })
                {
                    var lbl = new Label
                    {
                        Text = Strings.IsVi
                            ? "Nhập đường dẫn ổ đĩa (vd: D:\\, E:\\), thư mục hoặc đường dẫn mạng UNC (\\\\server\\share):"
                            : "Enter drive path (e.g. D:\\, E:\\), folder, or UNC network share (\\\\server\\share):",
                        Location = new Point(15, 15),
                        AutoSize = true
                    };
                    var txt = new TextBox { Location = new Point(15, 42), Width = 475 };
                    var btnOk = new Button { Text = Strings.IsVi ? "Thêm" : "Add", DialogResult = DialogResult.OK, Location = new Point(305, 85), Size = new Size(85, 30) };
                    var btnPromptCancel = new Button { Text = Strings.Cancel, DialogResult = DialogResult.Cancel, Location = new Point(400, 85), Size = new Size(85, 30) };
                    prompt.Controls.AddRange(new Control[] { lbl, txt, btnOk, btnPromptCancel });
                    prompt.AcceptButton = btnOk;
                    prompt.CancelButton = btnPromptCancel;

                    if (prompt.ShowDialog(this) == DialogResult.OK)
                    {
                        var path = txt.Text.Trim();
                        if (!string.IsNullOrEmpty(path))
                        {
                            AddSourceItem(path);
                            UpdateSourceSummary();
                        }
                    }
                }
            };

            btnRemove.Click += (s, e) =>
            {
                if (lvSources.SelectedItems.Count > 0)
                {
                    lvSources.Items.Remove(lvSources.SelectedItems[0]);
                    UpdateSourceSummary();
                }
            };

            btnClear.Click += (s, e) =>
            {
                if (lvSources.Items.Count > 0)
                {
                    if (MessageBox.Show(this,
                        Strings.IsVi ? "Bạn có chắc chắn muốn xóa toàn bộ danh sách nguồn sao lưu không?" : "Are you sure you want to clear all backup sources?",
                        Strings.IsVi ? "Xác nhận" : "Confirm",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        lvSources.Items.Clear();
                        UpdateSourceSummary();
                    }
                }
            };

            var divSources = UiTheme.CreateDivider(20, 288, 656);

            var lblExclude = UiTheme.CreateFieldLabel(
                Strings.IsVi
                    ? "Mẫu tệp tin loại trừ (phân cách bằng dấu phẩy, vd: *.tmp, ~$*, Thumbs.db):"
                    : "Exclude patterns (comma separated, e.g. *.tmp, ~$*, Thumbs.db):",
                20, 300, _uiFont);
            txtExcludePatterns = new TextBox { Location = new Point(20, 326), Width = 656 };

            _debounceTimer = new Timer { Interval = 600 };
            _debounceTimer.Tick += (s, e) =>
            {
                _debounceTimer.Stop();
                UpdateSourceSummary();
            };
            txtExcludePatterns.TextChanged += (s, e) =>
            {
                if (_isLoading) return;
                _debounceTimer.Stop();
                _debounceTimer.Start();
            };

            card.Controls.AddRange(new Control[] { lblSources, lvSources, btnAddFolder, btnAddDrive, btnAddPath, btnRemove, btnClear, lblSourceSummary, divSources, lblExclude, txtExcludePatterns });
            page.Controls.Add(card);
            return page;
        }

        private static bool IsDriveRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root)) return false;
                return string.Equals(root.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void AddSourceItem(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = NormalizeLocalOrDrivePath(path);
            if (!IsDriveRoot(path))
            {
                path = path.TrimEnd('\\', '/');
            }

            foreach (ListViewItem existing in lvSources.Items)
            {
                if (string.Equals(existing.Text.TrimEnd('\\', '/'), path.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    return;
            }

            var item = new ListViewItem(path);
            item.SubItems.Add(Strings.IsVi ? "Đang tính..." : "Calculating...");
            lvSources.Items.Add(item);
        }

        private async void UpdateSourceSummary()
        {
            var oldCts = _sourceScanCts;
            _sourceScanCts = new System.Threading.CancellationTokenSource();
            var token = _sourceScanCts.Token;
            try { oldCts?.Cancel(); } catch { }

            var items = new List<ListViewItem>();
            foreach (ListViewItem item in lvSources.Items)
            {
                items.Add(item);
            }

            if (items.Count == 0)
            {
                _lastCalculatedSize = 0;
                _lastCalculatedFiles = 0;
                _sourceScanCompleted = true;
                lblSourceSummary.Text = Strings.TotalSourceSize + $" 0 B (0 {Strings.FilesUnit})";
                return;
            }

            var patterns = txtExcludePatterns.Text
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrEmpty(p))
                .ToList();

            lblSourceSummary.Text = Strings.TotalSourceSize + (Strings.IsVi ? " Đang tính toán..." : " Calculating...");

            try
            {
                long totalBytes = 0;
                int totalFiles = 0;

                foreach (var lvi in items)
                {
                    if (token.IsCancellationRequested) return;

                    string path = lvi.Text;
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    if (IsDriveRoot(path))
                    {
                        long used = await Task.Run(() =>
                        {
                            try
                            {
                                var d = new DriveInfo(path);
                                return d.IsReady ? (d.TotalSize - d.AvailableFreeSpace) : 0L;
                            }
                            catch { return 0L; }
                        }, token);

                        totalBytes += used;
                        if (!token.IsCancellationRequested && !IsDisposed)
                        {
                            string sizeStr = used > 0 ? FormatBytes(used) : "-";
                            if (lvi.SubItems.Count > 1)
                                lvi.SubItems[1].Text = sizeStr;
                            else
                                lvi.SubItems.Add(sizeStr);
                        }
                    }
                    else
                    {
                        var scan = await Task.Run(() =>
                        {
                            try
                            {
                                return FileScanner.Scan(new[] { path }, patterns, token);
                            }
                            catch
                            {
                                return new ScanResult();
                            }
                        }, token);

                        if (!token.IsCancellationRequested && !IsDisposed)
                        {
                            totalBytes += scan.TotalSizeBytes;
                            totalFiles += scan.Files.Count;
                            string sizeStr = $"{FormatBytes(scan.TotalSizeBytes)} ({scan.Files.Count:N0} {Strings.FilesUnit})";
                            if (lvi.SubItems.Count > 1)
                                lvi.SubItems[1].Text = sizeStr;
                            else
                                lvi.SubItems.Add(sizeStr);
                        }
                    }
                }

                if (!token.IsCancellationRequested && !IsDisposed)
                {
                    _lastCalculatedSize = totalBytes;
                    _lastCalculatedFiles = totalFiles;
                    _sourceScanCompleted = true;
                    lblSourceSummary.Text = totalFiles > 0
                        ? $"{Strings.TotalSourceSize} {FormatBytes(totalBytes)} ({totalFiles:N0} {Strings.FilesUnit})"
                        : $"{Strings.TotalSourceSize} {FormatBytes(totalBytes)}";
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled by a newer scan
            }
            catch
            {
                if (!IsDisposed)
                {
                    lblSourceSummary.Text = $"{Strings.TotalSourceSize} -";
                }
            }
        }

        private static string FormatBytes(long bytes)
        {
            string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            double dbl = bytes;
            while (dbl >= 1024 && i < suffixes.Length - 1)
            {
                dbl /= 1024;
                i++;
            }
            return $"{dbl:0.##} {suffixes[i]}";
        }

        private TabPage CreateDestinationTab()
        {
            var page = new TabPage(Strings.TabDestination) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardType = UiTheme.CreateCard(20, 16, 696, 56);
            var lblType = UiTheme.CreateFieldLabel(Strings.DestType, 20, 17, _uiFont, 165);
            cboDestType = new ComboBox { Location = new Point(192, 15), Width = 484, DropDownStyle = ComboBoxStyle.DropDownList };
            cboDestType.Items.Add(Strings.DestLocal);
            cboDestType.Items.Add(Strings.DestFtp);
            cboDestType.Items.Add(Strings.DestSftp);
            cboDestType.SelectedIndex = 0;
            cardType.Controls.AddRange(new Control[] { lblType, cboDestType });

            pnlLocal = CreateLocalPanel();
            pnlFtp = CreateFtpPanel();
            pnlSftp = CreateSftpPanel();

            pnlLocal.Location = new Point(20, 84);
            pnlFtp.Location = new Point(20, 84);
            pnlSftp.Location = new Point(20, 84);

            cboDestType.SelectedIndexChanged += (s, e) =>
            {
                pnlLocal.Visible = cboDestType.SelectedIndex == 0;
                pnlFtp.Visible = cboDestType.SelectedIndex == 1;
                pnlSftp.Visible = cboDestType.SelectedIndex == 2;
            };

            page.Controls.AddRange(new Control[] { cardType, pnlLocal, pnlFtp, pnlSftp });
            return page;
        }

        private Panel CreateLocalPanel()
        {
            var pnl = UiTheme.CreateCard(20, 84, 696, 336);
            pnl.Visible = true;

            var lblPath = UiTheme.CreateFieldLabel(Strings.DestPath, 20, 18, _uiFont);
            txtLocalPath = new TextBox { Location = new Point(20, 44), Width = 446 };
            var btnBrowse = new Button { Text = Strings.Browse, Location = new Point(476, 42), Size = new Size(96, 28) };
            var btnDrive = new Button { Text = Strings.IsVi ? "Ổ đĩa..." : "Drives...", Location = new Point(580, 42), Size = new Size(96, 28) };
            UiTheme.StyleSecondaryButton(btnBrowse, _uiFont);
            UiTheme.StyleSecondaryButton(btnDrive, _uiFont);

            btnBrowse.Click += (s, e) =>
            {
                var folder = FolderBrowserEx.SelectFolder(this, txtLocalPath.Text, Strings.IsVi ? "Chọn kho lưu trữ đích" : "Select destination repository path");
                if (!string.IsNullOrEmpty(folder)) txtLocalPath.Text = folder;
            };

            btnDrive.Click += async (s, e) =>
            {
                btnDrive.Enabled = false;
                Cursor = Cursors.WaitCursor;
                try
                {
                    string freeUnit = Strings.IsVi ? "trống" : "free";
                    var driveItems = await Task.Run(() =>
                    {
                        var list = new List<(string Label, string Path)>();
                        try
                        {
                            foreach (var d in DriveInfo.GetDrives())
                            {
                                try
                                {
                                    if (!d.IsReady) continue;
                                    string vol = "";
                                    try { vol = d.VolumeLabel; } catch { }
                                    string lbl = !string.IsNullOrEmpty(vol)
                                        ? $"{d.Name} ({vol}) - {FormatBytes(d.AvailableFreeSpace)} {freeUnit}"
                                        : $"{d.Name} [{d.DriveType}] - {FormatBytes(d.AvailableFreeSpace)} {freeUnit}";
                                    list.Add((lbl, d.RootDirectory.FullName));
                                }
                                catch { }
                            }
                        }
                        catch { }
                        return list;
                    });

                    if (IsDisposed || Disposing) return;

                    if (driveItems.Count > 0)
                    {
                        var menu = new ContextMenuStrip();
                        menu.Closed += (ms, me) => BeginInvoke(new Action(() => menu.Dispose()));
                        foreach (var di in driveItems)
                        {
                            string path = di.Path;
                            menu.Items.Add(new ToolStripMenuItem(di.Label, null, (s2, e2) => txtLocalPath.Text = path));
                        }
                        menu.Show(btnDrive, new Point(0, btnDrive.Height));
                    }
                    else
                    {
                        MessageBox.Show(this,
                            Strings.IsVi ? "Không tìm thấy ổ đĩa cục bộ sẵn sàng." : "No ready local drives found.",
                            Strings.IsVi ? "Thông báo" : "Notice",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing)
                    {
                        MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    if (!IsDisposed && !Disposing)
                    {
                        btnDrive.Enabled = true;
                        Cursor = Cursors.Default;
                    }
                }
            };

            var divUnc = UiTheme.CreateDivider(20, 90, 656);
            var lblUncTitle = UiTheme.CreateSectionTitle(
                Strings.IsVi ? "Thông tin xác thực mạng chia sẻ UNC (tùy chọn)" : "UNC Network Share Credentials (optional)",
                20, 106, _stepBoldFont);

            var lblUncUser = UiTheme.CreateFieldLabel(Strings.IsVi ? "Tài khoản (Domain\\User):" : "Username (Domain\\User):", 20, 142, _uiFont, 165);
            txtUncUser = new TextBox { Location = new Point(192, 140), Width = 484 };

            var lblUncPass = UiTheme.CreateFieldLabel(Strings.IsVi ? "Mật khẩu xác thực:" : "Password:", 20, 182, _uiFont, 165);
            txtUncPass = new TextBox { Location = new Point(192, 180), Width = 484, UseSystemPasswordChar = true };

            pnl.Controls.AddRange(new Control[] { lblPath, txtLocalPath, btnBrowse, btnDrive, divUnc, lblUncTitle, lblUncUser, txtUncUser, lblUncPass, txtUncPass });
            return pnl;
        }

        private Panel CreateFtpPanel()
        {
            var pnl = UiTheme.CreateCard(20, 84, 696, 336);
            pnl.Visible = false;

            var lblHost = UiTheme.CreateFieldLabel(Strings.FtpHost, 20, 21, _uiFont, 148);
            txtFtpHost = new TextBox { Location = new Point(175, 19), Width = 365 };
            var lblPort = UiTheme.CreateFieldLabel(Strings.FtpPort, 552, 21, _uiFont, 40);
            numFtpPort = new NumericUpDown { Location = new Point(596, 19), Width = 80, Minimum = 1, Maximum = 65535, Value = 21 };

            var lblRemote = UiTheme.CreateFieldLabel(Strings.RemotePath, 20, 61, _uiFont, 148);
            txtFtpRemotePath = new TextBox { Location = new Point(175, 59), Width = 501, Text = "/" };

            var divAuth = UiTheme.CreateDivider(20, 100, 656);

            var lblUser = UiTheme.CreateFieldLabel(Strings.Username, 20, 117, _uiFont, 148);
            txtFtpUser = new TextBox { Location = new Point(175, 115), Width = 501 };

            var lblPass = UiTheme.CreateFieldLabel(Strings.Password, 20, 157, _uiFont, 148);
            txtFtpPass = new TextBox { Location = new Point(175, 155), Width = 501, UseSystemPasswordChar = true };

            var divProto = UiTheme.CreateDivider(20, 196, 656);

            var lblEnc = UiTheme.CreateFieldLabel(Strings.SecurityProtocol, 20, 213, _uiFont, 148);
            cboFtpEncryption = new ComboBox { Location = new Point(175, 211), Width = 280, DropDownStyle = ComboBoxStyle.DropDownList };
            if (Strings.IsVi)
            {
                cboFtpEncryption.Items.AddRange(new object[] { "None (FTP tiêu chuẩn)", "Explicit TLS (FTPS bảo mật)", "Implicit TLS (Cổng 990)" });
            }
            else
            {
                cboFtpEncryption.Items.AddRange(new object[] { "None (Standard FTP)", "Explicit TLS (FTPS)", "Implicit TLS (Port 990)" });
            }
            cboFtpEncryption.SelectedIndex = 0;

            chkFtpPassive = new CheckBox { Text = Strings.FtpPassiveMode, Location = new Point(472, 214), AutoSize = true, Checked = true, ForeColor = UiTheme.TextPrimary };

            btnTestFtp = new Button
            {
                Text = Strings.TestConnection,
                Location = new Point(20, 266),
                Size = new Size(160, 32)
            };
            UiTheme.StyleAccentOutlineButton(btnTestFtp, _stepBoldFont);
            btnTestFtp.Click += async (s, e) => await TestFtpConnectionAsync();

            lblFtpTestStatus = new Label
            {
                Location = new Point(192, 264),
                Size = new Size(484, 58),
                AutoSize = false,
                Text = string.Empty,
                Font = _stepRegularFont,
                ForeColor = UiTheme.TextMuted
            };

            EventHandler resetFtpStatus = (s, e) =>
            {
                if (!_isLoading && lblFtpTestStatus != null)
                {
                    lblFtpTestStatus.Text = string.Empty;
                }
            };
            txtFtpHost.TextChanged += resetFtpStatus;
            numFtpPort.ValueChanged += resetFtpStatus;
            txtFtpUser.TextChanged += resetFtpStatus;
            txtFtpPass.TextChanged += resetFtpStatus;
            txtFtpRemotePath.TextChanged += resetFtpStatus;
            cboFtpEncryption.SelectedIndexChanged += resetFtpStatus;
            chkFtpPassive.CheckedChanged += resetFtpStatus;

            pnl.Controls.AddRange(new Control[] {
                lblHost, txtFtpHost, lblPort, numFtpPort,
                lblRemote, txtFtpRemotePath, divAuth,
                lblUser, txtFtpUser, lblPass, txtFtpPass, divProto,
                lblEnc, cboFtpEncryption, chkFtpPassive,
                btnTestFtp, lblFtpTestStatus
            });
            return pnl;
        }

        private async Task TestFtpConnectionAsync()
        {
            var host = txtFtpHost.Text.Trim();
            if (string.IsNullOrWhiteSpace(host))
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Vui lòng nhập địa chỉ máy chủ FTP trước khi kiểm tra kết nối." : "Please enter the FTP server host before testing connection.",
                    Strings.IsVi ? "Thiếu thông tin" : "Missing Information",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtFtpHost.Focus();
                return;
            }

            var ftpConfig = new DestinationConfig
            {
                Type = DestinationType.Ftp,
                FtpHost = host,
                FtpPort = (int)numFtpPort.Value,
                FtpUsername = txtFtpUser.Text.Trim(),
                FtpRemotePath = string.IsNullOrWhiteSpace(txtFtpRemotePath.Text) ? "/" : txtFtpRemotePath.Text.Trim(),
                FtpEncryption = (FtpEncryptionMode)Math.Max(0, cboFtpEncryption.SelectedIndex),
                FtpPassiveMode = chkFtpPassive.Checked,
                FtpValidateCertificate = _job.Destination?.FtpValidateCertificate ?? false
            };

            string plainPassword = (!_ftpPassModified && !string.IsNullOrEmpty(_origFtpPassProtected))
                ? SecretProtector.Unprotect(_origFtpPassProtected)
                : txtFtpPass.Text;

            try { _ftpTestCts?.Cancel(); _ftpTestCts?.Dispose(); } catch { }
            _ftpTestCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(25));
            var ct = _ftpTestCts.Token;

            btnTestFtp.Enabled = false;
            btnTestFtp.Text = Strings.IsVi ? "Đang kiểm tra..." : "Testing...";
            lblFtpTestStatus.ForeColor = UiTheme.AccentBlue;
            lblFtpTestStatus.Text = Strings.IsVi
                ? $"Đang kết nối tới {ftpConfig.FtpHost}:{ftpConfig.FtpPort}..."
                : $"Connecting to {ftpConfig.FtpHost}:{ftpConfig.FtpPort}...";
            Cursor = Cursors.WaitCursor;

            try
            {
                var result = await Task.Run(async () =>
                {
                    using (var dest = new FtpDestination(ftpConfig, plainPassword))
                    {
                        return await dest.TestConnectionDetailedAsync(ct).ConfigureAwait(false);
                    }
                }, ct);

                if (IsDisposed || Disposing) return;

                var modeText = ftpConfig.FtpPassiveMode ? "Passive" : "Active";
                var protocolText = cboFtpEncryption.SelectedItem?.ToString() ?? ftpConfig.FtpEncryption.ToString();

                if (result.Success)
                {
                    string remoteStatus = result.RemotePathExists
                        ? (Strings.IsVi
                            ? $"Đã tồn tại ({result.ListedItemCount} mục)"
                            : $"Exists ({result.ListedItemCount} items)")
                        : (Strings.IsVi
                            ? "Chưa tồn tại (sẽ tự động tạo khi sao lưu)"
                            : "Does not exist yet (will be created automatically on backup)");

                    lblFtpTestStatus.ForeColor = UiTheme.SuccessGreen;
                    lblFtpTestStatus.Text = Strings.IsVi
                        ? $"✓ Kết nối thành công ({result.ElapsedMs} ms)\nThư mục từ xa: {remoteStatus}"
                        : $"✓ Connected successfully ({result.ElapsedMs} ms)\nRemote path: {remoteStatus}";

                    string detailMsg = Strings.IsVi
                        ? $"{Strings.TestConnectionSuccess}\n\n" +
                          $"• Máy chủ: {ftpConfig.FtpHost}:{ftpConfig.FtpPort}\n" +
                          $"• Giao thức: {protocolText} ({modeText})\n" +
                          $"• Kênh dữ liệu ({modeText}): Hoạt động bình thường\n" +
                          $"• Thư mục từ xa ({result.ResolvedRemotePath}): {remoteStatus}\n" +
                          $"• Thời gian phản hồi: {result.ElapsedMs} ms"
                        : $"{Strings.TestConnectionSuccess}\n\n" +
                          $"• Server: {ftpConfig.FtpHost}:{ftpConfig.FtpPort}\n" +
                          $"• Protocol: {protocolText} ({modeText})\n" +
                          $"• Data channel ({modeText}): Verified\n" +
                          $"• Remote path ({result.ResolvedRemotePath}): {remoteStatus}\n" +
                          $"• Response time: {result.ElapsedMs} ms";

                    MessageBox.Show(this,
                        detailMsg,
                        Strings.TestConnection,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    var err = string.IsNullOrWhiteSpace(result.ErrorMessage)
                        ? (Strings.IsVi ? "Không thể kết nối tới máy chủ FTP." : "Unable to connect to the FTP server.")
                        : result.ErrorMessage;

                    lblFtpTestStatus.ForeColor = Color.Firebrick;
                    lblFtpTestStatus.Text = (Strings.IsVi ? "× Kết nối thất bại: " : "× Connection failed: ") + err;

                    string failMsg = Strings.IsVi
                        ? $"{Strings.TestConnectionFailed}{err}\n\n" +
                          "Vui lòng kiểm tra lại:\n" +
                          "• Địa chỉ máy chủ (Host), cổng (Port) và kết nối mạng/Firewall\n" +
                          "• Tài khoản đăng nhập và mật khẩu\n" +
                          "• Giao thức bảo mật (None / Explicit TLS / Implicit TLS) và chế độ Passive Mode"
                        : $"{Strings.TestConnectionFailed}{err}\n\n" +
                          "Please verify:\n" +
                          "• Server host, port, and network/firewall access\n" +
                          "• Username and password\n" +
                          "• Security protocol (None / Explicit TLS / Implicit TLS) and Passive Mode";

                    MessageBox.Show(this,
                        failMsg,
                        Strings.TestConnection,
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (OperationCanceledException)
            {
                if (IsDisposed || Disposing) return;

                string timeoutMsg = Strings.IsVi
                    ? $"Hết thời gian chờ kết nối tới {ftpConfig.FtpHost}:{ftpConfig.FtpPort} (25 giây)."
                    : $"Connection to {ftpConfig.FtpHost}:{ftpConfig.FtpPort} timed out (25 seconds).";

                lblFtpTestStatus.ForeColor = Color.Firebrick;
                lblFtpTestStatus.Text = "× " + timeoutMsg;

                MessageBox.Show(this,
                    Strings.TestConnectionFailed + timeoutMsg,
                    Strings.TestConnection,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;

                lblFtpTestStatus.ForeColor = Color.Firebrick;
                lblFtpTestStatus.Text = (Strings.IsVi ? "× Lỗi: " : "× Error: ") + ex.Message;

                MessageBox.Show(this,
                    Strings.TestConnectionFailed + ex.Message,
                    Strings.TestConnection,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    btnTestFtp.Enabled = true;
                    btnTestFtp.Text = Strings.TestConnection;
                    Cursor = Cursors.Default;
                }
            }
        }

        private Panel CreateSftpPanel()
        {
            var pnl = UiTheme.CreateCard(20, 84, 696, 336);
            pnl.Visible = false;

            var lblHost = UiTheme.CreateFieldLabel(Strings.SftpHost, 20, 21, _uiFont, 148);
            txtSftpHost = new TextBox { Location = new Point(175, 19), Width = 365 };
            var lblPort = UiTheme.CreateFieldLabel(Strings.FtpPort, 552, 21, _uiFont, 40);
            numSftpPort = new NumericUpDown { Location = new Point(596, 19), Width = 80, Minimum = 1, Maximum = 65535, Value = 22 };

            var lblRemote = UiTheme.CreateFieldLabel(Strings.RemotePath, 20, 61, _uiFont, 148);
            txtSftpRemotePath = new TextBox { Location = new Point(175, 59), Width = 501, Text = "/" };

            var divAuth = UiTheme.CreateDivider(20, 100, 656);

            var lblUser = UiTheme.CreateFieldLabel(Strings.Username, 20, 117, _uiFont, 148);
            txtSftpUser = new TextBox { Location = new Point(175, 115), Width = 501 };

            var lblPass = UiTheme.CreateFieldLabel(Strings.Password, 20, 157, _uiFont, 148);
            txtSftpPass = new TextBox { Location = new Point(175, 155), Width = 501, UseSystemPasswordChar = true };

            var divKey = UiTheme.CreateDivider(20, 196, 656);

            var lblKey = UiTheme.CreateFieldLabel(Strings.PrivateKey, 20, 213, _uiFont, 148);
            txtSftpKeyPath = new TextBox { Location = new Point(175, 211), Width = 400 };
            var btnKeyBrowse = new Button { Text = Strings.Browse, Location = new Point(583, 209), Size = new Size(93, 28) };
            UiTheme.StyleSecondaryButton(btnKeyBrowse, _uiFont);
            btnKeyBrowse.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog { Filter = "Key files (*.pem;*.ppk;id_*)|*.pem;*.ppk;id_*|All files (*.*)|*.*" })
                {
                    if (ofd.ShowDialog(this) == DialogResult.OK)
                        txtSftpKeyPath.Text = ofd.FileName;
                }
            };

            var lblKeyPass = UiTheme.CreateFieldLabel(Strings.KeyPassphrase, 20, 253, _uiFont, 148);
            txtSftpKeyPass = new TextBox { Location = new Point(175, 251), Width = 501, UseSystemPasswordChar = true };

            pnl.Controls.AddRange(new Control[] {
                lblHost, txtSftpHost, lblPort, numSftpPort,
                lblRemote, txtSftpRemotePath, divAuth,
                lblUser, txtSftpUser, lblPass, txtSftpPass, divKey,
                lblKey, txtSftpKeyPath, btnKeyBrowse,
                lblKeyPass, txtSftpKeyPass
            });
            return pnl;
        }

        private TabPage CreateOptionsTab()
        {
            var page = new TabPage(Strings.TabOptions) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardZip = UiTheme.CreateCard(20, 16, 696, 184);
            chkCompressionEnabled = new CheckBox
            {
                Text = Strings.TransferZip,
                Location = new Point(20, 13),
                AutoSize = true,
                Checked = false,
                Font = _stepBoldFont,
                ForeColor = UiTheme.TextPrimary
            };
            var divZip = UiTheme.CreateDivider(20, 44, 656);

            grpZip = new Panel
            {
                Location = new Point(1, 46),
                Size = new Size(694, 136),
                BackColor = UiTheme.CardBack
            };

            var lblLevel = UiTheme.CreateFieldLabel(Strings.CompressionLevel, 19, 16, _uiFont, 160);
            cboCompressionLevel = new ComboBox { Location = new Point(185, 14), Width = 290, DropDownStyle = ComboBoxStyle.DropDownList };
            if (Strings.IsVi)
            {
                cboCompressionLevel.Items.AddRange(new object[] { "Không nén (Store)", "Nhanh nhất (Fastest)", "Tiêu chuẩn (Normal)", "Tối đa (Maximum)" });
            }
            else
            {
                cboCompressionLevel.Items.AddRange(new object[] { "Store (No compression)", "Fastest", "Normal", "Maximum" });
            }
            cboCompressionLevel.SelectedIndex = 2;

            chkEncryptZip = new CheckBox { Text = Strings.EncryptZip, Location = new Point(185, 54), AutoSize = true, ForeColor = UiTheme.TextPrimary };

            var lblZipPass = UiTheme.CreateFieldLabel(Strings.ZipPassword, 19, 88, _uiFont, 160);
            txtZipPassword = new TextBox { Location = new Point(185, 86), Width = 290, UseSystemPasswordChar = true, Enabled = false };

            chkEncryptZip.CheckedChanged += (s, e) => txtZipPassword.Enabled = chkEncryptZip.Checked;
            chkCompressionEnabled.CheckedChanged += (s, e) => grpZip.Enabled = chkCompressionEnabled.Checked;

            grpZip.Controls.AddRange(new Control[] { lblLevel, cboCompressionLevel, chkEncryptZip, lblZipPass, txtZipPassword });
            cardZip.Controls.AddRange(new Control[] { chkCompressionEnabled, divZip, grpZip });

            var cardIntegrity = UiTheme.CreateCard(20, 214, 696, 184);
            var lblIntegrityTitle = UiTheme.CreateSectionTitle(
                Strings.IsVi ? "Cơ chế an toàn & Toàn vẹn dữ liệu" : "Data Integrity & Reliability",
                20, 14, _stepBoldFont);
            var divIntegrity = UiTheme.CreateDivider(20, 42, 656);

            chkEnableVss = new CheckBox
            {
                Text = Strings.VssSnapshot,
                Location = new Point(20, 54),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            chkCheckDiskSpace = new CheckBox
            {
                Text = Strings.IsVi ? "Kiểm tra dung lượng khả dụng trước khi thực thi (chống tràn đĩa)" : "Pre-flight disk space check",
                Location = new Point(20, 84),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            chkVerifyChecksum = new CheckBox
            {
                Text = Strings.IsVi ? "Xác thực mã băm SHA-256 sau khi truyền dữ liệu" : "Verify SHA-256 checksum after transfer",
                Location = new Point(20, 114),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            var lblRetry = UiTheme.CreateFieldLabel(Strings.RetryAttempts, 20, 146, _uiFont);
            numNetworkRetry = new NumericUpDown { Location = new Point(355, 144), Width = 68, Minimum = 1, Maximum = 10, Value = 3 };
            var lblRetrySuffix = UiTheme.CreateFieldLabel(Strings.RetryTimesSuffix, 431, 146, _uiFont);

            cardIntegrity.Controls.AddRange(new Control[] {
                lblIntegrityTitle, divIntegrity,
                chkEnableVss, chkCheckDiskSpace, chkVerifyChecksum,
                lblRetry, numNetworkRetry, lblRetrySuffix
            });

            page.Controls.AddRange(new Control[] { cardZip, cardIntegrity });
            return page;
        }

        private TabPage CreateScheduleTab()
        {
            var page = new TabPage(Strings.TabSchedule) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var card = UiTheme.CreateCard(20, 16, 696, 366);
            var lblTitle = UiTheme.CreateSectionTitle(
                Strings.IsVi
                    ? "Danh sách lịch thực thi tự động của Job sao lưu"
                    : "Automated backup execution schedules",
                20, 14, _stepBoldFont);

            lvSchedules = new ListView
            {
                Location = new Point(20, 44),
                Size = new Size(514, 298),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false,
                BorderStyle = BorderStyle.FixedSingle
            };
            lvSchedules.Columns.Add(Strings.ScheduleColType, 142);
            lvSchedules.Columns.Add(Strings.ScheduleColTime, 120);
            lvSchedules.Columns.Add(Strings.ScheduleColDetails, 172);
            lvSchedules.Columns.Add(Strings.IsVi ? "Trạng thái" : "Status", 74);

            var btnAdd = new Button { Text = "+ " + Strings.AddScheduleBtn, Location = new Point(546, 44), Size = new Size(130, 32) };
            var btnEdit = new Button { Text = Strings.EditScheduleBtn, Location = new Point(546, 84), Size = new Size(130, 32) };
            var btnDelete = new Button { Text = Strings.DeleteScheduleBtn, Location = new Point(546, 124), Size = new Size(130, 32) };
            UiTheme.StyleAccentOutlineButton(btnAdd, _uiFont);
            UiTheme.StyleSecondaryButton(btnEdit, _uiFont);
            UiTheme.StyleSecondaryButton(btnDelete, _uiFont);

            btnAdd.Click += (s, e) =>
            {
                var currentBackupType = (rbModeFull != null && rbModeFull.Checked) ? BackupType.Full : BackupType.Incremental;
                using (var dlg = new ScheduleEditDialog(new ScheduleDefinition(), currentBackupType, true))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _job.Schedules.Add(dlg.ResultSchedule);
                        RefreshScheduleList();
                    }
                }
            };

            btnEdit.Click += (s, e) =>
            {
                if (lvSchedules.SelectedIndices.Count > 0)
                {
                    int idx = lvSchedules.SelectedIndices[0];
                    var sched = _job.Schedules[idx];
                    var currentBackupType = (rbModeFull != null && rbModeFull.Checked) ? BackupType.Full : BackupType.Incremental;
                    using (var dlg = new ScheduleEditDialog(sched, currentBackupType, false))
                    {
                        if (dlg.ShowDialog(this) == DialogResult.OK)
                        {
                            _job.Schedules[idx] = dlg.ResultSchedule;
                            RefreshScheduleList();
                        }
                    }
                }
            };

            btnDelete.Click += (s, e) =>
            {
                if (lvSchedules.SelectedIndices.Count > 0)
                {
                    int idx = lvSchedules.SelectedIndices[0];
                    if (MessageBox.Show(this,
                        Strings.IsVi ? "Bạn có chắc chắn muốn xóa lịch thực thi đã chọn không?" : "Are you sure you want to delete the selected schedule?",
                        Strings.ConfirmDeleteTitle,
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question) == DialogResult.Yes)
                    {
                        _job.Schedules.RemoveAt(idx);
                        RefreshScheduleList();
                    }
                }
            };

            card.Controls.AddRange(new Control[] { lblTitle, lvSchedules, btnAdd, btnEdit, btnDelete });
            page.Controls.Add(card);
            return page;
        }

        private void RefreshScheduleList()
        {
            lvSchedules.Items.Clear();
            foreach (var s in _job.Schedules)
            {
                var item = new ListViewItem(FormatIntervalType(s.IntervalType));
                item.SubItems.Add(FormatScheduleTimeDisplay(s));
                item.SubItems.Add(FormatScheduleDetail(s));
                item.SubItems.Add(s.Enabled ? (Strings.IsVi ? "Bật" : "Active") : (Strings.IsVi ? "Tắt" : "Disabled"));
                lvSchedules.Items.Add(item);
            }
        }

        public static string FormatIntervalType(ScheduleIntervalType type)
        {
            if (Strings.IsVi)
            {
                switch (type)
                {
                    case ScheduleIntervalType.Once: return "Một lần (Once)";
                    case ScheduleIntervalType.Daily: return "Hằng ngày (Daily)";
                    case ScheduleIntervalType.Weekly: return "Hằng tuần (Weekly)";
                    case ScheduleIntervalType.Monthly: return "Hằng tháng (Monthly)";
                    case ScheduleIntervalType.RepeatEvery: return "Lặp định kỳ (Repeat)";
                    default: return type.ToString();
                }
            }
            else
            {
                switch (type)
                {
                    case ScheduleIntervalType.Once: return "Once";
                    case ScheduleIntervalType.Daily: return "Daily";
                    case ScheduleIntervalType.Weekly: return "Weekly";
                    case ScheduleIntervalType.Monthly: return "Monthly";
                    case ScheduleIntervalType.RepeatEvery: return "Repeat Every";
                    default: return type.ToString();
                }
            }
        }

        private static string FormatScheduleTimeDisplay(ScheduleDefinition s)
        {
            switch (s.IntervalType)
            {
                case ScheduleIntervalType.Once:
                    return s.RunOnceLocalTime.HasValue ? s.RunOnceLocalTime.Value.ToString("yyyy-MM-dd HH:mm") : "-";
                case ScheduleIntervalType.RepeatEvery:
                    return $"{s.RepeatStartTime} - {s.RepeatEndTime}";
                default:
                    if (TimeSpan.TryParse(s.TimeOfDay, out var ts))
                    {
                        var dt = DateTime.Today.Add(ts);
                        return $"{s.TimeOfDay} ({dt:hh:mm tt})";
                    }
                    return s.TimeOfDay ?? "-";
            }
        }

        public static string FormatScheduleDetail(ScheduleDefinition s)
        {
            if (s == null) return "";
            var days = s.DaysOfWeek ?? new List<int>();
            if (Strings.IsVi)
            {
                switch (s.IntervalType)
                {
                    case ScheduleIntervalType.Daily:
                        return $"Hằng ngày vào lúc {s.TimeOfDay}";
                    case ScheduleIntervalType.Weekly:
                        return $"{FormatDaysOfWeek(days, true)} vào lúc {s.TimeOfDay}";
                    case ScheduleIntervalType.Monthly:
                        return $"Ngày {s.DayOfMonth} hằng tháng vào lúc {s.TimeOfDay}";
                    case ScheduleIntervalType.RepeatEvery:
                        return $"Lặp mỗi {s.RepeatIntervalMinutes}p ({s.RepeatStartTime} - {s.RepeatEndTime})";
                    case ScheduleIntervalType.Once:
                        return s.RunOnceLocalTime.HasValue ? s.RunOnceLocalTime.Value.ToString("yyyy-MM-dd HH:mm") : "Một lần";
                    default:
                        return "";
                }
            }
            else
            {
                switch (s.IntervalType)
                {
                    case ScheduleIntervalType.Daily:
                        return $"Daily at {s.TimeOfDay}";
                    case ScheduleIntervalType.Weekly:
                        return $"Weekly on {FormatDaysOfWeek(days, false)} at {s.TimeOfDay}";
                    case ScheduleIntervalType.Monthly:
                        return $"Monthly on day {s.DayOfMonth} at {s.TimeOfDay}";
                    case ScheduleIntervalType.RepeatEvery:
                        return $"Every {s.RepeatIntervalMinutes} mins ({s.RepeatStartTime} - {s.RepeatEndTime})";
                    case ScheduleIntervalType.Once:
                        return s.RunOnceLocalTime.HasValue ? s.RunOnceLocalTime.Value.ToString("yyyy-MM-dd HH:mm") : "Once";
                    default:
                        return "";
                }
            }
        }

        private static string FormatDaysOfWeek(IEnumerable<int> days, bool isVi)
        {
            string[] namesVi = { "CN", "T2", "T3", "T4", "T5", "T6", "T7" };
            string[] namesEn = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
            var names = isVi ? namesVi : namesEn;

            var formatted = days
                .Where(d => d >= 0 && d <= 6)
                .Distinct()
                .OrderBy(d => d)
                .Select(d => names[d])
                .ToList();

            return formatted.Count > 0 ? string.Join(", ", formatted) : "-";
        }

        private TabPage CreateRetentionTab()
        {
            var page = new TabPage(Strings.TabRetention) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            pnlRetentionModeBanner = new Panel
            {
                Location = new Point(20, 16),
                Size = new Size(696, 40),
                BackColor = UiTheme.AccentBlueSoft,
                Padding = new Padding(12, 8, 12, 8)
            };
            pnlRetentionModeBanner.Paint += (s, e) =>
            {
                Color borderCol = (rbModeFull != null && rbModeFull.Checked) ? Color.FromArgb(180, 210, 245) : UiTheme.SuccessBorder;
                using (var pen = new Pen(borderCol, 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, pnlRetentionModeBanner.Width - 1, pnlRetentionModeBanner.Height - 1);
                }
            };

            lblRetentionModeTitle = new Label
            {
                Text = "● " + Strings.BackupMode + ": " + Strings.ModeFull,
                Location = new Point(14, 10),
                AutoSize = true,
                Font = _stepBoldFont,
                ForeColor = Color.FromArgb(0, 76, 153)
            };
            pnlRetentionModeBanner.Controls.Add(lblRetentionModeTitle);

            grpRetention = UiTheme.CreateCard(20, 68, 696, 174);
            var lblRetTitle = UiTheme.CreateSectionTitle(Strings.RetentionPolicyTitle, 20, 14, _stepBoldFont);
            var divRet = UiTheme.CreateDivider(20, 42, 656);

            // Option 1: Keep Count
            rbKeepFullCount = new RadioButton { Text = Strings.RetentionKeepCount, Location = new Point(20, 56), AutoSize = true, Checked = true, ForeColor = UiTheme.TextPrimary };
            numKeepFullCount = new NumericUpDown { Location = new Point(280, 54), Width = 68, Minimum = 1, Maximum = 100, Value = 5 };
            lblKeepFullCountSuffix = UiTheme.CreateFieldLabel(Strings.RetentionSetsUnit, 356, 56, _uiFont);

            // Option 2: Keep Days
            rbKeepDays = new RadioButton { Text = Strings.RetentionKeepDays, Location = new Point(20, 96), AutoSize = true, ForeColor = UiTheme.TextPrimary };
            numKeepDays = new NumericUpDown { Location = new Point(280, 94), Width = 68, Minimum = 1, Maximum = 3650, Value = 30, Enabled = false };
            lblKeepDaysSuffix = UiTheme.CreateFieldLabel(Strings.RetentionDaysUnit, 356, 96, _uiFont);

            // Option 3: Keep All
            rbKeepAll = new RadioButton { Text = Strings.RetentionKeepAll, Location = new Point(20, 136), AutoSize = true, ForeColor = UiTheme.TextPrimary };

            rbKeepFullCount.CheckedChanged += (s, e) => numKeepFullCount.Enabled = rbKeepFullCount.Checked;
            rbKeepDays.CheckedChanged += (s, e) => numKeepDays.Enabled = rbKeepDays.Checked;

            grpRetention.Controls.AddRange(new Control[] {
                lblRetTitle, divRet,
                rbKeepFullCount, numKeepFullCount, lblKeepFullCountSuffix,
                rbKeepDays, numKeepDays, lblKeepDaysSuffix,
                rbKeepAll
            });

            // Periodic Full rotation card (shown for Incremental jobs; 0 = disabled)
            grpAutoFull = UiTheme.CreateCard(20, 256, 696, 128);
            var lblAutoFullTitle = UiTheme.CreateSectionTitle(Strings.AutoFullSectionTitle, 20, 14, _stepBoldFont);
            var divAutoFull = UiTheme.CreateDivider(20, 42, 656);

            lblAutoFullAfterIncr = UiTheme.CreateFieldLabel(Strings.AutoFullAfterIncr, 20, 56, _uiFont);
            numFullEveryNIncr = new NumericUpDown
            {
                Location = new Point(280, 54),
                Width = 68,
                Minimum = 0,
                Maximum = 365,
                Value = 6
            };
            lblFullEveryNIncrSuffix = UiTheme.CreateFieldLabel(Strings.AutoFullIncrUnit, 356, 56, _uiFont);
            lblAutoFullHint = new Label
            {
                Text = Strings.AutoFullHint,
                Location = new Point(20, 88),
                Size = new Size(656, 32),
                ForeColor = UiTheme.TextMuted,
                Font = _stepRegularFont
            };

            grpAutoFull.Controls.AddRange(new Control[] {
                lblAutoFullTitle, divAutoFull,
                lblAutoFullAfterIncr, numFullEveryNIncr, lblFullEveryNIncrSuffix, lblAutoFullHint
            });

            page.Controls.AddRange(new Control[] { pnlRetentionModeBanner, grpRetention, grpAutoFull });
            return page;
        }

        private void UpdateRetentionUI()
        {
            if (pnlRetentionModeBanner == null || grpRetention == null) return;

            bool isFull = rbModeFull != null && rbModeFull.Checked;

            if (isFull)
            {
                pnlRetentionModeBanner.BackColor = UiTheme.AccentBlueSoft;
                lblRetentionModeTitle.Text = "● " + Strings.BackupMode + ": " + Strings.ModeFull;
                lblRetentionModeTitle.ForeColor = Color.FromArgb(0, 76, 153);

                rbKeepFullCount.Text = Strings.RetentionKeepCount;
                lblKeepFullCountSuffix.Text = Strings.IsVi ? "điểm Full gần nhất" : "latest Full points";

                rbKeepDays.Text = Strings.RetentionKeepDays;
                lblKeepDaysSuffix.Text = Strings.IsVi ? "ngày gần nhất" : "days";
                rbKeepAll.Text = Strings.RetentionKeepAll;
            }
            else
            {
                pnlRetentionModeBanner.BackColor = UiTheme.SuccessSoft;
                lblRetentionModeTitle.Text = "● " + Strings.BackupMode + ": " + Strings.ModeIncremental;
                lblRetentionModeTitle.ForeColor = UiTheme.SuccessGreen;

                rbKeepFullCount.Text = Strings.RetentionKeepCount;
                lblKeepFullCountSuffix.Text = Strings.IsVi ? "chuỗi Full + Incremental gần nhất" : "latest Full + Incremental chains";

                rbKeepDays.Text = Strings.RetentionKeepDays;
                lblKeepDaysSuffix.Text = Strings.IsVi ? "ngày gần nhất" : "days";
                rbKeepAll.Text = Strings.RetentionKeepAll;
            }

            // Align all numeric inputs vertically in one clean column across both cards
            int alignedNumericX = Math.Max(270, Math.Max(rbKeepFullCount.Right, rbKeepDays.Right) + 12);
            if (!isFull && lblAutoFullAfterIncr != null)
            {
                alignedNumericX = Math.Max(alignedNumericX, lblAutoFullAfterIncr.Right + 12);
            }

            numKeepFullCount.Location = new Point(alignedNumericX, 54);
            lblKeepFullCountSuffix.Location = new Point(numKeepFullCount.Right + 8, 56);

            numKeepDays.Location = new Point(alignedNumericX, 94);
            lblKeepDaysSuffix.Location = new Point(numKeepDays.Right + 8, 96);

            if (grpAutoFull != null)
            {
                grpAutoFull.Visible = !isFull;
                numFullEveryNIncr.Location = new Point(alignedNumericX, 54);
                lblFullEveryNIncrSuffix.Location = new Point(numFullEveryNIncr.Right + 8, 56);
            }

            pnlRetentionModeBanner.Invalidate();
        }

        private TabPage CreateNotificationTab()
        {
            var page = new TabPage(Strings.TabNotification) { BackColor = UiTheme.CanvasBack, Padding = new Padding(0) };

            var cardAlert = UiTheme.CreateCard(20, 16, 696, 224);

            chkNotificationEnabled = new CheckBox
            {
                Text = Strings.AlertEnable,
                Location = new Point(20, 13),
                AutoSize = true,
                Font = _stepBoldFont,
                ForeColor = UiTheme.TextPrimary
            };
            var divAlert = UiTheme.CreateDivider(20, 44, 656);

            var pnlAlertFields = new Panel
            {
                Location = new Point(1, 46),
                Size = new Size(694, 176),
                BackColor = UiTheme.CardBack,
                Enabled = false
            };

            var lblCond = UiTheme.CreateFieldLabel(Strings.AlertCondition, 19, 18, _uiFont, 168);
            cboNotificationCondition = new ComboBox { Location = new Point(195, 16), Width = 480, DropDownStyle = ComboBoxStyle.DropDownList };
            cboNotificationCondition.Items.AddRange(new object[] { Strings.ConditionAlways, Strings.ConditionFailureOnly, Strings.ConditionSuccessOnly });
            cboNotificationCondition.SelectedIndex = 0;

            var lblRecipients = UiTheme.CreateFieldLabel(Strings.AlertRecipients, 19, 60, _uiFont, 168);
            txtNotificationRecipients = new TextBox { Location = new Point(195, 58), Width = 480 };

            var lblSubject = UiTheme.CreateFieldLabel(Strings.AlertSubjectPrefix, 19, 102, _uiFont, 168);
            txtNotificationSubject = new TextBox { Location = new Point(195, 100), Width = 280, Text = "[FtpSysPro]" };

            chkNotificationEnabled.CheckedChanged += (s, e) => pnlAlertFields.Enabled = chkNotificationEnabled.Checked;

            pnlAlertFields.Controls.AddRange(new Control[] { lblCond, cboNotificationCondition, lblRecipients, txtNotificationRecipients, lblSubject, txtNotificationSubject });
            cardAlert.Controls.AddRange(new Control[] { chkNotificationEnabled, divAlert, pnlAlertFields });

            var pnlFinishBanner = new Panel
            {
                Location = new Point(20, 254),
                Size = new Size(696, 70),
                BackColor = UiTheme.SuccessSoft,
                Padding = new Padding(14)
            };
            pnlFinishBanner.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.SuccessBorder, 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, pnlFinishBanner.Width - 1, pnlFinishBanner.Height - 1);
                }
            };

            var lblFinishTitle = new Label
            {
                Text = Strings.IsVi ? "✓ Đã hoàn tất cấu hình Job sao lưu!" : "✓ Backup Job Configuration Complete!",
                Location = new Point(16, 12),
                AutoSize = true,
                Font = _finishBoldFont,
                ForeColor = UiTheme.SuccessGreen
            };

            var lblFinishDesc = new Label
            {
                Text = Strings.IsVi
                    ? "Nhấn nút '✓ Hoàn tất' để lưu cấu hình Job vào hệ thống và kích hoạt lịch thực thi tự động."
                    : "Click '✓ Finish' to save the job configuration and enable automated background scheduling.",
                Location = new Point(16, 37),
                Size = new Size(664, 24),
                ForeColor = Color.FromArgb(24, 96, 48),
                Font = _uiFont
            };

            pnlFinishBanner.Controls.AddRange(new Control[] { lblFinishTitle, lblFinishDesc });

            page.Controls.AddRange(new Control[] { cardAlert, pnlFinishBanner });
            return page;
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
                if (_job.Destination == null) _job.Destination = new DestinationConfig();
                if (_job.Compression == null) _job.Compression = new CompressionOptions();
                if (_job.Integrity == null) _job.Integrity = new IntegrityOptions();
                if (_job.Retention == null) _job.Retention = new RetentionPolicy();
                if (_job.Notification == null) _job.Notification = new NotificationOptions();
                if (_job.Schedules == null) _job.Schedules = new List<ScheduleDefinition>();
                if (_job.SourceDirectories == null) _job.SourceDirectories = new List<string>();

                // Wire modification tracking once
                txtUncPass.TextChanged += (s, e) => { if (!_isLoading) _uncPassModified = true; };
                txtFtpPass.TextChanged += (s, e) => { if (!_isLoading) _ftpPassModified = true; };
                txtSftpPass.TextChanged += (s, e) => { if (!_isLoading) _sftpPassModified = true; };
                txtSftpKeyPass.TextChanged += (s, e) => { if (!_isLoading) _sftpKeyPassModified = true; };
                txtZipPassword.TextChanged += (s, e) => { if (!_isLoading) _zipPassModified = true; };

                txtName.Text = _job.Name ?? string.Empty;
                txtDescription.Text = _job.Description ?? string.Empty;
                chkEnabled.Checked = _job.Enabled;
                if (_job.BackupType == BackupType.Full)
                    rbModeFull.Checked = true;
                else
                    rbModeIncremental.Checked = true;

                lvSources.Items.Clear();
                foreach (var s in _job.SourceDirectories)
                    AddSourceItem(s);

                txtExcludePatterns.Text = string.Join(", ", _job.ExcludePatterns ?? new List<string>());

                // Destination
                int destIdx = (int)_job.Destination.Type;
                cboDestType.SelectedIndex = (destIdx >= 0 && destIdx < cboDestType.Items.Count) ? destIdx : 0;
                txtLocalPath.Text = _job.Destination.LocalPath ?? string.Empty;
                txtUncUser.Text = _job.Destination.UncUsername ?? string.Empty;
                txtUncPass.Text = SecretProtector.TryUnprotect(_job.Destination.UncPasswordProtected, out var uPass, out _) ? uPass : string.Empty;

                txtFtpHost.Text = _job.Destination.FtpHost ?? string.Empty;
                numFtpPort.Value = ClampNumeric(_job.Destination.FtpPort > 0 ? _job.Destination.FtpPort : 21, numFtpPort);
                txtFtpUser.Text = _job.Destination.FtpUsername ?? string.Empty;
                txtFtpPass.Text = SecretProtector.TryUnprotect(_job.Destination.FtpPasswordProtected, out var fPass, out _) ? fPass : string.Empty;
                txtFtpRemotePath.Text = string.IsNullOrEmpty(_job.Destination.FtpRemotePath) ? "/" : _job.Destination.FtpRemotePath;
                int ftpEncIdx = (int)_job.Destination.FtpEncryption;
                cboFtpEncryption.SelectedIndex = (ftpEncIdx >= 0 && ftpEncIdx < cboFtpEncryption.Items.Count) ? ftpEncIdx : 0;
                chkFtpPassive.Checked = _job.Destination.FtpPassiveMode;

                txtSftpHost.Text = _job.Destination.SftpHost ?? string.Empty;
                numSftpPort.Value = ClampNumeric(_job.Destination.SftpPort > 0 ? _job.Destination.SftpPort : 22, numSftpPort);
                txtSftpUser.Text = _job.Destination.SftpUsername ?? string.Empty;
                txtSftpPass.Text = SecretProtector.TryUnprotect(_job.Destination.SftpPasswordProtected, out var sPass, out _) ? sPass : string.Empty;
                txtSftpKeyPath.Text = _job.Destination.SftpPrivateKeyPath ?? string.Empty;
                txtSftpKeyPass.Text = SecretProtector.TryUnprotect(_job.Destination.SftpPrivateKeyPassphraseProtected, out var kPass, out _) ? kPass : string.Empty;
                txtSftpRemotePath.Text = string.IsNullOrEmpty(_job.Destination.SftpRemotePath) ? "/" : _job.Destination.SftpRemotePath;

                // Options
                chkCompressionEnabled.Checked = _job.Compression.Enabled;
                grpZip.Enabled = _job.Compression.Enabled;
                switch (_job.Compression.Level)
                {
                    case CompressionLevel.None: cboCompressionLevel.SelectedIndex = 0; break;
                    case CompressionLevel.Fastest: cboCompressionLevel.SelectedIndex = 1; break;
                    case CompressionLevel.Maximum: cboCompressionLevel.SelectedIndex = 3; break;
                    default: cboCompressionLevel.SelectedIndex = 2; break;
                }
                chkEncryptZip.Checked = _job.Compression.EncryptWithPassword;
                txtZipPassword.Text = SecretProtector.TryUnprotect(_job.Compression.PasswordProtected, out var zPass, out _) ? zPass : string.Empty;

                // Integrity
                chkEnableVss.Checked = _job.Integrity.EnableVss;
                chkCheckDiskSpace.Checked = _job.Integrity.CheckFreeDiskSpace;
                chkVerifyChecksum.Checked = _job.Integrity.VerifySha256Checksum;
                numNetworkRetry.Value = ClampNumeric(_job.Integrity.NetworkRetryCount, numNetworkRetry);

                // Schedules
                RefreshScheduleList();

                // Retention (always load both numeric fields so toggling radio preserves stored values)
                numKeepDays.Value = ClampNumeric(_job.Retention.KeepDays > 0 ? _job.Retention.KeepDays : 30, numKeepDays);
                numKeepFullCount.Value = ClampNumeric(_job.Retention.KeepFullCount > 0 ? _job.Retention.KeepFullCount : 5, numKeepFullCount);
                int effectiveFullEveryN = _job.Retention.AutoFullAfterIncrementals
                    ? Math.Max(0, _job.Retention.FullBackupEveryNIncrementals)
                    : 0;
                numFullEveryNIncr.Value = ClampNumeric(effectiveFullEveryN, numFullEveryNIncr);
                switch (_job.Retention.Type)
                {
                    case RetentionType.KeepDays:
                        rbKeepDays.Checked = true;
                        break;
                    case RetentionType.KeepAll:
                        rbKeepAll.Checked = true;
                        break;
                    default:
                        rbKeepFullCount.Checked = true;
                        break;
                }

                // Notification
                chkNotificationEnabled.Checked = _job.Notification.Enabled;
                int condIdx = _job.Notification.Condition == NotificationCondition.Never
                    ? 0
                    : Math.Max(0, Math.Min(cboNotificationCondition.Items.Count - 1, (int)_job.Notification.Condition));
                cboNotificationCondition.SelectedIndex = condIdx;
                txtNotificationRecipients.Text = string.Join(", ", _job.Notification.Recipients ?? new List<string>());
                txtNotificationSubject.Text = string.IsNullOrEmpty(_job.Notification.CustomSubjectPrefix) ? "[FtpSysPro]" : _job.Notification.CustomSubjectPrefix;

                _uncPassModified = false;
                _ftpPassModified = false;
                _sftpPassModified = false;
                _sftpKeyPassModified = false;
                _zipPassModified = false;
            }
            finally
            {
                _isLoading = false;
            }

            UpdateRetentionUI();
            UpdateSourceSummary();
        }

        private bool SaveData()
        {
            int[] stepsToValidate = { 0, 1, 2, 3, 6 };
            foreach (var step in stepsToValidate)
            {
                if (!ValidateCurrentStep(step, true))
                {
                    GoToStep(step);
                    return false;
                }
            }

            _job.Name = txtName.Text.Trim();
            _job.Description = txtDescription.Text.Trim();
            _job.Enabled = chkEnabled.Checked;
            _job.BackupType = rbModeFull.Checked ? BackupType.Full : BackupType.Incremental;

            _job.SourceDirectories.Clear();
            foreach (ListViewItem item in lvSources.Items)
                _job.SourceDirectories.Add(item.Text);

            _job.ExcludePatterns = txtExcludePatterns.Text
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrEmpty(p))
                .ToList();

            if (_sourceScanCompleted)
            {
                _job.SourceSizeBytes = _lastCalculatedSize;
                _job.SourceFileCount = _lastCalculatedFiles;
            }

            // Destination
            _job.Destination.Type = (DestinationType)cboDestType.SelectedIndex;
            _job.Destination.LocalPath = NormalizeLocalOrDrivePath(txtLocalPath.Text);
            _job.Destination.UncUsername = txtUncUser.Text.Trim();
            _job.Destination.UncPasswordProtected = (!_uncPassModified && !string.IsNullOrEmpty(_origUncPassProtected))
                ? _origUncPassProtected
                : SecretProtector.Protect(txtUncPass.Text);

            _job.Destination.FtpHost = txtFtpHost.Text.Trim();
            _job.Destination.FtpPort = (int)numFtpPort.Value;
            _job.Destination.FtpUsername = txtFtpUser.Text.Trim();
            _job.Destination.FtpPasswordProtected = (!_ftpPassModified && !string.IsNullOrEmpty(_origFtpPassProtected))
                ? _origFtpPassProtected
                : SecretProtector.Protect(txtFtpPass.Text);
            _job.Destination.FtpRemotePath = string.IsNullOrWhiteSpace(txtFtpRemotePath.Text) ? "/" : txtFtpRemotePath.Text.Trim();
            _job.Destination.FtpEncryption = (FtpEncryptionMode)cboFtpEncryption.SelectedIndex;
            _job.Destination.FtpPassiveMode = chkFtpPassive.Checked;

            _job.Destination.SftpHost = txtSftpHost.Text.Trim();
            _job.Destination.SftpPort = (int)numSftpPort.Value;
            _job.Destination.SftpUsername = txtSftpUser.Text.Trim();
            _job.Destination.SftpPasswordProtected = (!_sftpPassModified && !string.IsNullOrEmpty(_origSftpPassProtected))
                ? _origSftpPassProtected
                : SecretProtector.Protect(txtSftpPass.Text);
            _job.Destination.SftpPrivateKeyPath = txtSftpKeyPath.Text.Trim();
            _job.Destination.SftpPrivateKeyPassphraseProtected = (!_sftpKeyPassModified && !string.IsNullOrEmpty(_origSftpKeyPassProtected))
                ? _origSftpKeyPassProtected
                : SecretProtector.Protect(txtSftpKeyPass.Text);
            _job.Destination.SftpRemotePath = string.IsNullOrWhiteSpace(txtSftpRemotePath.Text) ? "/" : txtSftpRemotePath.Text.Trim();

            // Options
            _job.Compression.Enabled = chkCompressionEnabled.Checked;
            switch (cboCompressionLevel.SelectedIndex)
            {
                case 0: _job.Compression.Level = CompressionLevel.None; break;
                case 1: _job.Compression.Level = CompressionLevel.Fastest; break;
                case 3: _job.Compression.Level = CompressionLevel.Maximum; break;
                default: _job.Compression.Level = CompressionLevel.Normal; break;
            }
            _job.Compression.EncryptWithPassword = chkEncryptZip.Checked;
            _job.Compression.PasswordProtected = (!_zipPassModified && !string.IsNullOrEmpty(_origZipPassProtected))
                ? _origZipPassProtected
                : SecretProtector.Protect(txtZipPassword.Text);

            // Integrity
            if (_job.Integrity == null) _job.Integrity = new IntegrityOptions();
            _job.Integrity.EnableVss = chkEnableVss.Checked;
            _job.Integrity.CheckFreeDiskSpace = chkCheckDiskSpace.Checked;
            _job.Integrity.VerifySha256Checksum = chkVerifyChecksum.Checked;
            _job.Integrity.NetworkRetryCount = (int)numNetworkRetry.Value;

            // Retention
            _job.Retention.KeepDays = (int)numKeepDays.Value;
            _job.Retention.KeepFullCount = (int)numKeepFullCount.Value;
            int fullEveryN = (int)numFullEveryNIncr.Value;
            _job.Retention.FullBackupEveryNIncrementals = fullEveryN;
            _job.Retention.AutoFullAfterIncrementals = fullEveryN > 0;
            if (rbKeepDays.Checked)
                _job.Retention.Type = RetentionType.KeepDays;
            else if (rbKeepAll.Checked)
                _job.Retention.Type = RetentionType.KeepAll;
            else
                _job.Retention.Type = RetentionType.KeepFullCount;

            // Notification
            _job.Notification.Enabled = chkNotificationEnabled.Checked;
            _job.Notification.Condition = (NotificationCondition)cboNotificationCondition.SelectedIndex;
            _job.Notification.Recipients = txtNotificationRecipients.Text
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Trim())
                .Where(r => !string.IsNullOrEmpty(r))
                .ToList();
            _job.Notification.CustomSubjectPrefix = txtNotificationSubject.Text.Trim();

            // Synchronize all schedules with the job's configured backup mode
            if (_job.Schedules != null)
            {
                foreach (var s in _job.Schedules)
                {
                    s.BackupType = _job.BackupType;
                }
            }

            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { _sourceScanCts?.Cancel(); } catch { }
                try { _ftpTestCts?.Cancel(); _ftpTestCts?.Dispose(); } catch { }
                try { _debounceTimer?.Stop(); _debounceTimer?.Dispose(); } catch { }
                _uiFont?.Dispose();
                _stepBoldFont?.Dispose();
                _stepRegularFont?.Dispose();
                _finishBoldFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class ScheduleEditDialog : Form
    {
        private readonly ScheduleDefinition _schedule;
        private readonly BackupType _jobBackupType;
        private readonly bool _isNew;

        private CheckBox chkEnabled;
        private ComboBox cboIntervalType;

        private FlowLayoutPanel pnlTimeFormat;
        private RadioButton rbTime24h;
        private RadioButton rbTime12h;

        private Panel pnlDaily;
        private Panel pnlWeekly;
        private Panel pnlMonthly;
        private Panel pnlRepeat;
        private Panel pnlOnce;

        private DateTimePicker dtpTimeOfDay;
        private DateTimePicker dtpTimeOfDayWeekly;
        private DateTimePicker dtpTimeOfDayMonthly;
        private CheckedListBox clbDaysOfWeek;
        private NumericUpDown numDayOfMonth;
        private NumericUpDown numRepeatInterval;
        private DateTimePicker dtpRepeatStart;
        private DateTimePicker dtpRepeatEnd;
        private DateTimePicker dtpOnce;

        private bool _isSyncingTime;
        private Font _schedUiFont;
        private Font _schedBoldFont;

        public ScheduleDefinition ResultSchedule => _schedule;

        public ScheduleEditDialog(ScheduleDefinition schedule, BackupType jobBackupType, bool isNew = false)
        {
            _schedule = schedule ?? new ScheduleDefinition();
            _jobBackupType = jobBackupType;
            _isNew = isNew;

            InitializeComponents();
            LoadData();
        }

        private void InitializeComponents()
        {
            _schedUiFont = new Font("Segoe UI", 9.5F);
            _schedBoldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            var uiFont = _schedUiFont;
            var boldFont = _schedBoldFont;

            Text = _isNew
                ? (Strings.IsVi ? "Thêm lịch thực thi sao lưu" : "Add Backup Schedule")
                : (Strings.IsVi ? "Chỉnh sửa lịch thực thi sao lưu" : "Edit Backup Schedule");
            Size = new Size(540, 460);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;

            // 1. Top Mode Banner
            bool isFull = _jobBackupType == BackupType.Full;
            var pnlModeBanner = new Panel
            {
                Location = new Point(20, 14),
                Size = new Size(484, 38),
                BackColor = isFull ? UiTheme.AccentBlueSoft : UiTheme.SuccessSoft
            };
            pnlModeBanner.Paint += (s, e) =>
            {
                Color border = isFull ? Color.FromArgb(180, 210, 245) : UiTheme.SuccessBorder;
                using (var pen = new Pen(border, 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, pnlModeBanner.Width - 1, pnlModeBanner.Height - 1);
                }
            };

            var lblModeTitle = new Label
            {
                Text = "● " + Strings.BackupMode + ": " + (isFull ? Strings.ModeFull : Strings.ModeIncremental),
                Location = new Point(14, 9),
                AutoSize = true,
                Font = boldFont,
                ForeColor = isFull ? Color.FromArgb(0, 76, 153) : UiTheme.SuccessGreen
            };
            pnlModeBanner.Controls.Add(lblModeTitle);

            // 2. Main Schedule Card
            var cardSettings = UiTheme.CreateCard(20, 64, 484, 290);

            var lblInterval = UiTheme.CreateFieldLabel(Strings.IsVi ? "Chu kỳ lặp:" : "Frequency:", 20, 19, uiFont, 92);
            cboIntervalType = new ComboBox
            {
                Location = new Point(118, 17),
                Width = 210,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            if (Strings.IsVi)
            {
                cboIntervalType.Items.AddRange(new object[] {
                    "Một lần (Once)",
                    "Hằng ngày (Daily)",
                    "Hằng tuần (Weekly)",
                    "Hằng tháng (Monthly)",
                    "Lặp định kỳ (Repeat Every)"
                });
            }
            else
            {
                cboIntervalType.Items.AddRange(new object[] {
                    "Once",
                    "Daily",
                    "Weekly",
                    "Monthly",
                    "Repeat Every"
                });
            }
            cboIntervalType.SelectedIndex = 1;

            chkEnabled = new CheckBox
            {
                Text = Strings.IsVi ? "Kích hoạt" : "Enabled",
                Location = new Point(346, 19),
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary
            };

            var divTop = UiTheme.CreateDivider(20, 56, 444);

            // 3. Dedicated row for 12h / 24h format selector (zero overlap/clipping)
            pnlTimeFormat = new FlowLayoutPanel
            {
                Location = new Point(20, 68),
                Size = new Size(444, 28),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Margin = new Padding(0),
                BackColor = UiTheme.CardBack
            };
            var lblTimeFmt = new Label { Text = Strings.IsVi ? "Định dạng giờ:" : "Time format:", AutoSize = true, ForeColor = UiTheme.TextLabel, Margin = new Padding(0, 4, 12, 0) };
            rbTime24h = new RadioButton { Text = Strings.IsVi ? "24 giờ" : "24-hour", AutoSize = true, Checked = true, ForeColor = UiTheme.TextPrimary, Margin = new Padding(0, 2, 16, 0) };
            rbTime12h = new RadioButton { Text = Strings.IsVi ? "12 giờ (AM/PM)" : "12-hour (AM/PM)", AutoSize = true, ForeColor = UiTheme.TextPrimary, Margin = new Padding(0, 2, 0, 0) };
            pnlTimeFormat.Controls.AddRange(new Control[] { lblTimeFmt, rbTime24h, rbTime12h });

            rbTime24h.CheckedChanged += (s, e) => { if (rbTime24h.Checked) UpdateTimePickerFormats(); };
            rbTime12h.CheckedChanged += (s, e) => { if (rbTime12h.Checked) UpdateTimePickerFormats(); };

            pnlDaily = CreateDailyPanel();
            pnlWeekly = CreateWeeklyPanel();
            pnlMonthly = CreateMonthlyPanel();
            pnlRepeat = CreateRepeatPanel();
            pnlOnce = CreateOncePanel();

            foreach (var sub in new[] { pnlDaily, pnlWeekly, pnlMonthly, pnlRepeat, pnlOnce })
            {
                sub.BackColor = UiTheme.CardBack;
                sub.Location = new Point(20, 102);
            }

            cardSettings.Controls.AddRange(new Control[] {
                lblInterval, cboIntervalType, chkEnabled, divTop,
                pnlTimeFormat, pnlDaily, pnlWeekly, pnlMonthly, pnlRepeat, pnlOnce
            });

            cboIntervalType.SelectedIndexChanged += (s, e) =>
            {
                pnlOnce.Visible = cboIntervalType.SelectedIndex == 0;
                pnlDaily.Visible = cboIntervalType.SelectedIndex == 1;
                pnlWeekly.Visible = cboIntervalType.SelectedIndex == 2;
                pnlMonthly.Visible = cboIntervalType.SelectedIndex == 3;
                pnlRepeat.Visible = cboIntervalType.SelectedIndex == 4;
            };

            // 5. Bottom Footer Bar
            var pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 56,
                BackColor = UiTheme.HeaderBack
            };
            pnlFooter.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
                }
            };

            var btnOk = new Button
            {
                Text = Strings.Save,
                Location = new Point(296, 12),
                Size = new Size(106, 32)
            };
            UiTheme.StylePrimaryButton(btnOk, boldFont);

            var btnCancel = new Button
            {
                Text = Strings.Cancel,
                DialogResult = DialogResult.Cancel,
                Location = new Point(410, 12),
                Size = new Size(94, 32)
            };
            UiTheme.StyleSecondaryButton(btnCancel, uiFont);

            btnOk.Click += (s, e) =>
            {
                if (!ValidateSchedule())
                    return;

                SaveData();
                DialogResult = DialogResult.OK;
                Close();
            };

            pnlFooter.Controls.AddRange(new Control[] { btnOk, btnCancel });

            Controls.AddRange(new Control[] {
                pnlModeBanner,
                cardSettings,
                pnlFooter
            });

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private bool ValidateSchedule()
        {
            var type = (ScheduleIntervalType)cboIntervalType.SelectedIndex;
            if (type == ScheduleIntervalType.Weekly)
            {
                bool anyChecked = false;
                for (int i = 0; i < 7; i++)
                {
                    if (clbDaysOfWeek.GetItemChecked(i)) { anyChecked = true; break; }
                }
                if (!anyChecked)
                {
                    MessageBox.Show(this,
                        Strings.IsVi ? "Vui lòng chọn ít nhất một ngày trong tuần." : "Please select at least one day of the week.",
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            else if (type == ScheduleIntervalType.Once)
            {
                if (dtpOnce.Value <= DateTime.Now)
                {
                    var res = MessageBox.Show(this,
                        Strings.IsVi
                            ? "Thời điểm chạy một lần đang nằm trong quá khứ và sẽ không bao giờ kích hoạt.\n\nBạn có muốn quay lại chỉnh sửa thời gian không?"
                            : "The one-time execution timestamp is in the past and will never trigger.\n\nWould you like to go back and adjust the time?",
                        Strings.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (res == DialogResult.Yes)
                        return false;
                }
            }
            return true;
        }

        private void UpdateTimePickerFormats()
        {
            bool is12h = rbTime12h != null && rbTime12h.Checked;
            string timeFormat = is12h ? "hh:mm tt" : "HH:mm";
            int timeWidth = is12h ? 105 : 90;

            if (dtpTimeOfDay != null)
            {
                dtpTimeOfDay.Format = DateTimePickerFormat.Custom;
                dtpTimeOfDay.CustomFormat = timeFormat;
                dtpTimeOfDay.Width = timeWidth;
            }

            if (dtpTimeOfDayWeekly != null)
            {
                dtpTimeOfDayWeekly.Format = DateTimePickerFormat.Custom;
                dtpTimeOfDayWeekly.CustomFormat = timeFormat;
                dtpTimeOfDayWeekly.Width = timeWidth;
            }

            if (dtpTimeOfDayMonthly != null)
            {
                dtpTimeOfDayMonthly.Format = DateTimePickerFormat.Custom;
                dtpTimeOfDayMonthly.CustomFormat = timeFormat;
                dtpTimeOfDayMonthly.Width = timeWidth;
            }

            if (dtpRepeatStart != null)
            {
                dtpRepeatStart.Format = DateTimePickerFormat.Custom;
                dtpRepeatStart.CustomFormat = timeFormat;
                dtpRepeatStart.Width = timeWidth;
            }

            if (dtpRepeatEnd != null)
            {
                dtpRepeatEnd.Format = DateTimePickerFormat.Custom;
                dtpRepeatEnd.CustomFormat = timeFormat;
                dtpRepeatEnd.Width = timeWidth;
            }

            if (dtpOnce != null)
            {
                dtpOnce.Format = DateTimePickerFormat.Custom;
                dtpOnce.CustomFormat = is12h ? "yyyy-MM-dd hh:mm tt" : "yyyy-MM-dd HH:mm";
                dtpOnce.Width = is12h ? 175 : 155;
            }
        }

        private void SyncTimePickers(DateTimePicker source)
        {
            if (_isSyncingTime || source == null) return;
            try
            {
                _isSyncingTime = true;
                var val = source.Value;
                if (dtpTimeOfDay != null && dtpTimeOfDay != source) dtpTimeOfDay.Value = val;
                if (dtpTimeOfDayWeekly != null && dtpTimeOfDayWeekly != source) dtpTimeOfDayWeekly.Value = val;
                if (dtpTimeOfDayMonthly != null && dtpTimeOfDayMonthly != source) dtpTimeOfDayMonthly.Value = val;
            }
            finally
            {
                _isSyncingTime = false;
            }
        }

        private Panel CreateDailyPanel()
        {
            var pnl = new Panel { Size = new Size(445, 190), Visible = true };
            var lblTime = new Label
            {
                Text = Strings.IsVi ? "Thời điểm thực thi:" : "Execution time:",
                Location = new Point(0, 15),
                AutoSize = true,
                Font = _schedBoldFont
            };
            dtpTimeOfDay = new DateTimePicker { Location = new Point(125, 12), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
            dtpTimeOfDay.ValueChanged += (s, e) => SyncTimePickers(dtpTimeOfDay);

            pnl.Controls.AddRange(new Control[] { lblTime, dtpTimeOfDay });
            return pnl;
        }

        private Panel CreateWeeklyPanel()
        {
            var pnl = new Panel { Size = new Size(445, 190), Visible = false };
            var lblTime = new Label
            {
                Text = Strings.IsVi ? "Thời điểm thực thi:" : "Execution time:",
                Location = new Point(0, 12),
                AutoSize = true,
                Font = _schedBoldFont
            };
            dtpTimeOfDayWeekly = new DateTimePicker { Location = new Point(125, 10), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
            dtpTimeOfDayWeekly.ValueChanged += (s, e) => SyncTimePickers(dtpTimeOfDayWeekly);

            var lblDays = new Label
            {
                Text = Strings.IsVi ? "Ngày thực thi trong tuần:" : "Days of the week:",
                Location = new Point(0, 45),
                AutoSize = true,
                Font = _schedBoldFont
            };
            clbDaysOfWeek = new CheckedListBox
            {
                Location = new Point(0, 68),
                Size = new Size(440, 85),
                MultiColumn = true,
                ColumnWidth = 105,
                CheckOnClick = true
            };
            if (Strings.IsVi)
            {
                clbDaysOfWeek.Items.AddRange(new object[] { "Chủ nhật", "Thứ Hai", "Thứ Ba", "Thứ Tư", "Thứ Năm", "Thứ Sáu", "Thứ Bảy" });
            }
            else
            {
                clbDaysOfWeek.Items.AddRange(new object[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" });
            }

            var btnWeekdays = new LinkLabel { Text = Strings.IsVi ? "Chọn T2 - T6" : "Weekdays (Mon-Fri)", Location = new Point(220, 46), AutoSize = true };
            btnWeekdays.LinkClicked += (s, e) =>
            {
                for (int i = 0; i < 7; i++)
                    clbDaysOfWeek.SetItemChecked(i, i >= 1 && i <= 5);
            };

            var btnAllWeek = new LinkLabel { Text = Strings.IsVi ? "Chọn cả tuần" : "All Week", Location = new Point(340, 46), AutoSize = true };
            btnAllWeek.LinkClicked += (s, e) =>
            {
                for (int i = 0; i < 7; i++)
                    clbDaysOfWeek.SetItemChecked(i, true);
            };

            pnl.Controls.AddRange(new Control[] { lblTime, dtpTimeOfDayWeekly, lblDays, btnWeekdays, btnAllWeek, clbDaysOfWeek });
            return pnl;
        }

        private Panel CreateMonthlyPanel()
        {
            var pnl = new Panel { Size = new Size(445, 190), Visible = false };
            var lblDay = new Label
            {
                Text = Strings.IsVi ? "Ngày trong tháng (1 - 31):" : "Day of month (1 - 31):",
                Location = new Point(0, 15),
                AutoSize = true,
                Font = _schedBoldFont
            };
            numDayOfMonth = new NumericUpDown { Location = new Point(175, 12), Width = 65, Minimum = 1, Maximum = 31, Value = 1 };

            var lblTime = new Label
            {
                Text = Strings.IsVi ? "Thời điểm thực thi:" : "Execution time:",
                Location = new Point(0, 52),
                AutoSize = true,
                Font = _schedBoldFont
            };
            dtpTimeOfDayMonthly = new DateTimePicker { Location = new Point(175, 48), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 90 };
            dtpTimeOfDayMonthly.ValueChanged += (s, e) => SyncTimePickers(dtpTimeOfDayMonthly);

            pnl.Controls.AddRange(new Control[] { lblDay, numDayOfMonth, lblTime, dtpTimeOfDayMonthly });
            return pnl;
        }

        private Panel CreateRepeatPanel()
        {
            var pnl = new Panel { Size = new Size(445, 190), Visible = false };
            var lblEvery = new Label
            {
                Text = Strings.IsVi ? "Chu kỳ lặp lại:" : "Repeat every:",
                Location = new Point(0, 15),
                AutoSize = true,
                Font = _schedBoldFont
            };
            numRepeatInterval = new NumericUpDown { Location = new Point(115, 12), Width = 70, Minimum = 1, Maximum = 1440, Value = 60 };
            var lblUnit = new Label { Text = Strings.IsVi ? "phút" : "minutes", Location = new Point(190, 15), AutoSize = true };

            var lblRange = new Label
            {
                Text = Strings.IsVi ? "Trong khung giờ:" : "Between hours:",
                Location = new Point(0, 52),
                AutoSize = true,
                Font = _schedBoldFont
            };
            dtpRepeatStart = new DateTimePicker { Location = new Point(115, 48), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 105 };
            var lblTo = new Label { Text = Strings.IsVi ? "đến" : "to", Location = new Point(228, 52), AutoSize = true };
            dtpRepeatEnd = new DateTimePicker { Location = new Point(265, 48), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 105 };

            pnl.Controls.AddRange(new Control[] { lblEvery, numRepeatInterval, lblUnit, lblRange, dtpRepeatStart, lblTo, dtpRepeatEnd });
            return pnl;
        }

        private Panel CreateOncePanel()
        {
            var pnl = new Panel { Size = new Size(445, 190), Visible = false };
            var lblOnce = new Label
            {
                Text = Strings.IsVi ? "Thời điểm thực thi:" : "Execution time:",
                Location = new Point(0, 15),
                AutoSize = true,
                Font = _schedBoldFont
            };
            dtpOnce = new DateTimePicker { Location = new Point(125, 12), CustomFormat = "yyyy-MM-dd HH:mm", Format = DateTimePickerFormat.Custom, Width = 155 };

            pnl.Controls.AddRange(new Control[] { lblOnce, dtpOnce });
            return pnl;
        }

        private void LoadData()
        {
            chkEnabled.Checked = _schedule.Enabled;
            cboIntervalType.SelectedIndex = (int)_schedule.IntervalType;

            if (TimeSpan.TryParse(_schedule.TimeOfDay, out var ts))
            {
                var dt = DateTime.Today.Add(ts);
                dtpTimeOfDay.Value = dt;
                if (dtpTimeOfDayWeekly != null) dtpTimeOfDayWeekly.Value = dt;
                if (dtpTimeOfDayMonthly != null) dtpTimeOfDayMonthly.Value = dt;
            }

            for (int i = 0; i < 7; i++)
            {
                clbDaysOfWeek.SetItemChecked(i, _schedule.DaysOfWeek != null && _schedule.DaysOfWeek.Contains(i));
            }

            numDayOfMonth.Value = Math.Max(1, Math.Min(31, _schedule.DayOfMonth));
            numRepeatInterval.Value = Math.Max(1, Math.Min(1440, _schedule.RepeatIntervalMinutes));

            if (TimeSpan.TryParse(_schedule.RepeatStartTime, out var tsStart))
                dtpRepeatStart.Value = DateTime.Today.Add(tsStart);
            if (TimeSpan.TryParse(_schedule.RepeatEndTime, out var tsEnd))
                dtpRepeatEnd.Value = DateTime.Today.Add(tsEnd);

            if (_schedule.RunOnceLocalTime.HasValue)
            {
                var v = _schedule.RunOnceLocalTime.Value;
                if (v < dtpOnce.MinDate) v = dtpOnce.MinDate;
                if (v > dtpOnce.MaxDate) v = dtpOnce.MaxDate;
                dtpOnce.Value = v;
            }
            else if (_isNew)
            {
                dtpOnce.Value = DateTime.Now.AddHours(1);
            }

            UpdateTimePickerFormats();
        }

        private void SaveData()
        {
            _schedule.Name = JobEditDialog.FormatIntervalType((ScheduleIntervalType)cboIntervalType.SelectedIndex);
            _schedule.Enabled = chkEnabled.Checked;
            _schedule.BackupType = _jobBackupType;
            _schedule.IntervalType = (ScheduleIntervalType)cboIntervalType.SelectedIndex;

            if (_schedule.IntervalType == ScheduleIntervalType.Weekly && dtpTimeOfDayWeekly != null)
            {
                _schedule.TimeOfDay = dtpTimeOfDayWeekly.Value.ToString("HH:mm");
            }
            else if (_schedule.IntervalType == ScheduleIntervalType.Monthly && dtpTimeOfDayMonthly != null)
            {
                _schedule.TimeOfDay = dtpTimeOfDayMonthly.Value.ToString("HH:mm");
            }
            else if (dtpTimeOfDay != null)
            {
                _schedule.TimeOfDay = dtpTimeOfDay.Value.ToString("HH:mm");
            }

            _schedule.DaysOfWeek = new List<int>();
            for (int i = 0; i < 7; i++)
            {
                if (clbDaysOfWeek.GetItemChecked(i))
                    _schedule.DaysOfWeek.Add(i);
            }

            _schedule.DayOfMonth = (int)numDayOfMonth.Value;
            _schedule.RepeatIntervalMinutes = (int)numRepeatInterval.Value;
            _schedule.RepeatStartTime = dtpRepeatStart.Value.ToString("HH:mm");
            _schedule.RepeatEndTime = dtpRepeatEnd.Value.ToString("HH:mm");
            _schedule.RunOnceLocalTime = dtpOnce.Value;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _schedUiFont?.Dispose();
                _schedBoldFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

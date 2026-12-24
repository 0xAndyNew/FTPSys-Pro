using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;
using FtpSysPro.Core.Config;
using Newtonsoft.Json;

namespace FtpSysPro.Manager.UI
{
    public class RestoreWizardDialog : Form
    {
        private readonly List<BackupJob> _jobs;
        private readonly PipeClient _pipeClient;
        private readonly ConfigStore _configStore;

        // Source Mode Radios
        private FlowLayoutPanel pnlRadios;
        private RadioButton rdoJob;
        private RadioButton rdoFolder;
        private RadioButton rdoRemote;

        // Job Source Panel
        private Panel pnlJob;
        private ComboBox cboJob;

        // Folder Source Panel
        private Panel pnlFolder;
        private TextBox txtSourceFolder;
        private Button btnBrowseSource;
        private Button btnScanFolder;

        // Remote FTP/SFTP Source Panel
        private Panel pnlRemote;
        private ComboBox cboRemoteProto;
        private TextBox txtRemoteHost;
        private NumericUpDown numRemotePort;
        private TextBox txtRemoteUser;
        private TextBox txtRemotePass;
        private TextBox txtRemotePath;
        private ComboBox cboRemoteFtpEnc;
        private CheckBox chkRemoteFtpPassive;
        private TextBox txtRemoteSftpKey;
        private Button btnBrowseRemoteKey;
        private Button btnRemoteScan;

        // Step 2: Restore Points
        private ListView lvBackupSets;

        // Step 3: Target & Options
        private TextBox txtTargetFolder;
        private Button btnBrowseTarget;
        private bool _targetManuallyEdited;
        private bool _isSettingTargetProgrammatically;
        private CheckBox chkSelectiveFolder;
        private Label lblSelectedSubFoldersCount;
        private ListView lvSelectiveFolders;
        private Button btnBrowseSubFolder;
        private Button btnRemoveSubFolder;
        private Button btnClearSubFolder;
        private List<string> _selectedRestoreItems = new List<string>();
        private bool _allRestoreItemsSelected;
        private ZipRestorePreview _zipPreview;
        private Dictionary<string, string> _selectedFileVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private System.Threading.CancellationTokenSource _previewCts;

        private Dictionary<string, SubFolderStats> _folderStats = new Dictionary<string, SubFolderStats>(StringComparer.OrdinalIgnoreCase);
        private CheckBox chkOverwrite;
        private TextBox txtPassword;
        private Label lblPassword;

        // Progress & Execution
        private ProgressBar progressBar;
        private Label lblStatus;
        private Button btnRestore;
        private Button btnCancel;
        private Button btnViewLogs;

        private List<BackupSetManifest> _loadedSets = new List<BackupSetManifest>();
        private System.Threading.CancellationTokenSource _scanCts;
        private System.Threading.CancellationTokenSource _restoreCts;
        private int _scanRequestId;
        private bool _isInitializing;
        private bool _isRestoring;

        private Font _uiFont;
        private Font _boldFont;
        private Font _smallFont;
        private Font _smallBoldFont;
        private ContextMenuStrip _lvMenu;

        public RestoreWizardDialog(List<BackupJob> jobs, PipeClient pipeClient, string preselectedJobId = null, ConfigStore configStore = null)
        {
            _jobs = jobs ?? new List<BackupJob>();
            _pipeClient = pipeClient;
            _configStore = configStore ?? new ConfigStore();

            _isInitializing = true;
            try
            {
                InitializeComponents();
                PopulateJobs(preselectedJobId);
            }
            finally
            {
                _isInitializing = false;
            }

            Shown += async (s, e) =>
            {
                if (rdoJob.Checked && cboJob.Items.Count > 0 && cboJob.SelectedIndex >= 0)
                {
                    await LoadBackupSetsForSelectedJobAsync();
                }
            };
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9.5F);
            _boldFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _smallFont = new Font("Segoe UI", 8.5F);
            _smallBoldFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);

            Text = Strings.AppName + " - " + Strings.Restore;
            ClientSize = new Size(820, 730);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;
            Font = _uiFont;

            FormClosing += (s, e) =>
            {
                if (_isRestoring)
                {
                    var confirm = MessageBox.Show(this,
                        Strings.IsVi
                            ? "Quá trình phục hồi đang diễn ra. Bạn có muốn hủy quá trình phục hồi không?"
                            : "A restoration is currently in progress. Do you want to cancel it?",
                        Strings.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);

                    e.Cancel = true;
                    if (confirm == DialogResult.Yes)
                    {
                        try { _restoreCts?.Cancel(); } catch { }
                        lblStatus.Text = Strings.IsVi ? "Đang hủy phục hồi..." : "Cancelling restoration...";
                    }
                }
            };
            FormClosed += (s, e) => ClearRestorePreview();

            const int cardX = 16;
            const int cardW = 788;
            const int innerX = 16;
            const int innerW = cardW - 32;

            // ==========================================
            // Step 1: Nguồn phục hồi (Restoration Source)
            // ==========================================
            var cardSource = UiTheme.CreateCard(cardX, 14, cardW, 146);
            var lblSource = UiTheme.CreateSectionTitle(Strings.RestoreSource, innerX, 12, _boldFont);
            lblSource.UseMnemonic = false;
            var divSource = UiTheme.CreateDivider(innerX, 36, innerW);

            pnlRadios = new FlowLayoutPanel
            {
                Location = new Point(innerX, 44),
                Size = new Size(innerW, 26),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = false,
                BackColor = UiTheme.CardBack
            };

            rdoJob = new RadioButton
            {
                Text = Strings.RestoreFromJob,
                AutoSize = true,
                Checked = true,
                ForeColor = UiTheme.TextPrimary,
                UseMnemonic = false,
                Margin = new Padding(0, 0, 22, 0)
            };
            rdoFolder = new RadioButton
            {
                Text = Strings.RestoreFromFolder,
                AutoSize = true,
                ForeColor = UiTheme.TextPrimary,
                UseMnemonic = false,
                Margin = new Padding(0, 0, 22, 0)
            };
            rdoRemote = new RadioButton
            {
                Text = Strings.RestoreFromRemote,
                AutoSize = true,
                ForeColor = UiTheme.TextPrimary,
                UseMnemonic = false,
                Margin = new Padding(0, 0, 0, 0)
            };

            rdoJob.CheckedChanged += (s, e) => UpdateSourceModeUi();
            rdoFolder.CheckedChanged += (s, e) => UpdateSourceModeUi();
            rdoRemote.CheckedChanged += (s, e) => UpdateSourceModeUi();

            pnlRadios.Controls.AddRange(new Control[] { rdoJob, rdoFolder, rdoRemote });

            // Panel 1: Job
            pnlJob = new Panel { Location = new Point(innerX, 74), Size = new Size(innerW, 62), Visible = true, BackColor = UiTheme.CardBack };
            var lblSelectJob = UiTheme.CreateFieldLabel(Strings.IsVi ? "Chọn Job:" : "Select Job:", 0, 5, _uiFont, 84);
            cboJob = new ComboBox { Location = new Point(88, 3), Width = 668, DropDownStyle = ComboBoxStyle.DropDownList };
            cboJob.SelectedIndexChanged += async (s, e) =>
            {
                if (_isInitializing) return;
                await LoadBackupSetsForSelectedJobAsync();
            };
            pnlJob.Controls.AddRange(new Control[] { lblSelectJob, cboJob });

            // Panel 2: Folder
            pnlFolder = new Panel { Location = new Point(innerX, 74), Size = new Size(innerW, 62), Visible = false, BackColor = UiTheme.CardBack };
            var lblFolder = UiTheme.CreateFieldLabel(Strings.IsVi ? "Thư mục:" : "Directory:", 0, 5, _uiFont, 84);
            txtSourceFolder = new TextBox { Location = new Point(88, 3), Width = 414 };
            txtSourceFolder.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    btnScanFolder.PerformClick();
                }
            };

            btnBrowseSource = new Button { Text = Strings.Browse, Location = new Point(510, 2), Size = new Size(96, 27) };
            UiTheme.StyleSecondaryButton(btnBrowseSource, _uiFont);
            btnBrowseSource.Click += async (s, e) =>
            {
                var folder = FolderBrowserEx.SelectFolder(this, txtSourceFolder.Text, Strings.IsVi ? "Chọn thư mục chứa các bản sao lưu" : "Select folder containing backup sets");
                if (!string.IsNullOrEmpty(folder))
                {
                    txtSourceFolder.Text = folder;
                    await LoadBackupSetsForFolderAsync();
                }
            };
            btnScanFolder = new Button { Text = Strings.RestoreScan, Location = new Point(614, 2), Size = new Size(142, 27), UseMnemonic = false };
            UiTheme.StyleAccentOutlineButton(btnScanFolder, _uiFont);
            btnScanFolder.Click += async (s, e) => await LoadBackupSetsForFolderAsync();
            var lblFolderHint = new Label
            {
                Text = Strings.IsVi ? "Chọn thư mục trên máy tính, ổ cứng USB hoặc chia sẻ mạng UNC chứa dữ liệu sao lưu." : "Select a local directory, USB drive, or UNC share containing backup sets.",
                Location = new Point(88, 34),
                AutoSize = true,
                Font = _smallFont,
                ForeColor = UiTheme.TextMuted
            };
            pnlFolder.Controls.AddRange(new Control[] { lblFolder, txtSourceFolder, btnBrowseSource, btnScanFolder, lblFolderHint });

            // Panel 3: Remote FTP/SFTP (with FTPS encryption, Passive mode, and SFTP Key support)
            pnlRemote = new Panel { Location = new Point(innerX, 74), Size = new Size(innerW, 64), Visible = false, BackColor = UiTheme.CardBack };
            var lblProto = UiTheme.CreateFieldLabel(Strings.IsVi ? "Giao thức:" : "Proto:", 0, 5, _uiFont);
            cboRemoteProto = new ComboBox { Location = new Point(74, 2), Width = 96, DropDownStyle = ComboBoxStyle.DropDownList };
            cboRemoteProto.Items.AddRange(new object[] { "FTP / FTPS", "SFTP" });
            cboRemoteProto.SelectedIndex = 0;

            var lblHost = UiTheme.CreateFieldLabel("Host:", 178, 5, _uiFont);
            txtRemoteHost = new TextBox { Location = new Point(218, 2), Width = 148 };

            var lblPort = UiTheme.CreateFieldLabel("Port:", 374, 5, _uiFont);
            numRemotePort = new NumericUpDown { Location = new Point(410, 2), Width = 58, Minimum = 1, Maximum = 65535, Value = 21 };

            var lblUser = UiTheme.CreateFieldLabel("User:", 476, 5, _uiFont);
            txtRemoteUser = new TextBox { Location = new Point(514, 2), Width = 96 };

            var lblPass = UiTheme.CreateFieldLabel("Pass:", 618, 5, _uiFont);
            txtRemotePass = new TextBox { Location = new Point(656, 2), Width = 100, UseSystemPasswordChar = true };

            var lblRemotePath = UiTheme.CreateFieldLabel(Strings.IsVi ? "Đường dẫn:" : "Path:", 0, 36, _uiFont);
            txtRemotePath = new TextBox { Location = new Point(74, 33), Width = 166, Text = "/" };

            cboRemoteFtpEnc = new ComboBox { Location = new Point(248, 33), Width = 160, DropDownStyle = ComboBoxStyle.DropDownList };
            cboRemoteFtpEnc.Items.AddRange(new object[] { "FTP (Plain)", "FTPS (Explicit TLS)", "FTPS (Implicit TLS)" });
            cboRemoteFtpEnc.SelectedIndex = 0;

            chkRemoteFtpPassive = new CheckBox { Text = "Passive", Location = new Point(418, 35), AutoSize = true, Checked = true, ForeColor = UiTheme.TextPrimary };

            txtRemoteSftpKey = new TextBox { Location = new Point(248, 33), Width = 204, Visible = false };
            btnBrowseRemoteKey = new Button { Text = "Key...", Location = new Point(458, 32), Size = new Size(64, 27), Visible = false };
            UiTheme.StyleSecondaryButton(btnBrowseRemoteKey, _uiFont);
            btnBrowseRemoteKey.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog { Title = "Select SFTP Private Key" })
                {
                    if (ofd.ShowDialog(this) == DialogResult.OK)
                        txtRemoteSftpKey.Text = ofd.FileName;
                }
            };

            cboRemoteProto.SelectedIndexChanged += (s, e) =>
            {
                bool isSftp = cboRemoteProto.SelectedIndex == 1;
                numRemotePort.Value = isSftp ? 22 : 21;
                cboRemoteFtpEnc.Visible = !isSftp;
                chkRemoteFtpPassive.Visible = !isSftp;
                txtRemoteSftpKey.Visible = isSftp;
                btnBrowseRemoteKey.Visible = isSftp;
            };

            btnRemoteScan = new Button
            {
                Text = Strings.RestoreConnectAndScan,
                Location = new Point(606, 32),
                Size = new Size(150, 28),
                UseMnemonic = false
            };
            UiTheme.StyleAccentOutlineButton(btnRemoteScan, _uiFont);
            btnRemoteScan.Click += async (s, e) => await LoadBackupSetsForRemoteAsync();

            pnlRemote.Controls.AddRange(new Control[] {
                lblProto, cboRemoteProto,
                lblHost, txtRemoteHost,
                lblPort, numRemotePort,
                lblUser, txtRemoteUser,
                lblPass, txtRemotePass,
                lblRemotePath, txtRemotePath,
                cboRemoteFtpEnc, chkRemoteFtpPassive,
                txtRemoteSftpKey, btnBrowseRemoteKey,
                btnRemoteScan
            });

            cardSource.Controls.AddRange(new Control[] { lblSource, divSource, pnlRadios, pnlJob, pnlFolder, pnlRemote });

            // ==========================================
            // Step 2: Lựa chọn điểm phục hồi (Restore Point)
            // ==========================================
            var cardSets = UiTheme.CreateCard(cardX, 170, cardW, 198);
            var lblSets = UiTheme.CreateSectionTitle(
                Strings.IsVi ? "2. Lựa chọn điểm phục hồi cần khôi phục (Full & Incremental):" : "2. Select Restore Point to restore (Full & Incremental):",
                innerX, 12, _boldFont);
            lblSets.UseMnemonic = false;
            var divSets = UiTheme.CreateDivider(innerX, 36, innerW);

            lvBackupSets = new ListView
            {
                Location = new Point(innerX, 46),
                Size = new Size(innerW, 140),
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false,
                GridLines = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                ForeColor = UiTheme.TextPrimary,
                Font = _uiFont
            };
            lvBackupSets.Columns.Add(Strings.IsVi ? "Thời điểm tạo" : "Created (Local)", 145);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Chế độ" : "Mode", 88);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Mã điểm phục hồi" : "Restore Point ID", 240);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Số tệp" : "Files", 65);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Dung lượng" : "Size", 95);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Định dạng" : "Format", 102);
            lvBackupSets.DoubleClick += async (s, e) =>
            {
                if (lvBackupSets.SelectedItems.Count == 0 || _isRestoring) return;
                if (chkSelectiveFolder.Checked)
                    await OpenRestoreItemPickerAsync();
                else
                    chkSelectiveFolder.Checked = true;
            };

            lvBackupSets.SelectedIndexChanged += (s, e) =>
            {
                btnRestore.Enabled = !_isRestoring && lvBackupSets.SelectedItems.Count > 0;
                ClearRestorePreview();
                _selectedRestoreItems.Clear();
                _folderStats.Clear();
                if (chkSelectiveFolder != null && chkSelectiveFolder.Checked)
                {
                    chkSelectiveFolder.Checked = false;
                }
                UpdateFolderSelectionDisplay();

                if (lvBackupSets.SelectedItems.Count > 0 && (!_targetManuallyEdited || string.IsNullOrWhiteSpace(txtTargetFolder.Text)))
                {
                    var set = lvBackupSets.SelectedItems[0].Tag as BackupSetManifest;
                    var safeName = ConfigStore.Sanitize(!string.IsNullOrEmpty(set?.JobName) ? set.JobName : "Restored");
                    _isSettingTargetProgrammatically = true;
                    try
                    {
                        txtTargetFolder.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Restored_" + safeName);
                    }
                    finally
                    {
                        _isSettingTargetProgrammatically = false;
                    }
                }
            };

            cardSets.Controls.AddRange(new Control[] { lblSets, divSets, lvBackupSets });

            // ==========================================
            // Step 3: Cấu hình phục hồi & Thư mục đích
            // ==========================================
            var cardConfig = UiTheme.CreateCard(cardX, 378, cardW, 240);
            var lblTarget = UiTheme.CreateSectionTitle(
                Strings.IsVi ? "3. Cấu hình phục hồi dữ liệu:" : "3. Restoration Configuration:",
                innerX, 12, _boldFont);
            lblTarget.UseMnemonic = false;
            var divTarget = UiTheme.CreateDivider(innerX, 36, innerW);

            var lblTargetDir = UiTheme.CreateFieldLabel(Strings.IsVi ? "Thư mục đích (*):" : "Target Folder (*):", innerX, 50, _uiFont, 122);
            txtTargetFolder = new TextBox { Location = new Point(142, 47), Width = 508 };
            txtTargetFolder.TextChanged += (s, e) =>
            {
                if (!_isSettingTargetProgrammatically)
                    _targetManuallyEdited = !string.IsNullOrWhiteSpace(txtTargetFolder.Text);
            };
            btnBrowseTarget = new Button { Text = Strings.Browse, Location = new Point(658, 46), Size = new Size(114, 28) };
            UiTheme.StyleSecondaryButton(btnBrowseTarget, _uiFont);
            btnBrowseTarget.Click += (s, e) =>
            {
                var folder = FolderBrowserEx.SelectFolder(this, txtTargetFolder.Text, Strings.IsVi ? "Chọn thư mục đích tiếp nhận dữ liệu phục hồi" : "Select target directory for data restoration");
                if (!string.IsNullOrEmpty(folder))
                {
                    txtTargetFolder.Text = folder;
                    _targetManuallyEdited = true;
                }
            };

            chkSelectiveFolder = new CheckBox
            {
                Location = new Point(innerX, 84),
                AutoSize = true,
                ForeColor = UiTheme.TextPrimary,
                UseMnemonic = false
            };

            lblSelectedSubFoldersCount = new Label
            {
                Text = "",
                Location = new Point(260, 86),
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = UiTheme.AccentBlue,
                UseMnemonic = false
            };

            lvSelectiveFolders = new ListView
            {
                Location = new Point(innerX, 110),
                Size = new Size(634, 86),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = true,
                ShowItemToolTips = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Font = _uiFont,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.White,
                Enabled = false
            };
            lvSelectiveFolders.Columns.Add(Strings.IsVi ? "Đường dẫn nguồn" : "Source Path", 448);
            lvSelectiveFolders.Columns.Add(Strings.IsVi ? "Dung lượng" : "Size", 164);

            btnBrowseSubFolder = new Button
            {
                Text = Strings.SelectSubFolderBrowse,
                Location = new Point(658, 110),
                Size = new Size(114, 26),
                Enabled = false,
                UseMnemonic = false
            };
            UiTheme.StyleAccentOutlineButton(btnBrowseSubFolder, _uiFont);
            btnBrowseSubFolder.Click += async (s, e) => await OpenRestoreItemPickerAsync();

            btnRemoveSubFolder = new Button
            {
                Text = Strings.DeselectSelectedFolder,
                Location = new Point(658, 140),
                Size = new Size(114, 26),
                Enabled = false,
                UseMnemonic = false
            };
            UiTheme.StyleSecondaryButton(btnRemoveSubFolder, _uiFont);
            btnRemoveSubFolder.Click += (s, e) => RemoveSelectedSubFolder();

            btnClearSubFolder = new Button
            {
                Text = Strings.ClearAllSelectedFolders,
                Location = new Point(658, 170),
                Size = new Size(114, 26),
                Enabled = false,
                UseMnemonic = false
            };
            UiTheme.StyleSecondaryButton(btnClearSubFolder, _uiFont);
            btnClearSubFolder.Click += (s, e) => ClearAllSubFolders();

            lvSelectiveFolders.DoubleClick += async (s, e) =>
            {
                if (btnBrowseSubFolder.Enabled)
                {
                    await OpenRestoreItemPickerAsync();
                }
            };

            lvSelectiveFolders.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)
                {
                    RemoveSelectedSubFolder();
                    e.Handled = true;
                }
            };

            _lvMenu = new ContextMenuStrip
            {
                Font = _uiFont,
                Renderer = new ModernToolStripRenderer()
            };
            var mnuRemoveItem = new ToolStripMenuItem(Strings.IsVi ? "Bỏ chọn mục này" : "Remove selected item", null, (s, e) => RemoveSelectedSubFolder());
            var mnuClearAllItems = new ToolStripMenuItem(Strings.IsVi ? "Xóa tất cả danh sách" : "Clear all", null, (s, e) => ClearAllSubFolders());
            _lvMenu.Items.AddRange(new ToolStripItem[] { mnuRemoveItem, new ToolStripSeparator(), mnuClearAllItems });
            lvSelectiveFolders.ContextMenuStrip = _lvMenu;

            chkSelectiveFolder.CheckedChanged += async (s, e) =>
            {
                if (chkSelectiveFolder.Checked)
                {
                    UpdateFolderSelectionDisplay();
                    if (_selectedRestoreItems.Count == 0 && lvBackupSets.SelectedItems.Count > 0)
                    {
                        await OpenRestoreItemPickerAsync();
                    }
                }
                else
                {
                    _selectedRestoreItems.Clear();
                    _selectedFileVersions.Clear();
                    _allRestoreItemsSelected = false;
                    UpdateFolderSelectionDisplay();
                }
            };

            chkOverwrite = new CheckBox
            {
                Text = Strings.IsVi ? "Ghi đè tệp nếu đã tồn tại ở thư mục đích" : "Overwrite existing files in target directory",
                Location = new Point(innerX, 206),
                AutoSize = true,
                Checked = false,
                ForeColor = UiTheme.TextPrimary
            };

            lblPassword = UiTheme.CreateFieldLabel(
                Strings.IsVi ? "Mật khẩu giải mã (AES-256):" : "Decryption Password:",
                368, 207, _uiFont);
            txtPassword = new TextBox { Location = new Point(550, 204), Width = 222, UseSystemPasswordChar = true };

            cardConfig.Controls.AddRange(new Control[] {
                lblTarget, divTarget,
                lblTargetDir, txtTargetFolder, btnBrowseTarget,
                chkSelectiveFolder, lblSelectedSubFoldersCount,
                lvSelectiveFolders, btnBrowseSubFolder, btnRemoveSubFolder, btnClearSubFolder,
                chkOverwrite, lblPassword, txtPassword
            });

            // ==========================================
            // Step 4: Tiến độ & Thanh hành động (Footer)
            // ==========================================
            progressBar = new ProgressBar { Location = new Point(cardX, 626), Size = new Size(cardW, 14), Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 0, Visible = false };
            lblStatus = new Label
            {
                Location = new Point(cardX, 644),
                Size = new Size(cardW, 22),
                AutoSize = false,
                Text = "",
                Font = _smallFont,
                ForeColor = UiTheme.TextMuted
            };

            var pnlFooter = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 58,
                BackColor = UiTheme.HeaderBack
            };
            pnlFooter.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
                }
            };

            btnViewLogs = new Button
            {
                Text = Strings.ViewRestoreLogs,
                Location = new Point(cardX, 12),
                Size = new Size(165, 34),
                UseMnemonic = false
            };
            UiTheme.StyleSecondaryButton(btnViewLogs, _uiFont);
            btnViewLogs.Click += (s, e) =>
            {
                using (var dlg = new LogViewerDialog(_configStore, null, null, "restore.log"))
                {
                    dlg.ShowDialog(this);
                }
            };

            btnRestore = new Button
            {
                Location = new Point(512, 12),
                Size = new Size(184, 34),
                Enabled = false,
                UseMnemonic = false
            };
            UiTheme.StylePrimaryButton(btnRestore, _boldFont);

            void SyncRestoreButtonStyle()
            {
                if (btnRestore.Enabled)
                {
                    btnRestore.BackColor = UiTheme.AccentBlue;
                    btnRestore.ForeColor = Color.White;
                    btnRestore.FlatAppearance.BorderSize = 0;
                }
                else
                {
                    btnRestore.BackColor = Color.FromArgb(229, 234, 241);
                    btnRestore.ForeColor = UiTheme.TextMuted;
                    btnRestore.FlatAppearance.BorderSize = 1;
                    btnRestore.FlatAppearance.BorderColor = UiTheme.CardBorder;
                }
            }
            btnRestore.EnabledChanged += (s, e) => SyncRestoreButtonStyle();
            SyncRestoreButtonStyle();

            btnCancel = new Button { Text = Strings.Close, Location = new Point(704, 12), Size = new Size(100, 34) };
            UiTheme.StyleSecondaryButton(btnCancel, _uiFont);
            btnCancel.Click += (s, e) =>
            {
                if (_isRestoring)
                {
                    try { _restoreCts?.Cancel(); } catch { }
                    btnCancel.Enabled = false;
                    lblStatus.Text = Strings.IsVi ? "Đang hủy phục hồi..." : "Cancelling restoration...";
                }
                else
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };

            btnRestore.Click += async (s, e) => await ExecuteRestoreAsync();

            pnlFooter.Controls.AddRange(new Control[] { btnViewLogs, btnRestore, btnCancel });

            Controls.AddRange(new Control[] {
                cardSource,
                cardSets,
                cardConfig,
                progressBar, lblStatus,
                pnlFooter
            });

            foreach (var sourceField in new[] { txtSourceFolder, txtRemoteHost, txtRemoteUser, txtRemotePass,
                txtRemotePath, txtRemoteSftpKey })
                sourceField.TextChanged += (s, e) => InvalidateRestorePoints();
            numRemotePort.ValueChanged += (s, e) => InvalidateRestorePoints();
            cboRemoteProto.SelectedIndexChanged += (s, e) => InvalidateRestorePoints();
            cboRemoteFtpEnc.SelectedIndexChanged += (s, e) => InvalidateRestorePoints();
            chkRemoteFtpPassive.CheckedChanged += (s, e) => InvalidateRestorePoints();
            UpdateFolderSelectionDisplay();
        }

        private void InvalidateRestorePoints()
        {
            _scanRequestId++;
            try { _scanCts?.Cancel(); } catch { }
            lvBackupSets.Items.Clear();
            ClearRestorePreview();
        }

        private void RemoveSelectedSubFolder()
        {
            if (_allRestoreItemsSelected)
            {
                ClearAllSubFolders();
                return;
            }
            if (lvSelectiveFolders.SelectedItems.Count > 0)
            {
                var toRemove = new List<string>();
                foreach (ListViewItem item in lvSelectiveFolders.SelectedItems)
                {
                    toRemove.Add((string)item.Tag);
                }

                foreach (var p in toRemove)
                {
                    _selectedRestoreItems.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                    _selectedFileVersions.Remove(p);
                }

                UpdateFolderSelectionDisplay();
            }
            else if (_selectedRestoreItems.Count == 1)
            {
                _selectedRestoreItems.Clear();
                _selectedFileVersions.Clear();
                UpdateFolderSelectionDisplay();
            }
            else if (_selectedRestoreItems.Count > 1)
            {
                MessageBox.Show(this,
                    Strings.IsVi
                        ? "Vui lòng chọn mục cần bỏ trong danh sách."
                        : "Select an item in the list to remove it.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ClearAllSubFolders()
        {
            if (_selectedRestoreItems.Count == 0 && !_allRestoreItemsSelected) return;

            if (_selectedRestoreItems.Count > 1 && !_allRestoreItemsSelected)
            {
                if (MessageBox.Show(this,
                    Strings.IsVi
                        ? "Bạn có muốn bỏ chọn tất cả các mục khôi phục không?"
                        : "Clear all selected restore items?",
                    Strings.IsVi ? "Xác nhận" : "Confirm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    return;
                }
            }

            _selectedRestoreItems.Clear();
            _selectedFileVersions.Clear();
            _allRestoreItemsSelected = false;
            UpdateFolderSelectionDisplay();
        }

        private void UpdateFolderSelectionDisplay()
        {
            chkSelectiveFolder.Text = Strings.IsVi ? "Chỉ khôi phục tệp và thư mục đã chọn" : "Restore only selected files and folders";
            btnRestore.Text = chkSelectiveFolder.Checked && !_allRestoreItemsSelected
                ? (Strings.IsVi ? "Khôi phục mục đã chọn" : "Restore Selected Items")
                : (Strings.IsVi ? "Khôi phục toàn bộ" : "Restore All Data");
            lvSelectiveFolders.Items.Clear();
            lblSelectedSubFoldersCount.Location = new Point(chkSelectiveFolder.Right + 10, chkSelectiveFolder.Top + 2);

            if (!chkSelectiveFolder.Checked)
            {
                lblSelectedSubFoldersCount.Text = "";
                lvSelectiveFolders.Enabled = false;
                btnBrowseSubFolder.Enabled = false;
                btnRemoveSubFolder.Enabled = false;
                btnClearSubFolder.Enabled = false;
                return;
            }

            lvSelectiveFolders.Enabled = true;
            btnBrowseSubFolder.Enabled = true;
            btnRemoveSubFolder.Enabled = _allRestoreItemsSelected || _selectedRestoreItems.Count > 0;
            btnClearSubFolder.Enabled = btnRemoveSubFolder.Enabled;

            if (_allRestoreItemsSelected)
            {
                var row = new ListViewItem(Strings.IsVi ? "Toàn bộ dữ liệu" : "All data")
                {
                    ForeColor = Color.FromArgb(10, 80, 180),
                    Font = _boldFont
                };
                row.SubItems.Add(_folderStats.TryGetValue(string.Empty, out var totalStats)
                    ? totalStats.GetSizeDisplay(Strings.IsVi)
                    : "-");
                lvSelectiveFolders.Items.Add(row);
                lblSelectedSubFoldersCount.Text = Strings.IsVi ? "Đã chọn toàn bộ" : "All selected";
                lblSelectedSubFoldersCount.ForeColor = row.ForeColor;
                return;
            }

            long totalBytes = 0;
            int totalFiles = 0;

            foreach (var folder in _selectedRestoreItems)
            {
                var item = new ListViewItem(folder.Replace('/', '\\')) { Tag = folder };
                if (_selectedFileVersions.TryGetValue(folder, out var backupId))
                    item.ToolTipText = backupId;
                item.ForeColor = Color.FromArgb(10, 80, 180);
                item.Font = _boldFont;

                if (_folderStats.TryGetValue(folder, out var st) && (st.SizeBytes > 0 || st.FileCount > 0))
                {
                    totalBytes += st.SizeBytes;
                    totalFiles += st.FileCount;
                    item.SubItems.Add(st.GetSizeDisplay(Strings.IsVi));
                }
                else
                {
                    item.SubItems.Add("-");
                }

                lvSelectiveFolders.Items.Add(item);
            }

            if (_selectedRestoreItems.Count == 0)
            {
                lblSelectedSubFoldersCount.Text = Strings.IsVi
                    ? "(Chưa chọn - Bấm 'Chọn mục...' để chọn)"
                    : "(None selected - Click 'Browse...')";
                lblSelectedSubFoldersCount.ForeColor = UiTheme.TextMuted;
                btnRemoveSubFolder.Enabled = false;
                btnClearSubFolder.Enabled = false;
            }
            else
            {
                string summaryStr = (totalBytes > 0 || totalFiles > 0)
                    ? $" ({FormatBytes(totalBytes)}, {totalFiles:N0} {(Strings.IsVi ? "tệp" : "files")})"
                    : "";
                lblSelectedSubFoldersCount.Text = Strings.IsVi
                    ? $"Đã chọn {_selectedRestoreItems.Count} tệp{summaryStr}"
                    : $"{_selectedRestoreItems.Count} files selected{summaryStr}";
                lblSelectedSubFoldersCount.ForeColor = Color.FromArgb(10, 80, 180);
                btnRemoveSubFolder.Enabled = true;
                btnClearSubFolder.Enabled = true;
            }
        }

        private async System.Threading.Tasks.Task OpenRestoreItemPickerAsync()
        {
            if (lvBackupSets.SelectedItems.Count == 0)
            {
                MessageBox.Show(this,
                    Strings.RequireRestorePointFirst,
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selectedSet = lvBackupSets.SelectedItems[0].Tag as BackupSetManifest;
            if (selectedSet == null) return;
            if (_previewCts != null || _isRestoring) return;

            using (var cancellation = new System.Threading.CancellationTokenSource())
            {
                _previewCts = cancellation;
                lvBackupSets.Enabled = false;
                btnRestore.Enabled = false;
                lblStatus.Text = Strings.IsVi ? "Đang đọc nội dung bản sao lưu..." : "Reading backup contents...";
                progressBar.Style = ProgressBarStyle.Marquee;
                progressBar.Visible = true;
                try
                {
                    var (destination, root, job) = GetPreviewSource();
                    var engine = new RestoreEngine(_configStore);
                    RestorePointPreview catalog;
                    if (selectedSet.IsCompressed)
                    {
                        if (_zipPreview == null)
                        {
                            var preview = await engine.PreviewZipAsync(destination, root, selectedSet.BackupSetId,
                                job, cancellation.Token);
                            if (cancellation.IsCancellationRequested || IsDisposed || Disposing || !chkSelectiveFolder.Checked)
                            {
                                preview.Dispose();
                                return;
                            }
                            _zipPreview = preview;
                        }

                        catalog = _zipPreview.Catalog;
                    }
                    else
                    {
                        catalog = await engine.PreviewRawAsync(destination, root, selectedSet.BackupSetId,
                            job, cancellation.Token);
                    }
                    if (cancellation.IsCancellationRequested || IsDisposed || Disposing || !chkSelectiveFolder.Checked)
                        return;

                    if (catalog.Warnings.Count > 0)
                        MessageBox.Show(this, Strings.IsVi
                            ? "Không tìm thấy bản Full. Danh sách chỉ gồm dữ liệu từ các bản Incremental hiện có."
                            : "The Full backup is missing. The list contains data from the available Incremental backups only.",
                            Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);

                    progressBar.Visible = false;
                    lblStatus.Text = "";
                    using (var picker = new RestoreItemPickerDialog(selectedSet.BackupSetId, catalog,
                        _selectedFileVersions, _allRestoreItemsSelected))
                    {
                        if (picker.ShowDialog(this) != DialogResult.OK) return;
                        _allRestoreItemsSelected = picker.AllDataSelected;
                        _selectedFileVersions = picker.SelectedVersions;
                        _selectedRestoreItems = _selectedFileVersions.Keys.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
                        _folderStats = picker.SelectedStats;
                        _folderStats[string.Empty] = new SubFolderStats
                        {
                            FileCount = catalog.Files.Count,
                            SizeBytes = catalog.Files.Sum(file => file.SizeBytes)
                        };
                    }
                    UpdateFolderSelectionDisplay();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing && !cancellation.IsCancellationRequested)
                        MessageBox.Show(this, (Strings.IsVi ? "Không thể đọc nội dung bản sao lưu. " : "Could not read the backup contents. ")
                            + ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    _previewCts = null;
                    if (!IsDisposed && !Disposing)
                    {
                        lvBackupSets.Enabled = true;
                        btnRestore.Enabled = lvBackupSets.SelectedItems.Count > 0;
                        progressBar.Visible = false;
                        lblStatus.Text = "";
                    }
                }
            }
        }

        private void ClearRestorePreview()
        {
            try { _previewCts?.Cancel(); } catch { }
            try { _zipPreview?.Dispose(); } catch { }
            _zipPreview = null;
            _selectedFileVersions.Clear();
            _allRestoreItemsSelected = false;
        }

        private (DestinationConfig Destination, string Root, BackupJob Job) GetPreviewSource()
        {
            if (rdoJob.Checked && cboJob.SelectedIndex >= 0)
            {
                var job = _jobs[cboJob.SelectedIndex];
                return (job.Destination, ConfigStore.Sanitize(job.Name), job);
            }
            if (rdoFolder.Checked)
                return (new DestinationConfig { LocalPath = txtSourceFolder.Text.Trim() }, string.Empty, null);

            bool isSftp = cboRemoteProto.SelectedIndex == 1;
            var destination = BuildRemoteDestinationConfig(isSftp, txtRemoteHost.Text.Trim());
            return (destination, string.Empty, null);
        }

        private void UpdateSourceModeUi()
        {
            pnlJob.Visible = rdoJob.Checked;
            pnlFolder.Visible = rdoFolder.Checked;
            pnlRemote.Visible = rdoRemote.Checked;

            _scanRequestId++;
            try { _scanCts?.Cancel(); } catch { }

            ClearRestorePreview();
            _selectedRestoreItems.Clear();
            _folderStats.Clear();
            if (chkSelectiveFolder != null && chkSelectiveFolder.Checked)
                chkSelectiveFolder.Checked = false;
            UpdateFolderSelectionDisplay();

            lvBackupSets.Items.Clear();
            _loadedSets.Clear();
            lblStatus.Text = "";
            btnRestore.Enabled = false;

            if (!_isInitializing && rdoJob.Checked && cboJob.Items.Count > 0 && cboJob.SelectedIndex >= 0)
            {
                _ = LoadBackupSetsForSelectedJobAsync();
            }
        }

        private void PopulateJobs(string preselectedJobId)
        {
            cboJob.Items.Clear();
            int selectedIndex = 0;
            for (int i = 0; i < _jobs.Count; i++)
            {
                var j = _jobs[i];
                cboJob.Items.Add(j.Name);
                if (!string.IsNullOrEmpty(preselectedJobId) && j.Id == preselectedJobId)
                {
                    selectedIndex = i;
                }
            }

            if (_jobs.Count > 0)
            {
                rdoJob.Checked = true;
                cboJob.SelectedIndex = selectedIndex;
            }
            else
            {
                // If no jobs configured, fallback to Folder restore automatically
                rdoJob.Enabled = false;
                rdoJob.Text = Strings.IsVi ? "Từ Job đã lưu (Không có Job)" : "From Configured Job (None)";
                rdoFolder.Checked = true;
            }
        }

        private async System.Threading.Tasks.Task LoadBackupSetsForSelectedJobAsync()
        {
            if (cboJob.SelectedIndex < 0 || cboJob.SelectedIndex >= _jobs.Count)
                return;

            var job = _jobs[cboJob.SelectedIndex];
            var req = new ListBackupSetsRequest { JobId = job.Id };
            await QueryBackupSetsAsync(req, Strings.IsVi
                ? $"Đang đọc danh sách điểm sao lưu của Job '{job.Name}'..."
                : $"Loading restore points for job '{job.Name}'...");
        }

        private async System.Threading.Tasks.Task LoadBackupSetsForFolderAsync()
        {
            var folder = txtSourceFolder.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Vui lòng chọn một thư mục sao lưu hợp lệ." : "Please select a valid backup folder.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var dest = new DestinationConfig
            {
                Type = DestinationType.LocalOrUnc,
                LocalPath = folder
            };

            var req = new ListBackupSetsRequest
            {
                CustomDestination = dest,
                RemoteRoot = ""
            };

            await QueryBackupSetsAsync(req, Strings.IsVi
                ? $"Đang quét các điểm sao lưu trong thư mục: {folder}..."
                : $"Scanning backup sets in folder: {folder}...");
        }

        private async System.Threading.Tasks.Task LoadBackupSetsForRemoteAsync()
        {
            var host = txtRemoteHost.Text.Trim();
            if (string.IsNullOrWhiteSpace(host))
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Vui lòng nhập địa chỉ máy chủ từ xa." : "Please enter remote host address.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtRemoteHost.Focus();
                return;
            }

            var isSftp = cboRemoteProto.SelectedIndex == 1;
            var dest = BuildRemoteDestinationConfig(isSftp, host);

            var req = new ListBackupSetsRequest
            {
                CustomDestination = dest,
                RemoteRoot = string.Empty
            };

            await QueryBackupSetsAsync(req, Strings.IsVi
                ? $"Đang kết nối máy chủ {(isSftp ? "SFTP" : "FTP")} và quét điểm sao lưu..."
                : $"Connecting to {(isSftp ? "SFTP" : "FTP")} server and scanning backup sets...");
        }

        private DestinationConfig BuildRemoteDestinationConfig(bool isSftp, string host)
        {
            var remotePath = string.IsNullOrWhiteSpace(txtRemotePath.Text) ? "/" : txtRemotePath.Text.Trim();
            return new DestinationConfig
            {
                Type = isSftp ? DestinationType.Sftp : DestinationType.Ftp,
                FtpHost = host,
                FtpPort = (int)numRemotePort.Value,
                FtpUsername = txtRemoteUser.Text.Trim(),
                FtpPasswordProtected = SecretProtector.Protect(txtRemotePass.Text),
                FtpRemotePath = remotePath,
                FtpEncryption = (FtpEncryptionMode)Math.Max(0, cboRemoteFtpEnc.SelectedIndex),
                FtpPassiveMode = chkRemoteFtpPassive.Checked,
                SftpHost = host,
                SftpPort = (int)numRemotePort.Value,
                SftpUsername = txtRemoteUser.Text.Trim(),
                SftpPasswordProtected = SecretProtector.Protect(txtRemotePass.Text),
                SftpPrivateKeyPath = txtRemoteSftpKey.Text.Trim(),
                SftpRemotePath = remotePath
            };
        }

        private void PopulateBackupSetsListView()
        {
            lvBackupSets.Items.Clear();
            foreach (var s in _loadedSets)
            {
                var item = new ListViewItem(s.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                item.SubItems.Add(s.BackupType == BackupType.Full ? (Strings.IsVi ? "Toàn phần" : "Full") : (Strings.IsVi ? "Gia tăng" : "Incremental"));
                item.SubItems.Add(s.BackupSetId);
                item.SubItems.Add(s.FileCount.ToString("N0"));
                item.SubItems.Add(FormatBytes(s.TotalSizeBytes));
                item.SubItems.Add((s.IsCompressed ? "ZIP" : "Raw") + (s.IsEncrypted ? " [AES-256]" : ""));
                item.Tag = s;
                lvBackupSets.Items.Add(item);
            }

            lblStatus.Text = Strings.IsVi
                ? $"Đã tìm thấy {_loadedSets.Count} điểm phục hồi khả dụng (Full & Incremental)."
                : $"Found {_loadedSets.Count} available restore points (Full & Incremental).";

            if (lvBackupSets.Items.Count > 0)
            {
                lvBackupSets.Items[0].Selected = true;
                lvBackupSets.Items[0].Focused = true;
                lvBackupSets.Focus();
                btnRestore.Enabled = !_isRestoring;
            }
            else
            {
                btnRestore.Enabled = false;
            }
        }

        private async System.Threading.Tasks.Task QueryBackupSetsAsync(ListBackupSetsRequest req, string statusText)
        {
            int requestId = ++_scanRequestId;
            try { _scanCts?.Cancel(); } catch { }
            try { _scanCts?.Dispose(); } catch { }
            _scanCts = new System.Threading.CancellationTokenSource();
            var ct = _scanCts.Token;

            ClearRestorePreview();
            _selectedRestoreItems.Clear();
            _folderStats.Clear();
            lvBackupSets.Items.Clear();
            _loadedSets.Clear();
            lblStatus.Text = statusText;
            btnRestore.Enabled = false;

            List<BackupSetManifest> results = null;
            bool fetchedViaIpc = false;

            if (_pipeClient != null)
            {
                try
                {
                    var resp = await _pipeClient.SendAsync(new IpcMessage
                    {
                        Action = IpcActions.ListBackupSets,
                        PayloadJson = JsonConvert.SerializeObject(req)
                    }, 30000, ct);

                    if (resp != null && resp.Success)
                    {
                        results = JsonConvert.DeserializeObject<List<BackupSetManifest>>(resp.PayloadJson) ?? new List<BackupSetManifest>();
                        fetchedViaIpc = true;
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // IPC unavailable, fallback to direct engine below
                }
            }

            if (!fetchedViaIpc)
            {
                try
                {
                    var restoreEngine = new RestoreEngine(_configStore);
                    if (req.CustomDestination != null)
                    {
                        results = await restoreEngine.ListAvailableBackupSetsFromDestinationAsync(
                            req.CustomDestination, req.RemoteRoot ?? "", ct);
                    }
                    else if (!string.IsNullOrEmpty(req.JobId))
                    {
                        var job = _jobs.FirstOrDefault(j => j.Id == req.JobId);
                        if (job != null)
                        {
                            results = await restoreEngine.ListAvailableBackupSetsAsync(job, ct);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing && requestId == _scanRequestId)
                    {
                        lblStatus.Text = (Strings.IsVi ? "Lỗi đọc điểm phục hồi: " : "Failed to load restore points: ") + ex.Message;
                    }
                    return;
                }
            }

            // Discard stale response if user switched source or job while scanning
            if (IsDisposed || Disposing || requestId != _scanRequestId)
                return;

            _loadedSets = results ?? new List<BackupSetManifest>();
            PopulateBackupSetsListView();
        }

        private bool ValidateRestoreTarget(string targetRaw, out string canonicalTarget)
        {
            canonicalTarget = null;
            if (string.IsNullOrWhiteSpace(targetRaw))
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Vui lòng chỉ định thư mục đích tiếp nhận dữ liệu phục hồi." : "Please specify a target directory for restoration.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtTargetFolder.Focus();
                return false;
            }

            try
            {
                var trimmed = targetRaw.Trim();
                if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                    trimmed += "\\";
                canonicalTarget = Path.GetFullPath(trimmed);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    (Strings.IsVi ? "Đường dẫn thư mục đích không hợp lệ: " : "Target directory path is invalid: ") + ex.Message,
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtTargetFolder.Focus();
                return false;
            }

            // Block dangerous system directories
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var targetNorm = canonicalTarget.TrimEnd('\\');
            var winNorm = (winDir ?? "").TrimEnd('\\');
            var sysDriveRoot = Path.GetPathRoot(winDir ?? @"C:\")?.TrimEnd('\\') ?? "C:";

            if (string.Equals(targetNorm, sysDriveRoot, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(winNorm) && (targetNorm.Equals(winNorm, StringComparison.OrdinalIgnoreCase) ||
                 targetNorm.StartsWith(winNorm + "\\", StringComparison.OrdinalIgnoreCase))) ||
                (!string.IsNullOrEmpty(progFiles) && targetNorm.Equals(progFiles.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this,
                    Strings.IsVi
                        ? $"NGUY HIỂM: Không được phép phục hồi trực tiếp vào thư mục hệ thống '{canonicalTarget}'. Vui lòng chọn một thư mục dữ liệu riêng!"
                        : $"DANGEROUS: Restoring directly into system directory '{canonicalTarget}' is blocked. Please select a dedicated folder!",
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                txtTargetFolder.Focus();
                return false;
            }

            // Block restoring into the backup repository itself
            string backupRepoPath = null;
            if (rdoFolder.Checked && !string.IsNullOrWhiteSpace(txtSourceFolder.Text))
                backupRepoPath = txtSourceFolder.Text.Trim();
            else if (rdoJob.Checked && cboJob.SelectedIndex >= 0 && cboJob.SelectedIndex < _jobs.Count &&
                     _jobs[cboJob.SelectedIndex].Destination?.Type == DestinationType.LocalOrUnc)
                backupRepoPath = _jobs[cboJob.SelectedIndex].Destination.LocalPath;

            if (!string.IsNullOrEmpty(backupRepoPath))
            {
                try
                {
                    var repoNorm = Path.GetFullPath(backupRepoPath).TrimEnd('\\');
                    if (targetNorm.Equals(repoNorm, StringComparison.OrdinalIgnoreCase) ||
                        targetNorm.StartsWith(repoNorm + "\\", StringComparison.OrdinalIgnoreCase))
                    {
                        MessageBox.Show(this,
                            Strings.IsVi
                                ? $"NGUY HIỂM: Thư mục đích '{canonicalTarget}' trùng hoặc nằm trong chính kho lưu trữ sao lưu '{repoNorm}'. Vui lòng chọn thư mục khác!"
                                : $"DANGEROUS: Target folder '{canonicalTarget}' overlaps with the backup repository '{repoNorm}'. Please select a different folder!",
                            Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        txtTargetFolder.Focus();
                        return false;
                    }
                }
                catch { }
            }

            return true;
        }

        private async System.Threading.Tasks.Task ExecuteRestoreAsync()
        {
            if (_isRestoring || _previewCts != null) return;

            if (lvBackupSets.SelectedItems.Count == 0)
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Vui lòng chọn một điểm phục hồi cần khôi phục." : "Please select a restore point to restore.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (!ValidateRestoreTarget(txtTargetFolder.Text, out var canonicalTarget))
                return;

            if (chkSelectiveFolder.Checked && !_allRestoreItemsSelected && _selectedRestoreItems.Count == 0)
            {
                MessageBox.Show(this,
                    Strings.IsVi
                        ? "Hãy chọn mục cần khôi phục hoặc bỏ tích chế độ chọn lọc để phục hồi toàn bộ."
                        : "Select items to restore or turn off selective restore to restore all data.",
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selectedSet = (BackupSetManifest)lvBackupSets.SelectedItems[0].Tag;
            var selectedItems = chkSelectiveFolder.Checked ? _selectedRestoreItems : new List<string>();
            var selectedVersions = chkSelectiveFolder.Checked && !_allRestoreItemsSelected
                ? new Dictionary<string, string>(_selectedFileVersions, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>();
            bool hasFileSelection = selectedVersions.Count > 0;

            string scopeDescription;
            string scopeLog;
            if (_allRestoreItemsSelected || selectedItems.Count == 0)
            {
                scopeDescription = Strings.IsVi ? "Toàn bộ dữ liệu" : "All data";
                scopeLog = scopeDescription;
            }
            else
            {
                scopeLog = Strings.IsVi ? $"{selectedItems.Count:N0} tệp" : $"{selectedItems.Count:N0} file(s)";
                scopeDescription = scopeLog + "\n  " + string.Join("\n  ", selectedItems.Take(8).Select(item =>
                    selectedVersions.TryGetValue(item, out var backupId) ? $"• {item} [{backupId}]" : $"• {item}"));
                if (selectedItems.Count > 8)
                    scopeDescription += Strings.IsVi ? $"\n  … và {selectedItems.Count - 8:N0} mục khác" : $"\n  … and {selectedItems.Count - 8:N0} more";
            }

            string overwriteLine = chkOverwrite.Checked
                ? (Strings.IsVi ? "• Ghi đè tệp hiện có: CÓ (⚠ tệp trùng tên sẽ bị ghi đè)" : "• Overwrite existing files: YES (⚠ existing files will be overwritten)")
                : (Strings.IsVi ? "• Ghi đè tệp hiện có: KHÔNG (bỏ qua tệp đã tồn tại)" : "• Overwrite existing files: NO (skip existing files)");

            var restoreDescription = selectedVersions.Count > 0
                ? (Strings.IsVi ? "Mỗi tệp sẽ được lấy từ bản sao lưu đã chọn." : "Each file will be restored from its selected backup.")
                : (Strings.IsVi ? "Hệ thống sẽ tự động ghép chuỗi Full + Incremental tương ứng." : "The Full + Incremental chain will be applied.");
            var confirmMsg = Strings.IsVi
                ? $"Chuẩn bị tiến hành phục hồi dữ liệu:\n\n• Điểm phục hồi: {selectedSet.BackupSetId}\n• Phạm vi: {scopeDescription}\n• Thư mục đích: {canonicalTarget}\n{overwriteLine}\n\n{restoreDescription}\nBạn có muốn tiếp tục không?"
                : $"Ready to restore data:\n\n• Restore Point: {selectedSet.BackupSetId}\n• Scope: {scopeDescription}\n• Target: {canonicalTarget}\n{overwriteLine}\n\n{restoreDescription}\nDo you want to proceed?";

            if (MessageBox.Show(this, confirmMsg, Strings.IsVi ? "Xác nhận phục hồi dữ liệu" : "Confirm Data Restoration", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            string selectedJobId = null;
            string selectedJobName = selectedSet.JobName;
            if (rdoJob.Checked && cboJob.SelectedIndex >= 0 && cboJob.SelectedIndex < _jobs.Count)
            {
                selectedJobId = _jobs[cboJob.SelectedIndex].Id;
                selectedJobName = _jobs[cboJob.SelectedIndex].Name;
            }

            _isRestoring = true;
            _restoreCts = new System.Threading.CancellationTokenSource();
            var ct = _restoreCts.Token;

            btnRestore.Enabled = false;
            lvBackupSets.Enabled = false;
            pnlRadios.Enabled = pnlJob.Enabled = pnlFolder.Enabled = pnlRemote.Enabled = false;
            btnCancel.Text = Strings.Cancel;
            btnCancel.Enabled = true;
            progressBar.Visible = true;
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.MarqueeAnimationSpeed = 30;
            lblStatus.Text = Strings.IsVi
                ? "Đang tiến hành phục hồi dữ liệu (tải và tái tạo chuỗi Full + Incremental)..."
                : "Restoring data (downloading and reconstructing Full + Incremental backup chain)...";

            bool executedViaService = false;

            try
            {
                var req = new RestoreRequest
                {
                    BackupSetId = selectedSet.BackupSetId,
                    TargetDirectory = canonicalTarget,
                    OverwriteExisting = chkOverwrite.Checked,
                    ZipPasswordProtected = SecretProtector.Protect(txtPassword.Text)
                };

                if (rdoJob.Checked && cboJob.SelectedIndex >= 0)
                {
                    req.JobId = selectedJobId;
                }
                else if (rdoFolder.Checked)
                {
                    req.CustomDestination = new DestinationConfig
                    {
                        Type = DestinationType.LocalOrUnc,
                        LocalPath = txtSourceFolder.Text.Trim()
                    };
                    req.RemoteRoot = "";
                }
                else if (rdoRemote.Checked)
                {
                    var isSftp = cboRemoteProto.SelectedIndex == 1;
                    req.CustomDestination = BuildRemoteDestinationConfig(isSftp, txtRemoteHost.Text.Trim());
                    req.RemoteRoot = string.Empty;
                }

                RestoreResult result = null;

                // The Manager owns selective file progress, cancellation, and any cached ZIP preview.
                bool useCachedPreview = hasFileSelection && _zipPreview?.HasCachedArchive == true;
                bool serviceReachable = !hasFileSelection && _pipeClient != null
                    && await _pipeClient.IsServiceAvailableAsync(1000);
                if (serviceReachable)
                {
                    executedViaService = true;
                    var resp = await _pipeClient.SendAsync(new IpcMessage
                    {
                        Action = IpcActions.Restore,
                        PayloadJson = JsonConvert.SerializeObject(req)
                    }, 600000, ct);

                    if (resp == null)
                        throw new IOException("No response received from backup service.");

                    if (!resp.Success)
                    {
                        result = new RestoreResult { Success = false, Message = resp.ErrorMessage ?? "Service restore failed." };
                    }
                    else
                    {
                        result = JsonConvert.DeserializeObject<RestoreResult>(resp.PayloadJson);
                    }
                }
                else
                {
                    _configStore.AppendRestoreLog("INF",
                        $"Bắt đầu phục hồi (trực tiếp): Bản sao lưu '{selectedSet.BackupSetId}', Phạm vi: {scopeLog}, Thư mục đích: '{canonicalTarget}'",
                        selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);

                    var restoreEngine = new RestoreEngine(_configStore);
                    var restoreOpts = new RestoreOptions
                    {
                        TargetDirectory = canonicalTarget,
                        OverwriteExisting = req.OverwriteExisting,
                        ZipPassword = txtPassword.Text,
                        SelectedFileVersions = selectedVersions
                    };

                    var uiProgress = new Progress<JobProgressInfo>(p =>
                    {
                        if (!IsDisposed && !Disposing && p != null)
                        {
                            progressBar.Style = ProgressBarStyle.Continuous;
                            progressBar.Value = (int)Math.Max(0, Math.Min(100, Math.Round(p.PercentComplete)));
                            lblStatus.Text = $"{p.CurrentPhase}: {p.CurrentFile} ({p.ProcessedFiles:N0} files)";
                        }
                    });

                    if (useCachedPreview)
                    {
                        var job = _jobs.FirstOrDefault(j => j.Id == req.JobId);
                        if (string.IsNullOrEmpty(restoreOpts.ZipPassword) && job?.Compression?.EncryptWithPassword == true)
                            restoreOpts.ZipPassword = SecretProtector.Unprotect(job.Compression.PasswordProtected);
                        result = await restoreEngine.RestoreCachedZipAsync(_zipPreview, restoreOpts, uiProgress, ct);
                    }
                    else if (req.CustomDestination != null)
                    {
                        result = await restoreEngine.RestoreFromDestinationToPointInTimeAsync(
                            req.CustomDestination,
                            req.RemoteRoot ?? "",
                            req.BackupSetId,
                            restoreOpts,
                            txtPassword.Text,
                            uiProgress,
                            ct);
                    }
                    else
                    {
                        var job = _jobs.FirstOrDefault(j => j.Id == req.JobId);
                        if (job != null)
                        {
                            result = await restoreEngine.RestoreToPointInTimeAsync(
                                job,
                                req.BackupSetId,
                                restoreOpts,
                                uiProgress,
                                ct);
                        }
                        else
                        {
                            result = new RestoreResult
                            {
                                Success = false,
                                Message = Strings.IsVi ? "Không tìm thấy cấu hình Job tương ứng." : "Configured Job not found."
                            };
                        }
                    }
                }

                if (IsDisposed || Disposing) return;

                if (hasFileSelection && result?.Success != true)
                    ct.ThrowIfCancellationRequested();

                if (result != null && result.Success)
                {
                    if (!executedViaService)
                    {
                        _configStore.AppendRestoreLog("INF",
                            $"Phục hồi THÀNH CÔNG: Đã khôi phục {result.RestoredFiles:N0} tệp ({FormatBytes(result.RestoredBytes)}). {result.Message}",
                            selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);
                    }

                    string summary = $"{result.Message}\n\n{(Strings.IsVi ? "Đã khôi phục" : "Restored")}: {result.RestoredFiles:N0} {(Strings.IsVi ? "tệp" : "files")} ({FormatBytes(result.RestoredBytes)})";
                    MessageBox.Show(this, summary, Strings.IsVi ? "Phục hồi dữ liệu thành công" : "Restoration Succeeded", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    _isRestoring = false;
                    Close();
                }
                else
                {
                    var errMsg = result?.Message;
                    if (string.IsNullOrWhiteSpace(errMsg) && result?.Errors?.Count > 0)
                        errMsg = string.Join("; ", result.Errors);

                    if (!executedViaService)
                    {
                        _configStore.AppendRestoreLog("ERR",
                            $"Phục hồi THẤT BÀI: {errMsg}",
                            selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);
                    }

                    MessageBox.Show(this,
                        (Strings.IsVi ? "Phục hồi dữ liệu thất bại: " : "Restoration failed: ") + errMsg,
                        Strings.IsVi ? "Lỗi thực thi" : "Execution Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (OperationCanceledException)
            {
                if (!executedViaService)
                {
                    _configStore.AppendRestoreLog("WRN", "Phục hồi đã bị hủy bởi người dùng.", selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);
                }
                if (!IsDisposed && !Disposing)
                {
                    MessageBox.Show(this,
                        Strings.IsVi ? "Quá trình phục hồi đã bị hủy." : "Restoration was cancelled.",
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                if (!executedViaService)
                {
                    _configStore.AppendRestoreLog("ERR",
                        $"Lỗi ngoại lệ khi phục hồi: {ex.Message}",
                        selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);
                }

                if (!IsDisposed && !Disposing)
                {
                    MessageBox.Show(this,
                        (Strings.IsVi ? "Lỗi: " : "Error: ") + ex.Message,
                        Strings.IsVi ? "Lỗi" : "Error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                _isRestoring = false;
                try { _restoreCts?.Dispose(); } catch { }
                _restoreCts = null;

                if (!IsDisposed && !Disposing)
                {
                    btnRestore.Enabled = lvBackupSets.SelectedItems.Count > 0;
                    lvBackupSets.Enabled = true;
                    pnlRadios.Enabled = pnlJob.Enabled = pnlFolder.Enabled = pnlRemote.Enabled = true;
                    btnCancel.Text = Strings.Close;
                    btnCancel.Enabled = true;
                    progressBar.Visible = false;
                    lblStatus.Text = "";
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearRestorePreview();
                try { _scanCts?.Cancel(); _scanCts?.Dispose(); } catch { }
                try { _restoreCts?.Cancel(); _restoreCts?.Dispose(); } catch { }
                _lvMenu?.Dispose();
                _uiFont?.Dispose();
                _boldFont?.Dispose();
                _smallFont?.Dispose();
                _smallBoldFont?.Dispose();
            }
            base.Dispose(disposing);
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
    }
}

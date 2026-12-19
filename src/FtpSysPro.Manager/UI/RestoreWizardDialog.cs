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
        private ZipRestorePreview _zipPreview;
        private System.Threading.CancellationTokenSource _zipPreviewCts;

        private bool IsZipSelected => lvBackupSets?.SelectedItems.Count > 0
            && (lvBackupSets.SelectedItems[0].Tag as BackupSetManifest)?.IsCompressed == true;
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
        private Font _smallBoldFont;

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
            _uiFont = new Font("Segoe UI", 9F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _smallBoldFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);

            Text = Strings.AppName + " - " + Strings.Restore;
            ClientSize = new Size(780, 685);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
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
            FormClosed += (s, e) => ClearZipPreview();

            // ==========================================
            // Step 1: Nguồn phục hồi (Restoration Source)
            // ==========================================
            var lblSource = new Label
            {
                Text = Strings.RestoreSource,
                Location = new Point(20, 12),
                AutoSize = true,
                Font = _boldFont
            };

            pnlRadios = new FlowLayoutPanel
            {
                Location = new Point(20, 36),
                Size = new Size(740, 28),
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = false
            };

            rdoJob = new RadioButton
            {
                Text = Strings.RestoreFromJob,
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 0, 20, 0)
            };
            rdoFolder = new RadioButton
            {
                Text = Strings.RestoreFromFolder,
                AutoSize = true,
                Margin = new Padding(0, 0, 20, 0)
            };
            rdoRemote = new RadioButton
            {
                Text = Strings.RestoreFromRemote,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 0)
            };

            rdoJob.CheckedChanged += (s, e) => UpdateSourceModeUi();
            rdoFolder.CheckedChanged += (s, e) => UpdateSourceModeUi();
            rdoRemote.CheckedChanged += (s, e) => UpdateSourceModeUi();

            pnlRadios.Controls.AddRange(new Control[] { rdoJob, rdoFolder, rdoRemote });

            // Panel 1: Job
            pnlJob = new Panel { Location = new Point(20, 68), Size = new Size(740, 62), Visible = true };
            var lblSelectJob = new Label { Text = Strings.IsVi ? "Chọn Job:" : "Select Job:", Location = new Point(0, 6), AutoSize = true };
            cboJob = new ComboBox { Location = new Point(80, 3), Width = 520, DropDownStyle = ComboBoxStyle.DropDownList };
            cboJob.SelectedIndexChanged += async (s, e) =>
            {
                if (_isInitializing) return;
                await LoadBackupSetsForSelectedJobAsync();
            };
            pnlJob.Controls.AddRange(new Control[] { lblSelectJob, cboJob });

            // Panel 2: Folder
            pnlFolder = new Panel { Location = new Point(20, 68), Size = new Size(740, 62), Visible = false };
            var lblFolder = new Label { Text = Strings.IsVi ? "Thư mục:" : "Directory:", Location = new Point(0, 6), AutoSize = true };
            txtSourceFolder = new TextBox { Location = new Point(80, 3), Width = 450 };
            txtSourceFolder.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    btnScanFolder.PerformClick();
                }
            };

            btnBrowseSource = new Button { Text = Strings.Browse, Location = new Point(538, 2), Size = new Size(85, 26) };
            btnBrowseSource.Click += async (s, e) =>
            {
                var folder = FolderBrowserEx.SelectFolder(this, txtSourceFolder.Text, Strings.IsVi ? "Chọn thư mục chứa các bản sao lưu" : "Select folder containing backup sets");
                if (!string.IsNullOrEmpty(folder))
                {
                    txtSourceFolder.Text = folder;
                    await LoadBackupSetsForFolderAsync();
                }
            };
            btnScanFolder = new Button { Text = Strings.RestoreScan, Location = new Point(628, 2), Size = new Size(110, 26), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowOnly };
            btnScanFolder.Click += async (s, e) => await LoadBackupSetsForFolderAsync();
            var lblFolderHint = new Label
            {
                Text = Strings.IsVi ? "(Chọn thư mục trên máy tính, ổ cứng USB hoặc chia sẻ mạng UNC chứa dữ liệu sao lưu)" : "(Select local directory, USB drive, or UNC share containing backup sets)",
                Location = new Point(80, 32),
                AutoSize = true,
                ForeColor = Color.DimGray
            };
            pnlFolder.Controls.AddRange(new Control[] { lblFolder, txtSourceFolder, btnBrowseSource, btnScanFolder, lblFolderHint });

            // Panel 3: Remote FTP/SFTP (with FTPS encryption, Passive mode, and SFTP Key support)
            pnlRemote = new Panel { Location = new Point(20, 68), Size = new Size(740, 68), Visible = false };
            var lblProto = new Label { Text = Strings.IsVi ? "Giao thức:" : "Proto:", Location = new Point(0, 6), AutoSize = true };
            cboRemoteProto = new ComboBox { Location = new Point(65, 3), Width = 85, DropDownStyle = ComboBoxStyle.DropDownList };
            cboRemoteProto.Items.AddRange(new object[] { "FTP / FTPS", "SFTP" });
            cboRemoteProto.SelectedIndex = 0;

            var lblHost = new Label { Text = "Host:", Location = new Point(155, 6), AutoSize = true };
            txtRemoteHost = new TextBox { Location = new Point(190, 3), Width = 150 };

            var lblPort = new Label { Text = "Port:", Location = new Point(345, 6), AutoSize = true };
            numRemotePort = new NumericUpDown { Location = new Point(380, 3), Width = 55, Minimum = 1, Maximum = 65535, Value = 21 };

            var lblUser = new Label { Text = "User:", Location = new Point(440, 6), AutoSize = true };
            txtRemoteUser = new TextBox { Location = new Point(478, 3), Width = 100 };

            var lblPass = new Label { Text = "Pass:", Location = new Point(585, 6), AutoSize = true };
            txtRemotePass = new TextBox { Location = new Point(625, 3), Width = 110, UseSystemPasswordChar = true };

            var lblRemotePath = new Label { Text = Strings.IsVi ? "Đường dẫn:" : "Path:", Location = new Point(0, 37), AutoSize = true };
            txtRemotePath = new TextBox { Location = new Point(65, 34), Width = 155, Text = "/" };

            cboRemoteFtpEnc = new ComboBox { Location = new Point(226, 34), Width = 145, DropDownStyle = ComboBoxStyle.DropDownList };
            cboRemoteFtpEnc.Items.AddRange(new object[] { "FTP (Plain)", "FTPS (Explicit TLS)", "FTPS (Implicit TLS)" });
            cboRemoteFtpEnc.SelectedIndex = 0;

            chkRemoteFtpPassive = new CheckBox { Text = "Passive", Location = new Point(378, 36), AutoSize = true, Checked = true };

            txtRemoteSftpKey = new TextBox { Location = new Point(226, 34), Width = 185, Visible = false };
            btnBrowseRemoteKey = new Button { Text = "Key...", Location = new Point(415, 33), Size = new Size(55, 25), Visible = false };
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

            btnRemoteScan = new Button { Text = "🔌 " + Strings.RestoreConnectAndScan, Location = new Point(595, 32), Size = new Size(140, 27) };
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

            // ==========================================
            // Step 2: Lựa chọn điểm phục hồi (Restore Point)
            // ==========================================
            var lblSets = new Label
            {
                Text = Strings.IsVi ? "2. Lựa chọn điểm phục hồi cần khôi phục (Full & Incremental):" : "2. Select Restore Point to restore (Full & Incremental):",
                Location = new Point(20, 142),
                AutoSize = true,
                Font = _boldFont
            };
            lvBackupSets = new ListView
            {
                Location = new Point(20, 164),
                Size = new Size(740, 155),
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = false,
                HideSelection = false
            };
            lvBackupSets.Columns.Add(Strings.IsVi ? "Thời điểm tạo" : "Created (Local)", 140);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Chế độ" : "Mode", 85);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Mã điểm phục hồi" : "Restore Point ID", 225);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Số tệp" : "Files", 65);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Dung lượng" : "Size", 90);
            lvBackupSets.Columns.Add(Strings.IsVi ? "Định dạng" : "Format", 100);
            lvBackupSets.DoubleClick += async (s, e) =>
            {
                if (!IsZipSelected || _isRestoring) return;
                if (chkSelectiveFolder.Checked)
                    await OpenSubFolderPickerAsync();
                else
                    chkSelectiveFolder.Checked = true;
            };

            lvBackupSets.SelectedIndexChanged += (s, e) =>
            {
                btnRestore.Enabled = !_isRestoring && lvBackupSets.SelectedItems.Count > 0;
                ClearZipPreview();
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

            // ==========================================
            // Step 3: Cấu hình phục hồi & Thư mục đích
            // ==========================================
            var lblTarget = new Label
            {
                Text = Strings.IsVi ? "3. Cấu hình phục hồi dữ liệu:" : "3. Restoration Configuration:",
                Location = new Point(20, 329),
                AutoSize = true,
                Font = _boldFont
            };

            var lblTargetDir = new Label { Text = Strings.IsVi ? "Thư mục đích (*):" : "Target Folder (*):", Location = new Point(20, 357), AutoSize = true };
            txtTargetFolder = new TextBox { Location = new Point(135, 354), Width = 510 };
            txtTargetFolder.TextChanged += (s, e) =>
            {
                if (!_isSettingTargetProgrammatically)
                    _targetManuallyEdited = !string.IsNullOrWhiteSpace(txtTargetFolder.Text);
            };
            btnBrowseTarget = new Button { Text = Strings.Browse, Location = new Point(655, 352), Size = new Size(105, 27) };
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
                Text = Strings.RestoreSelectiveSubFolder,
                Location = new Point(20, 390),
                AutoSize = true
            };

            lblSelectedSubFoldersCount = new Label
            {
                Text = "",
                Location = new Point(240, 392),
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = Color.FromArgb(10, 80, 180)
            };

            lvSelectiveFolders = new ListView
            {
                Location = new Point(20, 415),
                Size = new Size(610, 85),
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = true,
                HeaderStyle = ColumnHeaderStyle.Nonclickable,
                Font = new Font("Segoe UI", 9F),
                BorderStyle = BorderStyle.FixedSingle,
                Enabled = false
            };
            lvSelectiveFolders.Columns.Add(Strings.IsVi ? "Đường dẫn nguồn" : "Source Path", 415);
            lvSelectiveFolders.Columns.Add(Strings.IsVi ? "Dung lượng" : "Size", 170);

            btnBrowseSubFolder = new Button
            {
                Text = Strings.SelectSubFolderBrowse,
                Location = new Point(640, 415),
                Size = new Size(120, 26),
                Enabled = false,
                FlatStyle = FlatStyle.System
            };
            btnBrowseSubFolder.Click += async (s, e) => await OpenSubFolderPickerAsync();

            btnRemoveSubFolder = new Button
            {
                Text = Strings.DeselectSelectedFolder,
                Location = new Point(640, 444),
                Size = new Size(120, 26),
                Enabled = false,
                FlatStyle = FlatStyle.System
            };
            btnRemoveSubFolder.Click += (s, e) => RemoveSelectedSubFolder();

            btnClearSubFolder = new Button
            {
                Text = Strings.ClearAllSelectedFolders,
                Location = new Point(640, 473),
                Size = new Size(120, 26),
                Enabled = false,
                FlatStyle = FlatStyle.System
            };
            btnClearSubFolder.Click += (s, e) => ClearAllSubFolders();

            lvSelectiveFolders.DoubleClick += async (s, e) =>
            {
                if (btnBrowseSubFolder.Enabled)
                {
                    await OpenSubFolderPickerAsync();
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

            var lvMenu = new ContextMenuStrip();
            var mnuRemoveItem = new ToolStripMenuItem(Strings.IsVi ? "🗑 Bỏ chọn thư mục này" : "🗑 Remove selected folder", null, (s, e) => RemoveSelectedSubFolder());
            var mnuClearAllItems = new ToolStripMenuItem(Strings.IsVi ? "❌ Xóa tất cả danh sách" : "❌ Clear all", null, (s, e) => ClearAllSubFolders());
            lvMenu.Items.AddRange(new ToolStripItem[] { mnuRemoveItem, new ToolStripSeparator(), mnuClearAllItems });
            lvSelectiveFolders.ContextMenuStrip = lvMenu;

            chkSelectiveFolder.CheckedChanged += async (s, e) =>
            {
                if (chkSelectiveFolder.Checked)
                {
                    UpdateFolderSelectionDisplay();
                    if (_selectedRestoreItems.Count == 0 && lvBackupSets.SelectedItems.Count > 0)
                    {
                        await OpenSubFolderPickerAsync();
                    }
                }
                else
                {
                    _selectedRestoreItems.Clear();
                    UpdateFolderSelectionDisplay();
                }
            };

            chkOverwrite = new CheckBox
            {
                Text = Strings.IsVi ? "Ghi đè tệp nếu đã tồn tại ở thư mục đích" : "Overwrite existing files in target directory",
                Location = new Point(20, 512),
                AutoSize = true,
                Checked = false
            };

            lblPassword = new Label
            {
                Text = Strings.IsVi ? "Mật khẩu giải mã (AES-256):" : "Decryption Password:",
                Location = new Point(340, 513),
                AutoSize = true
            };
            txtPassword = new TextBox { Location = new Point(530, 510), Width = 230, UseSystemPasswordChar = true };

            // ==========================================
            // Step 4: Tiến độ & Nút thực thi
            // ==========================================
            progressBar = new ProgressBar { Location = new Point(20, 544), Size = new Size(740, 18), Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 0, Visible = false };
            lblStatus = new Label { Location = new Point(20, 567), Size = new Size(740, 30), AutoSize = false, Text = "" };

            btnViewLogs = new Button
            {
                Text = Strings.ViewRestoreLogs,
                Location = new Point(20, 616),
                Size = new Size(165, 36),
                FlatStyle = FlatStyle.System
            };
            btnViewLogs.Click += (s, e) =>
            {
                using (var dlg = new LogViewerDialog(_configStore, null, null, "restore.log"))
                {
                    dlg.ShowDialog(this);
                }
            };

            btnRestore = new Button
            {
                Text = "🔄 " + Strings.Restore,
                Location = new Point(480, 616),
                Size = new Size(175, 36),
                BackColor = SystemColors.ControlLight,
                ForeColor = SystemColors.GrayText,
                FlatStyle = FlatStyle.Flat,
                Font = _boldFont,
                Enabled = false
            };
            btnRestore.FlatAppearance.BorderSize = 1;
            btnRestore.FlatAppearance.BorderColor = Color.FromArgb(0, 120, 215);

            btnRestore.EnabledChanged += (s, e) =>
            {
                if (btnRestore.Enabled)
                {
                    btnRestore.BackColor = Color.FromArgb(0, 120, 215);
                    btnRestore.ForeColor = Color.White;
                }
                else
                {
                    btnRestore.BackColor = SystemColors.ControlLight;
                    btnRestore.ForeColor = SystemColors.GrayText;
                }
            };

            btnCancel = new Button { Text = Strings.Close, Location = new Point(665, 616), Size = new Size(95, 36) };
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

            Controls.AddRange(new Control[] {
                lblSource, pnlRadios,
                pnlJob, pnlFolder, pnlRemote,
                lblSets, lvBackupSets,
                lblTarget, lblTargetDir, txtTargetFolder, btnBrowseTarget,
                chkSelectiveFolder, lblSelectedSubFoldersCount, btnBrowseSubFolder, btnRemoveSubFolder, btnClearSubFolder, lvSelectiveFolders,
                chkOverwrite, lblPassword, txtPassword,
                progressBar, lblStatus,
                btnViewLogs, btnRestore, btnCancel
            });

            foreach (var sourceField in new[] { txtSourceFolder, txtRemoteHost, txtRemoteUser, txtRemotePass,
                txtRemotePath, txtRemoteSftpKey })
                sourceField.TextChanged += (s, e) => InvalidateRestorePoints();
            numRemotePort.ValueChanged += (s, e) => InvalidateRestorePoints();
            cboRemoteProto.SelectedIndexChanged += (s, e) => InvalidateRestorePoints();
            cboRemoteFtpEnc.SelectedIndexChanged += (s, e) => InvalidateRestorePoints();
            chkRemoteFtpPassive.CheckedChanged += (s, e) => InvalidateRestorePoints();
        }

        private void InvalidateRestorePoints()
        {
            _scanRequestId++;
            _scanCts?.Cancel();
            lvBackupSets.Items.Clear();
            ClearZipPreview();
        }

        private void RemoveSelectedSubFolder()
        {
            if (lvSelectiveFolders.SelectedItems.Count > 0)
            {
                var toRemove = new List<string>();
                foreach (ListViewItem item in lvSelectiveFolders.SelectedItems)
                {
                    toRemove.Add(item.Text);
                }

                foreach (var p in toRemove)
                {
                    _selectedRestoreItems.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                }

                UpdateFolderSelectionDisplay();
            }
            else if (_selectedRestoreItems.Count == 1)
            {
                _selectedRestoreItems.Clear();
                UpdateFolderSelectionDisplay();
            }
            else if (_selectedRestoreItems.Count > 1)
            {
                MessageBox.Show(this,
                    Strings.IsVi
                        ? "Vui lòng nhấp chọn dòng thư mục cần bỏ chọn trong danh sách bên dưới."
                        : "Please select a folder item from the list below to deselect.",
                    Strings.IsVi ? "Thông báo" : "Notice",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void ClearAllSubFolders()
        {
            if (_selectedRestoreItems.Count == 0) return;

            if (_selectedRestoreItems.Count > 1)
            {
                if (MessageBox.Show(this,
                    Strings.IsVi
                        ? "Bạn có chắc chắn muốn bỏ chọn toàn bộ danh sách thư mục phục hồi không?"
                        : "Are you sure you want to clear all selected restore folders?",
                    Strings.IsVi ? "Xác nhận" : "Confirm",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    return;
                }
            }

            _selectedRestoreItems.Clear();
            UpdateFolderSelectionDisplay();
        }

        private void UpdateFolderSelectionDisplay()
        {
            chkSelectiveFolder.Text = IsZipSelected
                ? (Strings.IsVi ? "Chọn tệp trong ZIP" : "Select files in ZIP")
                : Strings.RestoreSelectiveSubFolder;
            lvSelectiveFolders.Items.Clear();
            lblSelectedSubFoldersCount.Location = new Point(chkSelectiveFolder.Right + 8, 388);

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
            btnRemoveSubFolder.Enabled = _selectedRestoreItems.Count > 0;
            btnClearSubFolder.Enabled = _selectedRestoreItems.Count > 0;

            long totalBytes = 0;
            int totalFiles = 0;

            foreach (var folder in _selectedRestoreItems)
            {
                var item = new ListViewItem(folder);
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
                    ? "(Chưa chọn - Bấm '📁 Chọn mục...' để chọn)"
                    : "(None selected - Click '📁 Browse...')";
                lblSelectedSubFoldersCount.ForeColor = Color.FromArgb(120, 120, 120);
                btnRemoveSubFolder.Enabled = false;
                btnClearSubFolder.Enabled = false;
            }
            else
            {
                string summaryStr = (totalBytes > 0 || totalFiles > 0)
                    ? $" ({FormatBytes(totalBytes)}, {totalFiles:N0} {(Strings.IsVi ? "tệp" : "files")})"
                    : "";
                lblSelectedSubFoldersCount.Text = Strings.IsVi
                    ? $"Đã chọn {_selectedRestoreItems.Count} {(IsZipSelected ? "tệp" : "thư mục con")}{summaryStr}"
                    : $"{_selectedRestoreItems.Count} {(IsZipSelected ? "files" : "subfolders")} selected{summaryStr}";
                lblSelectedSubFoldersCount.ForeColor = Color.FromArgb(10, 80, 180);
                btnRemoveSubFolder.Enabled = true;
                btnClearSubFolder.Enabled = true;
            }
        }

        private async System.Threading.Tasks.Task OpenSubFolderPickerAsync()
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
            if (selectedSet.IsCompressed)
            {
                await OpenZipFilePickerAsync(selectedSet);
                return;
            }

            lblStatus.Text = Strings.IsVi ? "Đang đọc cấu trúc thư mục của bản sao lưu..." : "Loading backup set folder structure...";
            progressBar.Visible = true;
            progressBar.MarqueeAnimationSpeed = 30;

            lvBackupSets.Enabled = false;
            try
            {
                var folders = await GetAvailableSubFoldersAsync(selectedSet);
                if (IsDisposed || Disposing) return;

                progressBar.Visible = false;
                lblStatus.Text = "";

                if (folders.Count == 0)
                {
                    MessageBox.Show(this,
                        Strings.IsVi
                            ? "Bản sao lưu này không chứa thư mục con nào (hoặc là bản sao lưu từ xa không có danh mục cục bộ)."
                            : Strings.NoSubFoldersFound,
                        Strings.IsVi ? "Thông báo" : "Notice",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                using (var dlg = new SubFolderPickerDialog(selectedSet.BackupSetId, folders, _selectedRestoreItems, _folderStats))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _selectedRestoreItems = dlg.SelectedSubFolders ?? new List<string>();
                        chkSelectiveFolder.Checked = _selectedRestoreItems.Count > 0;
                        UpdateFolderSelectionDisplay();
                    }
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing) return;
                progressBar.Visible = false;
                lblStatus.Text = (Strings.IsVi ? "Lỗi: " : "Error: ") + ex.Message;
                MessageBox.Show(this,
                    (Strings.IsVi ? "Không thể đọc danh sách thư mục: " : "Could not load folder list: ") + ex.Message,
                    Strings.IsVi ? "Lỗi" : "Error",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    lvBackupSets.Enabled = true;
                }
            }
        }

        private void ClearZipPreview()
        {
            _zipPreviewCts?.Cancel();
            _zipPreview?.Dispose();
            _zipPreview = null;
        }

        private async System.Threading.Tasks.Task OpenZipFilePickerAsync(BackupSetManifest set)
        {
            if (_zipPreviewCts != null || _isRestoring) return;
            using (var cancellation = new System.Threading.CancellationTokenSource())
            {
                _zipPreviewCts = cancellation;
                lvBackupSets.Enabled = false;
                btnRestore.Enabled = false;
                lblStatus.Text = Strings.IsVi ? "Đang đọc nội dung ZIP..." : "Reading ZIP contents...";
                progressBar.Style = ProgressBarStyle.Marquee;
                progressBar.Visible = true;
                try
                {
                    if (_zipPreview == null)
                    {
                        var job = rdoJob.Checked && cboJob.SelectedIndex >= 0
                            ? _jobs[cboJob.SelectedIndex] : null;
                        DestinationConfig destination;
                        string root;
                        if (job != null)
                        {
                            destination = job.Destination;
                            root = ConfigStore.Sanitize(job.Name);
                        }
                        else if (rdoFolder.Checked)
                        {
                            destination = new DestinationConfig { LocalPath = txtSourceFolder.Text.Trim() };
                            root = "";
                        }
                        else
                        {
                            bool isSftp = cboRemoteProto.SelectedIndex == 1;
                            destination = BuildRemoteDestinationConfig(isSftp, txtRemoteHost.Text.Trim());
                            root = isSftp ? destination.SftpRemotePath : destination.FtpRemotePath;
                        }

                        var preview = await new RestoreEngine(_configStore).PreviewZipAsync(destination, root,
                            set.BackupSetId, job, cancellation.Token);
                        if (cancellation.IsCancellationRequested || IsDisposed || Disposing || !chkSelectiveFolder.Checked)
                        {
                            preview.Dispose();
                            return;
                        }
                        _zipPreview = preview;
                    }

                    using (var picker = new ZipFilePickerDialog(_zipPreview.Files, _selectedRestoreItems))
                    {
                        if (picker.ShowDialog(this) != DialogResult.OK) return;
                        _selectedRestoreItems = picker.SelectedFiles;
                        _folderStats = _zipPreview.Files.ToDictionary(f => f.RelativePath,
                            f => new SubFolderStats { RelativePath = f.RelativePath, FileCount = 1, SizeBytes = f.SizeBytes },
                            StringComparer.OrdinalIgnoreCase);
                        UpdateFolderSelectionDisplay();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing)
                        MessageBox.Show(this, (Strings.IsVi ? "Không thể đọc nội dung ZIP. " : "Could not read ZIP contents. ")
                            + ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    _zipPreviewCts = null;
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

        private async System.Threading.Tasks.Task<List<string>> GetAvailableSubFoldersAsync(BackupSetManifest manifest)
        {
            // Capture UI control values safely on the UI thread BEFORE spawning Task.Run
            string capturedZipPassword = txtPassword.Text;
            string localSearchPath = null;
            if (rdoFolder.Checked && !string.IsNullOrWhiteSpace(txtSourceFolder.Text))
            {
                localSearchPath = txtSourceFolder.Text.Trim();
            }
            else if (rdoJob.Checked && cboJob.SelectedIndex >= 0 && cboJob.SelectedIndex < _jobs.Count)
            {
                var job = _jobs[cboJob.SelectedIndex];
                if (job.Destination?.Type == DestinationType.LocalOrUnc)
                {
                    localSearchPath = job.Destination.LocalPath;
                }
            }

            var scanResult = await System.Threading.Tasks.Task.Run(() =>
            {
                var folderSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var stats = new Dictionary<string, SubFolderStats>(StringComparer.OrdinalIgnoreCase);
                var rootStats = new SubFolderStats { RelativePath = string.Empty };
                stats[string.Empty] = rootStats;

                // 0. Try local catalog manifest
                var manifestFiles = manifest.Files;
                if ((manifestFiles == null || manifestFiles.Count == 0) && !string.IsNullOrEmpty(manifest.JobId))
                {
                    try
                    {
                        var localManifests = _configStore.LoadLocalManifests(manifest.JobId);
                        var matched = localManifests.FirstOrDefault(m => string.Equals(m.BackupSetId, manifest.BackupSetId, StringComparison.OrdinalIgnoreCase));
                        if (matched?.SnapshotFiles != null && matched.SnapshotFiles.Count > 0)
                            manifestFiles = matched.SnapshotFiles;
                        else if (matched?.Files != null && matched.Files.Count > 0)
                            manifestFiles = matched.Files;
                    }
                    catch { }
                }

                // 1. From manifest files
                if (manifestFiles != null && manifestFiles.Count > 0)
                {
                    foreach (var f in manifestFiles)
                    {
                        rootStats.SizeBytes += f.SizeBytes;
                        rootStats.FileCount++;

                        var rel = f.RelativePath.Replace('/', '\\').Trim('\\');
                        var dir = Path.GetDirectoryName(rel);
                        while (!string.IsNullOrEmpty(dir))
                        {
                            folderSet.Add(dir);
                            if (!stats.TryGetValue(dir, out var st))
                            {
                                st = new SubFolderStats { RelativePath = dir };
                                stats[dir] = st;
                            }
                            st.SizeBytes += f.SizeBytes;
                            st.FileCount++;
                            dir = Path.GetDirectoryName(dir);
                        }
                    }
                    return (Folders: folderSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), Stats: stats);
                }

                // 2. Local directory or ZIP inspection
                if (!string.IsNullOrEmpty(localSearchPath) && Directory.Exists(localSearchPath))
                {
                    var zipName = manifest.ArchiveFileName ?? (manifest.BackupSetId + ".zip");
                    var zipCandidates = new List<string>
                    {
                        Path.Combine(localSearchPath, manifest.RelativeLocation ?? "", zipName),
                        Path.Combine(localSearchPath, zipName),
                        Path.Combine(localSearchPath, manifest.BackupSetId + ".zip")
                    };

                    string foundZip = zipCandidates.FirstOrDefault(File.Exists);
                    if (foundZip == null)
                    {
                        try
                        {
                            foundZip = Directory.GetFiles(localSearchPath, zipName, SearchOption.AllDirectories).FirstOrDefault()
                                    ?? Directory.GetFiles(localSearchPath, manifest.BackupSetId + ".zip", SearchOption.AllDirectories).FirstOrDefault();
                        }
                        catch { }
                    }

                    if (!string.IsNullOrEmpty(foundZip) && File.Exists(foundZip))
                    {
                        using (var fs = new FileStream(foundZip, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var zip = new ICSharpCode.SharpZipLib.Zip.ZipFile(fs))
                        {
                            if (!string.IsNullOrEmpty(capturedZipPassword))
                                zip.Password = capturedZipPassword;

                            foreach (ICSharpCode.SharpZipLib.Zip.ZipEntry entry in zip)
                            {
                                if (entry.IsDirectory)
                                {
                                    var cleanDir = entry.Name.Replace('/', '\\').Trim('\\');
                                    while (!string.IsNullOrEmpty(cleanDir))
                                    {
                                        folderSet.Add(cleanDir);
                                        cleanDir = Path.GetDirectoryName(cleanDir);
                                    }
                                    continue;
                                }

                                var cleanName = entry.Name.Replace('/', '\\').Trim('\\');
                                var size = entry.Size > 0 ? entry.Size : 0;
                                rootStats.SizeBytes += size;
                                rootStats.FileCount++;

                                var dir = Path.GetDirectoryName(cleanName);
                                while (!string.IsNullOrEmpty(dir))
                                {
                                    folderSet.Add(dir);
                                    if (!stats.TryGetValue(dir, out var st))
                                    {
                                        st = new SubFolderStats { RelativePath = dir };
                                        stats[dir] = st;
                                    }
                                    st.SizeBytes += size;
                                    st.FileCount++;
                                    dir = Path.GetDirectoryName(dir);
                                }
                            }
                        }
                        return (Folders: folderSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), Stats: stats);
                    }

                    var dirCandidates = new List<string>
                    {
                        Path.Combine(localSearchPath, manifest.RelativeLocation ?? "", manifest.BackupSetId),
                        Path.Combine(localSearchPath, manifest.BackupSetId)
                    };

                    string foundDir = dirCandidates.FirstOrDefault(Directory.Exists);
                    if (foundDir == null)
                    {
                        try
                        {
                            foundDir = Directory.GetDirectories(localSearchPath, manifest.BackupSetId, SearchOption.AllDirectories).FirstOrDefault();
                        }
                        catch { }
                    }

                    if (!string.IsNullOrEmpty(foundDir) && Directory.Exists(foundDir))
                    {
                        var allFiles = Directory.GetFiles(foundDir, "*", SearchOption.AllDirectories);
                        foreach (var filePath in allFiles)
                        {
                            var rel = filePath.Substring(foundDir.Length).TrimStart('\\');
                            long size = 0;
                            try { size = new FileInfo(filePath).Length; } catch { }

                            rootStats.SizeBytes += size;
                            rootStats.FileCount++;

                            var dir = Path.GetDirectoryName(rel);
                            while (!string.IsNullOrEmpty(dir))
                            {
                                folderSet.Add(dir);
                                if (!stats.TryGetValue(dir, out var st))
                                {
                                    st = new SubFolderStats { RelativePath = dir };
                                    stats[dir] = st;
                                }
                                st.SizeBytes += size;
                                st.FileCount++;
                                dir = Path.GetDirectoryName(dir);
                            }
                        }
                    }
                }

                return (Folders: folderSet.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), Stats: stats);
            });

            if (!IsDisposed && !Disposing)
            {
                _folderStats = scanResult.Stats;
            }
            return scanResult.Folders;
        }

        private void UpdateSourceModeUi()
        {
            pnlJob.Visible = rdoJob.Checked;
            pnlFolder.Visible = rdoFolder.Checked;
            pnlRemote.Visible = rdoRemote.Checked;

            _scanRequestId++;
            try { _scanCts?.Cancel(); } catch { }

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
                RemoteRoot = isSftp ? dest.SftpRemotePath : dest.FtpRemotePath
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
            _scanCts = new System.Threading.CancellationTokenSource();
            var ct = _scanCts.Token;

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
                    }, 10000, ct);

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
            if (_isRestoring || _zipPreviewCts != null) return;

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

            if (chkSelectiveFolder.Checked && _selectedRestoreItems.Count == 0)
            {
                MessageBox.Show(this,
                    Strings.IsVi
                        ? "Hãy chọn mục cần khôi phục hoặc bỏ tích chế độ chọn lọc để phục hồi toàn bộ."
                        : "Select items to restore or turn off selective restore to restore all data.",
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selectedSet = (BackupSetManifest)lvBackupSets.SelectedItems[0].Tag;
            var selectiveFolders = chkSelectiveFolder.Checked ? new List<string>(_selectedRestoreItems) : new List<string>();
            var selectedFiles = selectedSet.IsCompressed ? selectiveFolders : new List<string>();
            if (selectedFiles.Count > 0) selectiveFolders = new List<string>();

            string subFolderDesc;
            string subFolderLogDesc;
            if (selectedFiles.Count > 0)
            {
                subFolderDesc = Strings.IsVi ? $"{selectedFiles.Count:N0} tệp đã chọn" : $"{selectedFiles.Count:N0} selected files";
                subFolderLogDesc = subFolderDesc;
            }
            else if (selectiveFolders.Count == 0)
            {
                subFolderDesc = Strings.IsVi ? "Toàn bộ dữ liệu" : "All data";
                subFolderLogDesc = subFolderDesc;
            }
            else if (selectiveFolders.Count == 1)
            {
                string sizeInfo = _folderStats.TryGetValue(selectiveFolders[0], out var st) && (st.SizeBytes > 0 || st.FileCount > 0)
                    ? $" ({st.GetSizeDisplay(Strings.IsVi)})"
                    : "";
                subFolderDesc = Strings.IsVi ? $"Chỉ thư mục con '{selectiveFolders[0]}'{sizeInfo}" : $"Subfolder '{selectiveFolders[0]}'{sizeInfo} only";
                subFolderLogDesc = $"{selectiveFolders[0]}{sizeInfo}";
            }
            else
            {
                var folderLines = new List<string>();
                long totalBytes = 0;
                int totalFiles = 0;
                foreach (var folder in selectiveFolders)
                {
                    string sizeInfo = "";
                    if (_folderStats.TryGetValue(folder, out var st) && (st.SizeBytes > 0 || st.FileCount > 0))
                    {
                        totalBytes += st.SizeBytes;
                        totalFiles += st.FileCount;
                        sizeInfo = $" - {st.GetSizeDisplay(Strings.IsVi)}";
                    }
                    folderLines.Add($"• {folder}{sizeInfo}");
                }
                string sumStr = (totalBytes > 0 || totalFiles > 0) ? $" [{FormatBytes(totalBytes)}, {totalFiles:N0} {(Strings.IsVi ? "tệp" : "files")}]" : "";
                subFolderDesc = Strings.IsVi
                    ? $"{selectiveFolders.Count} thư mục con{sumStr}:\n  " + string.Join("\n  ", folderLines)
                    : $"{selectiveFolders.Count} subfolders{sumStr}:\n  " + string.Join("\n  ", folderLines);
                subFolderLogDesc = $"{selectiveFolders.Count} subfolders: '{string.Join("; ", selectiveFolders)}'";
            }

            string overwriteLine = chkOverwrite.Checked
                ? (Strings.IsVi ? "• Ghi đè tệp hiện có: CÓ (⚠ tệp trùng tên sẽ bị ghi đè)" : "• Overwrite existing files: YES (⚠ existing files will be overwritten)")
                : (Strings.IsVi ? "• Ghi đè tệp hiện có: KHÔNG (bỏ qua tệp đã tồn tại)" : "• Overwrite existing files: NO (skip existing files)");

            var confirmMsg = Strings.IsVi
                ? $"Chuẩn bị tiến hành phục hồi dữ liệu:\n\n• Điểm phục hồi: {selectedSet.BackupSetId}\n• Phạm vi: {subFolderDesc}\n• Thư mục đích: {canonicalTarget}\n{overwriteLine}\n\nHệ thống sẽ tự động ghép chuỗi Full + Incremental tương ứng.\nBạn có muốn tiếp tục không?"
                : $"Ready to restore data:\n\n• Restore Point: {selectedSet.BackupSetId}\n• Scope: {subFolderDesc}\n• Target: {canonicalTarget}\n{overwriteLine}\n\nSystem will automatically reconstruct the Full + Incremental chain.\nDo you want to proceed?";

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
                    ZipPasswordProtected = SecretProtector.Protect(txtPassword.Text),
                    SelectedSubFolder = string.Empty,
                    SelectedSubFolders = selectiveFolders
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
                    req.RemoteRoot = isSftp ? req.CustomDestination.SftpRemotePath : req.CustomDestination.FtpRemotePath;
                }

                RestoreResult result = null;

                // The Manager owns selective ZIP progress, cancellation, and the downloaded preview.
                bool useCachedPreview = selectedFiles.Count > 0 && _zipPreview?.HasCachedArchive == true;
                bool serviceReachable = selectedFiles.Count == 0 && _pipeClient != null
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
                        $"Bắt đầu phục hồi (trực tiếp): Bản sao lưu '{selectedSet.BackupSetId}', Phạm vi: {subFolderLogDesc}, Thư mục đích: '{canonicalTarget}'",
                        selectedJobId, selectedJobName, selectedSet.BackupSetId, canonicalTarget);

                    var restoreEngine = new RestoreEngine(_configStore);
                    var restoreOpts = new RestoreOptions
                    {
                        TargetDirectory = canonicalTarget,
                        OverwriteExisting = req.OverwriteExisting,
                        ZipPassword = txtPassword.Text,
                        SelectedSubFolders = selectiveFolders,
                        SelectedFiles = selectedFiles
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

                if (selectedFiles.Count > 0 && result?.Success != true)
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
                try { _scanCts?.Cancel(); _scanCts?.Dispose(); } catch { }
                try { _restoreCts?.Cancel(); _restoreCts?.Dispose(); } catch { }
                _uiFont?.Dispose();
                _boldFont?.Dispose();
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

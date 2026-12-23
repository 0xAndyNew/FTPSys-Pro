using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Ipc;
using FtpSysPro.Core.Logging;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class MainForm : Form
    {
        private static readonly Newtonsoft.Json.JsonSerializerSettings ReplaceCollectionSettings =
            new Newtonsoft.Json.JsonSerializerSettings { ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace };

        private readonly ConfigStore _configStore;
        private readonly PipeClient _pipeClient;
        private AppConfig _currentConfig;
        private readonly bool _startMinimized;
        private bool _allowVisible;

        // Cached GDI fonts, icons & tooltip (disposed in Dispose(bool) to prevent handle leaks)
        private Font _uiFont;
        private Font _boldFont;
        private Font _headerFont;
        private Font _smallFont;
        private Font _smallBoldFont;
        private Font _italicFont;
        private Icon _appIcon;
        private UiIcons _icons;
        private ImageList _tabImages;
        private ToolTip _toolTip;

        private ToolStrip toolStrip;
        private ToolStripButton btnRun;
        private ToolStripButton btnStop;
        private ToolStripSeparator sep2;
        private ToolStripButton btnRestore;
        private ToolStripButton btnLogs;
        private ToolStripButton btnSettings;
        private ToolStripButton btnRefresh;

        private JobListControl listJobs;
        private Label lblJobsHeader;
        private Button btnAddJobHeader;
        private StatusStrip statusStrip;
        private ToolStripStatusLabel lblServiceStatus;
        private ToolStripStatusLabel lblServiceAction;
        private ToolStripProgressBar progressBar;
        private ToolStripStatusLabel lblProgressPercent;
        private ToolStripStatusLabel lblLastBackup;

        // Right-side Cobian-style TabControl
        private SplitContainer splitContainer;
        private TabControl tabRight;
        private TabPage tabProperties;
        private TabPage tabHistory;
        private TabPage tabLog;
        private TabPage tabRestoreLog;
        private OperationLogControl operationRestoreLogControl;

        // Tab 1: Task Properties
        private Panel pnlPropHeader;
        private Label lblPropJobName;
        private Button btnQuickEditJob;
        private Label lblPropJobBadge;
        private DataGridView gridProperties;
        private DataGridViewTextBoxColumn colPropName;
        private DataGridViewTextBoxColumn colPropValue;

        // Tab 2: Execution History
        private DataGridView gridHistory;
        private Panel pnlHistTop;
        private Button btnHistRefresh;
        private Button btnHistClear;
        private Button btnHistDetails;
        private Label lblHistSummary;

        // Tab 3: Embedded Log Viewer
        private OperationLogControl operationLogControl;

        // Context menus
        private ContextMenuStrip _jobMenu;
        private ToolStripMenuItem itemRun;
        private ToolStripMenuItem itemStop;
        private ToolStripMenuItem itemEdit;
        private ToolStripMenuItem itemClone;
        private ToolStripMenuItem itemDelete;
        private ToolStripMenuItem itemHistory;
        private ToolStripMenuItem itemLogs;
        private ToolStripMenuItem itemTrayOpen;
        private ToolStripMenuItem itemTrayExit;

        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;

        private Timer refreshTimer;
        private bool _isClosingForReal;
        private bool _isServiceConnected;
        private bool _isPolling;
        private bool _isStartingService;
        private bool _suppressSelectionChanged;
        private string _lastLoadedHistoryJobId;
        private readonly HashSet<string> _runningJobIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly DateTime _managerStartedUtc = DateTime.UtcNow;
        private string _lastCompletionId = string.Empty;

        public MainForm(bool startMinimized = false)
        {
            _startMinimized = startMinimized;
            _allowVisible = !startMinimized;
            _configStore = new ConfigStore();
            _pipeClient = new PipeClient();

            ApplyLanguage();
            InitializeComponents();
            UpdateUiLanguage();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (!_allowVisible && value)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
            }
            base.SetVisibleCore(value);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Allow WM_SHOW_FTPSYSPRO across UIPI so non-elevated shortcut launches can restore elevated Manager from tray
            try
            {
                Program.ChangeWindowMessageFilterEx(Handle, Program.WM_SHOW_FTPSYSPRO, Program.MSGFLT_ALLOW, IntPtr.Zero);
            }
            catch { }
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9.5F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _headerFont = new Font("Segoe UI", 12F, FontStyle.Bold);
            _smallFont = new Font("Segoe UI", 8.5F);
            _smallBoldFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _italicFont = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            _icons = new UiIcons();
            _toolTip = new ToolTip();

            Text = $"{Strings.AppName} v{Strings.AppVersion}" + (Program.IsAdministrator() ? Strings.AdministratorBadge : "");
            Size = new Size(1180, 680);
            MinimumSize = new Size(960, 540);
            StartPosition = FormStartPosition.CenterScreen;
            Font = _uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;
            try { _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            Icon = _appIcon ?? SystemIcons.Shield;

            // Streamlined Modern Flat ToolStrip with Crisp Service Icons
            // (Add Job moved to Jobs sidebar '+'; Edit/Clone/Delete moved to each job's '...' menu)
            toolStrip = new ToolStrip
            {
                AutoSize = false,
                Height = 44,
                GripStyle = ToolStripGripStyle.Hidden,
                Padding = new Padding(10, 5, 10, 5),
                Font = _uiFont,
                ImageScalingSize = new Size(16, 16),
                Renderer = new ModernToolStripRenderer(drawBottomBorder: true)
            };

            btnRun = CreateToolbarButton(Strings.Run, _icons.Play, _boldFont, UiTheme.SuccessGreen);
            btnStop = CreateToolbarButton(Strings.Stop, _icons.Stop, _uiFont, Color.FromArgb(190, 38, 38));
            btnStop.Enabled = false;

            sep2 = new ToolStripSeparator { Margin = new Padding(6, 0, 6, 0) };

            btnRestore = CreateToolbarButton(Strings.Restore, _icons.Restore, _uiFont, UiTheme.TextPrimary);
            btnLogs = CreateToolbarButton(Strings.Logs, _icons.Logs, _uiFont, UiTheme.TextPrimary);
            btnSettings = CreateToolbarButton(Strings.Settings, _icons.Settings, _uiFont, UiTheme.TextPrimary);
            btnRefresh = CreateToolbarButton(Strings.Refresh, _icons.Refresh, _uiFont, UiTheme.TextPrimary);

            toolStrip.Items.AddRange(new ToolStripItem[] {
                btnRun, btnStop,
                sep2,
                btnRestore, btnLogs, btnSettings, btnRefresh
            });

            // Left Sidebar: Modern SQLBackupAndFTP-style Jobs Card (Header with '+' + Rich Job Rows with '...')
            var pnlJobsCard = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = JobListControl.SidebarCanvasBack,
                Padding = new Padding(1)
            };
            pnlJobsCard.Paint += (s, e) =>
            {
                using (var pen = new Pen(JobListControl.SidebarHeaderBack, 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, pnlJobsCard.Width - 1, pnlJobsCard.Height - 1);
                }
            };

            var pnlJobsHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = JobListControl.SidebarHeaderBack,
                Padding = new Padding(14, 0, 0, 0)
            };
            lblJobsHeader = new Label
            {
                Text = Strings.IsVi ? "Danh sách Job" : "Jobs",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = _headerFont,
                ForeColor = Color.White
            };
            btnAddJobHeader = new Button
            {
                Dock = DockStyle.Right,
                Width = 46,
                FlatStyle = FlatStyle.Flat,
                BackColor = JobListControl.SidebarHeaderBack,
                Image = _icons.PlusWhite,
                ImageAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btnAddJobHeader.FlatAppearance.BorderSize = 0;
            btnAddJobHeader.FlatAppearance.MouseOverBackColor = Color.FromArgb(63, 79, 96);
            btnAddJobHeader.FlatAppearance.MouseDownBackColor = UiTheme.AccentBlue;
            btnAddJobHeader.Click += (s, e) => AddNewJob();
            _toolTip.SetToolTip(btnAddJobHeader, Strings.Add);

            pnlJobsHeader.Controls.Add(lblJobsHeader);
            pnlJobsHeader.Controls.Add(btnAddJobHeader);

            listJobs = new JobListControl
            {
                Dock = DockStyle.Fill,
                IsJobRunning = id => !string.IsNullOrEmpty(id) && _runningJobIds.Contains(id)
            };
            listJobs.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressSelectionChanged) return;
                UpdateSelectedJobDetail();
                SyncRunStopButtonStates();
            };
            listJobs.JobDoubleClicked += vm => EditSelectedJob();
            listJobs.JobMenuRequested += (vm, screenPt) => ShowJobActionMenu(vm?.Job, screenPt);

            pnlJobsCard.Controls.Add(listJobs);
            pnlJobsCard.Controls.Add(pnlJobsHeader);

            _jobMenu = new ContextMenuStrip
            {
                Font = _uiFont,
                ImageScalingSize = new Size(16, 16),
                Renderer = new ModernToolStripRenderer()
            };
            itemEdit = new ToolStripMenuItem(Strings.Edit, _icons.Edit, (s, e) => EditSelectedJob());
            itemRun = new ToolStripMenuItem(Strings.Run, _icons.Play, async (s, e) => await RunSelectedJobAsync());
            itemStop = new ToolStripMenuItem(Strings.Stop, _icons.Stop, async (s, e) => await StopSelectedJobAsync()) { Enabled = false };
            itemClone = new ToolStripMenuItem(Strings.Clone, _icons.Clone, (s, e) => CloneSelectedJob());
            itemDelete = new ToolStripMenuItem(Strings.Delete, _icons.Delete, (s, e) => DeleteSelectedJob())
            {
                ForeColor = Color.FromArgb(190, 38, 38)
            };
            itemHistory = new ToolStripMenuItem(Strings.TabHistory, _icons.History, (s, e) =>
            {
                if (tabRight != null) tabRight.SelectedTab = tabHistory;
            });
            itemLogs = new ToolStripMenuItem(Strings.ViewJobLog, _icons.Logs, (s, e) =>
            {
                if (tabRight != null) tabRight.SelectedTab = tabLog;
                var job = GetSelectedJob();
                operationLogControl?.SetCurrentJob(job);
            });
            _jobMenu.Items.AddRange(new ToolStripItem[] {
                itemEdit, itemRun, itemStop, itemClone, new ToolStripSeparator(),
                itemHistory, itemLogs, new ToolStripSeparator(),
                itemDelete
            });

            // Right-side Cobian-style TabControl wrapped in crisp card with service icons
            var pnlRightCard = UiTheme.CreateDockedCard();
            _tabImages = new ImageList
            {
                ImageSize = new Size(16, 16),
                ColorDepth = ColorDepth.Depth32Bit
            };
            _tabImages.Images.Add("props", _icons.Properties);
            _tabImages.Images.Add("history", _icons.History);
            _tabImages.Images.Add("log", _icons.Logs);
            _tabImages.Images.Add("restore", _icons.Restore);

            tabRight = new TabControl
            {
                Dock = DockStyle.Fill,
                Alignment = TabAlignment.Bottom,
                Padding = new Point(12, 5),
                Font = _uiFont,
                ImageList = _tabImages
            };

            // -----------------------------------------------------------------
            // Tab 1: Task properties (Thuộc tính Job)
            // -----------------------------------------------------------------
            tabProperties = new TabPage
            {
                Text = Strings.TabTaskProperties,
                ImageKey = "props",
                BackColor = Color.White,
                Padding = new Padding(0)
            };

            pnlPropHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = 62,
                BackColor = Color.White
            };

            lblPropJobName = new Label
            {
                Text = Strings.NoJobSelected,
                Font = _headerFont,
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(16, 9),
                AutoSize = true,
                UseMnemonic = false
            };

            btnQuickEditJob = new Button
            {
                Size = new Size(28, 28),
                Location = new Point(180, 8),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                Image = _icons.PencilBlue,
                ImageAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand,
                Visible = false,
                TabStop = false
            };
            btnQuickEditJob.FlatAppearance.BorderSize = 0;
            btnQuickEditJob.FlatAppearance.MouseOverBackColor = UiTheme.AccentBlueSoft;
            btnQuickEditJob.FlatAppearance.MouseDownBackColor = Color.FromArgb(215, 234, 252);
            btnQuickEditJob.Click += (s, e) => EditSelectedJob();
            _toolTip.SetToolTip(btnQuickEditJob, Strings.Edit);

            lblPropJobBadge = new Label
            {
                Text = "",
                Font = _smallFont,
                ForeColor = UiTheme.SuccessGreen,
                Location = new Point(16, 37),
                AutoSize = true,
                UseMnemonic = false
            };

            pnlPropHeader.Controls.Add(lblPropJobName);
            pnlPropHeader.Controls.Add(btnQuickEditJob);
            pnlPropHeader.Controls.Add(lblPropJobBadge);

            var pnlPropDivider = new Panel
            {
                Dock = DockStyle.Top,
                Height = 1,
                BackColor = UiTheme.DividerColor
            };

            gridProperties = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells
            };
            UiTheme.StyleModernGrid(gridProperties, _uiFont, _smallBoldFont, rowHeight: 32);
            gridProperties.DefaultCellStyle.SelectionBackColor = Color.FromArgb(245, 248, 252);
            gridProperties.DefaultCellStyle.SelectionForeColor = UiTheme.TextPrimary;
            gridProperties.DefaultCellStyle.Padding = new Padding(14, 6, 14, 6);
            gridProperties.ColumnHeadersDefaultCellStyle.Padding = new Padding(14, 0, 14, 0);
            gridProperties.CellPainting += GridProperties_CellPainting;

            colPropName = new DataGridViewTextBoxColumn
            {
                Name = "colPropName",
                HeaderText = Strings.ColProperty,
                Width = 232,
                ReadOnly = true
            };
            colPropName.DefaultCellStyle.Font = _boldFont;
            colPropName.DefaultCellStyle.ForeColor = Color.FromArgb(71, 85, 105);
            colPropName.DefaultCellStyle.BackColor = Color.FromArgb(250, 251, 253);

            colPropValue = new DataGridViewTextBoxColumn
            {
                Name = "colPropValue",
                HeaderText = Strings.ColValue,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                ReadOnly = true
            };
            colPropValue.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            colPropValue.DefaultCellStyle.Font = _uiFont;
            colPropValue.DefaultCellStyle.ForeColor = UiTheme.TextPrimary;

            gridProperties.Columns.Add(colPropName);
            gridProperties.Columns.Add(colPropValue);

            tabProperties.Controls.Add(gridProperties);
            tabProperties.Controls.Add(pnlPropDivider);
            tabProperties.Controls.Add(pnlPropHeader);

            // -----------------------------------------------------------------
            // Tab 2: History (Lịch sử thực thi)
            // -----------------------------------------------------------------
            tabHistory = new TabPage
            {
                Text = Strings.TabHistory,
                ImageKey = "history",
                BackColor = Color.White,
                Padding = new Padding(0)
            };

            pnlHistTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Color.White,
                Padding = new Padding(12, 8, 12, 8)
            };
            pnlHistTop.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.DividerColor, 1))
                {
                    e.Graphics.DrawLine(pen, 0, pnlHistTop.Height - 1, pnlHistTop.Width, pnlHistTop.Height - 1);
                }
            };

            btnHistRefresh = new Button
            {
                Text = Strings.Refresh,
                Location = new Point(12, 8),
                Size = new Size(90, 30)
            };
            UiTheme.StyleSecondaryButton(btnHistRefresh, _uiFont);
            btnHistRefresh.Click += async (s, e) =>
            {
                var job = GetSelectedJob();
                await LoadSelectedJobHistoryAsync(job?.Id, forceReload: true);
            };

            btnHistClear = new Button
            {
                Text = Strings.ClearHistory,
                Location = new Point(110, 8),
                Size = new Size(116, 30)
            };
            UiTheme.StyleSecondaryButton(btnHistClear, _uiFont);
            btnHistClear.Click += (s, e) => ClearSelectedJobHistory();

            btnHistDetails = new Button
            {
                Text = Strings.ViewHistoryDetails,
                Location = new Point(234, 8),
                Size = new Size(124, 30)
            };
            UiTheme.StyleAccentOutlineButton(btnHistDetails, _uiFont);
            btnHistDetails.Click += (s, e) => ShowSelectedHistoryDetail();

            lblHistSummary = new Label
            {
                Text = Strings.HistNoRuns,
                Location = new Point(370, 14),
                AutoSize = true,
                Font = _italicFont,
                ForeColor = UiTheme.TextMuted
            };

            pnlHistTop.Controls.AddRange(new Control[] { btnHistRefresh, btnHistClear, btnHistDetails, lblHistSummary });

            gridHistory = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AutoGenerateColumns = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false
            };
            UiTheme.StyleModernGrid(gridHistory, _uiFont, _smallBoldFont, rowHeight: 30);

            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistStart", HeaderText = Strings.ColHistStartTime, DataPropertyName = "StartTime", Width = 140 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistDuration", HeaderText = Strings.ColHistDuration, DataPropertyName = "Duration", Width = 80 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistType", HeaderText = Strings.ColHistBackupType, DataPropertyName = "BackupTypeDisplay", Width = 80 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistStatus", HeaderText = Strings.ColHistStatus, DataPropertyName = "StatusDisplay", Width = 92 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistSize", HeaderText = Strings.ColHistSize, DataPropertyName = "SizeDisplay", Width = 90 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistFiles", HeaderText = Strings.ColHistFiles, DataPropertyName = "FilesDisplay", Width = 70 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistErrors", HeaderText = Strings.ColHistErrors, DataPropertyName = "ErrorsDisplay", Width = 110 });
            gridHistory.Columns.Add(new DataGridViewTextBoxColumn { Name = "colHistMessage", HeaderText = Strings.ColHistMessage, DataPropertyName = "MessageDisplay", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });

            gridHistory.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                ShowSelectedHistoryDetail(e.RowIndex);
            };
            gridHistory.CellClick += (s, e) =>
            {
                if (e.RowIndex < 0 || e.RowIndex >= gridHistory.Rows.Count || e.ColumnIndex < 0) return;
                var col = gridHistory.Columns[e.ColumnIndex];
                if (col.Name == "colHistErrors" || col.Name == "colHistStatus")
                {
                    ShowSelectedHistoryDetail(e.RowIndex);
                }
            };
            gridHistory.CellFormatting += GridHistory_CellFormatting;

            tabHistory.Controls.Add(gridHistory);
            tabHistory.Controls.Add(pnlHistTop);

            // -----------------------------------------------------------------
            // Tab 3: Operation Log (Nhật ký vận hành)
            // -----------------------------------------------------------------
            tabLog = new TabPage
            {
                Text = Strings.TabLog,
                ImageKey = "log",
                BackColor = Color.White,
                Padding = new Padding(0)
            };

            operationLogControl = new OperationLogControl(_configStore, _currentConfig);
            tabLog.Controls.Add(operationLogControl);

            // -----------------------------------------------------------------
            // Tab 4: Restore Log (Nhật ký phục hồi)
            // -----------------------------------------------------------------
            tabRestoreLog = new TabPage
            {
                Text = Strings.TabRestoreLog,
                ImageKey = "restore",
                BackColor = Color.White,
                Padding = new Padding(0)
            };

            operationRestoreLogControl = new OperationLogControl(_configStore, _currentConfig);
            operationRestoreLogControl.SetCustomLogFile(_configStore.RestoreLogFilePath, Strings.TabRestoreLog);
            tabRestoreLog.Controls.Add(operationRestoreLogControl);

            // Add all tabs to TabControl
            tabRight.TabPages.AddRange(new TabPage[] { tabProperties, tabHistory, tabLog, tabRestoreLog });
            pnlRightCard.Controls.Add(tabRight);

            tabRight.SelectedIndexChanged += async (s, e) =>
            {
                if (tabRight.SelectedTab == tabRestoreLog)
                {
                    operationRestoreLogControl?.SetCustomLogFile(_configStore.RestoreLogFilePath, Strings.TabRestoreLog);
                }
                else if (tabRight.SelectedTab == tabHistory)
                {
                    var job = GetSelectedJob();
                    await LoadSelectedJobHistoryAsync(job?.Id, forceReload: false);
                }
            };

            // SplitContainer with clean canvas gutters
            splitContainer = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                BackColor = UiTheme.CanvasBack,
                SplitterWidth = 8
            };
            splitContainer.Panel1.BackColor = UiTheme.CanvasBack;
            splitContainer.Panel1.Padding = new Padding(12, 12, 4, 12);
            splitContainer.Panel1.Controls.Add(pnlJobsCard);

            splitContainer.Panel2.BackColor = UiTheme.CanvasBack;
            splitContainer.Panel2.Padding = new Padding(4, 12, 12, 12);
            splitContainer.Panel2.Controls.Add(pnlRightCard);

            // Modern StatusStrip
            statusStrip = new StatusStrip
            {
                ShowItemToolTips = true,
                SizingGrip = false,
                Padding = new Padding(12, 4, 12, 4),
                Font = _uiFont,
                Renderer = new ModernToolStripRenderer(drawTopBorder: true)
            };
            lblServiceStatus = new ToolStripStatusLabel
            {
                Text = "● " + Strings.ServiceStatusDisconnected,
                Font = _boldFont
            };
            lblServiceAction = new ToolStripStatusLabel { IsLink = true, Text = "", Margin = new Padding(8, 0, 0, 0) };
            lblServiceAction.Click += async (s, e) => await StartOrRestartServiceAsync();

            progressBar = new ToolStripProgressBar
            {
                Visible = false,
                Style = ProgressBarStyle.Continuous,
                Minimum = 0,
                Maximum = 100,
                Width = 150
            };

            lblProgressPercent = new ToolStripStatusLabel
            {
                Visible = false,
                Text = "",
                Font = _boldFont,
                ForeColor = UiTheme.AccentBlue,
                Margin = new Padding(6, 2, 0, 2)
            };

            lblLastBackup = new ToolStripStatusLabel
            {
                Spring = true,
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = UiTheme.TextMuted,
                Margin = new Padding(10, 2, 0, 2)
            };
            statusStrip.Items.AddRange(new ToolStripItem[]
                { lblServiceStatus, lblServiceAction, progressBar, lblProgressPercent, lblLastBackup });

            // Tray
            trayMenu = new ContextMenuStrip
            {
                Font = _uiFont,
                Renderer = new ModernToolStripRenderer()
            };
            itemTrayOpen = new ToolStripMenuItem(Strings.TrayOpen, null, (s, e) => ShowMainWindow());
            var itemSep = new ToolStripSeparator();
            itemTrayExit = new ToolStripMenuItem(Strings.TrayExit, null, (s, e) => ExitApplication());
            trayMenu.Items.AddRange(new ToolStripItem[] { itemTrayOpen, itemSep, itemTrayExit });

            trayIcon = new NotifyIcon
            {
                Text = $"FTPSys Pro v{Strings.AppVersion}",
                Icon = _appIcon ?? SystemIcons.Shield,
                ContextMenuStrip = trayMenu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => ShowMainWindow();

            // Layout
            Controls.Add(splitContainer);
            Controls.Add(toolStrip);
            Controls.Add(statusStrip);

            // Wire events
            btnRun.Click += async (s, e) => await RunSelectedJobAsync();
            btnStop.Click += async (s, e) => await StopSelectedJobAsync();
            btnRestore.Click += (s, e) => OpenRestoreWizard();
            btnLogs.Click += (s, e) => OpenLogViewer();
            btnSettings.Click += (s, e) => OpenSettings();
            btnRefresh.Click += async (s, e) => await RefreshAllAsync();

            // Timer
            refreshTimer = new Timer { Interval = 3000 };
            refreshTimer.Tick += async (s, e) => await PeriodicCheckAsync();
            refreshTimer.Start();

            FormClosing += OnMainFormClosing;
            Load += async (s, e) =>
            {
                AdjustSplitterDistance();
                await RefreshAllAsync();
            };
            Shown += (s, e) =>
            {
                AdjustSplitterDistance();
                gridProperties?.ClearSelection();
            };
        }

        private static ToolStripButton CreateToolbarButton(string text, Image icon, Font font, Color foreColor)
        {
            return new ToolStripButton(text, icon)
            {
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                ImageAlign = ContentAlignment.MiddleLeft,
                ImageScaling = ToolStripItemImageScaling.None,
                Font = font,
                ForeColor = foreColor,
                Padding = new Padding(9, 4, 10, 4),
                Margin = new Padding(2, 2, 2, 2)
            };
        }

        private void ShowJobActionMenu(BackupJob job, Point screenPoint)
        {
            if (job == null || _jobMenu == null) return;
            string name = string.IsNullOrWhiteSpace(job.Name) ? Strings.DefaultNewJobName(1) : job.Name;
            string displayName = name.Length > 28 ? name.Substring(0, 27) + "…" : name;

            if (itemEdit != null) itemEdit.Text = Strings.IsVi ? $"Mở & chỉnh sửa \"{displayName}\"" : $"Edit {displayName}";
            if (itemRun != null) itemRun.Text = Strings.IsVi ? $"Chạy \"{displayName}\" ngay" : $"Run {displayName} now";
            if (itemStop != null) itemStop.Text = Strings.IsVi ? $"Dừng \"{displayName}\"" : $"Stop {displayName}";
            if (itemClone != null) itemClone.Text = Strings.IsVi ? $"Nhân bản \"{displayName}\"" : $"Clone {displayName}";
            if (itemDelete != null) itemDelete.Text = Strings.IsVi ? $"Xóa \"{displayName}\"" : $"Delete {displayName}";

            SyncRunStopButtonStates();
            _jobMenu.Show(screenPoint);
        }

        private void GridProperties_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0) return;

            e.PaintBackground(e.ClipBounds, true);

            // Bottom hairline divider
            using (var pen = new Pen(gridProperties.GridColor, 1))
            {
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }

            var row = gridProperties.Rows[e.RowIndex];
            var icon = row.Tag as Image;
            int textX = e.CellBounds.Left + 14;
            if (icon != null)
            {
                int iconY = e.CellBounds.Top + (e.CellBounds.Height - 16) / 2;
                e.Graphics.DrawImage(icon, e.CellBounds.Left + 12, iconY, 16, 16);
                textX = e.CellBounds.Left + 36;
            }

            string label = e.FormattedValue?.ToString() ?? string.Empty;
            var textRect = new Rectangle(textX, e.CellBounds.Top, Math.Max(10, e.CellBounds.Right - textX - 8), e.CellBounds.Height);
            TextRenderer.DrawText(
                e.Graphics,
                label,
                e.CellStyle.Font ?? _boldFont,
                textRect,
                e.CellStyle.ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            e.Handled = true;
        }

        private void ApplyLanguage()
        {
            _currentConfig = _configStore.LoadConfig() ?? new AppConfig();
            if (_currentConfig.Jobs == null)
                _currentConfig.Jobs = new List<BackupJob>();
            if (_currentConfig.Settings == null)
                _currentConfig.Settings = new AppSettings();

            Strings.SetLanguage(_currentConfig.Settings.Language ?? "en");
        }

        public void UpdateUiLanguage()
        {
            if (InvokeRequired)
            {
                Invoke(new Action(UpdateUiLanguage));
                return;
            }

            // Window Title
            Text = $"{Strings.AppName} v{Strings.AppVersion}" + (Program.IsAdministrator() ? Strings.AdministratorBadge : "");

            // ToolStrip buttons
            if (btnRun != null) btnRun.Text = Strings.Run;
            if (btnStop != null) btnStop.Text = Strings.Stop;
            if (btnRestore != null) btnRestore.Text = Strings.Restore;
            if (btnLogs != null) btnLogs.Text = Strings.Logs;
            if (btnSettings != null) btnSettings.Text = Strings.Settings;
            if (btnRefresh != null) btnRefresh.Text = Strings.Refresh;
            if (lblJobsHeader != null) lblJobsHeader.Text = Strings.IsVi ? "Danh sách Job" : "Jobs";
            if (btnAddJobHeader != null && _toolTip != null) _toolTip.SetToolTip(btnAddJobHeader, Strings.Add);
            if (btnQuickEditJob != null && _toolTip != null) _toolTip.SetToolTip(btnQuickEditJob, Strings.Edit);

            // Context Menu Items
            if (itemRun != null) itemRun.Text = Strings.Run;
            if (itemStop != null) itemStop.Text = Strings.Stop;
            if (itemEdit != null) itemEdit.Text = Strings.Edit;
            if (itemClone != null) itemClone.Text = Strings.Clone;
            if (itemDelete != null) itemDelete.Text = Strings.Delete;
            if (itemHistory != null) itemHistory.Text = Strings.TabHistory;
            if (itemLogs != null) itemLogs.Text = Strings.ViewJobLog;

            // Cobian-style Tabs
            if (tabProperties != null) tabProperties.Text = Strings.TabTaskProperties;
            if (tabHistory != null) tabHistory.Text = Strings.TabHistory;
            if (tabLog != null) tabLog.Text = Strings.TabLog;
            if (tabRestoreLog != null) tabRestoreLog.Text = Strings.TabRestoreLog;

            // Property-Value column headers
            if (colPropName != null) colPropName.HeaderText = Strings.ColProperty;
            if (colPropValue != null) colPropValue.HeaderText = Strings.ColValue;

            // History toolbar & headers
            if (btnHistRefresh != null) btnHistRefresh.Text = Strings.Refresh;
            if (btnHistClear != null) btnHistClear.Text = Strings.ClearHistory;
            if (btnHistDetails != null) btnHistDetails.Text = Strings.ViewHistoryDetails;
            if (gridHistory != null)
            {
                if (gridHistory.Columns["colHistStart"] != null) gridHistory.Columns["colHistStart"].HeaderText = Strings.ColHistStartTime;
                if (gridHistory.Columns["colHistDuration"] != null) gridHistory.Columns["colHistDuration"].HeaderText = Strings.ColHistDuration;
                if (gridHistory.Columns["colHistType"] != null) gridHistory.Columns["colHistType"].HeaderText = Strings.ColHistBackupType;
                if (gridHistory.Columns["colHistStatus"] != null) gridHistory.Columns["colHistStatus"].HeaderText = Strings.ColHistStatus;
                if (gridHistory.Columns["colHistSize"] != null) gridHistory.Columns["colHistSize"].HeaderText = Strings.ColHistSize;
                if (gridHistory.Columns["colHistFiles"] != null) gridHistory.Columns["colHistFiles"].HeaderText = Strings.ColHistFiles;
                if (gridHistory.Columns["colHistErrors"] != null) gridHistory.Columns["colHistErrors"].HeaderText = Strings.ColHistErrors;
                if (gridHistory.Columns["colHistMessage"] != null) gridHistory.Columns["colHistMessage"].HeaderText = Strings.ColHistMessage;
            }

            // Embedded Operation Logs
            operationLogControl?.UpdateUiLanguage();
            operationRestoreLogControl?.UpdateUiLanguage();

            // Tray
            if (itemTrayOpen != null) itemTrayOpen.Text = Strings.TrayOpen;
            if (itemTrayExit != null) itemTrayExit.Text = Strings.TrayExit;
            if (trayIcon != null) trayIcon.Text = $"FTPSys Pro v{Strings.AppVersion}";

            // Status strip
            if (lblServiceStatus != null && lblServiceAction != null)
            {
                if (_isServiceConnected)
                {
                    lblServiceStatus.Text = "● " + Strings.ServiceStatusConnected;
                    lblServiceStatus.ForeColor = UiTheme.SuccessGreen;
                    lblServiceAction.Text = "";
                }
                else
                {
                    lblServiceStatus.Text = "● " + Strings.ServiceStatusDisconnected;
                    lblServiceStatus.ForeColor = Color.Firebrick;
                    lblServiceAction.Text = Strings.ServiceStartPrompt;
                }
            }

            // Refresh grid data to re-evaluate ViewModel string properties
            RefreshJobGrid();
        }

        private void EnsureConfig()
        {
            if (_currentConfig == null) _currentConfig = new AppConfig();
            if (_currentConfig.Jobs == null) _currentConfig.Jobs = new List<BackupJob>();
            if (_currentConfig.Settings == null) _currentConfig.Settings = new AppSettings();
        }

        private BackupJob GetSelectedJob()
        {
            return listJobs?.SelectedViewModel?.Job;
        }

        private async void AddNewJob()
        {
            try
            {
                EnsureConfig();
                var newJob = new BackupJob { Name = Strings.DefaultNewJobName(_currentConfig.Jobs.Count + 1) };
                using (var dlg = new JobEditDialog(newJob, true))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _currentConfig.Jobs.Add(dlg.ResultJob);
                        bool saved = await SaveConfigToServiceAsync();
                        if (IsDisposed || Disposing) return;
                        if (!saved)
                        {
                            _currentConfig.Jobs.Remove(dlg.ResultJob);
                            return;
                        }
                        RefreshJobGrid(dlg.ResultJob.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void EditSelectedJob()
        {
            try
            {
                EnsureConfig();
                var job = GetSelectedJob();
                if (job == null) return;

                using (var dlg = new JobEditDialog(job, false))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        var idx = _currentConfig.Jobs.FindIndex(j => j.Id == job.Id);
                        if (idx >= 0)
                        {
                            var previous = _currentConfig.Jobs[idx];
                            _currentConfig.Jobs[idx] = dlg.ResultJob;
                            bool saved = await SaveConfigToServiceAsync();
                            if (IsDisposed || Disposing) return;
                            if (!saved)
                            {
                                _currentConfig.Jobs[idx] = previous;
                                return;
                            }
                            RefreshJobGrid(dlg.ResultJob.Id);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void CloneSelectedJob()
        {
            try
            {
                EnsureConfig();
                var job = GetSelectedJob();
                if (job == null) return;

                var copy = job.Clone();
                _currentConfig.Jobs.Add(copy);
                bool saved = await SaveConfigToServiceAsync();
                if (IsDisposed || Disposing) return;
                if (!saved)
                {
                    _currentConfig.Jobs.Remove(copy);
                    return;
                }
                RefreshJobGrid(copy.Id);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void DeleteSelectedJob()
        {
            try
            {
                EnsureConfig();
                var job = GetSelectedJob();
                if (job == null) return;

                if (_runningJobIds.Contains(job.Id))
                {
                    MessageBox.Show(this,
                        Strings.IsVi
                            ? $"Job '{job.Name}' đang chạy sao lưu. Vui lòng dừng Job trước khi xóa."
                            : $"Job '{job.Name}' is currently running. Please stop the job before deleting it.",
                        Strings.ConfirmDeleteTitle,
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }

                if (MessageBox.Show(this, $"{Strings.ConfirmDeleteJob}\n\nJob: {job.Name}", Strings.ConfirmDeleteTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    var idx = _currentConfig.Jobs.FindIndex(j => j.Id == job.Id);
                    if (idx < 0) return;
                    var removed = _currentConfig.Jobs[idx];
                    _currentConfig.Jobs.RemoveAt(idx);
                    if (await SaveConfigToServiceAsync())
                    {
                        _configStore.DeleteJobData(job.Id);
                    }
                    else
                    {
                        _currentConfig.Jobs.Insert(idx, removed);
                        return;
                    }
                    if (IsDisposed || Disposing) return;
                    RefreshJobGrid();
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task RunSelectedJobAsync()
        {
            var job = GetSelectedJob();
            if (job == null) return;

            btnRun.Enabled = false;
            if (itemRun != null) itemRun.Enabled = false;

            try
            {
                var req = new RunJobRequest { JobId = job.Id, BackupType = job.BackupType };
                var resp = await _pipeClient.SendAsync(new IpcMessage
                {
                    Action = IpcActions.RunJob,
                    PayloadJson = Newtonsoft.Json.JsonConvert.SerializeObject(req)
                });

                if (IsDisposed || Disposing) return;

                if (resp != null && resp.Success)
                {
                    _runningJobIds.Add(job.Id);
                    SyncRunStopButtonStates();
                    await RefreshAllAsync();
                }
                else
                {
                    MessageBox.Show(this, Strings.UnableToStartJob + (resp?.ErrorMessage ?? "Unknown error"), Strings.ExecutionErrorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    MessageBox.Show(this, Strings.UnableToStartJob + ex.Message, Strings.ExecutionErrorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                {
                    SyncRunStopButtonStates();
                }
            }
        }

        private async Task StopSelectedJobAsync()
        {
            var job = GetSelectedJob();
            if (job == null || !_runningJobIds.Contains(job.Id)) return;

            if (MessageBox.Show(this, Strings.ConfirmStopJob, Strings.StopJobTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
            {
                try
                {
                    await _pipeClient.SendAsync(new IpcMessage
                    {
                        Action = IpcActions.StopJob,
                        PayloadJson = job.Id
                    });
                    if (!IsDisposed && !Disposing)
                    {
                        await RefreshAllAsync();
                    }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && !Disposing)
                    {
                        MessageBox.Show(this, (Strings.IsVi ? "Không thể dừng Job: " : "Could not stop job: ") + ex.Message,
                            Strings.StopJobTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void OpenRestoreWizard()
        {
            EnsureConfig();
            var selectedJob = GetSelectedJob();
            using (var dlg = new RestoreWizardDialog(_currentConfig.Jobs, _pipeClient, selectedJob?.Id, _configStore))
            {
                dlg.ShowDialog(this);
            }
            operationRestoreLogControl?.SetCustomLogFile(_configStore.RestoreLogFilePath, Strings.TabRestoreLog);
        }

        private async void OpenSettings()
        {
            EnsureConfig();
            using (var dlg = new SettingsDialog(_currentConfig.Settings, _pipeClient))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _currentConfig.Settings = dlg.ResultSettings;
                    Strings.SetLanguage(_currentConfig.Settings.Language);
                    UpdateUiLanguage();
                    var (saved, savedViaService) = await SaveConfigWithSourceAsync();
                    if (saved)
                    {
                        if (savedViaService)
                        {
                            // Service (LocalSystem) already updated the all-users Task Scheduler entry;
                            // remove any legacy per-user Run entry to prevent duplicate launches.
                            Utils.StartupHelper.DeleteLegacyCurrentUserRunValue();
                        }
                        else
                        {
                            Utils.StartupHelper.SetRunAtStartup(
                                _currentConfig.Settings.StartWithWindows,
                                _currentConfig.Settings.StartMinimizedToTray);
                        }
                    }
                }
            }
        }

        private async Task<bool> SaveConfigToServiceAsync()
        {
            var (saved, _) = await SaveConfigWithSourceAsync();
            return saved;
        }

        private async Task<(bool Saved, bool SavedViaService)> SaveConfigWithSourceAsync()
        {
            EnsureConfig();

            // Prefer persisting through the Service over IPC to avoid dual-process file races
            if (_isServiceConnected)
            {
                try
                {
                    var resp = await _pipeClient.SendAsync(new IpcMessage
                    {
                        Action = IpcActions.SaveConfig,
                        PayloadJson = Newtonsoft.Json.JsonConvert.SerializeObject(_currentConfig)
                    });

                    if (resp != null && resp.Success)
                        return (true, true);
                }
                catch
                {
                    // Fall through to local ConfigStore save if service just went offline
                }
            }

            try
            {
                _configStore.SaveConfig(_currentConfig);
                return (true, false);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    MessageBox.Show(this,
                        (Strings.IsVi ? "Không thể lưu cấu hình: " : "Failed to save configuration: ") + ex.Message,
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return (false, false);
            }
        }

        private async Task RefreshAllAsync()
        {
            try
            {
                var resp = await _pipeClient.SendAsync(new IpcMessage { Action = IpcActions.GetConfig }, 3000);
                if (IsDisposed || Disposing) return;

                if (resp != null && resp.Success && !string.IsNullOrEmpty(resp.PayloadJson))
                {
                    _isServiceConnected = true;
                    lblServiceStatus.Text = "● " + Strings.ServiceStatusConnected;
                    lblServiceStatus.ForeColor = UiTheme.SuccessGreen;
                    lblServiceAction.Text = "";

                    var serviceConfig = Newtonsoft.Json.JsonConvert.DeserializeObject<AppConfig>(resp.PayloadJson, ReplaceCollectionSettings);
                    if (serviceConfig != null)
                    {
                        if (serviceConfig.Settings?.Language != null &&
                            !string.Equals(serviceConfig.Settings.Language, _currentConfig?.Settings?.Language, StringComparison.OrdinalIgnoreCase))
                        {
                            _currentConfig = serviceConfig;
                            Strings.SetLanguage(_currentConfig.Settings.Language);
                            UpdateUiLanguage();
                            return;
                        }
                        _currentConfig = serviceConfig;
                    }
                }
                else
                {
                    SetDisconnectedState();
                    _currentConfig = _configStore.LoadConfig();
                }
            }
            catch
            {
                if (IsDisposed || Disposing) return;
                SetDisconnectedState();
                try { _currentConfig = _configStore.LoadConfig(); } catch { }
            }

            EnsureConfig();
            RefreshJobGrid();
        }

        private void SetDisconnectedState()
        {
            _isServiceConnected = false;
            _runningJobIds.Clear();
            lblServiceStatus.Text = "● " + Strings.ServiceStatusDisconnected;
            lblServiceStatus.ForeColor = Color.Firebrick;
            lblServiceAction.Text = Strings.ServiceStartPrompt;
            progressBar.Visible = false;
            lblProgressPercent.Visible = false;
            lblProgressPercent.Text = "";
            SyncRunStopButtonStates();
        }

        private void SyncRunStopButtonStates()
        {
            var selectedJob = GetSelectedJob();
            bool hasSelection = selectedJob != null;
            bool selectedIsRunning = hasSelection && _runningJobIds.Contains(selectedJob.Id);

            if (btnRun != null) btnRun.Enabled = _isServiceConnected && hasSelection && !selectedIsRunning;
            if (btnStop != null) btnStop.Enabled = _isServiceConnected && selectedIsRunning;
            if (itemRun != null) itemRun.Enabled = _isServiceConnected && hasSelection && !selectedIsRunning;
            if (itemStop != null) itemStop.Enabled = _isServiceConnected && selectedIsRunning;
            listJobs?.Invalidate();
        }

        private async Task PeriodicCheckAsync()
        {
            if (_isPolling || IsDisposed || Disposing) return;
            _isPolling = true;

            try
            {
                var resp = await _pipeClient.SendAsync(new IpcMessage
                {
                    Action = IpcActions.GetRunningJobs,
                    PayloadJson = Newtonsoft.Json.JsonConvert.SerializeObject(_lastCompletionId)
                }, 1500);
                if (IsDisposed || Disposing) return;

                if (resp != null && resp.Success)
                {
                    _isServiceConnected = true;
                    lblServiceStatus.Text = "● " + Strings.ServiceStatusConnected;
                    lblServiceStatus.ForeColor = UiTheme.SuccessGreen;
                    lblServiceAction.Text = "";

                    var running = (!string.IsNullOrEmpty(resp.PayloadJson)
                        ? Newtonsoft.Json.JsonConvert.DeserializeObject<List<JobProgressInfo>>(resp.PayloadJson)
                        : null) ?? new List<JobProgressInfo>();
                    var activeIds = running.Select(job => job.JobId);
                    var finishedLegacyIds = resp.BackupCompletions == null
                        ? _runningJobIds.Except(activeIds, StringComparer.OrdinalIgnoreCase).ToList()
                        : new List<string>();

                    _runningJobIds.Clear();
                    _runningJobIds.UnionWith(activeIds);
                    if (running.Count > 0)
                    {
                        var selectedJob = GetSelectedJob();
                        var active = (selectedJob != null ? running.FirstOrDefault(r => r.JobId == selectedJob.Id) : null) ?? running[0];
                        int percent = (int)Math.Max(0, Math.Min(100, Math.Round(active.PercentComplete)));

                        progressBar.Visible = true;
                        progressBar.Style = ProgressBarStyle.Continuous;
                        progressBar.Value = percent;

                        string phaseName = FormatPhase(active.CurrentPhase);
                        string phase = string.IsNullOrEmpty(phaseName) ? "" : $" ({phaseName})";
                        lblProgressPercent.Visible = true;
                        lblProgressPercent.Text = $"{percent}%{phase}";
                        lblProgressPercent.ToolTipText = $"{active.JobName}: {percent}%{phase} - {JobViewModel.FormatBytes(active.ProcessedBytes)} / {JobViewModel.FormatBytes(active.TotalBytes)}";

                        if (refreshTimer.Interval != 1000)
                            refreshTimer.Interval = 1000;
                    }
                    else
                    {
                        progressBar.Visible = false;
                        lblProgressPercent.Visible = false;
                        lblProgressPercent.Text = "";

                        int idleInterval = Visible ? 3000 : 8000;
                        if (refreshTimer.Interval != idleInterval)
                            refreshTimer.Interval = idleInterval;

                    }

                    SyncRunStopButtonStates();
                    var completions = resp.BackupCompletions;
                    if (completions?.Count > 0)
                    {
                        _lastCompletionId = completions[completions.Count - 1].RunId;
                        var newCompletions = completions.Where(run => run.CompletedUtc >= _managerStartedUtc).ToList();
                        if (newCompletions.Count > 0)
                        {
                            await RefreshAllAsync();
                            if (IsDisposed || Disposing) return;
                            foreach (var run in newCompletions)
                                ShowBackupCompletion(run.JobName, run.Status, run.BackedUpFiles, run.BackedUpBytes);
                        }
                    }
                    else if (finishedLegacyIds.Count > 0)
                    {
                        await RefreshAllAsync();
                        if (IsDisposed || Disposing) return;
                        foreach (var job in _currentConfig.Jobs.Where(job => finishedLegacyIds.Contains(job.Id)
                            && job.LastRunUtc >= _managerStartedUtc))
                            ShowBackupCompletion(job.Name, job.LastStatus, job.LastFileCount, job.LastSizeBytes);
                    }
                }
                else
                {
                    SetDisconnectedState();
                }
            }
            catch
            {
                if (!IsDisposed && !Disposing)
                {
                    SetDisconnectedState();
                }
            }
            finally
            {
                _isPolling = false;
            }
        }

        private void ShowBackupCompletion(string jobName, JobExecutionStatus status, int files, long bytes)
        {
            var settings = _currentConfig?.Settings;
            string message;
            ToolTipIcon icon;
            bool showNotification;
            switch (status)
            {
                case JobExecutionStatus.Failed:
                    message = Strings.TrayBalloonFailed;
                    icon = ToolTipIcon.Error;
                    showNotification = settings?.ShowNotificationsOnError != false;
                    break;
                case JobExecutionStatus.Warning:
                    message = Strings.TrayBalloonWarning;
                    icon = ToolTipIcon.Warning;
                    showNotification = settings?.ShowNotificationsOnError != false;
                    break;
                case JobExecutionStatus.Cancelled:
                    message = Strings.TrayBalloonCancelled;
                    icon = ToolTipIcon.Info;
                    showNotification = true;
                    break;
                case JobExecutionStatus.Success:
                    message = Strings.TrayBalloonSuccess;
                    icon = ToolTipIcon.Info;
                    showNotification = settings?.ShowNotificationsOnSuccess != false;
                    break;
                default:
                    return;
            }

            if (status == JobExecutionStatus.Success || status == JobExecutionStatus.Warning)
                message += $" · {files:N0} {(Strings.IsVi ? "tệp" : "files")} ({JobViewModel.FormatBytes(bytes)})";

            string summary = $"{jobName} · {message}";
            lblLastBackup.Text = summary;
            lblLastBackup.ToolTipText = summary;
            if (showNotification)
                trayIcon.ShowBalloonTip(4000, Strings.AppName, summary, icon);
        }

        private void OpenLogViewer(string initialJob = null)
        {
            using (var dlg = new LogViewerDialog(_configStore, _currentConfig, initialJob))
            {
                dlg.ShowDialog(this);
            }
        }

        private async Task StartOrRestartServiceAsync()
        {
            if (_isStartingService) return;
            _isStartingService = true;
            lblServiceAction.Text = Strings.StartingService;
            string errorMessage = null;

            try
            {
                await Task.Run(() =>
                {
                    try
                    {
                        using (var sc = new ServiceController("FtpSysProService"))
                        {
                            if (sc.Status != ServiceControllerStatus.Running)
                            {
                                sc.Start();
                                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        try
                        {
                            var psi = new ProcessStartInfo("sc.exe", "start FtpSysProService")
                            {
                                Verb = "runas",
                                UseShellExecute = true,
                                WindowStyle = ProcessWindowStyle.Hidden
                            };
                            using (var proc = Process.Start(psi))
                            {
                                proc?.WaitForExit(15000);
                            }

                            using (var sc = new ServiceController("FtpSysProService"))
                            {
                                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                            }
                        }
                        catch (Exception ex)
                        {
                            errorMessage = ex.Message;
                        }
                    }
                });

                if (IsDisposed || Disposing) return;

                if (!string.IsNullOrEmpty(errorMessage))
                {
                    MessageBox.Show(this, Strings.UnableToStartService + errorMessage, Strings.ServiceErrorTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }

                await RefreshAllAsync();
            }
            finally
            {
                _isStartingService = false;
            }
        }

        private void RefreshJobGrid(string selectJobId = null)
        {
            string previousId = selectJobId ?? GetSelectedJob()?.Id;

            _suppressSelectionChanged = true;
            try
            {
                var list = (_currentConfig?.Jobs ?? new List<BackupJob>())
                    .Select(j => new JobViewModel(j))
                    .ToList();
                listJobs?.SetJobs(list, previousId);
            }
            finally
            {
                _suppressSelectionChanged = false;
            }

            _lastLoadedHistoryJobId = null;
            UpdateSelectedJobDetail();
            SyncRunStopButtonStates();
        }

        private void UpdateSelectedJobDetail()
        {
            var vm = listJobs?.SelectedViewModel;
            var job = vm?.Job;

            UpdateSelectedJobProperties(job, vm);
            operationLogControl?.SetCurrentJob(job);

            // Lazy-load history asynchronously only when the History tab is visible to keep UI instant
            if (tabRight != null && tabRight.SelectedTab == tabHistory)
            {
                _ = LoadSelectedJobHistoryAsync(job?.Id, forceReload: false);
            }
        }

        private void AddPropertyRow(Image icon, string name, string value, bool boldValue = false, Color? valueColor = null)
        {
            int rowIdx = gridProperties.Rows.Add(name, value);
            var row = gridProperties.Rows[rowIdx];
            row.Tag = icon;
            if (boldValue)
            {
                row.Cells[1].Style.Font = _boldFont;
            }
            if (valueColor.HasValue)
            {
                row.Cells[1].Style.ForeColor = valueColor.Value;
            }
        }

        private void UpdateSelectedJobProperties(BackupJob job, JobViewModel vm)
        {
            gridProperties.SuspendLayout();
            gridProperties.Rows.Clear();

            if (job == null)
            {
                lblPropJobName.Text = Strings.NoJobSelected;
                lblPropJobBadge.Text = "";
                if (btnQuickEditJob != null) btnQuickEditJob.Visible = false;
                AddPropertyRow(_icons?.Server, Strings.PropTaskName, "-");
                gridProperties.ResumeLayout();
                return;
            }

            // 1. Header + inline quick Edit pencil button
            lblPropJobName.MaximumSize = new Size(Math.Max(160, pnlPropHeader.ClientSize.Width - 68), 0);
            lblPropJobName.Text = job.Name ?? string.Empty;
            if (btnQuickEditJob != null)
            {
                btnQuickEditJob.Visible = true;
                btnQuickEditJob.Location = new Point(Math.Min(lblPropJobName.Right + 6, Math.Max(16, pnlPropHeader.ClientSize.Width - 40)), lblPropJobName.Top - 1);
            }
            string statusStr = vm != null ? vm.StatusDisplay : Strings.StatusIdle;
            lblPropJobBadge.Text = $"● {(job.Enabled ? Strings.BadgeEnabled : Strings.BadgeDisabled)}  •  {Strings.BackupMode}: {(job.BackupType == BackupType.Full ? Strings.ModeFull : Strings.ModeIncremental)}  •  {statusStr}";
            lblPropJobBadge.ForeColor = job.Enabled ? UiTheme.SuccessGreen : UiTheme.TextMuted;

            // 2. Service Property | Value rows with crisp icons for every service item
            AddPropertyRow(_icons?.Server, Strings.PropTaskName, job.Name ?? Strings.NoneOrEmpty, boldValue: true);
            AddPropertyRow(_icons?.TagId, Strings.PropTaskId, job.Id ?? "-");
            AddPropertyRow(job.Enabled ? _icons?.CheckCircle : _icons?.WarningCircle, Strings.PropEnabled, job.Enabled ? Strings.Yes : Strings.No);
            AddPropertyRow(_icons?.Database, Strings.PropBackupType, job.BackupType == BackupType.Full ? Strings.ModeFull : Strings.ModeIncremental, boldValue: true);

            string sourcesText = (job.SourceDirectories != null && job.SourceDirectories.Count > 0)
                ? string.Join(Environment.NewLine, job.SourceDirectories)
                : Strings.NoneOrEmpty;
            AddPropertyRow(_icons?.Folder, Strings.PropSource, sourcesText, boldValue: true, valueColor: UiTheme.AccentBlue);

            string sourceSizeText = job.SourceSizeBytes > 0
                ? $"{JobViewModel.FormatBytes(job.SourceSizeBytes)} ({job.SourceFileCount:N0} {Strings.FilesUnit})"
                : (job.SourceDirectories != null && job.SourceDirectories.Count > 0 ? Strings.DetailNotScannedOrZero : "-");
            AddPropertyRow(_icons?.HardDrive, Strings.PropSourceSize, sourceSizeText, boldValue: true);

            Image destIcon = (job.Destination != null && (job.Destination.Type == DestinationType.Ftp || job.Destination.Type == DestinationType.Sftp))
                ? _icons?.Cloud
                : _icons?.Folder;
            AddPropertyRow(destIcon, Strings.PropDestination, vm != null ? vm.DestinationDisplay : "-", boldValue: true, valueColor: UiTheme.AccentBlue);
            AddPropertyRow(_icons?.Shield, Strings.PropVss, (job.Integrity?.EnableVss == true) ? Strings.Yes : Strings.No);

            string compText = (job.Compression != null && job.Compression.Enabled)
                ? Strings.DetailZipLevel(job.Compression.Level)
                : Strings.DirectCopyUncompressed;
            AddPropertyRow(_icons?.Archive, Strings.PropCompression, compText);

            string encText = (job.Compression != null && job.Compression.EncryptWithPassword)
                ? Strings.EncryptedAes256
                : Strings.NotEncrypted;
            AddPropertyRow(_icons?.Lock, Strings.PropEncryption, encText);

            string schedText = (job.Schedules != null && job.Schedules.Count > 0)
                ? string.Join(Environment.NewLine, job.Schedules.Select(s => JobEditDialog.FormatScheduleDetail(s)))
                : Strings.ScheduleManualOnly;
            AddPropertyRow(_icons?.Calendar, Strings.PropSchedule, schedText);

            string retText = Strings.RetentionKeepAllText;
            if (job.Retention != null)
            {
                if (job.Retention.Type == RetentionType.KeepDays)
                    retText = Strings.RetentionDaysText(job.Retention.KeepDays);
                else if (job.Retention.Type == RetentionType.KeepFullCount)
                    retText = Strings.RetentionCountText(job.Retention.KeepFullCount);

                if (job.BackupType == BackupType.Incremental &&
                    job.Retention.AutoFullAfterIncrementals &&
                    job.Retention.FullBackupEveryNIncrementals > 0)
                {
                    retText += " | " + Strings.RetentionAutoFullSummary(job.Retention.FullBackupEveryNIncrementals);
                }
            }
            AddPropertyRow(_icons?.Retention, Strings.PropRetention, retText);

            string alertText = (job.Notification != null && job.Notification.Enabled && job.Notification.Recipients != null && job.Notification.Recipients.Count > 0)
                ? $"{Strings.Yes} ({string.Join(", ", job.Notification.Recipients)})"
                : Strings.AlertDisabled;
            AddPropertyRow(_icons?.Mail, Strings.PropAlert, alertText);

            string retryText = (job.Integrity != null) ? Strings.RetryCountText(job.Integrity.NetworkRetryCount) : "-";
            AddPropertyRow(_icons?.Refresh, Strings.PropNetworkRetry, retryText);

            string lastRunText = job.LastRunUtc.HasValue
                ? $"{job.LastRunUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                : Strings.NeverExecuted;
            AddPropertyRow(_icons?.History, Strings.PropLastRun, lastRunText);

            string lastResultText = !string.IsNullOrWhiteSpace(job.LastMessage)
                ? job.LastMessage
                : (job.LastRunUtc.HasValue ? statusStr : "-");
            Image resultIcon = job.LastStatus == JobExecutionStatus.Failed ? _icons?.ErrorCircle
                : job.LastStatus == JobExecutionStatus.Warning ? _icons?.WarningCircle
                : _icons?.CheckCircle;
            AddPropertyRow(resultIcon, Strings.PropLastResult, lastResultText, boldValue: true);

            string nextRunText = job.NextRunUtc.HasValue
                ? job.NextRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                : Strings.ScheduleManualOnly;
            AddPropertyRow(_icons?.Calendar, Strings.PropNextRun, nextRunText);

            gridProperties.CurrentCell = null;
            gridProperties.ClearSelection();
            gridProperties.ResumeLayout();
        }

        private async Task LoadSelectedJobHistoryAsync(string jobId, bool forceReload)
        {
            try
            {
                if (string.IsNullOrEmpty(jobId))
                {
                    _lastLoadedHistoryJobId = null;
                    gridHistory.DataSource = new List<HistoryViewModel>();
                    lblHistSummary.Text = Strings.HistNoRuns;
                    if (btnHistClear != null) btnHistClear.Enabled = false;
                    if (btnHistDetails != null) btnHistDetails.Enabled = false;
                    return;
                }

                if (!forceReload && string.Equals(_lastLoadedHistoryJobId, jobId, StringComparison.OrdinalIgnoreCase))
                    return;

                if (btnHistClear != null) btnHistClear.Enabled = true;
                if (btnHistDetails != null) btnHistDetails.Enabled = true;

                var records = await Task.Run(() => _configStore.LoadHistoryRecords(jobId, 200));
                if (IsDisposed || Disposing) return;

                // Discard result if user already selected a different job
                if (GetSelectedJob()?.Id != jobId) return;

                _lastLoadedHistoryJobId = jobId;
                var viewModels = records.Select(r => new HistoryViewModel(r)).ToList();
                gridHistory.DataSource = viewModels;
                lblHistSummary.Text = viewModels.Count > 0 ? Strings.HistTotalRuns(viewModels.Count) : Strings.HistNoRuns;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[MainForm] Error loading history: " + ex.Message);
            }
        }

        private void GridHistory_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= gridHistory.Rows.Count || e.ColumnIndex < 0) return;
            var col = gridHistory.Columns[e.ColumnIndex];
            if (col.Name == "colHistStatus" && e.Value != null)
            {
                string val = e.Value.ToString();
                if (val == Strings.StatusSuccess)
                {
                    e.CellStyle.ForeColor = Color.FromArgb(20, 140, 40);
                    e.CellStyle.Font = _boldFont;
                }
                else if (val == Strings.StatusWarning)
                {
                    e.CellStyle.ForeColor = Color.FromArgb(200, 130, 0);
                    e.CellStyle.Font = _boldFont;
                }
                else if (val == Strings.StatusFailed)
                {
                    e.CellStyle.ForeColor = Color.FromArgb(220, 30, 30);
                    e.CellStyle.Font = _boldFont;
                }
            }
            else if (col.Name == "colHistErrors" && e.Value != null)
            {
                string val = e.Value.ToString();
                if (val.Contains("❌"))
                {
                    e.CellStyle.ForeColor = Color.FromArgb(220, 30, 30);
                    e.CellStyle.Font = _boldFont;
                }
                else if (val.Contains("⚠️"))
                {
                    e.CellStyle.ForeColor = Color.FromArgb(200, 130, 0);
                    e.CellStyle.Font = _boldFont;
                }
            }
        }

        private void ShowSelectedHistoryDetail(int rowIndex = -1)
        {
            HistoryViewModel vm = null;
            if (rowIndex >= 0 && rowIndex < gridHistory.Rows.Count)
            {
                vm = gridHistory.Rows[rowIndex].DataBoundItem as HistoryViewModel;
            }
            else if (gridHistory.SelectedRows.Count > 0)
            {
                vm = gridHistory.SelectedRows[0].DataBoundItem as HistoryViewModel;
            }
            if (vm?.Record == null) return;

            using (var dlg = new HistoryDetailDialog(vm.Record))
            {
                dlg.OnViewLogRequested = (logTime, jobId) =>
                {
                    if (tabRight != null && tabLog != null)
                    {
                        tabRight.SelectedTab = tabLog;
                    }
                    var job = _currentConfig?.Jobs?.FirstOrDefault(j => j.Id == jobId) ?? GetSelectedJob();
                    if (job != null)
                    {
                        operationLogControl?.NavigateToDateAndJob(logTime, job);
                    }
                };
                dlg.ShowDialog(this);
            }
        }

        private async void ClearSelectedJobHistory()
        {
            var job = GetSelectedJob();
            if (job == null) return;

            string confirm = Strings.ConfirmClearHistory + "\n\nJob: " + (job.Name ?? job.Id);
            if (MessageBox.Show(this, confirm, Strings.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                _configStore.ClearHistory(job.Id);
                _configStore.ClearJobLog(job.Id);
                await LoadSelectedJobHistoryAsync(job.Id, forceReload: true);
                operationLogControl?.SetCurrentJob(job);
            }
        }

        private void AdjustSplitterDistance()
        {
            try
            {
                if (splitContainer == null) return;

                int width = splitContainer.Width;
                int minPanel1 = 220;
                int minPanel2 = 500;

                if (width > (minPanel1 + minPanel2))
                {
                    splitContainer.Panel1MinSize = minPanel1;
                    splitContainer.Panel2MinSize = minPanel2;

                    int calculated = (int)(width * 0.28);
                    int maxDistance = width - minPanel2;
                    splitContainer.SplitterDistance = Math.Max(minPanel1, Math.Min(calculated, maxDistance));
                }
            }
            catch { }
        }

        public void ShowMainWindow()
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action(ShowMainWindow));
                return;
            }

            _allowVisible = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            ShowInTaskbar = true;
            BringToFront();
            Activate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == (int)Program.WM_SHOW_FTPSYSPRO)
            {
                ShowMainWindow();
                return;
            }
            base.WndProc(ref m);
        }

        private void ExitApplication()
        {
            _isClosingForReal = true;
            CleanupResources();
            Close();
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_isClosingForReal && _currentConfig?.Settings?.MinimizeToTrayOnClose == true)
            {
                e.Cancel = true;
                Hide();
                try
                {
                    trayIcon.ShowBalloonTip(2000, Strings.AppName, Strings.TrayRunningBackground, ToolTipIcon.Info);
                }
                catch { }
                return;
            }

            CleanupResources();
        }

        private void CleanupResources()
        {
            try { refreshTimer?.Stop(); } catch { }
            try { if (trayIcon != null) trayIcon.Visible = false; } catch { }
            operationLogControl?.CleanUp();
            operationRestoreLogControl?.CleanUp();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CleanupResources();
                refreshTimer?.Dispose();
                trayIcon?.Dispose();
                trayMenu?.Dispose();
                _jobMenu?.Dispose();
                _pipeClient?.Dispose();
                _uiFont?.Dispose();
                _boldFont?.Dispose();
                _headerFont?.Dispose();
                _smallFont?.Dispose();
                _smallBoldFont?.Dispose();
                _italicFont?.Dispose();
                _appIcon?.Dispose();
                _tabImages?.Dispose();
                _icons?.Dispose();
                _toolTip?.Dispose();
            }
            base.Dispose(disposing);
        }

        private static string FormatPhase(string phase)
        {
            if (string.IsNullOrWhiteSpace(phase)) return "";
            if (Strings.IsVi)
            {
                switch (phase)
                {
                    case "Checking Disk Space": return "Kiểm tra dung lượng";
                    case "Scanning": return "Đang quét dữ liệu";
                    case "Uploading": return "Đang sao lưu";
                    case "Compressing": return "Đang nén ZIP";
                    case "Calculating Checksum": return "Tính mã băm";
                    case "Verifying Checksum": return "Xác minh dữ liệu";
                    case "Finalizing": return "Hoàn tất";
                    case "VSS Snapshot": return "Chụp ảnh VSS";
                    case "Applying Retention": return "Dọn dẹp bản cũ";
                    default: return phase;
                }
            }
            return phase;
        }
    }

    public class JobViewModel
    {
        public BackupJob Job { get; }

        public JobViewModel(BackupJob job)
        {
            Job = job ?? new BackupJob();
        }

        public string Name => Job.Name ?? string.Empty;
        public bool Enabled => Job.Enabled;
        public string BackupTypeDisplay => Job.BackupType == BackupType.Full
            ? Strings.ModeFullShort
            : Strings.ModeIncrementalShort;

        public string SourceDisplay => (Job.SourceDirectories != null && Job.SourceDirectories.Count > 0)
            ? string.Join("; ", Job.SourceDirectories)
            : "-";

        public string SourceSizeDisplay => Job.SourceSizeBytes > 0
            ? $"{FormatBytes(Job.SourceSizeBytes)} ({Job.SourceFileCount:N0} {Strings.FilesUnit})"
            : (Job.SourceDirectories != null && Job.SourceDirectories.Count > 0 ? Strings.NotScanned : "-");

        public string CompressionDisplay => Job.Compression != null && Job.Compression.Enabled
            ? Strings.ZipCompression + (Job.Compression.EncryptWithPassword ? " [AES-256]" : "")
            : Strings.DirectCopy;

        public string DestinationDisplay
        {
            get
            {
                if (Job.Destination == null) return "-";
                switch (Job.Destination.Type)
                {
                    case DestinationType.Ftp: return $"FTP: {Job.Destination.FtpHost}:{Job.Destination.FtpPort}{Job.Destination.FtpRemotePath}";
                    case DestinationType.Sftp: return $"SFTP: {Job.Destination.SftpHost}:{Job.Destination.SftpPort}{Job.Destination.SftpRemotePath}";
                    default: return string.IsNullOrEmpty(Job.Destination.LocalPath) ? "(Local)" : Job.Destination.LocalPath;
                }
            }
        }

        public string LastRunDisplay => Job.LastRunUtc.HasValue ? Job.LastRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "-";

        public string StatusDisplay
        {
            get
            {
                switch (Job.LastStatus)
                {
                    case JobExecutionStatus.Success: return Strings.StatusSuccess;
                    case JobExecutionStatus.Warning: return Strings.StatusWarning;
                    case JobExecutionStatus.Failed: return Strings.StatusFailed;
                    case JobExecutionStatus.Running: return Strings.StatusRunning;
                    case JobExecutionStatus.Cancelled: return Strings.StatusCancelled;
                    default: return Strings.StatusIdle;
                }
            }
        }

        public string NextRunDisplay => Job.NextRunUtc.HasValue ? Job.NextRunUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "-";

        public string SizeDisplay
        {
            get
            {
                if (Job.LastSizeBytes > 0) return FormatBytes(Job.LastSizeBytes);
                if (Job.SourceSizeBytes > 0) return FormatBytes(Job.SourceSizeBytes);
                return "-";
            }
        }

        public static string FormatBytes(long bytes)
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

    public class HistoryViewModel
    {
        [System.ComponentModel.Browsable(false)]
        public BackupRunResult Record { get; }

        public HistoryViewModel(BackupRunResult record)
        {
            Record = record ?? new BackupRunResult();
        }

        public string StartTime => Record.StartTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

        public string Duration
        {
            get
            {
                var d = Record.Duration;
                if (d <= TimeSpan.Zero) return "-";
                if (d.TotalHours >= 1) return $"{(int)d.TotalHours}h {d.Minutes}m {d.Seconds}s";
                if (d.TotalMinutes >= 1) return $"{d.Minutes}m {d.Seconds}s";
                return $"{d.Seconds}s";
            }
        }

        public string BackupTypeDisplay => Record.BackupType == BackupType.Full ? Strings.ModeFullShort : Strings.ModeIncrementalShort;

        public string StatusDisplay
        {
            get
            {
                switch (Record.Status)
                {
                    case JobExecutionStatus.Success: return Strings.StatusSuccess;
                    case JobExecutionStatus.Warning: return Strings.StatusWarning;
                    case JobExecutionStatus.Failed: return Strings.StatusFailed;
                    case JobExecutionStatus.Running: return Strings.StatusRunning;
                    case JobExecutionStatus.Cancelled: return Strings.StatusCancelled;
                    default: return Strings.StatusIdle;
                }
            }
        }

        public string SizeDisplay => Record.BackedUpBytes > 0 ? JobViewModel.FormatBytes(Record.BackedUpBytes) : "0 B";

        public string FilesDisplay => $"{Record.BackedUpFiles:N0}";

        public string ErrorsDisplay
        {
            get
            {
                int errs = Record.ErrorCount;
                int warns = Record.WarningCount;
                if (errs > 0 && warns > 0) return $"❌ {errs} / ⚠️ {warns}";
                if (errs > 0) return $"❌ {errs} err";
                if (warns > 0) return $"⚠️ {warns} warn";
                return "0 / 0";
            }
        }

        public string MessageDisplay => !string.IsNullOrEmpty(Record.Message) ? Record.Message : "-";
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Logging;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class LogViewerDialog : Form
    {
        private readonly ConfigStore _configStore;
        private readonly AppConfig _config;
        private readonly string _initialJobFilter;
        private readonly string _initialLogFile;

        private ComboBox cboLogFiles;
        private ComboBox cboJobFilter;
        private ComboBox cboLevel;
        private TextBox txtSearch;
        private Button btnRefresh;
        private Button btnOpenInNotepad;
        private Button btnOpenFolder;
        private Button btnClear;
        private CheckBox chkAutoRefresh;
        private CheckBox chkAutoScroll;
        private CheckBox chkWordWrap;
        private Label lblMatchCount;

        private RichTextBox txtLog;
        private StatusStrip statusStrip;
        private ToolStripStatusLabel lblStatusFile;
        private ToolStripStatusLabel lblStatusLines;
        private ToolStripStatusLabel lblStatusSize;
        private ToolStripStatusLabel lblStatusUpdated;

        private Timer timerAutoRefresh;
        private Timer _searchTimer;
        private string _activeFilePath;
        private long _lastLoadedLength;
        private DateTime _lastLoadedTime;
        private bool _isLoading;
        private bool _hasAppliedInitialSelection;
        private bool _suppressSelectionChange;
        private bool _isSearchPlaceholderActive = true;
        private int _loadGeneration;

        private Font _uiFont;
        private Font _smallFont;
        private Font _smallBoldFont;
        private Font _italicFont;
        private Font _monoFont;
        private Icon _appIcon;

        private class LogFileItem
        {
            public string FullPath { get; set; }
            public string FileName { get; set; }
            public long Length { get; set; }
            public DateTime LastWriteTime { get; set; }
            public bool IsAutoRefreshTarget { get; set; }

            public override string ToString()
            {
                return $"{FileName} ({FormatBytes(Length)} - {LastWriteTime:dd/MM/yyyy HH:mm:ss})";
            }
        }

        private class JobFilterItem
        {
            public string JobId { get; set; }
            public string JobName { get; set; }

            public override string ToString()
            {
                return string.IsNullOrEmpty(JobId) ? Strings.AllJobs : JobName;
            }
        }

        public LogViewerDialog(ConfigStore configStore, AppConfig config, string initialJobFilter = null, string initialLogFile = null)
        {
            _configStore = configStore ?? new ConfigStore();
            _config = config ?? _configStore.LoadConfig();
            _initialJobFilter = initialJobFilter;
            _initialLogFile = initialLogFile;

            InitializeComponents();
            LoadJobFilterItems();

            // Defer initial file scan & async load until Shown so dialog opens immediately without blocking UI
            Shown += async (s, e) =>
            {
                PopulateLogFileList();
                await LoadCurrentLogAsync(appendOnly: false);
                timerAutoRefresh?.Start();
            };
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9F);
            _smallFont = new Font("Segoe UI", 8.5F);
            _smallBoldFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _italicFont = new Font("Segoe UI", 8.5F, FontStyle.Italic);
            _monoFont = new Font("Consolas", 9.5F);

            Text = Strings.LogViewerTitle;
            Size = new Size(1180, 750);
            MinimumSize = new Size(920, 560);
            StartPosition = FormStartPosition.CenterParent;
            Font = _uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;
            try
            {
                _appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (_appIcon != null) Icon = _appIcon;
            }
            catch { }
            MaximizeBox = true;
            MinimizeBox = true;

            // Top Control Bar (2 Rows)
            var pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 86,
                BackColor = UiTheme.HeaderBack,
                Padding = new Padding(12, 10, 12, 8)
            };
            pnlTop.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, pnlTop.Height - 1, pnlTop.Width, pnlTop.Height - 1);
                }
            };

            // Row 1: File selection, Job filter, Level filter, Search
            var lblFile = new Label
            {
                Text = Strings.SelectLogFile,
                Location = new Point(12, 13),
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = UiTheme.TextLabel
            };

            cboLogFiles = new ComboBox
            {
                Location = new Point(92, 10),
                Width = 318,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = _smallFont
            };
            cboLogFiles.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressSelectionChange) return;
                if (cboLogFiles.SelectedItem is LogFileItem item)
                {
                    _activeFilePath = item.FullPath;
                    _lastLoadedLength = 0;
                    LoadCurrentLog(appendOnly: false);
                }
            };

            var lblJob = new Label
            {
                Text = Strings.FilterJob,
                Location = new Point(424, 13),
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = UiTheme.TextLabel
            };

            cboJobFilter = new ComboBox
            {
                Location = new Point(526, 10),
                Width = 220,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = _smallFont
            };
            cboJobFilter.SelectedIndexChanged += (s, e) =>
            {
                _lastLoadedLength = 0;
                LoadCurrentLog(appendOnly: false);
            };

            var lblLvl = new Label
            {
                Text = Strings.FilterLevel,
                Location = new Point(760, 13),
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = UiTheme.TextLabel
            };

            cboLevel = new ComboBox
            {
                Location = new Point(826, 10),
                Width = 140,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = _smallFont
            };
            cboLevel.Items.Add(Strings.AllLevels);
            if (Strings.IsVi)
            {
                cboLevel.Items.AddRange(new object[] {
                    "ERR (Lỗi)",
                    "WRN (Cảnh báo)",
                    "INF (Thông tin)"
                });
            }
            else
            {
                cboLevel.Items.AddRange(new object[] {
                    "ERR (Error)",
                    "WRN (Warning)",
                    "INF (Information)"
                });
            }
            cboLevel.SelectedIndex = 0;
            cboLevel.SelectedIndexChanged += (s, e) =>
            {
                _lastLoadedLength = 0;
                LoadCurrentLog(appendOnly: false);
            };

            txtSearch = new TextBox
            {
                Location = new Point(976, 10),
                Width = 176,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Font = _smallFont,
                ForeColor = UiTheme.TextMuted,
                Text = Strings.SearchKeywords
            };
            txtSearch.GotFocus += (s, e) =>
            {
                if (_isSearchPlaceholderActive)
                {
                    _isSearchPlaceholderActive = false;
                    txtSearch.Text = "";
                    txtSearch.ForeColor = UiTheme.TextPrimary;
                }
            };
            txtSearch.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(txtSearch.Text))
                {
                    _isSearchPlaceholderActive = true;
                    txtSearch.Text = Strings.SearchKeywords;
                    txtSearch.ForeColor = UiTheme.TextMuted;
                }
            };
            txtSearch.TextChanged += (s, e) =>
            {
                if (_isSearchPlaceholderActive) return;
                _searchTimer.Stop();
                _searchTimer.Start();
            };
            txtSearch.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    _searchTimer.Stop();
                    _lastLoadedLength = 0;
                    LoadCurrentLog(appendOnly: false);
                }
            };

            // Row 2: Actions & Options
            btnRefresh = new Button
            {
                Text = "↻ " + Strings.Refresh,
                Location = new Point(12, 46),
                Size = new Size(96, 28)
            };
            UiTheme.StyleAccentOutlineButton(btnRefresh, _smallFont);
            btnRefresh.Click += async (s, e) =>
            {
                PopulateLogFileList();
                _lastLoadedLength = 0;
                await LoadCurrentLogAsync(appendOnly: false);
            };

            btnOpenInNotepad = new Button
            {
                Text = Strings.OpenInNotepad,
                Location = new Point(116, 46),
                Size = new Size(138, 28)
            };
            UiTheme.StyleSecondaryButton(btnOpenInNotepad, _smallFont);
            btnOpenInNotepad.Click += (s, e) => OpenActiveLogInNotepad();

            btnOpenFolder = new Button
            {
                Text = Strings.OpenLogFolder,
                Location = new Point(262, 46),
                Size = new Size(146, 28)
            };
            UiTheme.StyleSecondaryButton(btnOpenFolder, _smallFont);
            btnOpenFolder.Click += (s, e) => OpenLogDirectoryInExplorer();

            btnClear = new Button
            {
                Text = Strings.ClearScreen,
                Location = new Point(416, 46),
                Size = new Size(106, 28)
            };
            UiTheme.StyleSecondaryButton(btnClear, _smallFont);
            btnClear.Click += (s, e) =>
            {
                txtLog.Clear();
                lblMatchCount.Text = Strings.IsVi ? "0 dòng hiển thị" : "0 lines shown";
                lblStatusLines.Text = Strings.IsVi ? "Dòng hiển thị: 0" : "Lines: 0";
            };

            chkAutoRefresh = new CheckBox
            {
                Text = Strings.AutoRefresh,
                Location = new Point(538, 51),
                AutoSize = true,
                Checked = true,
                Font = _smallFont,
                ForeColor = UiTheme.TextPrimary
            };

            chkAutoScroll = new CheckBox
            {
                Text = Strings.AutoScroll,
                Location = new Point(682, 51),
                AutoSize = true,
                Checked = true,
                Font = _smallFont,
                ForeColor = UiTheme.TextPrimary
            };

            chkWordWrap = new CheckBox
            {
                Text = Strings.IsVi ? "Xuống dòng" : "Word wrap",
                Location = new Point(782, 51),
                AutoSize = true,
                Checked = true,
                Font = _smallFont,
                ForeColor = UiTheme.TextPrimary
            };
            chkWordWrap.CheckedChanged += (s, e) =>
            {
                txtLog.WordWrap = chkWordWrap.Checked;
                txtLog.ScrollBars = chkWordWrap.Checked ? RichTextBoxScrollBars.Vertical : RichTextBoxScrollBars.Both;
            };

            lblMatchCount = new Label
            {
                Text = Strings.IsVi ? "0 dòng nhật ký" : "0 log entries",
                Location = new Point(888, 52),
                AutoSize = true,
                Font = _italicFont,
                ForeColor = UiTheme.TextMuted
            };

            pnlTop.Controls.AddRange(new Control[] {
                lblFile, cboLogFiles,
                lblJob, cboJobFilter,
                lblLvl, cboLevel,
                txtSearch,
                btnRefresh, btnOpenInNotepad, btnOpenFolder, btnClear,
                chkAutoRefresh, chkAutoScroll, chkWordWrap, lblMatchCount
            });

            // Center: RichTextBox inside crisp card on canvas
            var pnlBody = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = UiTheme.CanvasBack,
                Padding = new Padding(12, 10, 12, 10)
            };
            var cardLog = UiTheme.CreateDockedCard();
            cardLog.Padding = new Padding(8, 6, 8, 6);

            txtLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = UiTheme.CardBack,
                ForeColor = UiTheme.TextPrimary,
                Font = _monoFont,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                BorderStyle = BorderStyle.None
            };
            cardLog.Controls.Add(txtLog);
            pnlBody.Controls.Add(cardLog);

            // Bottom Status Strip
            statusStrip = new StatusStrip
            {
                BackColor = UiTheme.HeaderBack,
                ForeColor = UiTheme.TextMuted,
                Font = _smallFont,
                Renderer = new ModernToolStripRenderer(drawTopBorder: true)
            };
            lblStatusFile = new ToolStripStatusLabel { Text = Strings.IsVi ? "Tệp nhật ký: (Chưa chọn)" : "Log file: (None selected)", Width = 380, TextAlign = ContentAlignment.MiddleLeft };
            lblStatusLines = new ToolStripStatusLabel { Text = Strings.IsVi ? "Hiển thị: 0 dòng" : "Lines: 0", Width = 150 };
            lblStatusSize = new ToolStripStatusLabel { Text = Strings.IsVi ? "Dung lượng: 0 B" : "Size: 0 B", Width = 150 };
            lblStatusUpdated = new ToolStripStatusLabel { Text = Strings.IsVi ? "Cập nhật: -" : "Updated: -", Spring = true, TextAlign = ContentAlignment.MiddleRight };

            statusStrip.Items.AddRange(new ToolStripItem[] {
                lblStatusFile, lblStatusLines, lblStatusSize, lblStatusUpdated
            });

            Controls.Add(pnlBody);
            Controls.Add(pnlTop);
            Controls.Add(statusStrip);

            // Debounce timer for search input (350 ms)
            _searchTimer = new Timer { Interval = 350 };
            _searchTimer.Tick += async (s, e) =>
            {
                _searchTimer.Stop();
                _lastLoadedLength = 0;
                await LoadCurrentLogAsync(appendOnly: false);
            };

            // Auto-refresh timer (every 3 seconds) - started in Shown event
            timerAutoRefresh = new Timer { Interval = 3000 };
            timerAutoRefresh.Tick += async (s, e) =>
            {
                if (chkAutoRefresh.Checked && !string.IsNullOrEmpty(_activeFilePath))
                {
                    var selected = cboLogFiles.SelectedItem as LogFileItem;
                    if (selected != null && selected.IsAutoRefreshTarget)
                    {
                        await LoadCurrentLogAsync(appendOnly: true);
                    }
                }
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    _searchTimer?.Stop();
                    _searchTimer?.Dispose();
                    timerAutoRefresh?.Stop();
                    timerAutoRefresh?.Dispose();
                    _appIcon?.Dispose();
                    _uiFont?.Dispose();
                    _smallFont?.Dispose();
                    _smallBoldFont?.Dispose();
                    _italicFont?.Dispose();
                    _monoFont?.Dispose();
                }
                catch { }
            }
            base.Dispose(disposing);
        }

        private void LoadJobFilterItems()
        {
            cboJobFilter.Items.Clear();
            cboJobFilter.Items.Add(new JobFilterItem { JobId = null, JobName = Strings.AllJobs });

            int selectIndex = 0;
            if (_config?.Jobs != null)
            {
                for (int i = 0; i < _config.Jobs.Count; i++)
                {
                    var job = _config.Jobs[i];
                    var item = new JobFilterItem { JobId = job.Id, JobName = job.Name };
                    cboJobFilter.Items.Add(item);

                    if (!string.IsNullOrEmpty(_initialJobFilter) &&
                        (string.Equals(job.Id, _initialJobFilter, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(job.Name, _initialJobFilter, StringComparison.OrdinalIgnoreCase)))
                    {
                        selectIndex = i + 1;
                    }
                }
            }

            cboJobFilter.SelectedIndex = selectIndex;
        }

        public void PopulateLogFileList()
        {
            try
            {
                var logsDir = _configStore.LogsDirectory;
                if (!Directory.Exists(logsDir))
                {
                    _configStore.EnsureDirectories();
                }

                if (!Directory.Exists(logsDir))
                {
                    cboLogFiles.Items.Clear();
                    lblStatusFile.Text = Strings.NoLogsFound;
                    return;
                }

                var dir = new DirectoryInfo(logsDir);
                var files = dir.GetFiles("service-*.log")
                               .OrderByDescending(f => f.LastWriteTimeUtc)
                               .ToList();

                var restoreLogPath = Path.Combine(logsDir, "restore.log");
                if (File.Exists(restoreLogPath))
                {
                    files.Insert(0, new FileInfo(restoreLogPath));
                }

                var currentSelection = (cboLogFiles.SelectedItem as LogFileItem)?.FullPath;
                var latestServiceLogPath = files.FirstOrDefault(f => !f.Name.Equals("restore.log", StringComparison.OrdinalIgnoreCase))?.FullName;

                _suppressSelectionChange = true;
                try
                {
                    cboLogFiles.Items.Clear();
                    if (files.Count == 0)
                    {
                        _activeFilePath = null;
                        lblStatusFile.Text = Strings.NoLogsFound;
                        txtLog.Clear();
                        txtLog.AppendText(Strings.NoLogsFound + Environment.NewLine);
                        return;
                    }

                    int selectIdx = 0;
                    for (int i = 0; i < files.Count; i++)
                    {
                        var f = files[i];
                        var isRestoreLog = f.Name.Equals("restore.log", StringComparison.OrdinalIgnoreCase);
                        var isLatestService = string.Equals(f.FullName, latestServiceLogPath, StringComparison.OrdinalIgnoreCase);
                        var item = new LogFileItem
                        {
                            FullPath = f.FullName,
                            FileName = isRestoreLog
                                ? "restore.log (" + Strings.RestoreLogFileName + ")"
                                : f.Name,
                            Length = f.Length,
                            LastWriteTime = f.LastWriteTime,
                            IsAutoRefreshTarget = isRestoreLog || isLatestService
                        };
                        cboLogFiles.Items.Add(item);

                        if (!_hasAppliedInitialSelection && !string.IsNullOrEmpty(_initialLogFile) &&
                            f.Name.IndexOf(_initialLogFile, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            selectIdx = i;
                        }
                        else if (currentSelection != null && string.Equals(f.FullName, currentSelection, StringComparison.OrdinalIgnoreCase))
                        {
                            selectIdx = i;
                        }
                    }

                    _hasAppliedInitialSelection = true;
                    cboLogFiles.SelectedIndex = selectIdx;
                    _activeFilePath = (cboLogFiles.SelectedItem as LogFileItem)?.FullPath;
                }
                finally
                {
                    _suppressSelectionChange = false;
                }
            }
            catch (Exception ex)
            {
                lblStatusFile.Text = (Strings.IsVi ? "Lỗi khi quét thư mục log: " : "Error scanning log folder: ") + ex.Message;
            }
        }

        private void LoadCurrentLog(bool appendOnly)
        {
            _ = LoadCurrentLogAsync(appendOnly);
        }

        private async System.Threading.Tasks.Task LoadCurrentLogAsync(bool appendOnly)
        {
            if (IsDisposed || Disposing) return;
            if (appendOnly && _isLoading) return;
            if (string.IsNullOrEmpty(_activeFilePath) || !File.Exists(_activeFilePath))
                return;

            _isLoading = true;
            int myGeneration = ++_loadGeneration;

            string activePath = _activeFilePath;
            var selectedJobItem = cboJobFilter.SelectedItem as JobFilterItem;
            string filterJobName = selectedJobItem?.JobName;
            string filterJobId = selectedJobItem?.JobId;
            bool filterByJob = !string.IsNullOrEmpty(filterJobId);

            int levelIndex = cboLevel.SelectedIndex;
            string searchKeyword = (_isSearchPlaceholderActive || txtSearch.Text == Strings.SearchKeywords)
                ? ""
                : (txtSearch.Text ?? "").Trim();
            long prevLength = _lastLoadedLength;
            bool isVi = Strings.IsVi;

            try
            {
                var readResult = await System.Threading.Tasks.Task.Run(() =>
                {
                    long currentLen = new FileInfo(activePath).Length;
                    if (appendOnly && currentLen == prevLength)
                        return (Changed: false, Rtf: (string)null, DisplayedCount: 0, FileLength: currentLen);

                    var tailQueue = new Queue<(int LineNo, string Line)>(Math.Min(RtfLogRenderer.MaxDisplayedLines, 1024));
                    int matchedCount = 0;
                    bool truncated = false;
                    long finalPos = 0;

                    using (var fs = new FileStream(activePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length > RtfLogRenderer.MaxTailReadBytes)
                        {
                            fs.Seek(-RtfLogRenderer.MaxTailReadBytes, SeekOrigin.End);
                            truncated = true;
                            int b;
                            while ((b = fs.ReadByte()) != -1 && b != '\n') { }
                        }

                        using (var reader = new StreamReader(fs, Encoding.UTF8, true, 8192, leaveOpen: true))
                        {
                            bool lastJobMatched = false;
                            bool lastLevelMatched = true;
                            bool lastSearchMatched = false;
                            string line;

                            while ((line = reader.ReadLine()) != null)
                            {
                                bool isLogHeader = LogFilterHelper.IsLogEntryHeader(line);
                                bool isMatch = true;

                                if (filterByJob)
                                {
                                    if (isLogHeader)
                                    {
                                        isMatch = LogFilterHelper.LineMatchesJob(line, filterJobName, filterJobId);
                                        lastJobMatched = isMatch;
                                    }
                                    else
                                    {
                                        isMatch = lastJobMatched;
                                    }
                                }

                                if (isMatch && levelIndex > 0)
                                {
                                    if (isLogHeader)
                                    {
                                        lastLevelMatched = LogFilterHelper.LineMatchesLevel(line, levelIndex);
                                        isMatch = lastLevelMatched;
                                    }
                                    else
                                    {
                                        isMatch = lastLevelMatched;
                                    }
                                }

                                if (isMatch && !string.IsNullOrWhiteSpace(searchKeyword))
                                {
                                    if (line.IndexOf(searchKeyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        lastSearchMatched = true;
                                    }
                                    else if (isLogHeader || !lastSearchMatched)
                                    {
                                        isMatch = false;
                                        lastSearchMatched = false;
                                    }
                                }

                                if (isMatch)
                                {
                                    matchedCount++;
                                    if (tailQueue.Count >= RtfLogRenderer.MaxDisplayedLines)
                                    {
                                        tailQueue.Dequeue();
                                        truncated = true;
                                    }
                                    tailQueue.Enqueue((matchedCount, line));
                                }
                            }
                        }

                        finalPos = fs.Position;
                    }

                    var list = tailQueue.ToList();
                    string rtf = list.Count > 0
                        ? RtfLogRenderer.BuildRtf(list, null, searchKeyword, truncated, isVi)
                        : null;

                    return (Changed: true, Rtf: rtf, DisplayedCount: list.Count, FileLength: finalPos);
                });

                if (IsDisposed || Disposing || myGeneration != _loadGeneration) return;
                if (!readResult.Changed) return;

                RtfLogRenderer.SetRedraw(txtLog, false);
                try
                {
                    if (readResult.Rtf != null)
                    {
                        txtLog.Rtf = readResult.Rtf;
                    }
                    else
                    {
                        txtLog.Clear();
                        txtLog.AppendText((Strings.IsVi
                            ? "(Không có dòng nhật ký vận hành nào phù hợp với bộ lọc đã chọn)"
                            : "(No log entries match the selected filter)") + Environment.NewLine);
                    }

                    if (chkAutoScroll.Checked && readResult.DisplayedCount > 0)
                    {
                        txtLog.SelectionStart = txtLog.TextLength;
                        txtLog.ScrollToCaret();
                    }
                }
                finally
                {
                    RtfLogRenderer.SetRedraw(txtLog, true);
                }

                _lastLoadedLength = readResult.FileLength;
                _lastLoadedTime = DateTime.Now;

                lblMatchCount.Text = Strings.IsVi ? $"{readResult.DisplayedCount:N0} dòng hiển thị" : $"{readResult.DisplayedCount:N0} lines shown";
                lblStatusFile.Text = (Strings.IsVi ? "Tệp nhật ký: " : "Log file: ") + Path.GetFileName(activePath);
                lblStatusLines.Text = (Strings.IsVi ? "Dòng hiển thị: " : "Lines: ") + $"{readResult.DisplayedCount:N0}";
                lblStatusSize.Text = (Strings.IsVi ? "Dung lượng: " : "Size: ") + FormatBytes(readResult.FileLength);
                lblStatusUpdated.Text = (Strings.IsVi ? "Cập nhật: " : "Updated: ") + $"{_lastLoadedTime:HH:mm:ss}";
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    lblStatusFile.Text = (Strings.IsVi ? "Lỗi khi đọc tệp nhật ký: " : "Error reading log file: ") + ex.Message;
                }
            }
            finally
            {
                _isLoading = false;
            }
        }

        private static Color DetermineLineColor(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return Color.FromArgb(87, 96, 106);

            if (line.Contains("[ERR]") || line.Contains("[FTL]") || line.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0 || line.Contains("Thất bại") || line.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Color.FromArgb(207, 34, 46); // Crimson Red
            }
            if (line.Contains("[WRN]") || line.Contains("Cảnh báo") || line.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Color.FromArgb(154, 103, 0); // Deep Amber / Orange
            }
            if (line.Contains("Hoàn tất") || line.Contains("Thành công") || line.Contains("Success"))
            {
                return Color.FromArgb(26, 127, 55); // Forest Green
            }
            if (line.Contains("[INF]"))
            {
                return Color.FromArgb(9, 105, 218); // Royal Blue
            }
            return Color.FromArgb(36, 41, 47); // Dark Charcoal Text
        }

        private void AppendColorText(string text, Color color)
        {
            txtLog.SelectionStart = txtLog.TextLength;
            txtLog.SelectionLength = 0;
            txtLog.SelectionColor = color;
            txtLog.AppendText(text);
            txtLog.SelectionColor = txtLog.ForeColor;
        }

        private void OpenActiveLogInNotepad()
        {
            try
            {
                if (string.IsNullOrEmpty(_activeFilePath) || !File.Exists(_activeFilePath))
                {
                    MessageBox.Show(Strings.IsVi ? "Chưa chọn tệp nhật ký hoặc tệp không tồn tại." : "No log file selected or file does not exist.", Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_activeFilePath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show((Strings.IsVi ? "Không thể mở Notepad: " : "Cannot open Notepad: ") + ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OpenLogDirectoryInExplorer()
        {
            try
            {
                var dir = _configStore.LogsDirectory;
                if (!Directory.Exists(dir))
                {
                    _configStore.EnsureDirectories();
                }

                if (Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
                else
                {
                    MessageBox.Show((Strings.IsVi ? "Thư mục nhật ký không tồn tại: " : "Log directory does not exist: ") + dir, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show((Strings.IsVi ? "Không thể mở thư mục nhật ký: " : "Cannot open log directory: ") + ex.Message, Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("N1") + " KB";
            if (bytes < 1024 * 1024 * 1024) return (bytes / (1024.0 * 1024.0)).ToString("N1") + " MB";
            return (bytes / (1024.0 * 1024.0 * 1024.0)).ToString("N2") + " GB";
        }
    }
}

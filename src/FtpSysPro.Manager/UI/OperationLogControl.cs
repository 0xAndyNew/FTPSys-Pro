using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using FtpSysPro.Core.Config;
using FtpSysPro.Core.Logging;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    /// <summary>
    /// High-performance bulk RTF builder for Notepad++-style syntax-colored log rendering.
    /// Converts up to thousands of log lines into a single RTF payload on a background thread
    /// so RichTextBox renders in O(N) time (< 25ms) without O(N^2) AppendText/SelectionColor freezes.
    /// </summary>
    internal static class RtfLogRenderer
    {
        public const int MaxDisplayedLines = 4000;
        public const long MaxTailReadBytes = 2 * 1024 * 1024; // 2 MB tail read cap

        private const int WM_SETREDRAW = 0x000B;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);

        // Palette indices (1-based in RTF \cfN / \highlightN):
        // 1: Gutter Gray (128,128,128)
        // 2: Pipe Border (203,213,225)
        // 3: Timestamp Slate (92,99,112)
        // 4: Info Blue (9,105,218)
        // 5: Error Crimson (207,34,46)
        // 6: Warning Amber (180,83,9)
        // 7: Success Green (26,127,55)
        // 8: Default Dark Text (36,41,47)
        // 9: Highlight Text (15,23,42)
        // 10: Highlight Yellow Bg (254,240,138)
        // 11: Muted Slate (100,116,139)
        private const string RtfHeader =
            @"{\rtf1\ansi\deff0{\fonttbl{\f0 Consolas;}}" +
            @"{\colortbl;" +
            @"\red128\green128\blue128;" +
            @"\red203\green213\blue225;" +
            @"\red92\green99\blue112;" +
            @"\red9\green105\blue218;" +
            @"\red207\green34\blue46;" +
            @"\red180\green83\blue9;" +
            @"\red26\green127\blue55;" +
            @"\red36\green41\blue47;" +
            @"\red15\green23\blue42;" +
            @"\red254\green240\blue138;" +
            @"\red100\green116\blue139;}" +
            @"\viewkind4\uc1\pard\f0\fs19 ";

        public static void SetRedraw(Control control, bool enable)
        {
            if (control == null || control.IsDisposed || !control.IsHandleCreated) return;
            SendMessage(control.Handle, WM_SETREDRAW, enable ? new IntPtr(1) : IntPtr.Zero, IntPtr.Zero);
            if (enable)
            {
                control.Invalidate();
            }
        }

        public static string BuildRtf(
            IReadOnlyList<(int LineNumber, string Text)> lines,
            string stripJobName,
            string keyword,
            bool truncatedPrefixNotice = false,
            bool isVi = false)
        {
            var sb = new StringBuilder(Math.Max(1024, lines.Count * 140));
            sb.Append(RtfHeader);

            if (truncatedPrefixNotice)
            {
                string notice = isVi
                    ? $"--- (Chỉ hiển thị {MaxDisplayedLines:N0} dòng gần nhất để đảm bảo hiệu năng. Bấm 'Notepad' để xem toàn bộ tệp) ---"
                    : $"--- (Showing latest {MaxDisplayedLines:N0} lines for responsiveness. Click 'Notepad' to inspect full file) ---";
                sb.Append(@"\cf6 ");
                AppendRtfEscaped(sb, notice);
                sb.Append(@"\par ");
            }

            string jobPrefix = !string.IsNullOrEmpty(stripJobName) ? $"[Job '{stripJobName}']" : null;

            for (int i = 0; i < lines.Count; i++)
            {
                var entry = lines[i];
                var line = entry.Text ?? string.Empty;

                // Gutter line number + separator
                sb.Append(@"\cf1 ");
                sb.Append($"{entry.LineNumber,4} ");
                sb.Append(@"\cf2 | ");

                if (string.IsNullOrWhiteSpace(line))
                {
                    sb.Append(@"\par ");
                    continue;
                }

                int bracketIdx = line.IndexOf('[');
                int bracketEnd = (bracketIdx >= 0) ? line.IndexOf(']', bracketIdx) : -1;

                if (bracketIdx > 0 && bracketEnd > bracketIdx && bracketEnd - bracketIdx <= 6)
                {
                    string rawTs = line.Substring(0, bracketIdx).Trim();
                    string cleanTs = rawTs;
                    if (rawTs.Length >= 19 &&
                        DateTime.TryParseExact(rawTs.Substring(0, 19), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    {
                        cleanTs = dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    }

                    sb.Append(@"\cf3 ");
                    AppendRtfEscaped(sb, cleanTs + " ");

                    string levelTag = line.Substring(bracketIdx, bracketEnd - bracketIdx + 1);
                    int levelColor = 4; // Info Blue
                    if (levelTag.IndexOf("ERR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        levelTag.IndexOf("FTL", StringComparison.OrdinalIgnoreCase) >= 0)
                        levelColor = 5;
                    else if (levelTag.IndexOf("WRN", StringComparison.OrdinalIgnoreCase) >= 0)
                        levelColor = 6;
                    else if (levelTag.IndexOf("DBG", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             levelTag.IndexOf("VRB", StringComparison.OrdinalIgnoreCase) >= 0)
                        levelColor = 11;

                    sb.Append(@"\cf").Append(levelColor).Append(' ');
                    AppendRtfEscaped(sb, levelTag + " ");

                    string message = line.Substring(bracketEnd + 1).TrimStart();
                    if (jobPrefix != null && message.StartsWith(jobPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        message = message.Substring(jobPrefix.Length).TrimStart();
                    }

                    int msgColor = DetermineColorIndex(line);
                    AppendHighlightedRtf(sb, message, msgColor, keyword);
                }
                else
                {
                    int col = DetermineColorIndex(line);
                    AppendHighlightedRtf(sb, line, col, keyword);
                }

                sb.Append(@"\par ");
            }

            sb.Append('}');
            return sb.ToString();
        }

        private static int DetermineColorIndex(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return 11;

            if (line.IndexOf("[ERR]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("[FTL]", StringComparison.OrdinalIgnoreCase) >= 0)
                return 5;

            if (line.IndexOf("[WRN]", StringComparison.OrdinalIgnoreCase) >= 0)
                return 6;

            if (line.IndexOf("[INF]", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (line.IndexOf("Thành công", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("Success", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("Completed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("Hoàn tất", StringComparison.OrdinalIgnoreCase) >= 0)
                    return 7;

                return 8;
            }

            if (line.IndexOf("Exception", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Thất bại", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Failed", StringComparison.OrdinalIgnoreCase) >= 0)
                return 5;

            if (line.IndexOf("Warning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                line.IndexOf("Cảnh báo", StringComparison.OrdinalIgnoreCase) >= 0)
                return 6;

            return 8;
        }

        private static void AppendHighlightedRtf(StringBuilder sb, string text, int defaultColorIdx, string keyword)
        {
            if (string.IsNullOrEmpty(keyword))
            {
                sb.Append(@"\cf").Append(defaultColorIdx).Append(' ');
                AppendRtfEscaped(sb, text);
                return;
            }

            int start = 0;
            while (start < text.Length)
            {
                int idx = text.IndexOf(keyword, start, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                {
                    sb.Append(@"\cf").Append(defaultColorIdx).Append(@"\highlight0 ");
                    AppendRtfEscaped(sb, text.Substring(start));
                    break;
                }

                if (idx > start)
                {
                    sb.Append(@"\cf").Append(defaultColorIdx).Append(@"\highlight0 ");
                    AppendRtfEscaped(sb, text.Substring(start, idx - start));
                }

                sb.Append(@"\cf9\highlight10 ");
                AppendRtfEscaped(sb, text.Substring(idx, keyword.Length));
                sb.Append(@"\highlight0 ");
                start = idx + keyword.Length;
            }
        }

        private static void AppendRtfEscaped(StringBuilder sb, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (char c in text)
            {
                if (c == '\\') sb.Append(@"\\");
                else if (c == '{') sb.Append(@"\{");
                else if (c == '}') sb.Append(@"\}");
                else if (c >= 0x20 && c <= 0x7E) sb.Append(c);
                else if (c == '\t') sb.Append("    ");
                else if (c == '\r' || c == '\n') continue;
                else
                {
                    // RTF \uN? signed 16-bit representation for Unicode / Vietnamese diacritics
                    short signed = unchecked((short)c);
                    sb.Append(@"\u").Append(signed).Append('?');
                }
            }
        }
    }

    public class OperationLogControl : UserControl
    {
        private readonly ConfigStore _configStore;
        private AppConfig _config;
        private BackupJob _currentJob;

        private Panel pnlTop;
        private TableLayoutPanel tblRow1;
        private FlowLayoutPanel flowRow2;
        private Label lblJobTitle;
        private Label lblLvl;
        private ComboBox cboLevel;
        private TextBox txtSearch;

        private Button btnRefresh;
        private Button btnOpenInNotepad;
        private Button btnOpenFolder;
        private Button btnClear;
        private CheckBox chkWordWrap;
        private CheckBox chkAutoRefresh;
        private CheckBox chkAutoScroll;
        private Label lblMatchCount;

        private RichTextBox txtLog;
        private StatusStrip statusStrip;
        private ToolStripStatusLabel lblStatusFile;
        private ToolStripStatusLabel lblStatusLines;
        private ToolStripStatusLabel lblStatusSize;
        private ToolStripStatusLabel lblStatusEncoding;
        private ToolStripStatusLabel lblStatusUpdated;

        private Timer timerAutoRefresh;
        private Timer _searchTimer;
        private string _activeFilePath;
        private bool _isCustomFileMode;
        private string _customTitle;
        private long _lastLoadedLength;
        private int _displayedLineCount;
        private DateTime _lastLoadedTime;
        private bool _isLoading;
        private bool _isSearchPlaceholderActive = true;
        private bool _suppressUiEvents;
        private int _loadGeneration;
        private string _pendingScrollTimestamp;

        // Cached fonts disposed in Dispose(bool)
        private Font _uiFont;
        private Font _smallFont;
        private Font _smallBoldFont;
        private Font _badgeBoldFont;
        private Font _monoFont;

        public OperationLogControl(ConfigStore configStore = null, AppConfig config = null)
        {
            _configStore = configStore ?? new ConfigStore();
            _config = config ?? _configStore.LoadConfig();

            InitializeComponents();
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9F);
            _smallFont = new Font("Segoe UI", 8.5F);
            _smallBoldFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            _badgeBoldFont = new Font("Segoe UI", 8F, FontStyle.Bold);
            _monoFont = new Font("Consolas", 9.75F);

            Font = _uiFont;
            Dock = DockStyle.Fill;
            BackColor = Color.White;

            // Top Control Bar (Responsive 2-Tier Layout)
            pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 66,
                BackColor = Color.FromArgb(250, 251, 253),
                Padding = new Padding(10, 7, 10, 5)
            };
            pnlTop.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.DividerColor, 1))
                {
                    e.Graphics.DrawLine(pen, 0, pnlTop.Height - 1, pnlTop.Width, pnlTop.Height - 1);
                }
            };

            tblRow1 = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 26,
                ColumnCount = 5,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            tblRow1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblRow1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 115F));
            tblRow1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            tblRow1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            tblRow1.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            lblJobTitle = new Label
            {
                Text = Strings.IsVi ? "Chưa chọn Job" : "No job selected",
                Font = _smallBoldFont,
                ForeColor = UiTheme.TextMuted,
                BackColor = Color.FromArgb(241, 245, 249),
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Padding = new Padding(8, 3, 8, 3),
                Margin = new Padding(0, 0, 8, 0),
                UseMnemonic = false
            };

            lblLvl = new Label
            {
                Text = Strings.FilterLevel,
                AutoSize = true,
                Font = _smallBoldFont,
                ForeColor = UiTheme.TextLabel,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, 4, 0)
            };

            cboLevel = new ComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = _smallFont,
                BackColor = Color.White,
                Margin = new Padding(0, 0, 6, 0)
            };
            PopulateLevelItems(0);
            cboLevel.SelectedIndexChanged += async (s, e) =>
            {
                if (_suppressUiEvents) return;
                _lastLoadedLength = 0;
                await LoadCurrentLogAsync(appendOnly: false);
            };

            txtSearch = new TextBox
            {
                Dock = DockStyle.Fill,
                Font = _smallFont,
                ForeColor = UiTheme.TextMuted,
                Text = Strings.SearchKeywords,
                Margin = new Padding(0, 0, 6, 0),
                BorderStyle = BorderStyle.FixedSingle
            };
            _isSearchPlaceholderActive = true;

            txtSearch.GotFocus += (s, e) =>
            {
                if (_isSearchPlaceholderActive)
                {
                    _suppressUiEvents = true;
                    try
                    {
                        _isSearchPlaceholderActive = false;
                        txtSearch.Text = "";
                        txtSearch.ForeColor = UiTheme.TextPrimary;
                    }
                    finally { _suppressUiEvents = false; }
                }
            };
            txtSearch.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(txtSearch.Text))
                {
                    _suppressUiEvents = true;
                    try
                    {
                        _isSearchPlaceholderActive = true;
                        txtSearch.Text = Strings.SearchKeywords;
                        txtSearch.ForeColor = UiTheme.TextMuted;
                    }
                    finally { _suppressUiEvents = false; }
                }
            };
            txtSearch.TextChanged += (s, e) =>
            {
                if (_suppressUiEvents || _isSearchPlaceholderActive) return;
                _searchTimer?.Stop();
                _searchTimer?.Start();
            };

            lblMatchCount = new Label
            {
                Text = Strings.IsVi ? "0 dòng" : "0 lines",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Font = _badgeBoldFont,
                ForeColor = Color.FromArgb(100, 116, 139),
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(6, 3, 6, 3),
                Margin = new Padding(0)
            };

            tblRow1.Controls.Add(lblJobTitle, 0, 0);
            tblRow1.Controls.Add(lblLvl, 1, 0);
            tblRow1.Controls.Add(cboLevel, 2, 0);
            tblRow1.Controls.Add(txtSearch, 3, 0);
            tblRow1.Controls.Add(lblMatchCount, 4, 0);

            flowRow2 = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 26,
                WrapContents = true,
                AutoScroll = false,
                Margin = new Padding(0, 3, 0, 0),
                Padding = new Padding(0)
            };

            btnRefresh = CreateModernButton("↻ " + (Strings.IsVi ? "Làm mới" : "Refresh"), 82, async (s, e) =>
            {
                if (!_isCustomFileMode && _currentJob != null)
                {
                    var jobRef = _currentJob;
                    await Task.Run(() => _configStore.EnsureJobLogPopulated(jobRef));
                }
                _lastLoadedLength = 0;
                await LoadCurrentLogAsync(appendOnly: false);
            });

            btnOpenInNotepad = CreateModernButton("Notepad", 74, (s, e) => OpenActiveLogInNotepad());

            btnOpenFolder = CreateModernButton(Strings.IsVi ? "Thư mục" : "Folder", 74, (s, e) => OpenLogDirectoryInExplorer());

            btnClear = CreateModernButton(Strings.ClearScreen, 92, (s, e) =>
            {
                txtLog.Clear();
                _displayedLineCount = 0;
                lblStatusLines.Text = Strings.IsVi ? "Hiển thị: 0 dòng" : "Lines: 0";
                lblMatchCount.Text = Strings.IsVi ? "0 dòng" : "0 entries";
            });

            chkWordWrap = CreateModernCheckBox(Strings.IsVi ? "Xuống dòng" : "Word wrap", true, (s, e) =>
            {
                txtLog.WordWrap = chkWordWrap.Checked;
                txtLog.ScrollBars = chkWordWrap.Checked ? RichTextBoxScrollBars.Vertical : RichTextBoxScrollBars.Both;
            });

            chkAutoScroll = CreateModernCheckBox(Strings.IsVi ? "Tự cuộn" : "Auto-scroll", true);
            chkAutoRefresh = CreateModernCheckBox(Strings.IsVi ? "Tự làm mới (3s)" : "Auto (3s)", true);

            flowRow2.Controls.AddRange(new Control[] {
                btnRefresh, btnOpenInNotepad, btnOpenFolder, btnClear,
                chkWordWrap, chkAutoScroll, chkAutoRefresh
            });

            pnlTop.Controls.Add(flowRow2);
            pnlTop.Controls.Add(tblRow1);

            txtLog = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                Font = _monoFont,
                ReadOnly = true,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                BorderStyle = BorderStyle.None
            };
            txtLog.HandleCreated += (s, e) => SetRichTextBoxMargins(txtLog, 6, 6);

            statusStrip = new StatusStrip
            {
                BackColor = UiTheme.HeaderBack,
                ForeColor = UiTheme.TextMuted,
                Font = _smallFont,
                SizingGrip = false,
                Renderer = new ModernToolStripRenderer(drawTopBorder: true)
            };
            lblStatusFile = new ToolStripStatusLabel { Text = Strings.IsVi ? "Tệp: (Chưa chọn Job)" : "File: (No job selected)", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
            lblStatusLines = new ToolStripStatusLabel { Text = Strings.IsVi ? "0 dòng" : "0 lines", AutoSize = true };
            lblStatusSize = new ToolStripStatusLabel { Text = "0 B", AutoSize = true };
            lblStatusEncoding = new ToolStripStatusLabel { Text = "UTF-8", AutoSize = true, ForeColor = Color.FromArgb(100, 116, 139) };
            lblStatusUpdated = new ToolStripStatusLabel { Text = Strings.IsVi ? "Cập nhật: -" : "Updated: -", AutoSize = true };

            statusStrip.Items.AddRange(new ToolStripItem[] {
                lblStatusFile, lblStatusLines, lblStatusSize, lblStatusEncoding, lblStatusUpdated
            });

            Controls.Add(pnlTop);
            Controls.Add(statusStrip);
            Controls.Add(txtLog);
            txtLog.BringToFront();

            pnlTop.SizeChanged += (s, e) => UpdateTopPanelLayout();
            SizeChanged += (s, e) => UpdateTopPanelLayout();

            _searchTimer = new Timer { Interval = 350 };
            _searchTimer.Tick += async (s, e) =>
            {
                _searchTimer.Stop();
                _lastLoadedLength = 0;
                await LoadCurrentLogAsync(appendOnly: false);
            };

            timerAutoRefresh = new Timer { Interval = 3000 };
            timerAutoRefresh.Tick += async (s, e) =>
            {
                if (Visible && chkAutoRefresh.Checked && !string.IsNullOrEmpty(_activeFilePath))
                {
                    await LoadCurrentLogAsync(appendOnly: true);
                }
            };
            timerAutoRefresh.Start();
        }

        private void PopulateLevelItems(int selectedIndex)
        {
            _suppressUiEvents = true;
            try
            {
                cboLevel.Items.Clear();
                cboLevel.Items.AddRange(new object[] {
                    Strings.AllLevels,
                    "ERR (" + Strings.StatusFailed + ")",
                    "WRN (" + Strings.StatusWarning + ")",
                    "INF (" + Strings.LevelInfo + ")"
                });
                cboLevel.SelectedIndex = Math.Max(0, Math.Min(cboLevel.Items.Count - 1, selectedIndex));
            }
            finally
            {
                _suppressUiEvents = false;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wp, IntPtr lp);
        private const int EM_SETMARGINS = 0xd3;
        private const int EC_LEFTMARGIN = 0x1;
        private const int EC_RIGHTMARGIN = 0x2;

        private static void SetRichTextBoxMargins(RichTextBox rtb, int left, int right)
        {
            try
            {
                SendMessage(rtb.Handle, EM_SETMARGINS, (IntPtr)(EC_LEFTMARGIN | EC_RIGHTMARGIN), (IntPtr)((right << 16) | (left & 0xffff)));
            }
            catch { }
        }

        private void UpdateTopPanelLayout()
        {
            if (pnlTop == null || flowRow2 == null || tblRow1 == null || pnlTop.IsDisposed) return;

            try
            {
                int availWidth = pnlTop.ClientSize.Width - pnlTop.Padding.Horizontal;
                if (availWidth <= 50) return;

                int x = 0;
                int rows = 1;
                int maxRowHeight = 24;

                foreach (Control c in flowRow2.Controls)
                {
                    if (!c.Visible) continue;
                    int w = c.Width + c.Margin.Horizontal;
                    int h = c.Height + c.Margin.Vertical;
                    if (h > maxRowHeight) maxRowHeight = h;

                    if (x > 0 && x + w > availWidth)
                    {
                        rows++;
                        x = w;
                    }
                    else
                    {
                        x += w;
                    }
                }

                int neededFlowHeight = rows * (maxRowHeight + 2);
                if (flowRow2.Height != neededFlowHeight)
                {
                    flowRow2.Height = neededFlowHeight;
                }

                int neededTopHeight = tblRow1.Height + flowRow2.Height + pnlTop.Padding.Vertical + 6;
                if (pnlTop.Height != neededTopHeight)
                {
                    pnlTop.Height = neededTopHeight;
                }
            }
            catch { }
        }

        private Button CreateModernButton(string text, int width, EventHandler onClick)
        {
            var btn = new Button
            {
                Text = text,
                Width = width,
                Height = 23,
                Margin = new Padding(0, 1, 4, 1),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                Font = _smallFont,
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(226, 232, 240);
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        private CheckBox CreateModernCheckBox(string text, bool isChecked, EventHandler onCheckChanged = null)
        {
            var chk = new CheckBox
            {
                Text = text,
                AutoSize = true,
                Checked = isChecked,
                Margin = new Padding(0, 3, 10, 0),
                Font = _smallFont,
                ForeColor = Color.FromArgb(51, 65, 85),
                Cursor = Cursors.Hand
            };
            if (onCheckChanged != null) chk.CheckedChanged += onCheckChanged;
            return chk;
        }

        public async void SetCurrentJob(BackupJob job)
        {
            _isCustomFileMode = false;
            _customTitle = null;
            _currentJob = job;
            UpdateJobHeader();

            if (_currentJob != null)
            {
                _activeFilePath = _configStore.GetJobLogFilePath(_currentJob.Id);
                var jobRef = _currentJob;
                await Task.Run(() => _configStore.EnsureJobLogPopulated(jobRef));
                if (IsDisposed || Disposing || _currentJob?.Id != jobRef.Id) return;
            }
            else
            {
                _activeFilePath = null;
            }

            _lastLoadedLength = 0;
            await LoadCurrentLogAsync(appendOnly: false);
        }

        public async void SetCustomLogFile(string filePath, string displayTitle)
        {
            _isCustomFileMode = true;
            _customTitle = displayTitle;
            _currentJob = null;
            _activeFilePath = filePath;
            UpdateJobHeader();
            _lastLoadedLength = 0;
            await LoadCurrentLogAsync(appendOnly: false);
        }

        private void UpdateJobHeader()
        {
            if (_isCustomFileMode)
            {
                lblJobTitle.Text = _customTitle ?? Strings.TabRestoreLog;
                lblJobTitle.ForeColor = UiTheme.AccentBlue;
                lblJobTitle.BackColor = UiTheme.AccentBlueSoft;
            }
            else if (_currentJob != null)
            {
                lblJobTitle.Text = _currentJob.Name;
                lblJobTitle.ForeColor = UiTheme.AccentBlue;
                lblJobTitle.BackColor = UiTheme.AccentBlueSoft;
            }
            else
            {
                lblJobTitle.Text = Strings.IsVi ? "Chưa chọn Job" : "No job selected";
                lblJobTitle.ForeColor = UiTheme.TextMuted;
                lblJobTitle.BackColor = Color.FromArgb(241, 245, 249);
            }
        }

        public void LoadJobFilterItems(AppConfig config = null)
        {
            if (config != null)
                _config = config;
        }

        public void SelectJob(string jobId)
        {
            var job = _config?.Jobs?.FirstOrDefault(j => string.Equals(j.Id, jobId, StringComparison.OrdinalIgnoreCase));
            SetCurrentJob(job);
        }

        public void NavigateToDateAndJob(DateTime utcDate, BackupJob job)
        {
            _pendingScrollTimestamp = utcDate != DateTime.MinValue
                ? utcDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : null;
            SetCurrentJob(job);
        }

        public void NavigateToDateAndJob(DateTime utcDate, string jobId)
        {
            _pendingScrollTimestamp = utcDate != DateTime.MinValue
                ? utcDate.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : null;
            SelectJob(jobId);
        }

        public async void PopulateLogFileList()
        {
            if (_currentJob != null)
            {
                var jobRef = _currentJob;
                await Task.Run(() => _configStore.EnsureJobLogPopulated(jobRef));
                if (IsDisposed || Disposing) return;
            }
            _lastLoadedLength = 0;
            await LoadCurrentLogAsync(appendOnly: false);
        }

        private async Task LoadCurrentLogAsync(bool appendOnly)
        {
            if (IsDisposed || Disposing) return;
            // Only skip background auto-refresh ticks while busy; explicit job/filter/search loads must always supersede stale loads
            if (appendOnly && _isLoading) return;

            if (!_isCustomFileMode && _currentJob == null)
            {
                if (!appendOnly)
                {
                    RenderSimpleInfoNotice(
                        "NOTEPAD++ JOB LOG VIEWER - FTPSYS PRO",
                        Strings.IsVi
                            ? "[INFO] Vui lòng chọn một Job ở danh sách bên trái để xem nhật ký thực thi của Job đó."
                            : "[INFO] Please select a Job from the list on the left to view its execution logs.");
                    lblStatusFile.Text = Strings.IsVi ? "Tệp: (Chưa chọn Job)" : "File: (No job selected)";
                    lblStatusLines.Text = Strings.IsVi ? "Hiển thị: 0 dòng" : "Lines: 0";
                    lblStatusSize.Text = Strings.IsVi ? "Dung lượng: 0 B" : "Size: 0 B";
                    lblStatusUpdated.Text = Strings.IsVi ? "Cập nhật: -" : "Updated: -";
                    lblMatchCount.Text = Strings.IsVi ? "0 dòng" : "0 entries";
                }
                return;
            }

            string logFilePath = _activeFilePath;
            if (string.IsNullOrEmpty(logFilePath) || !File.Exists(logFilePath))
            {
                if (!appendOnly)
                {
                    string fileName = !string.IsNullOrEmpty(logFilePath) ? Path.GetFileName(logFilePath) : "restore.log";
                    RenderSimpleInfoNotice(
                        $"{(_isCustomFileMode ? _customTitle?.ToUpperInvariant() : "NOTEPAD++ JOB LOG VIEWER")} - FTPSYS PRO",
                        Strings.IsVi
                            ? (_isCustomFileMode ? "[INFO] Chưa có nhật ký phục hồi nào được ghi nhận." : $"[INFO] Job '{_currentJob?.Name}' chưa có dữ liệu nhật ký nào.")
                            : (_isCustomFileMode ? "[INFO] No restore log entries recorded yet." : $"[INFO] Job '{_currentJob?.Name}' has no log entries yet."));

                    lblStatusFile.Text = _isCustomFileMode ? $"{_customTitle} | {fileName}" : $"Job: {_currentJob?.Name}";
                    lblStatusLines.Text = Strings.IsVi ? "Hiển thị: 0 dòng" : "Lines: 0";
                    lblStatusSize.Text = Strings.IsVi ? "Dung lượng: 0 B" : "Size: 0 B";
                    lblStatusUpdated.Text = Strings.IsVi ? $"Cập nhật: {DateTime.Now:HH:mm:ss}" : $"Updated: {DateTime.Now:HH:mm:ss}";
                    lblMatchCount.Text = Strings.IsVi ? "0 dòng" : "0 entries";
                }
                return;
            }

            _isLoading = true;
            int myGeneration = ++_loadGeneration;

            int filterLevelIndex = cboLevel.SelectedIndex;
            string keyword = _isSearchPlaceholderActive ? null : txtSearch.Text?.Trim();
            if (string.IsNullOrEmpty(keyword)) keyword = null;
            string stripJobName = !_isCustomFileMode ? _currentJob?.Name : null;
            bool isVi = Strings.IsVi;
            long prevLength = _lastLoadedLength;

            try
            {
                var readResult = await Task.Run(() =>
                {
                    long currentLen = new FileInfo(logFilePath).Length;

                    // If polling and file hasn't changed at all -> skip cleanly
                    if (appendOnly && currentLen == prevLength)
                        return (Changed: false, Rtf: (string)null, DisplayedCount: 0, RawCount: 0, NewLength: currentLen, Truncated: false);

                    // Always render a clean tail-capped RTF window (covers append, truncation/clear, and huge logs in O(1) memory)
                    var tailQueue = new Queue<(int LineNo, string Line)>(Math.Min(RtfLogRenderer.MaxDisplayedLines, 1024));
                    int rawCount = 0;
                    int matchedCount = 0;
                    bool truncated = false;
                    long newPos = 0;

                    using (var fs = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length > RtfLogRenderer.MaxTailReadBytes)
                        {
                            fs.Seek(-RtfLogRenderer.MaxTailReadBytes, SeekOrigin.End);
                            truncated = true;
                            int b;
                            while ((b = fs.ReadByte()) != -1 && b != '\n') { }
                        }

                        using (var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 8192, leaveOpen: true))
                        {
                            bool lastLevelMatched = true;
                            bool lastSearchMatched = false;
                            string line;

                            while ((line = reader.ReadLine()) != null)
                            {
                                rawCount++;
                                bool isHeader = LogFilterHelper.IsLogEntryHeader(line);
                                bool isMatch = true;

                                if (filterLevelIndex > 0)
                                {
                                    if (isHeader)
                                    {
                                        lastLevelMatched = LogFilterHelper.LineMatchesLevel(line, filterLevelIndex);
                                        isMatch = lastLevelMatched;
                                    }
                                    else
                                    {
                                        // Stack trace / continuation lines stay attached to their matching header
                                        isMatch = lastLevelMatched;
                                    }
                                }

                                if (isMatch && keyword != null)
                                {
                                    if (line.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        lastSearchMatched = true;
                                    }
                                    else if (isHeader || !lastSearchMatched)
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

                        newPos = fs.Position;
                    }

                    var list = tailQueue.ToList();
                    string rtf = list.Count > 0
                        ? RtfLogRenderer.BuildRtf(list, stripJobName, keyword, truncated, isVi)
                        : null;

                    return (Changed: true, Rtf: rtf, DisplayedCount: list.Count, RawCount: rawCount, NewLength: newPos, Truncated: truncated);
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
                        string msg = readResult.RawCount > 0
                            ? (Strings.IsVi
                                ? $"[INFO] Tệp có {readResult.RawCount:N0} dòng nhật ký, nhưng không có dòng nào khớp với bộ lọc hiện tại."
                                : $"[INFO] File has {readResult.RawCount:N0} lines, but none matched the active filter.")
                            : $"[INFO] {Strings.NoLogsFound}";
                        RenderSimpleInfoNotice(
                            $"{(_isCustomFileMode ? _customTitle?.ToUpperInvariant() : "NOTEPAD++ JOB LOG VIEWER")} - FTPSYS PRO",
                            msg);
                    }

                    if (!string.IsNullOrEmpty(_pendingScrollTimestamp))
                    {
                        int idx = txtLog.Text.IndexOf(_pendingScrollTimestamp, StringComparison.OrdinalIgnoreCase);
                        _pendingScrollTimestamp = null;
                        if (idx >= 0)
                        {
                            txtLog.SelectionStart = idx;
                            txtLog.SelectionLength = Math.Min(16, txtLog.TextLength - idx);
                            txtLog.ScrollToCaret();
                        }
                    }
                    else if (chkAutoScroll.Checked)
                    {
                        txtLog.SelectionStart = txtLog.TextLength;
                        txtLog.ScrollToCaret();
                    }
                }
                finally
                {
                    RtfLogRenderer.SetRedraw(txtLog, true);
                }

                _lastLoadedLength = readResult.NewLength;
                _displayedLineCount = readResult.DisplayedCount;
                _lastLoadedTime = DateTime.Now;

                lblStatusFile.Text = _isCustomFileMode
                    ? $"{_customTitle} | {Path.GetFileName(logFilePath)}"
                    : $"Job: {_currentJob?.Name} | {Path.GetFileName(logFilePath)}";
                lblStatusLines.Text = Strings.IsVi ? $"Hiển thị: {_displayedLineCount:N0} dòng" : $"Lines: {_displayedLineCount:N0}";
                lblStatusSize.Text = Strings.IsVi ? $"Dung lượng: {SubFolderStats.FormatSizeBytes(readResult.NewLength)}" : $"Size: {SubFolderStats.FormatSizeBytes(readResult.NewLength)}";
                lblStatusUpdated.Text = Strings.IsVi ? $"Cập nhật: {_lastLoadedTime:HH:mm:ss}" : $"Updated: {_lastLoadedTime:HH:mm:ss}";
                lblMatchCount.Text = Strings.IsVi ? $"{_displayedLineCount:N0} dòng" : $"{_displayedLineCount:N0} entries";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[OperationLogControl] Error reading log: " + ex.Message);
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void RenderSimpleInfoNotice(string title, string message)
        {
            txtLog.Clear();
            txtLog.AppendText("--------------------------------------------------------------------------------" + Environment.NewLine);
            txtLog.AppendText("  " + title + Environment.NewLine);
            txtLog.AppendText("--------------------------------------------------------------------------------" + Environment.NewLine);
            txtLog.AppendText("  " + message + Environment.NewLine);
            txtLog.AppendText("--------------------------------------------------------------------------------" + Environment.NewLine);
        }

        private void OpenActiveLogInNotepad()
        {
            string path = _activeFilePath;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    using (Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true })) { }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this,
                        (Strings.IsVi ? "Không thể mở Notepad: " : "Could not open Notepad: ") + ex.Message,
                        Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            else
            {
                MessageBox.Show(this,
                    Strings.IsVi ? "Chưa có tệp nhật ký cho mục này." : "No log file found for this item.",
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void OpenLogDirectoryInExplorer()
        {
            try
            {
                var jobsLogDir = _configStore.JobLogsDirectory;
                if (!Directory.Exists(jobsLogDir))
                    _configStore.EnsureDirectories();

                if (!string.IsNullOrEmpty(_activeFilePath) && File.Exists(_activeFilePath))
                {
                    using (Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_activeFilePath}\"") { UseShellExecute = true })) { }
                }
                else
                {
                    using (Process.Start(new ProcessStartInfo("explorer.exe", $"\"{jobsLogDir}\"") { UseShellExecute = true })) { }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    (Strings.IsVi ? "Không thể mở thư mục Log: " : "Could not open log folder: ") + ex.Message,
                    Strings.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        public async void UpdateUiLanguage()
        {
            UpdateJobHeader();
            lblLvl.Text = Strings.FilterLevel;

            PopulateLevelItems(cboLevel.SelectedIndex);

            if (_isSearchPlaceholderActive)
            {
                _suppressUiEvents = true;
                try
                {
                    txtSearch.Text = Strings.SearchKeywords;
                    txtSearch.ForeColor = UiTheme.TextMuted;
                }
                finally { _suppressUiEvents = false; }
            }

            btnRefresh.Text = "↻ " + (Strings.IsVi ? "Làm mới" : "Refresh");
            btnOpenInNotepad.Text = "Notepad";
            btnOpenFolder.Text = Strings.IsVi ? "Thư mục" : "Folder";
            btnClear.Text = Strings.ClearScreen;
            chkWordWrap.Text = Strings.IsVi ? "Xuống dòng" : "Word wrap";
            chkAutoScroll.Text = Strings.IsVi ? "Tự cuộn" : "Auto-scroll";
            chkAutoRefresh.Text = Strings.IsVi ? "Tự làm mới (3s)" : "Auto (3s)";

            UpdateTopPanelLayout();

            if (!_isCustomFileMode && _currentJob != null)
            {
                var jobRef = _currentJob;
                await Task.Run(() => _configStore.EnsureJobLogPopulated(jobRef));
                if (IsDisposed || Disposing) return;
            }
            _lastLoadedLength = 0;
            await LoadCurrentLogAsync(appendOnly: false);
        }

        public void CleanUp()
        {
            try
            {
                timerAutoRefresh?.Stop();
                timerAutoRefresh?.Dispose();
                timerAutoRefresh = null;

                _searchTimer?.Stop();
                _searchTimer?.Dispose();
                _searchTimer = null;
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CleanUp();
                _uiFont?.Dispose();
                _smallFont?.Dispose();
                _smallBoldFont?.Dispose();
                _badgeBoldFont?.Dispose();
                _monoFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

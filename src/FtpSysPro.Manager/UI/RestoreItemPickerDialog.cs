using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FtpSysPro.Core.Engine;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class RestoreItemPickerDialog : Form
    {
        private readonly string _backupSetId;
        private readonly List<CatalogNode> _backupGroups = new List<CatalogNode>();
        private readonly Dictionary<string, CatalogNode> _snapshot = new Dictionary<string, CatalogNode>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, CatalogNode> _selected = new Dictionary<string, CatalogNode>(StringComparer.OrdinalIgnoreCase);
        private readonly SubFolderStats _total;

        private TreeView treeFolders;
        private TextBox txtSearch;
        private Label lblSelected;
        private Button btnOk;
        private Button btnCancel;
        private Button btnSelectAll;
        private Button btnClearAll;
        private ContextMenuStrip _treeMenu;
        private Timer _searchDebounceTimer;

        private Font _uiFont;
        private Font _headerFont;
        private Font _subFont;
        private Font _boldFont;
        private Font _okFont;
        private Font _treeFont;

        private bool _isUpdatingChecks;
        private bool _selectAllRoot;
        private bool _isPlaceholderActive = true;

        public bool AllDataSelected => _selectAllRoot;
        public Dictionary<string, string> SelectedVersions => _selected.ToDictionary(
            item => item.Key, item => item.Value.BackupSetId, StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, SubFolderStats> SelectedStats => _selected.ToDictionary(
            item => item.Key, item => item.Value.Stats, StringComparer.OrdinalIgnoreCase);

        public RestoreItemPickerDialog(string backupSetId, RestorePointPreview preview,
            IReadOnlyDictionary<string, string> selectedVersions, bool allDataSelected)
        {
            _backupSetId = backupSetId;
            _selectAllRoot = allDataSelected;
            _total = new SubFolderStats { FileCount = preview.Files.Count, SizeBytes = preview.Files.Sum(file => file.SizeBytes) };
            int incremental = 0;
            foreach (var set in preview.BackupSets)
            {
                string mode = set.BackupType == BackupType.Full ? "Full" : $"Incremental {++incremental}";
                var group = new CatalogNode(set.BackupSetId, string.Empty,
                    $"{mode} · {set.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
                _backupGroups.Add(group);
                foreach (var entry in set.Files)
                {
                    var parts = entry.RelativePath.Replace('\\', '/').Split('/');
                    var item = group;
                    foreach (var part in parts)
                    {
                        item.AddFileSize(entry.SizeBytes);
                        if (!item.Children.TryGetValue(part, out var child))
                        {
                            string path = item.Path.Length == 0 ? part : $"{item.Path}/{part}";
                            child = new CatalogNode(set.BackupSetId, path, part);
                            item.Children.Add(part, child);
                        }
                        item = child;
                    }
                    item.IsFile = true;
                    item.AddFileSize(entry.SizeBytes);
                    if (preview.FileSources.TryGetValue(item.Path, out var sourceId)
                        && string.Equals(sourceId, item.BackupSetId, StringComparison.OrdinalIgnoreCase))
                        _snapshot[item.Path] = item;
                    if (selectedVersions.TryGetValue(item.Path, out var selectedSet)
                        && string.Equals(selectedSet, item.BackupSetId, StringComparison.OrdinalIgnoreCase))
                        _selected[item.Path] = item;
                }
            }

            InitializeComponents();
            BuildTree(string.Empty);
            ApplySelectionToVisibleTree();
            UpdateSelectionDisplay();
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9.5F);
            _headerFont = new Font("Segoe UI", 10F, FontStyle.Bold);
            _subFont = new Font("Segoe UI", 8.5F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _okFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _treeFont = new Font("Segoe UI", 9.5F);

            Text = Strings.IsVi ? "Chọn tệp và thư mục cần khôi phục" : "Select Files and Folders to Restore";
            ClientSize = new Size(740, 590);
            MinimumSize = new Size(560, 440);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            Font = _uiFont;
            BackColor = UiTheme.CanvasBack;
            ForeColor = UiTheme.TextPrimary;

            _searchDebounceTimer = new Timer { Interval = 250 };
            _searchDebounceTimer.Tick += (s, e) =>
            {
                _searchDebounceTimer.Stop();
                RefreshTree();
            };

            // Top Panel
            var pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Size = new Size(ClientSize.Width, 94),
                Padding = new Padding(16, 12, 16, 10),
                BackColor = UiTheme.HeaderBack
            };
            pnlTop.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, pnlTop.Height - 1, pnlTop.Width, pnlTop.Height - 1);
                }
            };

            var lblHeader = new Label
            {
                Text = Strings.IsVi ? "Tích chọn tệp hoặc thư mục cần khôi phục" : "Check the files or folders to restore",
                Font = _headerFont,
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(16, 10),
                AutoSize = true,
                UseMnemonic = false
            };

            var lblSetInfo = new Label
            {
                Text = (Strings.IsVi ? "Bản sao lưu: " : "Backup Set: ") + _backupSetId,
                Font = _subFont,
                ForeColor = UiTheme.TextMuted,
                Location = new Point(16, 33),
                AutoSize = true,
                UseMnemonic = false
            };

            string searchPlaceholder = Strings.IsVi ? "Tìm tệp hoặc thư mục..." : "Search files or folders...";
            txtSearch = new TextBox
            {
                Location = new Point(16, 56),
                Width = pnlTop.ClientSize.Width - 32,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = UiTheme.TextMuted,
                Text = searchPlaceholder
            };
            txtSearch.GotFocus += (s, e) =>
            {
                if (_isPlaceholderActive)
                {
                    _isPlaceholderActive = false;
                    txtSearch.Text = "";
                    txtSearch.ForeColor = UiTheme.TextPrimary;
                }
            };
            txtSearch.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(txtSearch.Text))
                {
                    _isPlaceholderActive = true;
                    txtSearch.Text = searchPlaceholder;
                    txtSearch.ForeColor = UiTheme.TextMuted;
                }
            };
            txtSearch.TextChanged += (s, e) =>
            {
                if (!_isPlaceholderActive)
                {
                    _searchDebounceTimer.Stop();
                    _searchDebounceTimer.Start();
                }
            };

            pnlTop.Controls.AddRange(new Control[] { lblHeader, lblSetInfo, txtSearch });

            // Bottom Panel
            var pnlBottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 88,
                Padding = new Padding(16, 10, 16, 12),
                BackColor = UiTheme.HeaderBack
            };
            pnlBottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.CardBorder, 1))
                {
                    e.Graphics.DrawLine(pen, 0, 0, pnlBottom.Width, 0);
                }
            };

            lblSelected = new Label
            {
                Text = Strings.IsVi ? "Đang chọn: (Toàn bộ dữ liệu / Thư mục gốc)" : "Selected: (All data / Root)",
                Font = _boldFont,
                ForeColor = UiTheme.TextPrimary,
                Location = new Point(16, 10),
                Height = 22,
                AutoEllipsis = true,
                UseMnemonic = false
            };

            btnSelectAll = new Button
            {
                Text = Strings.SelectAllFolders,
                Size = new Size(118, 34),
                UseMnemonic = false
            };
            UiTheme.StyleSecondaryButton(btnSelectAll, _uiFont);
            btnSelectAll.Click += (s, e) => SetItemChecked(null, true);

            btnClearAll = new Button
            {
                Text = Strings.ClearAllSelection,
                Size = new Size(132, 34),
                UseMnemonic = false
            };
            UiTheme.StyleSecondaryButton(btnClearAll, _uiFont);
            btnClearAll.Click += (s, e) => SetItemChecked(null, false);

            btnOk = new Button
            {
                Text = "OK",
                Size = new Size(104, 34)
            };
            UiTheme.StylePrimaryButton(btnOk, _okFont);
            btnOk.Click += (s, e) =>
            {
                if (_selected.Count == 0 && !_selectAllRoot)
                {
                    var confirmRoot = MessageBox.Show(this,
                        Strings.IsVi
                            ? "Bạn chưa chọn tệp hay thư mục nào. Hệ thống sẽ khôi phục toàn bộ bản sao lưu.\n\nNhấn 'Có' (Yes) để khôi phục toàn bộ dữ liệu.\nNhấn 'Không' (No) để quay lại chọn tệp hoặc thư mục."
                            : "No files or folders are selected. The entire backup set will be restored.\n\nClick 'Yes' to restore all data.\nClick 'No' to go back and select files or folders.",
                        Strings.IsVi ? "Xác nhận phạm vi phục hồi" : "Confirm Restore Scope",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);

                    if (confirmRoot != DialogResult.Yes)
                    {
                        return;
                    }
                    _selectAllRoot = true;
                }

                DialogResult = DialogResult.OK;
                Close();
            };

            btnCancel = new Button
            {
                Text = Strings.IsVi ? "Hủy" : "Cancel",
                DialogResult = DialogResult.Cancel,
                Size = new Size(94, 34)
            };
            UiTheme.StyleSecondaryButton(btnCancel, _uiFont);

            void RepositionBottomControls()
            {
                int w = pnlBottom.ClientSize.Width;
                if (w <= 0) return;
                lblSelected.Width = Math.Max(100, w - 32);
                int rightPad = 16;
                btnCancel.Location = new Point(w - btnCancel.Width - rightPad, 40);
                btnOk.Location = new Point(btnCancel.Left - btnOk.Width - 10, 40);
                btnSelectAll.Location = new Point(16, 40);
                btnClearAll.Location = new Point(btnSelectAll.Right + 8, 40);
            }

            pnlBottom.Resize += (s, e) => RepositionBottomControls();
            pnlBottom.Layout += (s, e) => RepositionBottomControls();
            Shown += (s, e) =>
            {
                var workArea = Screen.FromControl(Owner ?? this).WorkingArea;
                Width = Math.Min(Width, workArea.Width);
                Height = Math.Min(Height, workArea.Height);
                Left = Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width));
                Top = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
                RepositionBottomControls();
            };

            pnlBottom.Controls.AddRange(new Control[] { lblSelected, btnSelectAll, btnClearAll, btnOk, btnCancel });

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            // Center TreeView wrapped in a crisp white card
            var pnlCenter = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(14, 12, 14, 12),
                BackColor = UiTheme.CanvasBack
            };
            var cardTree = UiTheme.CreateDockedCard();
            cardTree.Padding = new Padding(8, 6, 8, 6);

            treeFolders = new TreeView
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = UiTheme.CardBack,
                ForeColor = UiTheme.TextPrimary,
                Font = _treeFont,
                CheckBoxes = true,
                FullRowSelect = true,
                ShowNodeToolTips = true,
                HideSelection = false,
                ShowLines = true,
                ShowPlusMinus = true,
                ShowRootLines = true
            };

            treeFolders.AfterCheck += TreeFolders_AfterCheck;

            treeFolders.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete && treeFolders.SelectedNode != null)
                {
                    SetItemChecked((CatalogNode)treeFolders.SelectedNode.Tag, false);
                    e.Handled = true;
                }
            };

            _treeMenu = new ContextMenuStrip
            {
                Font = _uiFont,
                Renderer = new ModernToolStripRenderer()
            };
            var mnuCheck = new ToolStripMenuItem(Strings.IsVi ? "Chọn mục này" : "Select this item");
            var mnuUncheck = new ToolStripMenuItem(Strings.IsVi ? "Bỏ chọn mục này" : "Deselect this item");
            mnuCheck.Click += (s, e) =>
            {
                if (treeFolders.SelectedNode != null) SetItemChecked((CatalogNode)treeFolders.SelectedNode.Tag, true);
            };
            mnuUncheck.Click += (s, e) =>
            {
                if (treeFolders.SelectedNode != null) SetItemChecked((CatalogNode)treeFolders.SelectedNode.Tag, false);
            };
            _treeMenu.Items.AddRange(new ToolStripItem[] { mnuCheck, mnuUncheck });
            treeFolders.ContextMenuStrip = _treeMenu;
            treeFolders.NodeMouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    treeFolders.SelectedNode = e.Node;
                }
            };

            cardTree.Controls.Add(treeFolders);
            pnlCenter.Controls.Add(cardTree);

            Controls.Add(pnlCenter);
            Controls.Add(pnlTop);
            Controls.Add(pnlBottom);
        }

        private void TreeFolders_AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (!_isUpdatingChecks && e.Node != null)
                SetItemChecked((CatalogNode)e.Node.Tag, e.Node.Checked);
        }

        private void SetItemChecked(CatalogNode item, bool isChecked)
        {
            if (item == null)
            {
                _selectAllRoot = isChecked;
                _selected.Clear();
            }
            else if (item.Stats.FileCount > 0)
            {
                if (_selectAllRoot)
                {
                    _selectAllRoot = false;
                    foreach (var file in _snapshot)
                        _selected[file.Key] = file.Value;
                }
                string activeFilter = _isPlaceholderActive ? string.Empty : (txtSearch?.Text ?? string.Empty).Trim();
                foreach (var file in item.GetFiles())
                {
                    if (activeFilter.Length > 0 && file.Path.IndexOf(activeFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (isChecked)
                        _selected[file.Path] = file;
                    else if (IsSelected(file))
                        _selected.Remove(file.Path);
                }
            }

            ApplySelectionToVisibleTree();
            UpdateSelectionDisplay();
        }

        private bool IsSelected(CatalogNode file)
        {
            var versions = _selectAllRoot ? _snapshot : _selected;
            return versions.TryGetValue(file.Path, out var selected) && ReferenceEquals(selected, file);
        }

        private void UpdateSelectionDisplay()
        {
            if (_selectAllRoot)
            {
                lblSelected.Text = Strings.IsVi ? "Đã chọn toàn bộ dữ liệu" : "All data selected";
                return;
            }

            var bytes = SubFolderStats.FormatSizeBytes(_selected.Values.Sum(file => file.Stats.SizeBytes));
            int count = _selected.Count;
            lblSelected.Text = Strings.IsVi ? $"Đã chọn {count:N0} tệp ({bytes})"
                : $"{count:N0} {(count == 1 ? "file" : "files")} selected ({bytes})";
        }

        private void RefreshTree()
        {
            BuildTree(_isPlaceholderActive ? string.Empty : txtSearch.Text.Trim());
            ApplySelectionToVisibleTree();
        }

        private void BuildTree(string filter)
        {
            treeFolders.BeginUpdate();
            try
            {
                treeFolders.Nodes.Clear();
                var root = new TreeNode($"{Strings.RootFolderAllData}  [{_total.GetSizeDisplay(Strings.IsVi)}]");
                treeFolders.Nodes.Add(root);
                foreach (var group in _backupGroups)
                {
                    var groupNode = BuildNode(group);
                    if (groupNode == null) continue;
                    root.Nodes.Add(groupNode);
                }
                root.Expand();
                if (filter.Length > 0)
                    root.ExpandAll();
                else if (root.Nodes.Count == 1)
                    root.Nodes[0].Expand();
                treeFolders.SelectedNode = root;
            }
            finally
            {
                treeFolders.EndUpdate();
            }

            TreeNode BuildNode(CatalogNode item)
            {
                if (item.IsFile && item.Path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                    return null;
                bool isBackup = item.Path.Length == 0;
                string displayName = isBackup ? item.Name : item.IsFile ? item.Name : item.Name + "/";
                string size = item.IsFile ? item.Stats.FormatBytes() : item.Stats.GetSizeDisplay(Strings.IsVi);
                var node = new TreeNode($"{displayName}  [{size}]")
                {
                    Tag = item,
                    ToolTipText = isBackup ? item.BackupSetId : item.Path
                };
                foreach (var child in item.Children.Values.OrderBy(child => child.IsFile)
                    .ThenBy(child => child.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var childNode = BuildNode(child);
                    if (childNode != null)
                        node.Nodes.Add(childNode);
                }
                return filter.Length > 0 && !item.IsFile && node.Nodes.Count == 0 ? null : node;
            }
        }

        private void ApplySelectionToVisibleTree()
        {
            _isUpdatingChecks = true;
            treeFolders.BeginUpdate();
            try
            {
                var root = treeFolders.Nodes[0];
                root.Checked = _selectAllRoot;
                foreach (TreeNode node in root.Nodes)
                    ApplyChecks(node);
            }
            finally
            {
                treeFolders.EndUpdate();
                _isUpdatingChecks = false;
            }

            void ApplyChecks(TreeNode node)
            {
                var item = (CatalogNode)node.Tag;
                node.Checked = item.Stats.FileCount > 0 && item.GetFiles().All(IsSelected);
                foreach (TreeNode child in node.Nodes)
                    ApplyChecks(child);
            }
        }

        private sealed class CatalogNode
        {
            public CatalogNode(string backupSetId, string path, string name)
            {
                BackupSetId = backupSetId;
                Path = path;
                Name = name;
            }

            public string BackupSetId { get; }
            public string Path { get; }
            public string Name { get; }
            public bool IsFile { get; set; }
            public Dictionary<string, CatalogNode> Children { get; } =
                new Dictionary<string, CatalogNode>(StringComparer.OrdinalIgnoreCase);
            public SubFolderStats Stats { get; } = new SubFolderStats();

            public void AddFileSize(long size)
            {
                Stats.FileCount++;
                Stats.SizeBytes += size;
            }

            public IEnumerable<CatalogNode> GetFiles()
            {
                if (IsFile)
                    yield return this;
                foreach (var child in Children.Values)
                {
                    foreach (var file in child.GetFiles())
                        yield return file;
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _searchDebounceTimer?.Stop();
                _searchDebounceTimer?.Dispose();
                _treeMenu?.Dispose();
                _uiFont?.Dispose();
                _headerFont?.Dispose();
                _subFont?.Dispose();
                _boldFont?.Dispose();
                _okFont?.Dispose();
                _treeFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

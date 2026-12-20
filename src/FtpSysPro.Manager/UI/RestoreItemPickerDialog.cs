using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class RestoreItemPickerDialog : Form
    {
        private readonly string _backupSetId;
        private readonly Dictionary<string, List<string>> _children;
        private readonly HashSet<string> _files;
        private readonly Dictionary<string, SubFolderStats> _folderStats;
        private readonly HashSet<string> _selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
        private Font _rootBoldFont;

        private bool _isUpdatingChecks;
        private bool _selectAllRoot;
        private bool _isPlaceholderActive = true;

        public List<string> SelectedPaths { get; private set; } = new List<string>();

        public RestoreItemPickerDialog(string backupSetId, HashSet<string> files, IEnumerable<string> selectedPaths,
            Dictionary<string, SubFolderStats> stats)
        {
            _backupSetId = backupSetId;
            _files = files;
            _folderStats = stats;
            _children = stats.Keys.Where(path => path.Length > 0)
                .OrderBy(path => _files.Contains(path))
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .GroupBy(path => Path.GetDirectoryName(path) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            _selectedPaths.UnionWith(selectedPaths.Where(stats.ContainsKey));

            InitializeComponents();
            BuildTree(string.Empty);
            ApplySelectionToVisibleTree();
            UpdateSelectionDisplay();
        }

        private void InitializeComponents()
        {
            _uiFont = new Font("Segoe UI", 9F);
            _headerFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _subFont = new Font("Segoe UI", 8.25F);
            _boldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
            _okFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _treeFont = new Font("Segoe UI", 9.25F);
            _rootBoldFont = new Font("Segoe UI", 9.25F, FontStyle.Bold);

            Text = Strings.IsVi ? "Chọn tệp và thư mục cần khôi phục" : "Select Files and Folders to Restore";
            ClientSize = new Size(560, 570);
            MinimumSize = new Size(520, 420);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;
            MinimizeBox = false;
            Font = _uiFont;
            BackColor = Color.FromArgb(248, 250, 252);

            _searchDebounceTimer = new Timer { Interval = 250 };
            _searchDebounceTimer.Tick += (s, e) =>
            {
                _searchDebounceTimer.Stop();
                string filter = _isPlaceholderActive ? string.Empty : txtSearch.Text.Trim();
                BuildTree(filter);
                ApplySelectionToVisibleTree();
                UpdateSelectionDisplay();
            };

            // Top Panel
            var pnlTop = new Panel
            {
                Dock = DockStyle.Top,
                Height = 85,
                Padding = new Padding(15, 12, 15, 8),
                BackColor = Color.White
            };

            var lblHeader = new Label
            {
                Text = Strings.IsVi ? "Tích chọn tệp hoặc thư mục cần khôi phục" : "Check the files or folders to restore",
                Font = _headerFont,
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(15, 10),
                AutoSize = true
            };

            var lblSetInfo = new Label
            {
                Text = (Strings.IsVi ? "Bản sao lưu: " : "Backup Set: ") + _backupSetId,
                Font = _subFont,
                ForeColor = Color.FromArgb(100, 116, 139),
                Location = new Point(15, 33),
                AutoSize = true
            };

            string searchPlaceholder = Strings.IsVi ? "🔍 Tìm tệp hoặc thư mục..." : "🔍 Search files or folders...";
            txtSearch = new TextBox
            {
                Location = new Point(15, 54),
                Width = 530,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = Color.Gray,
                Text = searchPlaceholder
            };
            txtSearch.GotFocus += (s, e) =>
            {
                if (_isPlaceholderActive)
                {
                    _isPlaceholderActive = false;
                    txtSearch.Text = "";
                    txtSearch.ForeColor = Color.Black;
                }
            };
            txtSearch.LostFocus += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(txtSearch.Text))
                {
                    _isPlaceholderActive = true;
                    txtSearch.Text = searchPlaceholder;
                    txtSearch.ForeColor = Color.Gray;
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
                Height = 85,
                Padding = new Padding(15, 8, 15, 12),
                BackColor = Color.White
            };

            lblSelected = new Label
            {
                Text = Strings.IsVi ? "Đang chọn: 📦 (Toàn bộ dữ liệu / Thư mục gốc)" : "Selected: 📦 (All data / Root)",
                Font = _boldFont,
                ForeColor = Color.FromArgb(30, 41, 59),
                Location = new Point(15, 10),
                Height = 22,
                AutoEllipsis = true
            };

            btnSelectAll = new Button
            {
                Text = Strings.SelectAllFolders,
                Size = new Size(115, 34),
                FlatStyle = FlatStyle.System,
                Cursor = Cursors.Hand
            };
            btnSelectAll.Click += (s, e) => SetPathChecked(string.Empty, true);

            btnClearAll = new Button
            {
                Text = Strings.ClearAllSelection,
                Size = new Size(130, 34),
                FlatStyle = FlatStyle.System,
                Cursor = Cursors.Hand
            };
            btnClearAll.Click += (s, e) => SetPathChecked(string.Empty, false);

            btnOk = new Button
            {
                Text = "✓ OK",
                Size = new Size(100, 34),
                BackColor = Color.FromArgb(0, 120, 215),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = _okFont,
                Cursor = Cursors.Hand
            };
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Click += (s, e) =>
            {
                SelectedPaths = _selectedPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();

                if (SelectedPaths.Count == 0 && !_selectAllRoot)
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
                }

                DialogResult = DialogResult.OK;
                Close();
            };

            btnCancel = new Button
            {
                Text = Strings.IsVi ? "Hủy" : "Cancel",
                DialogResult = DialogResult.Cancel,
                Size = new Size(90, 34),
                FlatStyle = FlatStyle.System,
                Cursor = Cursors.Hand
            };

            void RepositionBottomControls()
            {
                int w = pnlBottom.ClientSize.Width;
                if (w <= 0) return;
                lblSelected.Width = Math.Max(100, w - 30);
                int rightPad = 15;
                btnCancel.Location = new Point(w - btnCancel.Width - rightPad, 38);
                btnOk.Location = new Point(btnCancel.Left - btnOk.Width - 10, 38);
                btnSelectAll.Location = new Point(15, 38);
                btnClearAll.Location = new Point(btnSelectAll.Right + 8, 38);
            }

            pnlBottom.Resize += (s, e) => RepositionBottomControls();
            pnlBottom.Layout += (s, e) => RepositionBottomControls();
            Shown += (s, e) => RepositionBottomControls();

            pnlBottom.Controls.AddRange(new Control[] { lblSelected, btnSelectAll, btnClearAll, btnOk, btnCancel });

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            // Center TreeView
            var pnlCenter = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(15, 10, 15, 10)
            };

            treeFolders = new TreeView
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                Font = _treeFont,
                CheckBoxes = true,
                FullRowSelect = true,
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
                    SetPathChecked((string)treeFolders.SelectedNode.Tag, false);
                    e.Handled = true;
                }
            };

            _treeMenu = new ContextMenuStrip();
            var mnuCheck = new ToolStripMenuItem(Strings.IsVi ? "☑ Chọn mục này" : "☑ Select this item");
            var mnuUncheck = new ToolStripMenuItem(Strings.IsVi ? "☐ Bỏ chọn mục này" : "☐ Deselect this item");
            mnuCheck.Click += (s, e) =>
            {
                if (treeFolders.SelectedNode != null) SetPathChecked((string)treeFolders.SelectedNode.Tag, true);
            };
            mnuUncheck.Click += (s, e) =>
            {
                if (treeFolders.SelectedNode != null) SetPathChecked((string)treeFolders.SelectedNode.Tag, false);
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

            pnlCenter.Controls.Add(treeFolders);

            Controls.Add(pnlCenter);
            Controls.Add(pnlTop);
            Controls.Add(pnlBottom);
        }

        private void TreeFolders_AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (!_isUpdatingChecks && e.Node != null)
                SetPathChecked((string)e.Node.Tag, e.Node.Checked);
        }

        private void SetPathChecked(string path, bool isChecked)
        {
            if (path.Length == 0)
            {
                _selectAllRoot = isChecked;
                _selectedPaths.Clear();
            }
            else
            {
                var parent = Path.GetDirectoryName(path) ?? string.Empty;
                while (parent.Length > 0 && !_selectedPaths.Contains(parent))
                    parent = Path.GetDirectoryName(parent) ?? string.Empty;

                if (isChecked)
                {
                    if (!_selectAllRoot && parent.Length == 0)
                    {
                        _selectedPaths.RemoveWhere(item => IsDescendant(item, path));
                        _selectedPaths.Add(path);
                    }
                }
                else
                {
                    if (_selectAllRoot || parent.Length > 0)
                    {
                        _selectAllRoot = false;
                        _selectedPaths.Remove(parent);

                        // Keep siblings from the complete catalog, including paths hidden by search.
                        for (var branch = path; !string.Equals(branch, parent, StringComparison.OrdinalIgnoreCase);)
                        {
                            var branchParent = Path.GetDirectoryName(branch) ?? string.Empty;
                            foreach (var sibling in _children[branchParent])
                            {
                                if (!string.Equals(sibling, branch, StringComparison.OrdinalIgnoreCase))
                                    _selectedPaths.Add(sibling);
                            }
                            branch = branchParent;
                        }
                    }

                    _selectedPaths.Remove(path);
                    _selectedPaths.RemoveWhere(item => IsDescendant(item, path));
                }
            }

            ApplySelectionToVisibleTree();
            UpdateSelectionDisplay();
        }

        private static bool IsDescendant(string path, string parent)
        {
            return path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateSelectionDisplay()
        {
            if (_selectAllRoot)
            {
                lblSelected.Text = Strings.IsVi ? "Đã chọn toàn bộ dữ liệu" : "All data selected";
                return;
            }

            var bytes = _selectedPaths.Sum(path => _folderStats[path].SizeBytes);
            var files = _selectedPaths.Sum(path => _folderStats[path].FileCount);
            lblSelected.Text = Strings.IsVi
                ? $"Đã chọn {files:N0} tệp ({SubFolderStats.FormatSizeBytes(bytes)})"
                : $"{files:N0} files selected ({SubFolderStats.FormatSizeBytes(bytes)})";
        }

        private void BuildTree(string filter)
        {
            HashSet<string> visiblePaths = null;
            if (filter.Length > 0)
            {
                visiblePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in _folderStats.Keys.Where(p => p.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    for (var parent = path; parent.Length > 0 && visiblePaths.Add(parent);)
                        parent = Path.GetDirectoryName(parent) ?? string.Empty;
                }
            }

            treeFolders.BeginUpdate();
            try
            {
                treeFolders.Nodes.Clear();
                var root = new TreeNode("📦 " + Strings.RootFolderAllData + $"  [{_folderStats[string.Empty].GetSizeDisplay(Strings.IsVi)}]")
                {
                    Tag = string.Empty,
                    NodeFont = _rootBoldFont
                };
                treeFolders.Nodes.Add(root);
                AddChildren(root);
                if (visiblePaths != null)
                    root.ExpandAll();
                else
                    root.Expand();
                treeFolders.SelectedNode = root;
            }
            finally
            {
                treeFolders.EndUpdate();
            }

            void AddChildren(TreeNode parent)
            {
                if (!_children.TryGetValue((string)parent.Tag, out var paths)) return;
                foreach (var path in paths)
                {
                    if (visiblePaths != null && !visiblePaths.Contains(path)) continue;
                    var isFile = _files.Contains(path);
                    var displaySize = isFile ? _folderStats[path].FormatBytes() : _folderStats[path].GetSizeDisplay(Strings.IsVi);
                    var name = Path.GetFileName(path);
                    var child = new TreeNode($"{(isFile ? "📄" : "📁")} {name}  [{displaySize}]") { Tag = path };
                    parent.Nodes.Add(child);
                    AddChildren(child);
                }
            }
        }

        private void ApplySelectionToVisibleTree()
        {
            _isUpdatingChecks = true;
            treeFolders.BeginUpdate();
            try
            {
                ApplyChecks(treeFolders.Nodes[0], _selectAllRoot);
            }
            finally
            {
                treeFolders.EndUpdate();
                _isUpdatingChecks = false;
            }

            void ApplyChecks(TreeNode node, bool selectedAncestor)
            {
                node.Checked = selectedAncestor || _selectedPaths.Contains((string)node.Tag);
                foreach (TreeNode child in node.Nodes)
                    ApplyChecks(child, node.Checked);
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
                _rootBoldFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

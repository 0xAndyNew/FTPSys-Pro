using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    public class SubFolderPickerDialog : Form
    {
        private readonly string _backupSetId;
        private readonly List<string> _allFolders;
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

        public List<string> SelectedSubFolders { get; private set; } = new List<string>();
        public string SelectedSubFolder => SelectedSubFolders.Count > 0 ? string.Join(Environment.NewLine, SelectedSubFolders) : string.Empty;

        public SubFolderPickerDialog(string backupSetId, List<string> folders, string currentSelected = null, Dictionary<string, SubFolderStats> folderStats = null)
            : this(backupSetId, folders, ParseLegacySelection(currentSelected), folderStats)
        {
        }

        public SubFolderPickerDialog(string backupSetId, List<string> folders, IEnumerable<string> currentSelectedList, Dictionary<string, SubFolderStats> folderStats = null)
        {
            _backupSetId = backupSetId ?? string.Empty;
            _allFolders = folders ?? new List<string>();
            _folderStats = folderStats ?? new Dictionary<string, SubFolderStats>(StringComparer.OrdinalIgnoreCase);

            if (currentSelectedList != null)
            {
                foreach (var p in currentSelectedList)
                {
                    var norm = NormalizePath(p);
                    if (!string.IsNullOrEmpty(norm))
                        _selectedPaths.Add(norm);
                }
            }

            SelectedSubFolders = _selectedPaths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

            InitializeComponents();
            BuildTree(string.Empty);
            ApplySelectionToVisibleTree();
            UpdateSelectionDisplay();
        }

        private static IEnumerable<string> ParseLegacySelection(string currentSelected)
        {
            if (string.IsNullOrWhiteSpace(currentSelected))
                return Enumerable.Empty<string>();

            return currentSelected
                .Split(new[] { '\r', '\n', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim())
                .Where(p => !string.IsNullOrEmpty(p));
        }

        private static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Trim().Replace('/', '\\').Trim('\\');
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

            Text = Strings.SelectSubFolderTitle;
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
                Text = Strings.IsVi ? "Chọn một hoặc nhiều thư mục con cần phục hồi (Tích chọn ☑):" : "Select one or more subfolders to restore (Check ☑):",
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

            string searchPlaceholder = Strings.IsVi ? "🔍 Tìm kiếm thư mục..." : "🔍 Search folder...";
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
            btnSelectAll.Click += (s, e) =>
            {
                _selectAllRoot = true;
                _selectedPaths.Clear();
                if (treeFolders.Nodes.Count > 0)
                {
                    _isUpdatingChecks = true;
                    try
                    {
                        treeFolders.Nodes[0].Checked = true;
                        CheckChildNodes(treeFolders.Nodes[0], true);
                    }
                    finally
                    {
                        _isUpdatingChecks = false;
                    }
                }
                UpdateSelectionDisplay();
            };

            btnClearAll = new Button
            {
                Text = Strings.ClearAllSelection,
                Size = new Size(130, 34),
                FlatStyle = FlatStyle.System,
                Cursor = Cursors.Hand
            };
            btnClearAll.Click += (s, e) =>
            {
                _selectAllRoot = false;
                _selectedPaths.Clear();
                if (treeFolders.Nodes.Count > 0)
                {
                    _isUpdatingChecks = true;
                    try
                    {
                        treeFolders.Nodes[0].Checked = false;
                        CheckChildNodes(treeFolders.Nodes[0], false);
                        treeFolders.SelectedNode = treeFolders.Nodes[0];
                    }
                    finally
                    {
                        _isUpdatingChecks = false;
                    }
                }
                UpdateSelectionDisplay();
            };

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
                SelectedSubFolders = GetSelectedFolderPaths();

                // Empty list means restoring all data (either user explicitly selected Root/All or left all unchecked)
                if (SelectedSubFolders.Count == 0 && !_selectAllRoot)
                {
                    var confirmRoot = MessageBox.Show(this,
                        Strings.IsVi
                            ? "Bạn chưa tích chọn thư mục con cụ thể nào. Hệ thống sẽ khôi phục toàn bộ bản sao lưu (bao gồm cả tệp ở thư mục gốc).\n\nNhấn 'Có' (Yes) để khôi phục toàn bộ dữ liệu.\nNhấn 'Không' (No) để quay lại tích chọn các thư mục con."
                            : "No specific subfolders are selected. System will restore the entire backup set (including root files).\n\nClick 'Yes' to restore all data.\nClick 'No' to go back and select subfolders.",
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
                    SetNodeAndChildrenChecked(treeFolders.SelectedNode, false);
                    e.Handled = true;
                }
            };

            _treeMenu = new ContextMenuStrip();
            var mnuCheck = new ToolStripMenuItem(Strings.IsVi ? "☑ Chọn mục này" : "☑ Select this item");
            var mnuUncheck = new ToolStripMenuItem(Strings.IsVi ? "☐ Bỏ chọn mục này" : "☐ Deselect this item");
            var mnuCheckAllChildren = new ToolStripMenuItem(Strings.IsVi ? "☑ Chọn mục này và tất cả mục con" : "☑ Select item and all sub-items");
            var mnuUncheckAllChildren = new ToolStripMenuItem(Strings.IsVi ? "☐ Bỏ chọn mục này và tất cả mục con" : "☐ Deselect item and all sub-items");

            mnuCheck.Click += (s, e) => { if (treeFolders.SelectedNode != null) SetNodeAndChildrenChecked(treeFolders.SelectedNode, true); };
            mnuUncheck.Click += (s, e) => { if (treeFolders.SelectedNode != null) SetNodeAndChildrenChecked(treeFolders.SelectedNode, false); };
            mnuCheckAllChildren.Click += (s, e) => { if (treeFolders.SelectedNode != null) SetNodeAndChildrenChecked(treeFolders.SelectedNode, true); };
            mnuUncheckAllChildren.Click += (s, e) => { if (treeFolders.SelectedNode != null) SetNodeAndChildrenChecked(treeFolders.SelectedNode, false); };

            _treeMenu.Items.AddRange(new ToolStripItem[] { mnuCheck, mnuUncheck, new ToolStripSeparator(), mnuCheckAllChildren, mnuUncheckAllChildren });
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

        private void SetNodeAndChildrenChecked(TreeNode node, bool isChecked)
        {
            if (node == null) return;
            _isUpdatingChecks = true;
            try
            {
                node.Checked = isChecked;
                CheckChildNodes(node, isChecked);
                UpdateParentNodes(node);
                SyncNodeChangeToSelectionSet(node, isChecked);
            }
            finally
            {
                _isUpdatingChecks = false;
            }
            UpdateSelectionDisplay();
        }

        private void TreeFolders_AfterCheck(object sender, TreeViewEventArgs e)
        {
            if (_isUpdatingChecks || e.Node == null) return;
            _isUpdatingChecks = true;
            try
            {
                CheckChildNodes(e.Node, e.Node.Checked);
                UpdateParentNodes(e.Node);
                SyncNodeChangeToSelectionSet(e.Node, e.Node.Checked);
            }
            finally
            {
                _isUpdatingChecks = false;
            }

            UpdateSelectionDisplay();
        }

        private void SyncNodeChangeToSelectionSet(TreeNode changedNode, bool isChecked)
        {
            if (treeFolders.Nodes.Count > 0 && changedNode == treeFolders.Nodes[0])
            {
                _selectAllRoot = isChecked;
                _selectedPaths.Clear();
                return;
            }

            if (_selectAllRoot && !isChecked)
            {
                // User unchecked a single node while "All" was checked -> materialize all currently checked folders
                _selectAllRoot = false;
                _selectedPaths.Clear();
                foreach (var folder in _allFolders)
                {
                    var norm = NormalizePath(folder);
                    if (!string.IsNullOrEmpty(norm))
                        _selectedPaths.Add(norm);
                }
            }

            var tag = NormalizePath(changedNode.Tag as string);
            if (string.IsNullOrEmpty(tag)) return;

            if (isChecked)
            {
                // Remove redundant descendants already covered by this parent folder
                _selectedPaths.RemoveWhere(p => p.StartsWith(tag + "\\", StringComparison.OrdinalIgnoreCase));
                _selectedPaths.Add(tag);
            }
            else
            {
                // Remove this path and its descendants
                _selectedPaths.Remove(tag);
                _selectedPaths.RemoveWhere(p => p.StartsWith(tag + "\\", StringComparison.OrdinalIgnoreCase));

                // If an ancestor was previously selected as a whole, expand it into its remaining checked siblings
                var ancestor = _selectedPaths.FirstOrDefault(p => tag.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase));
                if (ancestor != null)
                {
                    _selectedPaths.Remove(ancestor);
                    CollectCheckedLeaves(treeFolders.Nodes[0], _selectedPaths);
                }
            }

            // If all visible root children are checked and no filter is active, promote to _selectAllRoot
            if (treeFolders.Nodes.Count > 0 && treeFolders.Nodes[0].Checked && (_isPlaceholderActive || string.IsNullOrWhiteSpace(txtSearch.Text)))
            {
                _selectAllRoot = true;
                _selectedPaths.Clear();
            }
        }

        private static void CollectCheckedLeaves(TreeNode parent, HashSet<string> target)
        {
            if (parent == null) return;
            foreach (TreeNode child in parent.Nodes)
            {
                var tag = NormalizePath(child.Tag as string);
                if (child.Checked && !string.IsNullOrEmpty(tag))
                {
                    target.Add(tag);
                }
                else
                {
                    CollectCheckedLeaves(child, target);
                }
            }
        }

        private void CheckChildNodes(TreeNode node, bool isChecked)
        {
            foreach (TreeNode child in node.Nodes)
            {
                child.Checked = isChecked;
                CheckChildNodes(child, isChecked);
            }
        }

        private void UpdateParentNodes(TreeNode node)
        {
            var parent = node.Parent;
            if (parent == null) return;

            bool allChecked = parent.Nodes.Count > 0;
            foreach (TreeNode sibling in parent.Nodes)
            {
                if (!sibling.Checked)
                {
                    allChecked = false;
                    break;
                }
            }

            if (parent.Checked != allChecked)
            {
                parent.Checked = allChecked;
                UpdateParentNodes(parent);
            }
        }

        public List<string> GetSelectedFolderPaths()
        {
            // When Root ("All data") is selected, return empty list so RestoreEngine restores ALL files including root-level files
            if (_selectAllRoot)
                return new List<string>();

            // Collapse redundant descendants covered by a selected ancestor
            var sorted = _selectedPaths
                .Select(NormalizePath)
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.Length)
                .ThenBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var minimal = new List<string>();
            foreach (var p in sorted)
            {
                if (!minimal.Any(parent => p.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase)))
                {
                    minimal.Add(p);
                }
            }
            return minimal;
        }

        private void UpdateSelectionDisplay()
        {
            var paths = GetSelectedFolderPaths();
            SelectedSubFolders = paths;

            if (_selectAllRoot || paths.Count == 0)
            {
                lblSelected.Text = Strings.IsVi
                    ? "Đang chọn: 📦 (Toàn bộ dữ liệu / Thư mục gốc)"
                    : "Selected: 📦 (All data / Root)";
            }
            else if (paths.Count == 1)
            {
                string sizeStr = (_folderStats != null && _folderStats.TryGetValue(paths[0], out var st) && (st.SizeBytes > 0 || st.FileCount > 0))
                    ? $" - {st.GetSizeDisplay(Strings.IsVi)}"
                    : "";
                lblSelected.Text = Strings.IsVi
                    ? $"Đang chọn (1 thư mục): 📁 {paths[0]}{sizeStr}"
                    : $"Selected (1 folder): 📁 {paths[0]}{sizeStr}";
            }
            else
            {
                long totalSize = 0;
                int totalFiles = 0;
                if (_folderStats != null)
                {
                    foreach (var p in paths)
                    {
                        if (_folderStats.TryGetValue(p, out var st))
                        {
                            totalSize += st.SizeBytes;
                            totalFiles += st.FileCount;
                        }
                    }
                }

                string sizeSummary = (totalSize > 0 || totalFiles > 0)
                    ? $" [{SubFolderStats.FormatSizeBytes(totalSize)} ({totalFiles:N0} {(Strings.IsVi ? "tệp" : "files")})]"
                    : "";

                lblSelected.Text = Strings.IsVi
                    ? $"Đang chọn: {paths.Count} thư mục con{sizeSummary} (bấm OK để xác nhận)"
                    : $"Selected: {paths.Count} subfolders{sizeSummary} (click OK to confirm)";
            }
        }

        private void BuildTree(string filter)
        {
            treeFolders.BeginUpdate();
            treeFolders.Nodes.Clear();

            string rootLabel = Strings.IsVi ? "📦 (Toàn bộ dữ liệu / Thư mục gốc)" : "📦 (All data / Root)";
            if (_folderStats != null && _folderStats.TryGetValue(string.Empty, out var rootSt) && (rootSt.SizeBytes > 0 || rootSt.FileCount > 0))
            {
                rootLabel += $"  [{rootSt.GetSizeDisplay(Strings.IsVi)}]";
            }

            var rootNode = new TreeNode(rootLabel)
            {
                Tag = string.Empty,
                NodeFont = _rootBoldFont
            };
            treeFolders.Nodes.Add(rootNode);

            var foldersToDisplay = string.IsNullOrEmpty(filter)
                ? _allFolders
                : _allFolders.Where(f => f.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            var nodeMap = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase)
            {
                [string.Empty] = rootNode
            };

            foreach (var folder in foldersToDisplay.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var parts = folder.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                string currentPath = "";
                TreeNode parentNode = rootNode;

                for (int i = 0; i < parts.Length; i++)
                {
                    currentPath = (i == 0) ? parts[0] : currentPath + "\\" + parts[i];
                    if (!nodeMap.TryGetValue(currentPath, out var node))
                    {
                        string label = "📁 " + parts[i];
                        if (_folderStats != null && _folderStats.TryGetValue(currentPath, out var st) && (st.SizeBytes > 0 || st.FileCount > 0))
                        {
                            label += $"  [{st.GetSizeDisplay(Strings.IsVi)}]";
                        }

                        node = new TreeNode(label)
                        {
                            Tag = currentPath
                        };
                        parentNode.Nodes.Add(node);
                        nodeMap[currentPath] = node;
                    }
                    parentNode = node;
                }
            }

            rootNode.Expand();
            foreach (TreeNode child in rootNode.Nodes)
            {
                child.Expand();
            }

            if (treeFolders.Nodes.Count > 0)
            {
                treeFolders.SelectedNode = rootNode;
            }

            treeFolders.EndUpdate();
        }

        private void ApplySelectionToVisibleTree()
        {
            if (treeFolders.Nodes.Count == 0) return;

            _isUpdatingChecks = true;
            try
            {
                var root = treeFolders.Nodes[0];
                if (_selectAllRoot)
                {
                    root.Checked = true;
                    CheckChildNodes(root, true);
                    return;
                }

                if (_selectedPaths.Count == 0)
                    return;

                void CheckRecursive(TreeNode parent)
                {
                    foreach (TreeNode node in parent.Nodes)
                    {
                        var tag = NormalizePath(node.Tag as string);
                        bool isSelected = !string.IsNullOrEmpty(tag) &&
                                          (_selectedPaths.Contains(tag) ||
                                           _selectedPaths.Any(sel => tag.StartsWith(sel + "\\", StringComparison.OrdinalIgnoreCase)));
                        if (isSelected)
                        {
                            node.Checked = true;
                            node.EnsureVisible();
                            CheckChildNodes(node, true);
                            UpdateParentNodes(node);
                        }
                        else
                        {
                            CheckRecursive(node);
                        }
                    }
                }

                CheckRecursive(root);
            }
            finally
            {
                _isUpdatingChecks = false;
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

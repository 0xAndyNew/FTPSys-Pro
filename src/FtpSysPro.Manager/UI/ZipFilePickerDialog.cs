using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    internal sealed class ZipFilePickerDialog : Form
    {
        private readonly List<TreeNode> _fileNodes = new List<TreeNode>();
        private bool _checking;

        public List<string> SelectedFiles => _fileNodes.Where(node => node.Checked)
            .Select(node => (string)node.Tag).ToList();

        public ZipFilePickerDialog(IEnumerable<ManifestFileEntry> files, IEnumerable<string> previousSelection)
        {
            Text = Strings.IsVi ? "Chọn tệp và thư mục trong ZIP" : "Select files and folders in ZIP";
            ClientSize = new Size(650, 480);
            MinimumSize = new Size(470, 320);
            StartPosition = FormStartPosition.CenterParent;
            var tree = new TreeView { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = Strings.Cancel, DialogResult = DialogResult.Cancel, AutoSize = true };
            var confirm = new Button { Text = Strings.IsVi ? "Dùng mục đã chọn" : "Use selected files",
                DialogResult = DialogResult.OK, AutoSize = true };
            actions.Controls.Add(cancel);
            actions.Controls.Add(confirm);
            Controls.Add(tree);
            Controls.Add(actions);
            CancelButton = cancel;
            AcceptButton = confirm;

            var selected = new HashSet<string>(previousSelection, StringComparer.OrdinalIgnoreCase);
            var folders = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            tree.BeginUpdate();
            foreach (var file in files.OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase))
            {
                var parts = file.RelativePath.Split('/');
                var nodes = tree.Nodes;
                var folderPath = "";
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    folderPath += parts[i] + "/";
                    if (!folders.TryGetValue(folderPath, out var folder))
                    {
                        folder = nodes.Add(parts[i]);
                        folders.Add(folderPath, folder);
                    }
                    nodes = folder.Nodes;
                }
                string size = file.SizeBytes >= 1024 ? $"{file.SizeBytes / 1024d:N1} KB" : $"{file.SizeBytes:N0} B";
                var node = nodes.Add($"{parts[parts.Length - 1]}  ({size})");
                node.Tag = file.RelativePath;
                node.Checked = selected.Contains(file.RelativePath);
                _fileNodes.Add(node);
            }
            foreach (var folder in folders.Values.OrderByDescending(node => node.Level))
                folder.Checked = folder.Nodes.Cast<TreeNode>().All(child => child.Checked);
            tree.EndUpdate();
            confirm.Enabled = _fileNodes.Any(node => node.Checked);

            tree.AfterCheck += (sender, e) =>
            {
                if (_checking) return;
                _checking = true;
                try
                {
                    SetChildrenChecked(e.Node, e.Node.Checked);
                    for (var parent = e.Node.Parent; parent != null; parent = parent.Parent)
                        parent.Checked = parent.Nodes.Cast<TreeNode>().All(child => child.Checked);
                    confirm.Enabled = _fileNodes.Any(node => node.Checked);
                }
                finally { _checking = false; }
            };
        }

        private static void SetChildrenChecked(TreeNode node, bool isChecked)
        {
            foreach (TreeNode child in node.Nodes)
            {
                child.Checked = isChecked;
                SetChildrenChecked(child, isChecked);
            }
        }
    }
}

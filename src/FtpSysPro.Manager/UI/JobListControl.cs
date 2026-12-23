using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using FtpSysPro.Core.Models;
using FtpSysPro.Core.Resources;

namespace FtpSysPro.Manager.UI
{
    /// <summary>
    /// Modern SQLBackupAndFTP-style owner-drawn job list sidebar:
    /// bold job name, compact schedule/size subtitle, status dot, and inline '...' action menu button.
    /// </summary>
    internal sealed class JobListControl : ListBox
    {
        public static readonly Color SidebarHeaderBack = Color.FromArgb(47, 59, 72);
        public static readonly Color SidebarCanvasBack = Color.FromArgb(58, 70, 82);
        private static readonly Color ItemHoverBack = Color.FromArgb(69, 83, 97);
        private static readonly Color ItemDivider = Color.FromArgb(77, 92, 107);

        private readonly Font _titleFont;
        private readonly Font _subFont;
        private int _hoveredIndex = -1;
        private int _hoveredMenuIndex = -1;

        public Func<string, bool> IsJobRunning { get; set; }
        public event Action<JobViewModel, Point> JobMenuRequested;
        public event Action<JobViewModel> JobDoubleClicked;

        public JobListControl()
        {
            _titleFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
            _subFont = new Font("Segoe UI", 8.25F);

            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = 60;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            BackColor = SidebarCanvasBack;
            ForeColor = Color.White;
        }

        public JobViewModel SelectedViewModel => SelectedItem as JobViewModel;

        public void SetJobs(List<JobViewModel> jobs, string selectJobId)
        {
            BeginUpdate();
            try
            {
                Items.Clear();
                if (jobs != null)
                {
                    foreach (var vm in jobs)
                    {
                        Items.Add(vm);
                    }
                }

                int targetIndex = -1;
                if (!string.IsNullOrEmpty(selectJobId))
                {
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (Items[i] is JobViewModel vm &&
                            string.Equals(vm.Job?.Id, selectJobId, StringComparison.OrdinalIgnoreCase))
                        {
                            targetIndex = i;
                            break;
                        }
                    }
                }

                if (targetIndex < 0 && Items.Count > 0)
                {
                    targetIndex = 0;
                }

                SelectedIndex = targetIndex;
            }
            finally
            {
                EndUpdate();
                Invalidate();
            }
        }

        private static Rectangle GetMenuButtonRect(Rectangle itemBounds)
        {
            const int btnW = 26;
            const int btnH = 30;
            return new Rectangle(
                itemBounds.Right - btnW - 8,
                itemBounds.Top + (itemBounds.Height - btnH) / 2,
                btnW,
                btnH);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count)
            {
                using (var bg = new SolidBrush(SidebarCanvasBack))
                    e.Graphics.FillRectangle(bg, e.Bounds);
                return;
            }

            var vm = Items[e.Index] as JobViewModel;
            if (vm == null) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool isHovered = e.Index == _hoveredIndex;
            bool isMenuHovered = e.Index == _hoveredMenuIndex;
            bool isRunning = IsJobRunning != null && vm.Job != null && IsJobRunning(vm.Job.Id);

            // Background
            Color backColor = isSelected
                ? Color.White
                : (isHovered ? ItemHoverBack : SidebarCanvasBack);
            using (var bg = new SolidBrush(backColor))
            {
                g.FillRectangle(bg, e.Bounds);
            }

            // Left accent strip on selected job
            if (isSelected)
            {
                using (var accent = new SolidBrush(UiTheme.AccentBlue))
                {
                    g.FillRectangle(accent, e.Bounds.Left, e.Bounds.Top, 3, e.Bounds.Height);
                }
            }

            // Subtle bottom divider
            Color dividerColor = isSelected ? UiTheme.DividerColor : ItemDivider;
            using (var pen = new Pen(dividerColor, 1))
            {
                g.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            }

            // Status dot
            Color dotColor = ResolveStatusDotColor(vm.Job, isRunning);
            int dotX = e.Bounds.Left + 13;
            int dotY = e.Bounds.Top + 17;
            using (var dotBrush = new SolidBrush(dotColor))
            {
                g.FillEllipse(dotBrush, dotX, dotY, 8, 8);
            }

            var menuRect = GetMenuButtonRect(e.Bounds);
            int textLeft = dotX + 14;
            int textRight = menuRect.Left - 6;
            int textWidth = Math.Max(40, textRight - textLeft);

            // Line 1: Bold Job Name
            Color titleColor = isSelected ? Color.FromArgb(17, 24, 39) : Color.FromArgb(248, 250, 252);
            if (vm.Job != null && !vm.Job.Enabled)
            {
                titleColor = isSelected ? Color.FromArgb(107, 114, 128) : Color.FromArgb(168, 179, 193);
            }
            var titleRect = new Rectangle(textLeft, e.Bounds.Top + 10, textWidth, 21);
            TextRenderer.DrawText(
                g,
                vm.Name,
                _titleFont,
                titleRect,
                titleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Line 2: Schedule / Status / Size subtitle
            string subtitle = BuildSubtitle(vm, isRunning);
            Color subColor = isRunning
                ? (isSelected ? UiTheme.AccentBlue : Color.FromArgb(125, 211, 252))
                : (isSelected ? Color.FromArgb(100, 116, 139) : Color.FromArgb(196, 207, 219));
            var subRect = new Rectangle(textLeft, e.Bounds.Top + 32, textWidth, 18);
            TextRenderer.DrawText(
                g,
                subtitle,
                _subFont,
                subRect,
                subColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // Right '...' vertical action button (always visible on selected or hovered item)
            if (isSelected || isHovered)
            {
                if (isSelected || isMenuHovered)
                {
                    Color btnBg = isSelected
                        ? (isMenuHovered ? Color.FromArgb(226, 232, 240) : Color.FromArgb(241, 245, 249))
                        : Color.FromArgb(86, 102, 119);
                    Color btnBorder = isSelected
                        ? (isMenuHovered ? Color.FromArgb(148, 163, 184) : Color.FromArgb(203, 213, 225))
                        : Color.FromArgb(110, 128, 147);
                    using (var fill = new SolidBrush(btnBg))
                    using (var border = new Pen(btnBorder, 1))
                    {
                        g.FillRectangle(fill, menuRect);
                        g.DrawRectangle(border, menuRect.X, menuRect.Y, menuRect.Width - 1, menuRect.Height - 1);
                    }
                }

                Color dotsColor = isSelected ? Color.FromArgb(30, 41, 59) : Color.White;
                float cx = menuRect.X + menuRect.Width / 2f;
                float cy = menuRect.Y + menuRect.Height / 2f;
                using (var dotBrush = new SolidBrush(dotsColor))
                {
                    g.FillEllipse(dotBrush, cx - 1.5f, cy - 6.5f, 3f, 3f);
                    g.FillEllipse(dotBrush, cx - 1.5f, cy - 1.5f, 3f, 3f);
                    g.FillEllipse(dotBrush, cx - 1.5f, cy + 3.5f, 3f, 3f);
                }
            }
        }

        private static Color ResolveStatusDotColor(BackupJob job, bool isRunning)
        {
            if (isRunning) return UiTheme.AccentBlue;
            if (job == null || !job.Enabled) return Color.FromArgb(148, 163, 184);
            switch (job.LastStatus)
            {
                case JobExecutionStatus.Success: return Color.FromArgb(34, 197, 94);
                case JobExecutionStatus.Warning: return Color.FromArgb(245, 158, 11);
                case JobExecutionStatus.Failed: return Color.FromArgb(239, 68, 68);
                default: return Color.FromArgb(148, 163, 184);
            }
        }

        private static string BuildSubtitle(JobViewModel vm, bool isRunning)
        {
            if (isRunning)
            {
                return Strings.IsVi ? "Đang chạy sao lưu..." : "Running backup...";
            }

            var job = vm.Job;
            string schedulePart;
            if (job != null && job.NextRunUtc.HasValue)
            {
                var local = job.NextRunUtc.Value.ToLocalTime();
                schedulePart = Strings.IsVi
                    ? $"Lịch: {local:dd/MM HH:mm}"
                    : $"Next: {local:MMM dd HH:mm}";
            }
            else
            {
                schedulePart = Strings.IsVi ? "Chạy thủ công" : "Manual";
            }

            string size = vm.SizeDisplay;
            if (!string.IsNullOrEmpty(size) && size != "-")
            {
                return $"{schedulePart} · {size}";
            }
            return schedulePart;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = IndexFromPoint(e.Location);
            int menuIdx = -1;
            if (idx >= 0 && idx < Items.Count)
            {
                var rect = GetItemRectangle(idx);
                if (GetMenuButtonRect(rect).Contains(e.Location))
                {
                    menuIdx = idx;
                }
            }

            if (idx != _hoveredIndex || menuIdx != _hoveredMenuIndex)
            {
                int oldHover = _hoveredIndex;
                _hoveredIndex = idx;
                _hoveredMenuIndex = menuIdx;
                Cursor = menuIdx >= 0 ? Cursors.Hand : Cursors.Default;

                if (oldHover >= 0 && oldHover < Items.Count) Invalidate(GetItemRectangle(oldHover));
                if (idx >= 0 && idx < Items.Count) Invalidate(GetItemRectangle(idx));
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            int oldHover = _hoveredIndex;
            _hoveredIndex = -1;
            _hoveredMenuIndex = -1;
            Cursor = Cursors.Default;
            if (oldHover >= 0 && oldHover < Items.Count) Invalidate(GetItemRectangle(oldHover));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int idx = IndexFromPoint(e.Location);
            if (idx < 0 || idx >= Items.Count) return;

            if (SelectedIndex != idx)
            {
                SelectedIndex = idx;
            }

            var vm = Items[idx] as JobViewModel;
            if (vm == null) return;

            if (e.Button == MouseButtons.Right)
            {
                JobMenuRequested?.Invoke(vm, PointToScreen(e.Location));
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                var itemRect = GetItemRectangle(idx);
                var menuRect = GetMenuButtonRect(itemRect);
                if (menuRect.Contains(e.Location))
                {
                    var anchor = PointToScreen(new Point(menuRect.Left, menuRect.Bottom + 2));
                    JobMenuRequested?.Invoke(vm, anchor);
                }
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            int idx = IndexFromPoint(e.Location);
            if (idx < 0 || idx >= Items.Count) return;

            var itemRect = GetItemRectangle(idx);
            if (GetMenuButtonRect(itemRect).Contains(e.Location)) return;

            if (Items[idx] is JobViewModel vm)
            {
                JobDoubleClicked?.Invoke(vm);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont?.Dispose();
                _subFont?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

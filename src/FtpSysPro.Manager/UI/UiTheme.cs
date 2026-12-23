using System.Drawing;
using System.Windows.Forms;

namespace FtpSysPro.Manager.UI
{
    /// <summary>
    /// Shared modern enterprise visual styling helpers for configuration dialogs
    /// (clean light canvas, crisp white cards, hairline dividers, aligned flat controls).
    /// </summary>
    internal static class UiTheme
    {
        public static readonly Color CanvasBack = Color.FromArgb(246, 247, 249);
        public static readonly Color HeaderBack = Color.White;
        public static readonly Color CardBack = Color.White;
        public static readonly Color CardBorder = Color.FromArgb(218, 223, 231);
        public static readonly Color DividerColor = Color.FromArgb(228, 232, 239);

        public static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
        public static readonly Color TextLabel = Color.FromArgb(55, 65, 81);
        public static readonly Color TextMuted = Color.FromArgb(107, 114, 128);

        public static readonly Color AccentBlue = Color.FromArgb(0, 120, 212);
        public static readonly Color AccentBlueHover = Color.FromArgb(16, 110, 190);
        public static readonly Color AccentBlueSoft = Color.FromArgb(238, 246, 253);
        public static readonly Color AccentBlueBorder = Color.FromArgb(0, 120, 212);

        public static readonly Color SuccessGreen = Color.FromArgb(22, 130, 58);
        public static readonly Color SuccessSoft = Color.FromArgb(236, 250, 240);
        public static readonly Color SuccessBorder = Color.FromArgb(167, 224, 185);

        public static readonly Color ButtonBorder = Color.FromArgb(196, 203, 213);
        public static readonly Color ButtonHover = Color.FromArgb(241, 245, 249);

        public static Panel CreateCard(int x, int y, int width, int height)
        {
            var panel = new Panel
            {
                Location = new Point(x, y),
                Size = new Size(width, height),
                BackColor = CardBack
            };
            panel.Paint += (s, e) =>
            {
                using (var pen = new Pen(CardBorder, 1))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
                }
            };
            return panel;
        }

        public static Panel CreateDivider(int x, int y, int width)
        {
            return new Panel
            {
                Location = new Point(x, y),
                Size = new Size(width, 1),
                BackColor = DividerColor
            };
        }

        public static Label CreateFieldLabel(string text, int x, int y, Font font, int width = 0)
        {
            var lbl = new Label
            {
                Text = text,
                Location = new Point(x, y),
                ForeColor = TextLabel,
                Font = font,
                AutoSize = width <= 0
            };
            if (width > 0)
            {
                lbl.Size = new Size(width, 22);
                lbl.TextAlign = ContentAlignment.MiddleLeft;
            }
            return lbl;
        }

        public static Label CreateSectionTitle(string text, int x, int y, Font boldFont)
        {
            return new Label
            {
                Text = text,
                Location = new Point(x, y),
                AutoSize = true,
                Font = boldFont,
                ForeColor = TextPrimary
            };
        }

        public static void StyleSecondaryButton(Button btn, Font font)
        {
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = Color.White;
            btn.ForeColor = TextPrimary;
            btn.Font = font;
            btn.Cursor = Cursors.Hand;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = ButtonBorder;
            btn.FlatAppearance.MouseOverBackColor = ButtonHover;
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(229, 234, 241);
        }

        public static void StyleAccentOutlineButton(Button btn, Font font)
        {
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = AccentBlueSoft;
            btn.ForeColor = Color.FromArgb(0, 90, 165);
            btn.Font = font;
            btn.Cursor = Cursors.Hand;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = AccentBlueBorder;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(224, 239, 252);
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(207, 230, 250);
        }

        public static void StylePrimaryButton(Button btn, Font boldFont)
        {
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = AccentBlue;
            btn.ForeColor = Color.White;
            btn.Font = boldFont;
            btn.Cursor = Cursors.Hand;
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = AccentBlueHover;
            btn.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 90, 158);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace FtpSysPro.Manager.UI
{
    /// <summary>
    /// Crisp, anti-aliased 16x16 GDI+ vector icon bundle for MainForm toolbar,
    /// job action menu, service property rows, and tab headers.
    /// Owns and disposes all generated bitmaps.
    /// </summary>
    internal sealed class UiIcons : IDisposable
    {
        private readonly List<Bitmap> _owned = new List<Bitmap>();

        private static readonly Color Slate = Color.FromArgb(71, 85, 105);
        private static readonly Color SlateDark = Color.FromArgb(51, 65, 85);
        private static readonly Color Blue = Color.FromArgb(0, 120, 212);
        private static readonly Color Green = Color.FromArgb(22, 148, 66);
        private static readonly Color Red = Color.FromArgb(212, 46, 46);
        private static readonly Color Amber = Color.FromArgb(217, 119, 6);

        public Bitmap PlusWhite { get; }
        public Bitmap Play { get; }
        public Bitmap Stop { get; }
        public Bitmap Edit { get; }
        public Bitmap PencilBlue { get; }
        public Bitmap Clone { get; }
        public Bitmap Delete { get; }
        public Bitmap Restore { get; }
        public Bitmap Logs { get; }
        public Bitmap Settings { get; }
        public Bitmap Refresh { get; }
        public Bitmap History { get; }
        public Bitmap Properties { get; }

        // Service / property row icons
        public Bitmap Server { get; }
        public Bitmap TagId { get; }
        public Bitmap Database { get; }
        public Bitmap Folder { get; }
        public Bitmap HardDrive { get; }
        public Bitmap Cloud { get; }
        public Bitmap Shield { get; }
        public Bitmap Archive { get; }
        public Bitmap Lock { get; }
        public Bitmap Calendar { get; }
        public Bitmap Retention { get; }
        public Bitmap Mail { get; }
        public Bitmap CheckCircle { get; }
        public Bitmap WarningCircle { get; }
        public Bitmap ErrorCircle { get; }

        public UiIcons()
        {
            PlusWhite = CreateIcon(18, g => DrawPlus(g, Color.White, 18));
            Play = CreateIcon(16, g => DrawPlay(g, Green));
            Stop = CreateIcon(16, g => DrawStop(g, Red));
            Edit = CreateIcon(16, g => DrawEditDoc(g, SlateDark));
            PencilBlue = CreateIcon(16, g => DrawPencil(g, Blue));
            Clone = CreateIcon(16, g => DrawClone(g, Slate));
            Delete = CreateIcon(16, g => DrawTrash(g, Red));
            Restore = CreateIcon(16, g => DrawRestore(g, Blue));
            Logs = CreateIcon(16, g => DrawDocument(g, Slate));
            Settings = CreateIcon(16, g => DrawGear(g, Slate));
            Refresh = CreateIcon(16, g => DrawRefresh(g, Slate));
            History = CreateIcon(16, g => DrawClock(g, Slate));
            Properties = CreateIcon(16, g => DrawProperties(g, Slate));

            Server = CreateIcon(16, g => DrawServer(g, SlateDark));
            TagId = CreateIcon(16, g => DrawTagId(g, Slate));
            Database = CreateIcon(16, g => DrawDatabase(g, SlateDark));
            Folder = CreateIcon(16, g => DrawFolder(g, Slate));
            HardDrive = CreateIcon(16, g => DrawHardDrive(g, Slate));
            Cloud = CreateIcon(16, g => DrawCloud(g, Blue));
            Shield = CreateIcon(16, g => DrawShield(g, Slate));
            Archive = CreateIcon(16, g => DrawArchive(g, Slate));
            Lock = CreateIcon(16, g => DrawLock(g, Slate));
            Calendar = CreateIcon(16, g => DrawCalendar(g, SlateDark));
            Retention = CreateIcon(16, g => DrawRetention(g, Slate));
            Mail = CreateIcon(16, g => DrawMail(g, Slate));
            CheckCircle = CreateIcon(16, g => DrawCheckCircle(g, Green));
            WarningCircle = CreateIcon(16, g => DrawWarningCircle(g, Amber));
            ErrorCircle = CreateIcon(16, g => DrawErrorCircle(g, Red));
        }

        private Bitmap CreateIcon(int size, Action<Graphics> draw)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                draw(g);
            }
            _owned.Add(bmp);
            return bmp;
        }

        private static void DrawPlus(Graphics g, Color color, int size)
        {
            float c = size / 2f;
            float arm = size * 0.30f;
            using (var pen = new Pen(color, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, c - arm, c, c + arm, c);
                g.DrawLine(pen, c, c - arm, c, c + arm);
            }
        }

        private static void DrawPlay(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            {
                g.FillPolygon(brush, new[]
                {
                    new PointF(4f, 2.5f),
                    new PointF(13.5f, 8f),
                    new PointF(4f, 13.5f)
                });
            }
        }

        private static void DrawStop(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            using (var path = CreateRoundedRect(new RectangleF(3.5f, 3.5f, 9f, 9f), 1.8f))
            {
                g.FillPath(brush, path);
            }
        }

        private static void DrawEditDoc(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.4f))
            {
                g.DrawRectangle(pen, 2.5f, 2.5f, 9f, 11f);
                g.DrawLine(pen, 4.5f, 5.5f, 8.5f, 5.5f);
                g.DrawLine(pen, 4.5f, 8.2f, 7.5f, 8.2f);
            }
            using (var pen = new Pen(Blue, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, 8.2f, 11.8f, 13.8f, 6.2f);
            }
        }

        private static void DrawPencil(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            {
                var body = new[]
                {
                    new PointF(11.3f, 2.0f),
                    new PointF(14.0f, 4.7f),
                    new PointF(6.2f, 12.5f),
                    new PointF(3.5f, 9.8f)
                };
                g.FillPolygon(brush, body);
                var tip = new[]
                {
                    new PointF(3.2f, 10.2f),
                    new PointF(5.8f, 12.8f),
                    new PointF(2.0f, 14.0f)
                };
                g.FillPolygon(brush, tip);
            }
        }

        private static void DrawClone(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.4f))
            {
                g.DrawRectangle(pen, 5.5f, 2.5f, 8f, 9f);
                using (var brush = new SolidBrush(Color.White))
                    g.FillRectangle(brush, 2.5f, 5.5f, 8f, 8f);
                g.DrawRectangle(pen, 2.5f, 5.5f, 8f, 8f);
            }
        }

        private static void DrawTrash(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(pen, 2.5f, 4.2f, 13.5f, 4.2f);
                g.DrawLine(pen, 6f, 2.3f, 10f, 2.3f);
                g.DrawRectangle(pen, 4f, 4.5f, 8f, 9.2f);
                g.DrawLine(pen, 6.5f, 7f, 6.5f, 11.5f);
                g.DrawLine(pen, 9.5f, 7f, 9.5f, 11.5f);
            }
        }

        private static void DrawRestore(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(pen, 3f, 3f, 10.5f, 10.5f, -155, 290);
                // Arrowhead pointing counter-clockwise at top-left
                g.DrawLine(pen, 2.5f, 6.5f, 3.2f, 3.0f);
                g.DrawLine(pen, 2.5f, 6.5f, 6.0f, 6.2f);
                // Clock hands inside
                g.DrawLine(pen, 8.2f, 5.8f, 8.2f, 8.5f);
                g.DrawLine(pen, 8.2f, 8.5f, 10.2f, 9.6f);
            }
        }

        private static void DrawDocument(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.4f))
            {
                g.DrawRectangle(pen, 3f, 2f, 10f, 12f);
                g.DrawLine(pen, 5.2f, 5.2f, 10.8f, 5.2f);
                g.DrawLine(pen, 5.2f, 8f, 10.8f, 8f);
                g.DrawLine(pen, 5.2f, 10.8f, 9f, 10.8f);
            }
        }

        private static void DrawGear(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.6f))
            {
                g.DrawEllipse(pen, 5.2f, 5.2f, 5.6f, 5.6f);
            }
            using (var pen = new Pen(color, 2.0f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    float x1 = 8f + (float)(Math.Cos(a) * 4.4);
                    float y1 = 8f + (float)(Math.Sin(a) * 4.4);
                    float x2 = 8f + (float)(Math.Cos(a) * 6.3);
                    float y2 = 8f + (float)(Math.Sin(a) * 6.3);
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
            }
        }

        private static void DrawRefresh(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(pen, 2.8f, 2.8f, 10.4f, 10.4f, -45, 290);
                g.DrawLine(pen, 12.6f, 2.8f, 12.6f, 6.2f);
                g.DrawLine(pen, 9.4f, 6.2f, 12.6f, 6.2f);
            }
        }

        private static void DrawClock(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, 2.3f, 2.3f, 11.4f, 11.4f);
                g.DrawLine(pen, 8f, 4.8f, 8f, 8.2f);
                g.DrawLine(pen, 8f, 8.2f, 10.5f, 9.7f);
            }
        }

        private static void DrawProperties(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                for (int i = 0; i < 3; i++)
                {
                    float y = 4f + i * 4f;
                    g.FillEllipse(brush, 2.3f, y - 1.1f, 2.2f, 2.2f);
                    g.DrawLine(pen, 6.2f, y, 13.5f, y);
                }
            }
        }

        private static void DrawServer(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            using (var dotBrush = new SolidBrush(Color.White))
            {
                for (int i = 0; i < 3; i++)
                {
                    float y = 2f + i * 4.3f;
                    using (var path = CreateRoundedRect(new RectangleF(2.2f, y, 11.6f, 3.3f), 0.9f))
                        g.FillPath(brush, path);
                    g.FillEllipse(dotBrush, 3.6f, y + 1.0f, 1.4f, 1.4f);
                }
            }
        }

        private static void DrawTagId(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round })
            {
                g.DrawLine(pen, 5.8f, 2.5f, 4.6f, 13.5f);
                g.DrawLine(pen, 11.2f, 2.5f, 10.0f, 13.5f);
                g.DrawLine(pen, 2.8f, 6.0f, 13.2f, 6.0f);
                g.DrawLine(pen, 2.4f, 10.0f, 12.8f, 10.0f);
            }
        }

        private static void DrawDatabase(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            using (var sep = new Pen(Color.White, 1.1f))
            {
                g.FillEllipse(brush, 3f, 2f, 10f, 3.6f);
                g.FillRectangle(brush, 3f, 3.8f, 10f, 8.6f);
                g.FillEllipse(brush, 3f, 10.4f, 10f, 3.6f);
                g.DrawArc(sep, 3f, 3.6f, 10f, 2.8f, 0, 180);
                g.DrawArc(sep, 3f, 7.2f, 10f, 2.8f, 0, 180);
            }
        }

        private static void DrawFolder(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            {
                var path = new GraphicsPath();
                path.AddPolygon(new[]
                {
                    new PointF(2f, 4.2f),
                    new PointF(2f, 12.8f),
                    new PointF(14f, 12.8f),
                    new PointF(14f, 5.5f),
                    new PointF(7.8f, 5.5f),
                    new PointF(6.5f, 3.5f),
                    new PointF(2.5f, 3.5f)
                });
                g.FillPath(brush, path);
                path.Dispose();
            }
        }

        private static void DrawHardDrive(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f))
            using (var brush = new SolidBrush(color))
            {
                using (var path = CreateRoundedRect(new RectangleF(2.2f, 3.2f, 11.6f, 9.6f), 1.6f))
                    g.DrawPath(pen, path);
                g.DrawLine(pen, 2.4f, 9.4f, 13.6f, 9.4f);
                g.FillEllipse(brush, 10.6f, 10.5f, 1.6f, 1.6f);
            }
        }

        private static void DrawCloud(Graphics g, Color color)
        {
            using (var brush = new SolidBrush(color))
            {
                g.FillEllipse(brush, 2.0f, 7.2f, 5.2f, 5.2f);
                g.FillEllipse(brush, 4.4f, 4.0f, 6.4f, 6.4f);
                g.FillEllipse(brush, 8.8f, 6.8f, 5.2f, 5.6f);
                g.FillRectangle(brush, 4.4f, 8.6f, 7.2f, 3.8f);
            }
        }

        private static void DrawShield(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { LineJoin = LineJoin.Round })
            {
                g.DrawPolygon(pen, new[]
                {
                    new PointF(8f, 2f),
                    new PointF(13.2f, 4f),
                    new PointF(12.6f, 9.2f),
                    new PointF(8f, 13.8f),
                    new PointF(3.4f, 9.2f),
                    new PointF(2.8f, 4f)
                });
                g.DrawLine(pen, 6.0f, 8.0f, 7.5f, 9.6f);
                g.DrawLine(pen, 7.5f, 9.6f, 10.5f, 6.2f);
            }
        }

        private static void DrawArchive(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f))
            {
                g.DrawRectangle(pen, 2.4f, 2.8f, 11.2f, 3.0f);
                g.DrawRectangle(pen, 3.4f, 5.8f, 9.2f, 7.6f);
                g.DrawLine(pen, 6.4f, 8.6f, 9.6f, 8.6f);
            }
        }

        private static void DrawLock(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f))
            using (var brush = new SolidBrush(color))
            {
                g.DrawArc(pen, 5.2f, 2.4f, 5.6f, 6.0f, 180, 180);
                g.DrawLine(pen, 5.2f, 5.4f, 5.2f, 7.2f);
                g.DrawLine(pen, 10.8f, 5.4f, 10.8f, 7.2f);
                using (var path = CreateRoundedRect(new RectangleF(3.4f, 7.0f, 9.2f, 6.8f), 1.4f))
                    g.FillPath(brush, path);
            }
        }

        private static void DrawCalendar(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                using (var path = CreateRoundedRect(new RectangleF(2.4f, 3.6f, 11.2f, 10.2f), 1.5f))
                    g.DrawPath(pen, path);
                g.DrawLine(pen, 2.6f, 6.8f, 13.4f, 6.8f);
                g.DrawLine(pen, 5.4f, 2.0f, 5.4f, 4.4f);
                g.DrawLine(pen, 10.6f, 2.0f, 10.6f, 4.4f);
                g.FillRectangle(brush, 5.0f, 8.8f, 2.0f, 2.0f);
                g.FillRectangle(brush, 9.0f, 8.8f, 2.0f, 2.0f);
            }
        }

        private static void DrawRetention(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(pen, 2.6f, 2.6f, 10.8f, 10.8f, -30, 150);
                g.DrawArc(pen, 2.6f, 2.6f, 10.8f, 10.8f, 150, 150);
                g.DrawLine(pen, 12.8f, 4.2f, 10.4f, 4.6f);
                g.DrawLine(pen, 3.2f, 11.8f, 5.6f, 11.4f);
            }
        }

        private static void DrawMail(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.5f) { LineJoin = LineJoin.Round })
            {
                g.DrawRectangle(pen, 2.2f, 3.6f, 11.6f, 8.8f);
                g.DrawLines(pen, new[]
                {
                    new PointF(2.4f, 4.0f),
                    new PointF(8.0f, 8.6f),
                    new PointF(13.6f, 4.0f)
                });
            }
        }

        private static void DrawCheckCircle(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, 2.2f, 2.2f, 11.6f, 11.6f);
                g.DrawLines(pen, new[]
                {
                    new PointF(5.2f, 8.2f),
                    new PointF(7.2f, 10.2f),
                    new PointF(11.0f, 6.0f)
                });
            }
        }

        private static void DrawWarningCircle(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                g.DrawEllipse(pen, 2.2f, 2.2f, 11.6f, 11.6f);
                g.DrawLine(pen, 8.0f, 5.0f, 8.0f, 8.6f);
                g.FillEllipse(brush, 7.1f, 10.2f, 1.8f, 1.8f);
            }
        }

        private static void DrawErrorCircle(Graphics g, Color color)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round })
            {
                g.DrawEllipse(pen, 2.2f, 2.2f, 11.6f, 11.6f);
                g.DrawLine(pen, 5.6f, 5.6f, 10.4f, 10.4f);
                g.DrawLine(pen, 10.4f, 5.6f, 5.6f, 10.4f);
            }
        }

        private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void Dispose()
        {
            foreach (var bmp in _owned)
            {
                try { bmp?.Dispose(); } catch { }
            }
            _owned.Clear();
        }
    }
}

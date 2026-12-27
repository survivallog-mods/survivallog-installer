using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SurvivalLog.WorkshopTool.App
{
    internal sealed class StartupOverlay : Control
    {
        private static readonly Color BgColor = Color.FromArgb(0x15, 0x18, 0x22);
        private static readonly Color TrackColor = Color.FromArgb(0x28, 0x30, 0x44);
        private static readonly Color AccentColor = Color.FromArgb(0xC0, 0x84, 0xFC);
        private static readonly Color TitleColor = Color.FromArgb(0xEC, 0xEA, 0xE4);
        private static readonly Color SubColor = Color.FromArgb(0x9A, 0xA3, 0xB8);

        private readonly Timer _timer;
        private readonly Bitmap _logo;
        private float _angle;
        private string _statusText = "正在启动界面组件…";

        public StartupOverlay()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);

            Dock = DockStyle.Fill;
            BackColor = BgColor;
            _logo = LoadEmbeddedLogo();

            _timer = new Timer { Interval = 33 };
            _timer.Tick += (_, __) =>
            {
                _angle = (_angle + 10f) % 360f;
                Invalidate();
            };
            _timer.Start();
        }

        public void SetStatus(string text)
        {
            if (IsDisposed || string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            _statusText = text;
            Invalidate();
        }

        public void StopAndHide()
        {
            _timer.Stop();
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BgColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var scale = GetEffectiveScale(g);
            var cx = ClientSize.Width / 2f;
            var cy = ClientSize.Height / 2f - 28f * scale;

            var ringRadius = 56f * scale;
            var stroke = 3.5f * scale;
            var ringRect = new RectangleF(cx - ringRadius, cy - ringRadius, ringRadius * 2f, ringRadius * 2f);

            using (var trackPen = new Pen(TrackColor, stroke))
            {
                g.DrawEllipse(trackPen, ringRect);
            }

            using (var arcPen = new Pen(AccentColor, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawArc(arcPen, ringRect, _angle, 110f);
            }

            if (_logo != null)
            {
                var logoSize = 72f * scale;
                g.DrawImage(_logo, cx - logoSize / 2f, cy - logoSize / 2f, logoSize, logoSize);
            }

            var titleTop = cy + ringRadius + 24f * scale;
            using (var titleFont = new Font("Microsoft YaHei UI", 19f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subFont = new Font("Microsoft YaHei UI", 13.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var titleBrush = new SolidBrush(TitleColor))
            using (var subBrush = new SolidBrush(SubColor))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near })
            {
                var titleRect = new RectangleF(24f * scale, titleTop, ClientSize.Width - 48f * scale, 34f * scale);
                g.DrawString("生存日志 · 创意工坊 MOD 同步助手", titleFont, titleBrush, titleRect, fmt);

                var subRect = new RectangleF(24f * scale, titleTop + 34f * scale, ClientSize.Width - 48f * scale, 26f * scale);
                g.DrawString(_statusText, subFont, subBrush, subRect, fmt);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Stop();
                _timer.Dispose();
                _logo?.Dispose();
            }

            base.Dispose(disposing);
        }

        private static Bitmap LoadEmbeddedLogo()
        {
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("web/app-icon.png"))
                {
                    if (stream == null)
                    {
                        return null;
                    }

                    using (var raw = Image.FromStream(stream))
                    {
                        return new Bitmap(raw);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private float GetEffectiveScale(Graphics g)
        {
            try
            {
                if (IsHandleCreated)
                {
                    var dpi = GetDpiForWindow(Handle);
                    if (dpi >= 96)
                    {
                        return dpi / 96f;
                    }
                }
            }
            catch
            {
            }

            return Math.Max(1.0f, Math.Max(DeviceDpi, g.DpiX) / 96f);
        }

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
    }
}

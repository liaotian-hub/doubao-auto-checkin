using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DailyCheckIn
{
    public static class ModernTheme
    {
        public static readonly Color WindowBg = Color.FromArgb(244, 246, 250);
        public static readonly Color CardBg = Color.White;
        public static readonly Color CardBorder = Color.FromArgb(228, 234, 243);
        public static readonly Color SubtleBg = Color.FromArgb(248, 250, 252);
        public static readonly Color Divider = Color.FromArgb(238, 242, 247);

        public static readonly Color Primary = Color.FromArgb(37, 99, 235);
        public static readonly Color PrimaryHover = Color.FromArgb(29, 78, 216);
        public static readonly Color PrimaryPress = Color.FromArgb(30, 64, 175);
        public static readonly Color PrimarySoft = Color.FromArgb(239, 246, 255);

        public static readonly Color Success = Color.FromArgb(22, 163, 74);
        public static readonly Color SuccessSoft = Color.FromArgb(220, 252, 231);

        public static readonly Color Warning = Color.FromArgb(217, 119, 6);
        public static readonly Color WarningSoft = Color.FromArgb(254, 243, 199);

        public static readonly Color Danger = Color.FromArgb(220, 38, 38);
        public static readonly Color DangerHover = Color.FromArgb(185, 28, 28);

        public static readonly Color TextPrimary = Color.FromArgb(15, 23, 42);
        public static readonly Color TextSecondary = Color.FromArgb(100, 116, 139);
        public static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

        public static readonly Color LogBg = Color.FromArgb(248, 250, 252);
        public static readonly Color LogText = Color.FromArgb(51, 65, 85);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void ApplyWin11Chrome(Form form)
        {
            try
            {
                // DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2
                int corner = 2;
                DwmSetWindowAttribute(form.Handle, 33, ref corner, sizeof(int));

                // DWMWA_CAPTION_COLOR = 35 (COLORREF is 0x00BBGGRR)
                int captionColor = (WindowBg.B << 16) | (WindowBg.G << 8) | WindowBg.R;
                DwmSetWindowAttribute(form.Handle, 35, ref captionColor, sizeof(int));

                // DWMWA_TEXT_COLOR = 36
                int textColor = (TextPrimary.B << 16) | (TextPrimary.G << 8) | TextPrimary.R;
                DwmSetWindowAttribute(form.Handle, 36, ref textColor, sizeof(int));
            }
            catch { }
        }

        public static GraphicsPath CreateRoundRect(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.StartFigure();
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class ModernCard : Panel
    {
        public int CornerRadius { get; set; }
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }

        public ModernCard()
        {
            CornerRadius = 14;
            FillColor = ModernTheme.CardBg;
            BorderColor = ModernTheme.CardBorder;
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = ModernTheme.CreateRoundRect(rect, CornerRadius))
            using (var brush = new SolidBrush(FillColor))
            using (var pen = new Pen(BorderColor, 1f))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    public enum ModernButtonVariant
    {
        Primary,
        Secondary,
        Danger,
        Ghost
    }

    public class ModernButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private ModernButtonVariant _variant = ModernButtonVariant.Secondary;
        private int _cornerRadius = 9;

        public ModernButtonVariant Variant
        {
            get { return _variant; }
            set { _variant = value; Invalidate(); }
        }

        public int CornerRadius
        {
            get { return _cornerRadius; }
            set { _cornerRadius = value; Invalidate(); }
        }

        public ModernButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            Size = new Size(108, 36);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color bg, fg, border = Color.Transparent;
            bool drawBorder = false;

            if (!Enabled)
            {
                bg = Color.FromArgb(226, 232, 240);
                fg = Color.FromArgb(148, 163, 184);
            }
            else if (_variant == ModernButtonVariant.Primary)
            {
                bg = _pressed ? ModernTheme.PrimaryPress : (_hovered ? ModernTheme.PrimaryHover : ModernTheme.Primary);
                fg = Color.White;
            }
            else if (_variant == ModernButtonVariant.Danger)
            {
                bg = _pressed ? Color.FromArgb(153, 27, 27) : (_hovered ? ModernTheme.DangerHover : ModernTheme.Danger);
                fg = Color.White;
            }
            else if (_variant == ModernButtonVariant.Ghost)
            {
                bg = _pressed ? Color.FromArgb(226, 232, 240) : (_hovered ? Color.FromArgb(241, 245, 249) : Color.Transparent);
                fg = ModernTheme.TextSecondary;
            }
            else
            {
                bg = _pressed ? Color.FromArgb(238, 242, 247) : (_hovered ? Color.FromArgb(248, 250, 252) : Color.White);
                fg = ModernTheme.TextPrimary;
                border = _hovered ? Color.FromArgb(203, 213, 225) : ModernTheme.CardBorder;
                drawBorder = true;
            }

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = ModernTheme.CreateRoundRect(rect, _cornerRadius))
            {
                if (bg != Color.Transparent)
                {
                    using (var brush = new SolidBrush(bg))
                        g.FillPath(brush, path);
                }
                if (drawBorder)
                {
                    using (var pen = new Pen(border, 1f))
                        g.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(
                g,
                Text,
                Font,
                new Rectangle(4, 0, Width - 8, Height),
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    public class ModernToggle : Control
    {
        private bool _checked;
        private bool _hovered;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked != value)
                {
                    _checked = value;
                    Invalidate();
                    var h = CheckedChanged;
                    if (h != null) h(this, EventArgs.Empty);
                }
            }
        }

        public ModernToggle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(42, 24);
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var trackRect = new RectangleF(1f, 2f, Width - 2f, Height - 4f);
            float radius = trackRect.Height / 2f;
            Color trackColor = _checked
                ? (_hovered ? ModernTheme.PrimaryHover : ModernTheme.Primary)
                : (_hovered ? Color.FromArgb(180, 192, 208) : Color.FromArgb(203, 213, 225));

            using (var path = ModernTheme.CreateRoundRect(trackRect, radius))
            using (var brush = new SolidBrush(trackColor))
            {
                g.FillPath(brush, path);
            }

            float knobSize = trackRect.Height - 4f;
            float knobX = _checked ? (trackRect.Right - knobSize - 2f) : (trackRect.Left + 2f);
            float knobY = trackRect.Top + 2f;
            using (var knobBrush = new SolidBrush(Color.White))
            {
                g.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
            }
        }
    }

    public enum HeroVisualState
    {
        Done,
        Pending,
        Running,
        Warning
    }

    public class StatusBadgeCircle : Control
    {
        private HeroVisualState _state = HeroVisualState.Pending;

        public HeroVisualState VisualState
        {
            get { return _state; }
            set { _state = value; Invalidate(); }
        }

        public StatusBadgeCircle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(48, 48);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg, fg;
            if (_state == HeroVisualState.Done)
            {
                bg = ModernTheme.SuccessSoft;
                fg = ModernTheme.Success;
            }
            else if (_state == HeroVisualState.Running)
            {
                bg = ModernTheme.PrimarySoft;
                fg = ModernTheme.Primary;
            }
            else
            {
                bg = ModernTheme.WarningSoft;
                fg = ModernTheme.Warning;
            }

            using (var br = new SolidBrush(bg))
            {
                g.FillEllipse(br, 1, 1, Width - 2, Height - 2);
            }

            using (var pen = new Pen(fg, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                float w = Width, h = Height;
                if (_state == HeroVisualState.Done)
                {
                    g.DrawLines(pen, new[]
                    {
                        new PointF(w * 0.30f, h * 0.52f),
                        new PointF(w * 0.44f, h * 0.66f),
                        new PointF(w * 0.71f, h * 0.36f)
                    });
                }
                else if (_state == HeroVisualState.Running)
                {
                    // Play / lightning-like sleek circle arc
                    g.DrawArc(pen, w * 0.28f, h * 0.28f, w * 0.44f, h * 0.44f, -60, 260);
                }
                else
                {
                    // Sleek clock hands
                    g.DrawEllipse(new Pen(fg, 2.2f), w * 0.26f, h * 0.26f, w * 0.48f, h * 0.48f);
                    g.DrawLine(new Pen(fg, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round },
                        w * 0.50f, h * 0.50f, w * 0.50f, h * 0.36f);
                    g.DrawLine(new Pen(fg, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round },
                        w * 0.50f, h * 0.50f, w * 0.61f, h * 0.55f);
                }
            }
        }
    }
}

using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    internal enum HeaderGlyphKind
    {
        Settings,
        Pin,
        Minimize,
        Close
    }

    internal sealed class HeaderIconButton : Control
    {
        private bool _isHovered;
        private bool _isActive;
        private HeaderGlyphKind _glyph = HeaderGlyphKind.Close;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public HeaderGlyphKind Glyph
        {
            get => _glyph;
            set { _glyph = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive != value)
                {
                    _isActive = value;
                    Invalidate();
                }
            }
        }

        public HeaderIconButton()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = Theme.HeaderBg;
            Cursor = Cursors.Hand;
            Size = new Size(26, 22);
            TabStop = false;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _isHovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _isHovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            if (_isHovered || (_glyph == HeaderGlyphKind.Settings && _isActive))
            {
                Color hoverBg = _glyph == HeaderGlyphKind.Close
                    ? Color.FromArgb(140, 44, 48)
                    : Theme.SurfaceHoverBg;
                using var path = Theme.CreateRoundedRect(new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f), 4f);
                using var bgBrush = new SolidBrush(hoverBg);
                g.FillPath(bgBrush, path);
            }

            Color fg = (_glyph == HeaderGlyphKind.Pin || _glyph == HeaderGlyphKind.Settings) && _isActive
                ? Theme.AccentTeal
                : _isHovered ? Color.White : Theme.TextMuted;

            float cx = Width * 0.5f;
            float cy = Height * 0.5f;
            float dpiScale = DeviceDpi / 96f;
            float scale = dpiScale * Math.Clamp(Height / (18.5f * dpiScale), 1.0f, 1.25f);

            using var pen = new Pen(fg, 1.3f * scale)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            switch (_glyph)
            {
                case HeaderGlyphKind.Settings:
                    DrawGearIcon(g, pen, cx, cy, scale);
                    break;

                case HeaderGlyphKind.Close:
                {
                    float d = 3.3f * scale;
                    g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                    g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                    break;
                }

                case HeaderGlyphKind.Minimize:
                {
                    float d = 3.8f * scale;
                    float oy = 1.5f * scale;
                    g.DrawLine(pen, cx - d, cy + oy, cx + d, cy + oy);
                    break;
                }

                case HeaderGlyphKind.Pin:
                {
                    using (var fillBrush = new SolidBrush(fg))
                    {
                        if (_isActive)
                        {
                            g.FillEllipse(fillBrush, cx - 2.8f * scale, cy - 4.5f * scale, 5.6f * scale, 4.2f * scale);
                        }
                        else
                        {
                            g.DrawEllipse(pen, cx - 2.8f * scale, cy - 4.5f * scale, 5.6f * scale, 4.2f * scale);
                        }
                    }
                    g.DrawLine(pen, cx - 3.2f * scale, cy + 0.4f * scale, cx + 3.2f * scale, cy + 0.4f * scale);
                    g.DrawLine(pen, cx, cy + 0.4f * scale, cx, cy + 4.4f * scale);
                    break;
                }
            }
        }

        private static void DrawGearIcon(Graphics g, Pen pen, float cx, float cy, float scale)
        {
            float ringR = 2.5f * scale;
            float toothStartR = 2.7f * scale;
            float toothEndR = 4.3f * scale;

            using var toothPen = new Pen(pen.Color, 1.55f * scale)
            {
                StartCap = LineCap.Flat,
                EndCap = LineCap.Round
            };

            // 8 connected cog teeth
            for (int i = 0; i < 8; i++)
            {
                float angle = i * (MathF.PI / 4f);
                float cos = MathF.Cos(angle);
                float sin = MathF.Sin(angle);
                g.DrawLine(
                    toothPen,
                    cx + cos * toothStartR,
                    cy + sin * toothStartR,
                    cx + cos * toothEndR,
                    cy + sin * toothEndR);
            }

            // Connected outer ring
            g.DrawEllipse(pen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
        }
    }
}

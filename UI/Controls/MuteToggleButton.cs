using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    internal sealed class MuteToggleButton : Control
    {
        private bool _isHovered;
        private bool _isPressed;
        private bool _isMuted;
        private readonly Font _labelFont = new("Segoe UI Semibold", 6.8f, FontStyle.Regular);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted != value)
                {
                    _isMuted = value;
                    Invalidate();
                }
            }
        }

        public MuteToggleButton()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor,
                true);

            BackColor = Theme.WindowBg;
            Cursor = Cursors.Hand;
            Size = new Size(46, 22);
            TabStop = true;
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
            _isPressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _isPressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _isPressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var bounds = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);

            Color bg;
            Color border;
            Color fg;

            if (_isMuted)
            {
                bg = _isPressed ? Color.FromArgb(95, 38, 43) : _isHovered ? Theme.MuteHoverBg : Theme.MuteBg;
                border = Theme.MuteBorder;
                fg = Theme.MuteAccent;
            }
            else
            {
                bg = _isPressed ? Theme.SurfacePressedBg : _isHovered ? Theme.SurfaceHoverBg : Theme.SurfaceBg;
                border = _isHovered ? Color.FromArgb(62, 72, 90) : Theme.BorderSubtle;
                fg = _isHovered ? Theme.TextPrimary : Theme.TextSecondary;
            }

            using (var path = Theme.CreateRoundedRect(bounds, 6f))
            using (var bgBrush = new SolidBrush(bg))
            using (var borderPen = new Pen(border, 1f))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Small status LED dot + label ("MUTE" / "MUTED")
            string label = _isMuted ? "MUTED" : "MUTE";
            using var textBrush = new SolidBrush(fg);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };

            g.DrawString(label, _labelFont, textBrush, new RectangleF(0f, 0.5f, Width, Height), sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _labelFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}


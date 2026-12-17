using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    internal enum AudioDeviceIconKind
    {
        Speaker,
        Microphone
    }

    internal sealed class DeviceActionButton : Control
    {
        private bool _isHovered;
        private bool _isPressed;
        private float _volume = 0.7f;
        private bool _isMuted;
        private AudioDeviceIconKind _iconKind = AudioDeviceIconKind.Speaker;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public AudioDeviceIconKind IconKind
        {
            get => _iconKind;
            set { _iconKind = value; Invalidate(); }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float Volume
        {
            get => _volume;
            set
            {
                float clamped = Math.Clamp(value, 0f, 1f);
                if (MathF.Abs(_volume - clamped) > 0.005f)
                {
                    _volume = clamped;
                    Invalidate();
                }
            }
        }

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

        public DeviceActionButton()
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
            Size = new Size(46, 46);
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

            var bounds = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            Color fill = _isPressed
                ? Theme.SurfacePressedBg
                : _isHovered ? Theme.SurfaceHoverBg : Theme.SurfaceBg;

            Color border = _isHovered
                ? Color.FromArgb(66, 76, 96)
                : _isMuted ? Color.FromArgb(100, 52, 56) : Theme.BorderSubtle;

            using (var path = Theme.CreateRoundedRect(bounds, 9f))
            using (var fillBrush = new SolidBrush(fill))
            using (var borderPen = new Pen(border, 1f))
            {
                g.FillPath(fillBrush, path);
                g.DrawPath(borderPen, path);
            }

            // Draw main crisp vector icon
            float iconSize = Math.Min(Width, Height) * 0.54f;
            var iconRect = new RectangleF(
                (Width - iconSize) * 0.5f,
                (Height - iconSize) * 0.5f - 1.5f,
                iconSize,
                iconSize);

            Color iconColor = _isMuted
                ? Theme.TextSecondary
                : _isHovered ? Color.White : Theme.TextPrimary;

            if (_iconKind == AudioDeviceIconKind.Speaker)
            {
                Theme.DrawSpeakerIcon(g, iconRect, iconColor, _volume, _isMuted);
            }
            else
            {
                Theme.DrawMicrophoneIcon(g, iconRect, iconColor, _isMuted);
            }

            // Subtle mini chevron in bottom-right corner hinting device menu clickability
            float cx = Width - 9.5f;
            float cy = Height - 7.5f;
            using var chevronPen = new Pen(_isHovered ? Theme.AccentTeal : Theme.TextMuted, 1.3f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawLines(chevronPen,
            [
                new PointF(cx - 2.6f, cy - 1.4f),
                new PointF(cx, cy + 1.4f),
                new PointF(cx + 2.6f, cy - 1.4f)
            ]);
        }
    }
}


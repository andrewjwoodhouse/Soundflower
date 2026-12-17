using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// Compact centered Left/Right stereo balance control with magnetic center detent,
    /// drag/click/wheel interaction, and double-click or right-click to re-center.
    /// </summary>
    internal sealed class StereoBalanceControl : Control
    {
        private float _balance; // -1 (full L) .. 0 (center) .. +1 (full R)
        private bool _isMuted;
        private bool _isHovered;
        private bool _isDragging;

        private readonly Font _labelFont = new("Segoe UI Semibold", 7.2f, FontStyle.Regular);
        private readonly SolidBrush _trackBrush = new(Theme.RecessedBg);
        private readonly Pen _trackBorderPen = new(Theme.BorderSubtle, 1f);
        private readonly SolidBrush _labelBrush = new(Theme.TextSecondary);
        private readonly SolidBrush _labelActiveBrush = new(Theme.AccentTeal);
        private readonly SolidBrush _labelMutedBrush = new(Theme.TextMuted);
        private readonly Pen _centerTickPen = new(Color.FromArgb(165, 175, 190, 210), 1.2f);

        public event EventHandler<float>? BalanceChangedByUser;

        public bool IsDragging => _isDragging;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float Balance
        {
            get => _balance;
            set
            {
                float clamped = Math.Clamp(value, -1f, 1f);
                if (MathF.Abs(clamped) < 0.015f) clamped = 0f;
                if (MathF.Abs(_balance - clamped) > 0.002f)
                {
                    _balance = clamped;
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

        public StereoBalanceControl()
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
            Size = new Size(94, 24);
        }

        private RectangleF GetTrackRect()
        {
            float scale = DeviceDpi / 96f;
            float sidePad = 17f * scale;
            float trackH = 8.0f * scale;
            float trackW = Math.Max(22f, Width - (sidePad * 2f));
            float y = (Height - trackH) * 0.5f;
            return new RectangleF(sidePad, y, trackW, trackH);
        }

        private void UpdateBalanceFromX(int mouseX)
        {
            RectangleF track = GetTrackRect();
            float norm = Math.Clamp((mouseX - track.X) / track.Width, 0f, 1f);
            float bal = (norm * 2f) - 1f;
            // Subtle magnetic detent at center so returning to 0 is effortless
            if (MathF.Abs(bal) < 0.08f) bal = 0f;
            _balance = bal;
            Invalidate();
            BalanceChangedByUser?.Invoke(this, bal);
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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                _balance = 0f;
                Invalidate();
                BalanceChangedByUser?.Invoke(this, 0f);
            }
            else if (e.Button == MouseButtons.Left)
            {
                _isDragging = true;
                Capture = true;
                UpdateBalanceFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _balance = 0f;
                Invalidate();
                BalanceChangedByUser?.Invoke(this, 0f);
            }
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_isDragging)
            {
                UpdateBalanceFromX(e.X);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            float step = e.Delta > 0 ? 0.05f : -0.05f;
            float next = Math.Clamp(_balance + step, -1f, 1f);
            if (MathF.Abs(next) < 0.03f) next = 0f;
            _balance = next;
            Invalidate();
            BalanceChangedByUser?.Invoke(this, next);
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            float scale = DeviceDpi / 96f;
            RectangleF track = GetTrackRect();
            float radius = track.Height * 0.5f;
            float centerX = track.X + (track.Width * 0.5f);

            // Recessed track
            using (var path = Theme.CreateRoundedRect(track, radius))
            {
                g.FillPath(_trackBrush, path);
                g.DrawPath(_trackBorderPen, path);
            }

            // Center detent tick
            g.DrawLine(_centerTickPen, centerX, track.Y - (2f * scale), centerX, track.Bottom + (2f * scale));

            // Directional balance fill from center toward L or R
            float thumbX = centerX + (_balance * (track.Width * 0.5f));
            if (MathF.Abs(_balance) > 0.01f)
            {
                float fillX = MathF.Min(centerX, thumbX);
                float fillW = MathF.Max(2f, MathF.Abs(thumbX - centerX));
                var fillRect = new RectangleF(fillX, track.Y, fillW, track.Height);
                Color fillCol = _isMuted || !Enabled
                    ? Theme.AccentMutedTrack
                    : (_isHovered || _isDragging ? Color.FromArgb(98, 214, 210) : Theme.AccentTeal);
                using var fillBrush = new SolidBrush(fillCol);
                using var fillPath = Theme.CreateRoundedRect(fillRect, radius);
                g.FillPath(fillBrush, fillPath);
            }

            // Generous, easy-to-grab thumb knob with hover glow halo
            float thumbR = ((_isHovered || _isDragging) ? 7.5f : 6.4f) * scale;
            float thumbY = track.Y + (track.Height * 0.5f);
            if ((_isDragging || _isHovered) && Enabled)
            {
                Color haloCol = _isMuted
                    ? Color.FromArgb(45, Theme.TextSecondary)
                    : Color.FromArgb(60, Theme.AccentTeal);
                float haloPad = 2.6f * scale;
                using var haloBrush = new SolidBrush(haloCol);
                g.FillEllipse(haloBrush, thumbX - thumbR - haloPad, thumbY - thumbR - haloPad, (thumbR + haloPad) * 2f, (thumbR + haloPad) * 2f);
            }

            Color thumbCol = _isMuted || !Enabled
                ? Theme.TextMuted
                : (_isDragging || _isHovered ? Color.White : (MathF.Abs(_balance) < 0.01f ? Color.FromArgb(232, 240, 248) : Color.FromArgb(118, 224, 220)));
            using (var thumbBrush = new SolidBrush(thumbCol))
            {
                g.FillEllipse(thumbBrush, thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);
            }
            using (var ringPen = new Pen(Color.FromArgb(24, 28, 36), 1.2f * scale))
            {
                g.DrawEllipse(ringPen, thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);
            }

            // L / R end labels (highlight active channel side when panned)
            bool active = !_isMuted && Enabled;
            var leftBrush = !active ? _labelMutedBrush : (_balance < -0.02f ? _labelActiveBrush : _labelBrush);
            var rightBrush = !active ? _labelMutedBrush : (_balance > 0.02f ? _labelActiveBrush : _labelBrush);
            using var sfL = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float labelW = 11f * scale;
            g.DrawString("L", _labelFont, leftBrush, new RectangleF(0, 0, labelW, Height), sfL);
            g.DrawString("R", _labelFont, rightBrush, new RectangleF(Width - labelW, 0, labelW, Height), sfL);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _labelFont.Dispose();
                _trackBrush.Dispose();
                _trackBorderPen.Dispose();
                _labelBrush.Dispose();
                _labelActiveBrush.Dispose();
                _labelMutedBrush.Dispose();
                _centerTickPen.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

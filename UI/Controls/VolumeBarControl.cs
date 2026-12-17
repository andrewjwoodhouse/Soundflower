using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// Modern interactive horizontal volume bar with click, drag, mouse-wheel control,
    /// live external volume synchronization, and muted state styling.
    /// </summary>
    internal sealed class VolumeBarControl : Control
    {
        private float _volume;
        private bool _isMuted;
        private bool _isHovered;
        private bool _isDragging;
        private bool _showPercentageLabel = true;
        private bool _useInputAccent;

        private readonly Font _pctFont = new("Segoe UI Semibold", 8.2f, FontStyle.Regular);
        private readonly SolidBrush _trackBrush = new(Theme.RecessedBg);
        private readonly Pen _trackBorderPen = new(Theme.BorderSubtle, 1f);
        private readonly SolidBrush _mutedFillBrush = new(Theme.AccentMutedTrack);
        private readonly SolidBrush _pctBrush = new(Theme.TextPrimary);
        private readonly SolidBrush _pctMutedBrush = new(Theme.TextMuted);

        public event EventHandler<float>? VolumeChangedByUser;

        public bool IsDragging => _isDragging;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float Volume
        {
            get => _volume;
            set
            {
                float clamped = Math.Clamp(value, 0f, 1f);
                if (MathF.Abs(_volume - clamped) > 0.001f)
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

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool ShowPercentageLabel
        {
            get => _showPercentageLabel;
            set
            {
                if (_showPercentageLabel != value)
                {
                    _showPercentageLabel = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool UseInputAccent
        {
            get => _useInputAccent;
            set
            {
                if (_useInputAccent != value)
                {
                    _useInputAccent = value;
                    Invalidate();
                }
            }
        }

        public VolumeBarControl()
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
            Size = new Size(240, 24);
        }

        private RectangleF GetTrackRect()
        {
            float scale = DeviceDpi / 96f;
            float leftPad = 8f * scale;
            float rightLabelWidth = _showPercentageLabel ? (35f * scale) : (8f * scale);
            float trackH = (_showPercentageLabel ? 8.5f : 7.5f) * scale;
            float trackW = Math.Max(20f, Width - rightLabelWidth - leftPad - (_showPercentageLabel ? 5f * scale : 0f));
            float y = (Height - trackH) * 0.5f;
            return new RectangleF(leftPad, y, trackW, trackH);
        }

        private void UpdateVolumeFromX(int mouseX)
        {
            RectangleF track = GetTrackRect();
            float normalized = Math.Clamp((mouseX - track.X) / track.Width, 0f, 1f);
            _volume = normalized;
            Invalidate();
            VolumeChangedByUser?.Invoke(this, normalized);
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
            if (e.Button == MouseButtons.Left)
            {
                _isDragging = true;
                Capture = true;
                UpdateVolumeFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_isDragging)
            {
                UpdateVolumeFromX(e.X);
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
            float step = e.Delta > 0 ? 0.02f : -0.02f;
            float next = Math.Clamp(_volume + step, 0f, 1f);
            _volume = next;
            Invalidate();
            VolumeChangedByUser?.Invoke(this, next);
            base.OnMouseWheel(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            RectangleF track = GetTrackRect();
            float radius = track.Height * 0.5f;

            // Recessed track background
            using (var trackPath = Theme.CreateRoundedRect(track, radius))
            {
                g.FillPath(_trackBrush, trackPath);
                g.DrawPath(_trackBorderPen, trackPath);
            }

            // Active fill bar
            float fillW = track.Width * _volume;
            if (fillW >= 2f)
            {
                var fillRect = new RectangleF(track.X, track.Y, Math.Max(track.Height, fillW), track.Height);
                if (fillW < track.Height)
                {
                    fillRect.Width = fillW;
                }

                using var fillPath = Theme.CreateRoundedRect(fillRect, Math.Min(radius, fillRect.Width * 0.5f));
                if (_isMuted)
                {
                    g.FillPath(_mutedFillBrush, fillPath);
                }
                else
                {
                    Color startCol = _useInputAccent ? Color.FromArgb(62, 198, 128) : Theme.AccentTeal;
                    Color endCol = _useInputAccent ? Color.FromArgb(236, 178, 56) : Theme.AccentBlue;
                    using var grad = new LinearGradientBrush(
                        new PointF(track.X, track.Y),
                        new PointF(track.Right, track.Y),
                        startCol,
                        endCol);
                    g.FillPath(grad, fillPath);
                }
            }

            // Generous, easy-to-grab thumb indicator (brighter with glow halo on hover/drag)
            float scale = DeviceDpi / 96f;
            float thumbX = track.X + (track.Width * _volume);
            float thumbY = track.Y + (track.Height * 0.5f);
            float thumbR = ((_isDragging || _isHovered) ? 7.5f : 6.4f) * scale;

            if (_isDragging || _isHovered)
            {
                Color haloColor = _isMuted
                    ? Color.FromArgb(45, Theme.TextSecondary)
                    : Color.FromArgb(60, Theme.AccentTeal);
                float haloPad = 2.6f * scale;
                using var haloBrush = new SolidBrush(haloColor);
                g.FillEllipse(haloBrush, thumbX - thumbR - haloPad, thumbY - thumbR - haloPad, (thumbR + haloPad) * 2f, (thumbR + haloPad) * 2f);
            }

            Color thumbFill = _isMuted
                ? Color.FromArgb(140, 148, 162)
                : (_isDragging || _isHovered) ? Color.White : Color.FromArgb(232, 240, 248);
            using (var thumbBrush = new SolidBrush(thumbFill))
            using (var thumbPen = new Pen(Color.FromArgb(24, 28, 36), 1.2f * scale))
            {
                g.FillEllipse(thumbBrush, thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);
                g.DrawEllipse(thumbPen, thumbX - thumbR, thumbY - thumbR, thumbR * 2f, thumbR * 2f);
            }

            // Volume percentage readout on the right
            if (_showPercentageLabel)
            {
                int pct = (int)MathF.Round(_volume * 100f);
                var textRect = new RectangleF(track.Right + (7f * scale), 0f, Width - track.Right - (7f * scale), Height);
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Far,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString($"{pct}%", _pctFont, _isMuted ? _pctMutedBrush : _pctBrush, textRect, sf);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pctFont.Dispose();
                _trackBrush.Dispose();
                _trackBorderPen.Dispose();
                _mutedFillBrush.Dispose();
                _pctBrush.Dispose();
                _pctMutedBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

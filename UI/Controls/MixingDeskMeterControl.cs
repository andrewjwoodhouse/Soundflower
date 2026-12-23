using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// Classic studio audio mixing desk stereo (Left & Right) vertical LED input level meter
    /// with true dB scale markings (-48 dB to 0 dB), green/amber/red console zones, and peak hold.
    /// </summary>
    internal sealed class MixingDeskMeterControl : Control
    {
        private const float MinDb = -48f;
        private const float MaxDb = 0f;
        private const int SegmentCount = 16;

        private float _leftDb = MinDb;
        private float _rightDb = MinDb;
        private float _leftPeakDb = MinDb;
        private float _rightPeakDb = MinDb;
        private bool _isMuted;

        // Cached GDI resources
        private readonly SolidBrush _bgBrush = new(Theme.RecessedBg);
        private readonly Pen _borderPen = new(Theme.BorderSubtle, 1f);
        private readonly Font _scaleFont = new("Segoe UI", 5.8f, FontStyle.Regular);
        private readonly Font _chFont = new("Segoe UI Semibold", 6.6f, FontStyle.Regular);
        private readonly SolidBrush _scaleBrush = new(Theme.TextMuted);
        private readonly SolidBrush _chBrush = new(Theme.TextSecondary);

        private readonly SolidBrush _unlitBrush = new(Theme.DeskUnlit);
        private readonly SolidBrush _greenBrush = new(Theme.DeskGreen);
        private readonly SolidBrush _amberBrush = new(Theme.DeskAmber);
        private readonly SolidBrush _redBrush = new(Theme.DeskRed);

        private readonly SolidBrush _greenDimBrush = new(Color.FromArgb(65, Theme.DeskGreen));
        private readonly SolidBrush _amberDimBrush = new(Color.FromArgb(65, Theme.DeskAmber));
        private readonly SolidBrush _redDimBrush = new(Color.FromArgb(65, Theme.DeskRed));
        private readonly SolidBrush _peakCapBrush = new(Color.FromArgb(235, 240, 248));
        private readonly StringFormat _centerSf = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        private GraphicsPath? _cachedOuterPath;
        private int _cachedPathW;
        private int _cachedPathH;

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

        public MixingDeskMeterControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = Theme.WindowBg;
            Size = new Size(58, 92);
        }

        public void UpdateLevels(float leftDb, float rightDb, float leftPeakDb, float rightPeakDb)
        {
            float nL = Math.Clamp(leftDb, MinDb, MaxDb);
            float nR = Math.Clamp(rightDb, MinDb, MaxDb);
            float nPL = Math.Clamp(leftPeakDb, MinDb, MaxDb);
            float nPR = Math.Clamp(rightPeakDb, MinDb, MaxDb);

            if (MathF.Abs(_leftDb - nL) < 0.15f &&
                MathF.Abs(_rightDb - nR) < 0.15f &&
                MathF.Abs(_leftPeakDb - nPL) < 0.15f &&
                MathF.Abs(_rightPeakDb - nPR) < 0.15f)
            {
                return;
            }

            _leftDb = nL;
            _rightDb = nR;
            _leftPeakDb = nPL;
            _rightPeakDb = nPR;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Recessed console meter housing (cached path rebuilt only on resize)
            if (_cachedOuterPath == null || _cachedPathW != Width || _cachedPathH != Height)
            {
                _cachedOuterPath?.Dispose();
                _cachedOuterPath = Theme.CreateRoundedRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 7f);
                _cachedPathW = Width;
                _cachedPathH = Height;
            }
            g.FillPath(_bgBrush, _cachedOuterPath);
            g.DrawPath(_borderPen, _cachedOuterPath);

            float scale = DeviceDpi / 96f;
            float padTop = 6f * scale;
            float padBottom = 14f * scale;
            float padX = 6f * scale;
            float scaleCenterW = 18f * scale;

            float meterTop = padTop;
            float meterH = Math.Max(16f, Height - padTop - padBottom);
            float colW = Math.Max(6f, (Width - (padX * 2f) - scaleCenterW) * 0.5f);

            float leftColX = padX;
            float scaleX = leftColX + colW;
            float rightColX = scaleX + scaleCenterW;

            g.SmoothingMode = SmoothingMode.None;
            DrawMeterColumn(g, leftColX, meterTop, colW, meterH, _leftDb, _leftPeakDb);
            DrawMeterColumn(g, rightColX, meterTop, colW, meterH, _rightDb, _rightPeakDb);

            // Classic mixing desk dB scale markings down the center between L & R bars
            DrawDbMark(g, "0", 0f, scaleX, scaleCenterW, meterTop, meterH, _centerSf);
            if (meterH >= 56f)
            {
                DrawDbMark(g, "-6", -6f, scaleX, scaleCenterW, meterTop, meterH, _centerSf);
            }
            DrawDbMark(g, "-12", -12f, scaleX, scaleCenterW, meterTop, meterH, _centerSf);
            DrawDbMark(g, "-24", -24f, scaleX, scaleCenterW, meterTop, meterH, _centerSf);
            DrawDbMark(g, "-48", -48f, scaleX, scaleCenterW, meterTop, meterH, _centerSf);

            // L & R labels at the base of the meter columns
            float labelY = meterTop + meterH + 1f;
            float labelH = padBottom - 2f;
            g.DrawString("L", _chFont, _chBrush, new RectangleF(leftColX, labelY, colW, labelH), _centerSf);
            g.DrawString("R", _chFont, _chBrush, new RectangleF(rightColX, labelY, colW, labelH), _centerSf);
        }

        private void DrawDbMark(
            Graphics g,
            string text,
            float db,
            float x,
            float width,
            float meterTop,
            float meterH,
            StringFormat sf)
        {
            float norm = (db - MinDb) / (MaxDb - MinDb);
            float y = Math.Clamp(meterTop + meterH * (1f - norm), meterTop + 3.5f, meterTop + meterH - 3.5f);
            g.DrawString(text, _scaleFont, _scaleBrush, new RectangleF(x - 1f, y - 4.5f, width + 2f, 9f), sf);
        }

        private void DrawMeterColumn(
            Graphics g,
            float x,
            float y,
            float width,
            float height,
            float levelDb,
            float peakDb)
        {
            const float segGap = 1.2f;
            float segH = (height - (segGap * (SegmentCount - 1))) / SegmentCount;
            if (segH < 1.5f) segH = 1.5f;

            float normLevel = Math.Clamp((levelDb - MinDb) / (MaxDb - MinDb), 0f, 1f);
            float normPeak = Math.Clamp((peakDb - MinDb) / (MaxDb - MinDb), 0f, 1f);

            int litCount = normLevel > 0.02f
                ? Math.Clamp((int)MathF.Ceiling(normLevel * SegmentCount), 0, SegmentCount)
                : 0;

            int peakSeg = normPeak > 0.03f
                ? Math.Clamp((int)MathF.Ceiling(normPeak * SegmentCount) - 1, 0, SegmentCount - 1)
                : -1;

            for (int s = 0; s < SegmentCount; s++)
            {
                float sy = (y + height) - ((s + 1) * segH) - (s * segGap);
                float segTopDb = MinDb + ((s + 1f) / SegmentCount) * (MaxDb - MinDb);

                SolidBrush brush;
                if (s < litCount)
                {
                    brush = GetZoneBrush(segTopDb, dimmed: _isMuted);
                }
                else if (s == peakSeg && !_isMuted)
                {
                    // Peak-hold LED lights up in its true zone color (or crisp white-red at clip)
                    brush = segTopDb > -3f ? _redBrush : segTopDb > -12f ? _amberBrush : _peakCapBrush;
                }
                else
                {
                    brush = _unlitBrush;
                }

                g.FillRectangle(brush, x, sy, width, segH);
            }
        }

        private SolidBrush GetZoneBrush(float segTopDb, bool dimmed)
        {
            if (segTopDb > -3f)
            {
                return dimmed ? _redDimBrush : _redBrush;
            }
            if (segTopDb > -12f)
            {
                return dimmed ? _amberDimBrush : _amberBrush;
            }
            return dimmed ? _greenDimBrush : _greenBrush;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _bgBrush.Dispose();
                _borderPen.Dispose();
                _scaleFont.Dispose();
                _chFont.Dispose();
                _scaleBrush.Dispose();
                _chBrush.Dispose();
                _unlitBrush.Dispose();
                _greenBrush.Dispose();
                _amberBrush.Dispose();
                _redBrush.Dispose();
                _greenDimBrush.Dispose();
                _amberDimBrush.Dispose();
                _redDimBrush.Dispose();
                _peakCapBrush.Dispose();
                _centerSf.Dispose();
                _cachedOuterPath?.Dispose();
                _cachedOuterPath = null;
            }
            base.Dispose(disposing);
        }
    }
}

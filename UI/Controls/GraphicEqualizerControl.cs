using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using Soundflower.Audio;

namespace Soundflower.UI.Controls
{
    internal enum EqualizerStyleKind
    {
        AnalogVuMeters,
        ModernVuMeters,
        SegmentedLed,
        SmoothMinimal,
        MirroredStereo
    }

    internal sealed record EqualizerPreset(
        OutputVisualizerStyle Id,
        string Name,
        EqualizerStyleKind Style,
        Color LowColor,
        Color MidColor,
        Color HighColor,
        Color PeakColor)
    {
        public string DisplayName => Name;
    }

    /// <summary>
    /// Dual-channel (Left & Right) compact audio output visualizer supporting 7 clean styles
    /// (Analog VU default, Modern VU, Studio, Console, Sunset Ember, Arctic Minimal, Mirror Stereo)
    /// with independent per-style settings such as Peak Hold, VU Ballistics, Sensitivity, and Bar Style.
    /// </summary>
    internal sealed class GraphicEqualizerControl : Control
    {
        private const int Bands = FftSpectrumAnalyzer.BandCount;
        private const int SegmentsPerBand = 7;
        private const long OverlayHoldMs = 1100;
        private const long OverlayFadeMs = 450;

        // 4 distinct compact output visualizers; color schemes, bar style, peak hold, and VU ballistics live in per-style Settings
        private static readonly EqualizerPreset[] Presets =
        [
            // 1. Analog VU (DEFAULT - vintage warm amber)
            new(OutputVisualizerStyle.AnalogVu, "Analog VU", EqualizerStyleKind.AnalogVuMeters,
                Color.FromArgb(244, 208, 128), Color.FromArgb(198, 144, 62), Color.FromArgb(204, 42, 34), Color.FromArgb(214, 52, 42)),

            // 2. Modern VU (sleek black OLED background, illuminated cyan/white needles)
            new(OutputVisualizerStyle.ModernVu, "Modern VU", EqualizerStyleKind.ModernVuMeters,
                Theme.AccentTeal, Theme.AccentBlue, Theme.MuteAccent, Color.FromArgb(236, 98, 102)),

            // 3. Graphic Equalizer (Studio / Console / Sunset Ember / Arctic Minimal color schemes)
            new(OutputVisualizerStyle.GraphicEqualizer, "Graphic Equalizer", EqualizerStyleKind.SegmentedLed,
                Theme.EqLow, Theme.EqMid, Theme.EqHigh, Theme.EqPeakCap),

            // 4. Mirror Stereo (centered butterfly L-up / R-down violet-cyan spectrum)
            new(OutputVisualizerStyle.MirrorStereo, "Mirror Stereo", EqualizerStyleKind.MirroredStereo,
                Color.FromArgb(64, 196, 198), Color.FromArgb(118, 136, 238), Color.FromArgb(192, 108, 232), Color.FromArgb(234, 242, 255))
        ];

        private readonly float[] _leftBands = new float[Bands];
        private readonly float[] _leftPeaks = new float[Bands];
        private readonly float[] _rightBands = new float[Bands];
        private readonly float[] _rightPeaks = new float[Bands];

        // Analog VU critically-damped needle state (L & R)
        private float _vuLeftPos;
        private float _vuLeftVel;
        private float _vuRightPos;
        private float _vuRightVel;
        private float _vuLeftPeak;
        private float _vuRightPeak;
        private float _vuLeftPeakHold;
        private float _vuRightPeakHold;
        private float _vuLeftClipHold;
        private float _vuRightClipHold;
        private long _lastVuTimestamp = Stopwatch.GetTimestamp();

        private int _modeIndex;
        private bool _isMuted;
        private bool _isVisualizerOff;
        private OutputVisualizerOptions _options = OutputVisualizerOptions.DefaultFor(OutputVisualizerStyle.AnalogVu);
        private long _overlayShownAtTick = -10_000;

        // Cached static GDI resources
        private readonly SolidBrush _bgBrush = new(Theme.RecessedBg);
        private readonly Pen _borderPen = new(Theme.BorderSubtle, 1f);
        private readonly Pen _dividerPen = new(Color.FromArgb(28, 33, 43), 1f);
        private GraphicsPath? _cachedOuterPath;
        private int _cachedOuterW;
        private int _cachedOuterH;
        private readonly Font _channelFont = new("Segoe UI Semibold", 6.8f, FontStyle.Regular);
        private readonly Font _overlayFont = new("Segoe UI Semibold", 7.0f, FontStyle.Regular);
        private readonly Font _vuBadgeFont = new("Segoe UI Semibold", 6.2f, FontStyle.Regular);
        private readonly SolidBrush _channelBrush = new(Theme.TextMuted);
        private readonly SolidBrush _unlitBrush = new(Theme.EqUnlit);
        private readonly StringFormat _centerSf = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        // Cached static compact VU dial faceplate (rebuilt only on resize, mute, glow, or Analog/Modern change)
        private Bitmap? _vuFaceCache;
        private int _vuCacheW;
        private int _vuCacheH;
        private bool _vuCacheModern;
        private bool _vuCacheGlow;
        private bool _vuCacheMuted;
        private float _vuCacheScale;

        // Cached dynamic VU needle/LED/hood GDI resources (zero per-frame allocations)
        private readonly SolidBrush _vuLedHaloBrush = new(Color.FromArgb(125, 255, 62, 68));
        private readonly SolidBrush _vuLedCoreBrush = new(Color.FromArgb(255, 255, 84, 88));
        private readonly SolidBrush _vuHoodModernBrush = new(Color.FromArgb(245, 24, 28, 36));
        private readonly SolidBrush _vuHoodAnalogBrush = new(Color.FromArgb(240, 22, 24, 30));
        private readonly SolidBrush _vuPkModernBrush = new(Color.FromArgb(195, 242, 104, 108));
        private readonly SolidBrush _vuPkAnalogBrush = new(Color.FromArgb(175, 206, 38, 34));
        private readonly SolidBrush _vuPkMutedBrush = new(Color.FromArgb(95, 165, 64, 62));
        private Pen? _vuNeedleAnalogPen;
        private Pen? _vuNeedleAnalogShadowPen;
        private Pen? _vuNeedleModernPen;
        private Pen? _vuNeedleModernGlowPen;
        private Pen? _vuNeedleMutedPen;
        private Pen? _vuPkModernPen;
        private Pen? _vuPkAnalogPen;
        private Pen? _vuPkMutedPen;
        private Pen? _vuHoodRimPen;
        private float _vuPensScale;

        // Active palette brushes (rebuilt only when preset changes)
        private SolidBrush _lowBrush = new(Theme.EqLow);
        private SolidBrush _midBrush = new(Theme.EqMid);
        private SolidBrush _highBrush = new(Theme.EqHigh);
        private SolidBrush _peakBrush = new(Theme.EqPeakCap);
        private SolidBrush _lowMutedBrush = new(Color.FromArgb(72, Theme.EqLow));
        private SolidBrush _midMutedBrush = new(Color.FromArgb(72, Theme.EqMid));
        private SolidBrush _highMutedBrush = new(Color.FromArgb(72, Theme.EqHigh));
        private SolidBrush _peakMutedBrush = new(Color.FromArgb(90, Theme.EqPeakCap));

        public event EventHandler? VisualizationChanged;

        public static int PresetCount => Presets.Length;

        public static IReadOnlyList<EqualizerPreset> AllPresets => Presets;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int ModeIndex
        {
            get => _modeIndex;
            set
            {
                int normalized = ((value % Presets.Length) + Presets.Length) % Presets.Length;
                if (_modeIndex != normalized)
                {
                    _modeIndex = normalized;
                    RebuildPaletteBrushes();
                    Invalidate();
                }
            }
        }

        public EqualizerPreset CurrentPreset => Presets[_modeIndex];

        public OutputVisualizerStyle CurrentStyleId => Presets[_modeIndex].Id;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public OutputVisualizerOptions Options
        {
            get => _options;
            set
            {
                if (_options != value)
                {
                    bool colorChanged = _options.ColorScheme != value.ColorScheme;
                    _options = value;
                    if (colorChanged || CurrentStyleId == OutputVisualizerStyle.GraphicEqualizer)
                    {
                        RebuildPaletteBrushes();
                    }
                    Invalidate();
                }
            }
        }

        public bool IsOverlayActive => (Environment.TickCount64 - _overlayShownAtTick) < (OverlayHoldMs + OverlayFadeMs);

        public bool IsAnimating =>
            !_isVisualizerOff &&
            (IsOverlayActive ||
             ((CurrentPreset.Style == EqualizerStyleKind.AnalogVuMeters || CurrentPreset.Style == EqualizerStyleKind.ModernVuMeters) &&
              (_vuLeftPos > 0.004f || _vuRightPos > 0.004f ||
               _vuLeftPeak > 0.004f || _vuRightPeak > 0.004f ||
               _vuLeftClipHold > 0f || _vuRightClipHold > 0f)));

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsVisualizerOff
        {
            get => _isVisualizerOff;
            set
            {
                if (_isVisualizerOff != value)
                {
                    _isVisualizerOff = value;
                    if (_isVisualizerOff)
                    {
                        ClearSpectrum();
                    }
                    else
                    {
                        Invalidate();
                    }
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

        public GraphicEqualizerControl()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = Theme.WindowBg;
            Size = new Size(258, 64);
            RebuildPaletteBrushes();
        }

        public void CycleVisualization()
        {
            SelectVisualization(_modeIndex + 1, showOverlay: true);
        }

        public void SelectVisualization(int index, bool showOverlay = true)
        {
            _modeIndex = ((index % Presets.Length) + Presets.Length) % Presets.Length;
            RebuildPaletteBrushes();
            if (showOverlay)
            {
                _overlayShownAtTick = Environment.TickCount64;
            }
            Invalidate();
            VisualizationChanged?.Invoke(this, EventArgs.Empty);
        }

        public void UpdateSpectrum(float[] leftBands, float[] leftPeaks, float[] rightBands, float[] rightPeaks)
        {
            float gain = _options.SensitivityGain;
            if (MathF.Abs(gain - 1f) < 0.01f)
            {
                Array.Copy(leftBands, _leftBands, Bands);
                Array.Copy(leftPeaks, _leftPeaks, Bands);
                Array.Copy(rightBands, _rightBands, Bands);
                Array.Copy(rightPeaks, _rightPeaks, Bands);
            }
            else
            {
                for (int i = 0; i < Bands; i++)
                {
                    _leftBands[i] = Math.Clamp(leftBands[i] * gain, 0f, 1f);
                    _leftPeaks[i] = Math.Clamp(leftPeaks[i] * gain, 0f, 1f);
                    _rightBands[i] = Math.Clamp(rightBands[i] * gain, 0f, 1f);
                    _rightPeaks[i] = Math.Clamp(rightPeaks[i] * gain, 0f, 1f);
                }
            }

            long now = Stopwatch.GetTimestamp();
            float dt = (float)Math.Clamp((now - _lastVuTimestamp) / (double)Stopwatch.Frequency, 0.004, 0.08);
            _lastVuTimestamp = now;

            float prevL = _vuLeftPos, prevR = _vuRightPos, prevPL = _vuLeftPeak, prevPR = _vuRightPeak;
            bool prevClipL = _vuLeftClipHold > 0f, prevClipR = _vuRightClipHold > 0f;

            // Compute classic VU drive from low/mid musical body bands
            float leftTarget = ComputeVuTarget(_leftBands);
            float rightTarget = ComputeVuTarget(_rightBands);

            UpdateVuChannel(leftTarget, ref _vuLeftPos, ref _vuLeftVel, ref _vuLeftPeak, ref _vuLeftPeakHold, ref _vuLeftClipHold, dt, _options.VuBallistics);
            UpdateVuChannel(rightTarget, ref _vuRightPos, ref _vuRightVel, ref _vuRightPeak, ref _vuRightPeakHold, ref _vuRightClipHold, dt, _options.VuBallistics);

            // Skip redundant GDI+ repaints when compact VU needles didn't move visibly (saves UI thread time on 200% DPI)
            var style = CurrentPreset.Style;
            if ((style == EqualizerStyleKind.AnalogVuMeters || style == EqualizerStyleKind.ModernVuMeters) &&
                !IsOverlayActive &&
                MathF.Abs(_vuLeftPos - prevL) < 0.0008f &&
                MathF.Abs(_vuRightPos - prevR) < 0.0008f &&
                MathF.Abs(_vuLeftPeak - prevPL) < 0.0008f &&
                MathF.Abs(_vuRightPeak - prevPR) < 0.0008f &&
                (_vuLeftClipHold > 0f) == prevClipL &&
                (_vuRightClipHold > 0f) == prevClipR)
            {
                return;
            }

            Invalidate();
        }

        private static float ComputeVuTarget(float[] bands)
        {
            // Weight bass and mid bands where acoustic VU energy lives
            float sum = 0f;
            float maxBand = 0f;
            const int bodyCount = 10;
            for (int i = 0; i < bodyCount; i++)
            {
                float v = bands[i];
                sum += v;
                if (v > maxBand) maxBand = v;
            }
            float avg = sum / bodyCount;
            return Math.Clamp((avg * 0.72f + maxBand * 0.38f) * 1.08f, 0f, 1.04f);
        }

        private static void UpdateVuChannel(
            float target,
            ref float pos,
            ref float vel,
            ref float peak,
            ref float peakHold,
            ref float clipHold,
            float dt,
            VuMeterBallistics ballistics)
        {
            // Critically-damped studio VU needle physics honoring Vintage Smooth / Studio Standard / Fast Peak ballistics
            (float stiffness, float damping) = ballistics switch
            {
                VuMeterBallistics.VintageSmooth => (68f, 13.5f),
                VuMeterBallistics.FastPeakPpm => (330f, 26.5f),
                _ => (140f, 18.5f)
            };
            float accel = ((target - pos) * stiffness) - (vel * damping);
            vel += accel * dt;
            pos = Math.Clamp(pos + vel * dt, 0f, 1.04f);

            if (pos < 0.002f && target < 0.002f && MathF.Abs(vel) < 0.02f)
            {
                pos = 0f;
                vel = 0f;
            }

            if (pos >= peak)
            {
                peak = pos;
                peakHold = 0.55f;
            }
            else if (peakHold > 0f)
            {
                peakHold -= dt;
            }
            else
            {
                peak = MathF.Max(pos, peak - (0.72f * dt));
            }

            if (pos > 0.80f)
            {
                clipHold = 0.40f;
            }
            else if (clipHold > 0f)
            {
                clipHold = MathF.Max(0f, clipHold - dt);
            }
        }

        public void ClearSpectrum()
        {
            Array.Clear(_leftBands);
            Array.Clear(_leftPeaks);
            Array.Clear(_rightBands);
            Array.Clear(_rightPeaks);
            _vuLeftPos = 0f;
            _vuLeftVel = 0f;
            _vuRightPos = 0f;
            _vuRightVel = 0f;
            _vuLeftPeak = 0f;
            _vuRightPeak = 0f;
            _vuLeftPeakHold = 0f;
            _vuRightPeakHold = 0f;
            _vuLeftClipHold = 0f;
            _vuRightClipHold = 0f;
            _overlayShownAtTick = -10_000;
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            if (!Enabled)
            {
                ClearSpectrum();
            }
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                if (_isVisualizerOff)
                {
                    _isVisualizerOff = false;
                    SelectVisualization(_modeIndex, showOverlay: true);
                }
                else
                {
                    CycleVisualization();
                }
                return;
            }
            base.OnMouseDown(e);
        }

        private (Color Low, Color Mid, Color High, Color Peak) GetActivePalette()
        {
            var preset = CurrentPreset;
            if (preset.Id == OutputVisualizerStyle.GraphicEqualizer)
            {
                return _options.ColorScheme switch
                {
                    GraphicEqColorScheme.Console => (Theme.DeskGreen, Theme.DeskAmber, Theme.DeskRed, Color.FromArgb(245, 248, 252)),
                    GraphicEqColorScheme.SunsetEmber => (Color.FromArgb(218, 138, 66), Color.FromArgb(228, 98, 86), Color.FromArgb(214, 78, 146), Color.FromArgb(252, 232, 210)),
                    GraphicEqColorScheme.ArcticMinimal => (Color.FromArgb(106, 152, 198), Color.FromArgb(164, 204, 236), Color.FromArgb(226, 238, 250), Color.FromArgb(244, 248, 255)),
                    _ => (Theme.EqLow, Theme.EqMid, Theme.EqHigh, Theme.EqPeakCap)
                };
            }

            return (preset.LowColor, preset.MidColor, preset.HighColor, preset.PeakColor);
        }

        private void RebuildPaletteBrushes()
        {
            (Color low, Color mid, Color high, Color peak) = GetActivePalette();

            ReplaceBrush(ref _lowBrush, low);
            ReplaceBrush(ref _midBrush, mid);
            ReplaceBrush(ref _highBrush, high);
            ReplaceBrush(ref _peakBrush, peak);

            ReplaceBrush(ref _lowMutedBrush, Color.FromArgb(72, low));
            ReplaceBrush(ref _midMutedBrush, Color.FromArgb(72, mid));
            ReplaceBrush(ref _highMutedBrush, Color.FromArgb(72, high));
            ReplaceBrush(ref _peakMutedBrush, Color.FromArgb(90, peak));
        }

        private static void ReplaceBrush(ref SolidBrush target, Color color)
        {
            target.Dispose();
            target = new SolidBrush(color);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            if (_cachedOuterPath == null || _cachedOuterW != Width || _cachedOuterH != Height)
            {
                _cachedOuterPath?.Dispose();
                var outer = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
                _cachedOuterPath = Theme.CreateRoundedRect(outer, 7f);
                _cachedOuterW = Width;
                _cachedOuterH = Height;
            }
            g.FillPath(_bgBrush, _cachedOuterPath);
            g.DrawPath(_borderPen, _cachedOuterPath);

            float scale = DeviceDpi / 96f;
            float padX = 6f * scale;
            float padY = 4f * scale;
            float labelW = 11f * scale;
            float rowGap = 5f * scale;

            float contentX = padX + labelW + (3f * scale);
            float contentW = Width - contentX - padX;
            float rowH = (Height - (padY * 2f) - rowGap) * 0.5f;

            float topRowY = padY;
            float bottomRowY = padY + rowH + rowGap;

            var preset = CurrentPreset;
            if (_isVisualizerOff || !Enabled)
            {
                g.DrawString("Output Meter Off", _overlayFont, _channelBrush, new RectangleF(padX, padY, Width - (padX * 2f), Height - (padY * 2f)), _centerSf);
                return;
            }

            if (preset.Style == EqualizerStyleKind.AnalogVuMeters || preset.Style == EqualizerStyleKind.ModernVuMeters)
            {
                bool modernDark = preset.Style == EqualizerStyleKind.ModernVuMeters;
                DrawCompactVuMeters(g, scale, _options.PeakHoldEnabled, _options.PeakClipLedEnabled, _options.DialGlowEnabled, modernDark);
                if (_isMuted)
                {
                    DrawMutedIconOverlay(g, scale);
                }
                DrawModeOverlayIfVisible(g, scale);
                return;
            }

            float dividerY = topRowY + rowH + (rowGap * 0.5f);
            g.SmoothingMode = SmoothingMode.None;
            g.DrawLine(_dividerPen, padX, dividerY, Width - padX, dividerY);

            g.DrawString("L", _channelFont, _channelBrush, new RectangleF(padX - 1f, topRowY, labelW, rowH), _centerSf);
            g.DrawString("R", _channelFont, _channelBrush, new RectangleF(padX - 1f, bottomRowY, labelW, rowH), _centerSf);

            bool showPeak = _options.PeakHoldEnabled;
            bool solidBars = _options.SolidBars;

            switch (preset.Style)
            {
                case EqualizerStyleKind.SegmentedLed:
                    if (solidBars)
                    {
                        DrawSmoothRow(g, contentX, topRowY, contentW, rowH, _leftBands, _leftPeaks, showPeak, growUpward: true);
                        DrawSmoothRow(g, contentX, bottomRowY, contentW, rowH, _rightBands, _rightPeaks, showPeak, growUpward: true);
                    }
                    else
                    {
                        DrawSegmentedRow(g, contentX, topRowY, contentW, rowH, _leftBands, _leftPeaks, showPeak, growUpward: true);
                        DrawSegmentedRow(g, contentX, bottomRowY, contentW, rowH, _rightBands, _rightPeaks, showPeak, growUpward: true);
                    }
                    break;

                case EqualizerStyleKind.SmoothMinimal:
                    DrawSmoothRow(g, contentX, topRowY, contentW, rowH, _leftBands, _leftPeaks, showPeak, growUpward: true);
                    DrawSmoothRow(g, contentX, bottomRowY, contentW, rowH, _rightBands, _rightPeaks, showPeak, growUpward: true);
                    break;

                case EqualizerStyleKind.MirroredStereo:
                    if (solidBars)
                    {
                        DrawSmoothRow(g, contentX, topRowY, contentW, rowH, _leftBands, _leftPeaks, showPeak, growUpward: true);
                        DrawSmoothRow(g, contentX, bottomRowY, contentW, rowH, _rightBands, _rightPeaks, showPeak, growUpward: false);
                    }
                    else
                    {
                        DrawSegmentedRow(g, contentX, topRowY, contentW, rowH, _leftBands, _leftPeaks, showPeak, growUpward: true);
                        DrawSegmentedRow(g, contentX, bottomRowY, contentW, rowH, _rightBands, _rightPeaks, showPeak, growUpward: false);
                    }
                    break;
            }

            if (_isMuted)
            {
                DrawMutedIconOverlay(g, scale);
            }

            DrawModeOverlayIfVisible(g, scale);
        }

        private void DrawMutedIconOverlay(Graphics g, float scale)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float badgeSize = 30f * scale;
            var badgeRect = new RectangleF(
                (Width - badgeSize) * 0.5f,
                (Height - badgeSize) * 0.5f,
                badgeSize,
                badgeSize);

            using (var bgBrush = new SolidBrush(Color.FromArgb(215, 18, 21, 28)))
            using (var borderPen = new Pen(Color.FromArgb(205, Theme.MuteBorder), 1.2f * scale))
            {
                g.FillEllipse(bgBrush, badgeRect);
                g.DrawEllipse(borderPen, badgeRect);
            }

            float iconSize = 18f * scale;
            var iconRect = new RectangleF(
                (Width - iconSize) * 0.5f,
                (Height - iconSize) * 0.5f,
                iconSize,
                iconSize);

            Theme.DrawSpeakerIcon(g, iconRect, Theme.TextPrimary, volume: 0f, muted: true);
        }

        private void EnsureVuDynamicPens(float scale)
        {
            if (_vuNeedleAnalogPen != null && MathF.Abs(_vuPensScale - scale) < 0.02f) return;

            DisposeVuDynamicPens();
            _vuPensScale = scale;

            _vuNeedleAnalogPen = new Pen(Color.FromArgb(245, 24, 20, 16), 1.4f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuNeedleAnalogShadowPen = new Pen(Color.FromArgb(72, 42, 24, 12), 1.9f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuNeedleModernPen = new Pen(Color.FromArgb(248, 236, 246, 255), 1.35f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuNeedleModernGlowPen = new Pen(Color.FromArgb(95, 86, 214, 224), 3.2f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuNeedleMutedPen = new Pen(Color.FromArgb(145, 160, 174, 190), 1.35f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuPkModernPen = new Pen(Color.FromArgb(195, 242, 104, 108), 1.05f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuPkAnalogPen = new Pen(Color.FromArgb(175, 206, 38, 34), 1.05f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuPkMutedPen = new Pen(Color.FromArgb(95, 165, 64, 62), 1.05f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            _vuHoodRimPen = new Pen(Color.FromArgb(120, 72, 186, 180), 0.9f * scale);
        }

        private void DisposeVuDynamicPens()
        {
            _vuNeedleAnalogPen?.Dispose(); _vuNeedleAnalogPen = null;
            _vuNeedleAnalogShadowPen?.Dispose(); _vuNeedleAnalogShadowPen = null;
            _vuNeedleModernPen?.Dispose(); _vuNeedleModernPen = null;
            _vuNeedleModernGlowPen?.Dispose(); _vuNeedleModernGlowPen = null;
            _vuNeedleMutedPen?.Dispose(); _vuNeedleMutedPen = null;
            _vuPkModernPen?.Dispose(); _vuPkModernPen = null;
            _vuPkAnalogPen?.Dispose(); _vuPkAnalogPen = null;
            _vuPkMutedPen?.Dispose(); _vuPkMutedPen = null;
            _vuHoodRimPen?.Dispose(); _vuHoodRimPen = null;
        }

        private void EnsureVuFaceCache(float scale, bool dialGlow, bool modernDark)
        {
            int w = Math.Max(1, Width);
            int h = Math.Max(1, Height);
            if (_vuFaceCache != null &&
                _vuCacheW == w &&
                _vuCacheH == h &&
                _vuCacheModern == modernDark &&
                _vuCacheGlow == dialGlow &&
                _vuCacheMuted == _isMuted &&
                MathF.Abs(_vuCacheScale - scale) < 0.02f)
            {
                return;
            }

            _vuFaceCache?.Dispose();
            _vuFaceCache = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            _vuCacheW = w;
            _vuCacheH = h;
            _vuCacheModern = modernDark;
            _vuCacheGlow = dialGlow;
            _vuCacheMuted = _isMuted;
            _vuCacheScale = scale;

            using var bg = Graphics.FromImage(_vuFaceCache);
            bg.SmoothingMode = SmoothingMode.AntiAlias;
            bg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            bg.Clear(Color.Transparent);

            float padX = 5f * scale;
            float padY = 4.5f * scale;
            float gap = 6f * scale;
            float dialW = (w - (padX * 2f) - gap) * 0.5f;
            float dialH = h - (padY * 2f);

            RenderStaticVuDialToCache(bg, padX, padY, dialW, dialH, "L", dialGlow, modernDark, scale);
            RenderStaticVuDialToCache(bg, padX + dialW + gap, padY, dialW, dialH, "R", dialGlow, modernDark, scale);
        }

        private void RenderStaticVuDialToCache(
            Graphics g,
            float x,
            float y,
            float w,
            float h,
            string channelLabel,
            bool dialGlow,
            bool modernDark,
            float scale)
        {
            var dialRect = new RectangleF(x, y, w, h);
            float radius = 4.5f * scale;

            using var dialPath = Theme.CreateRoundedRect(dialRect, radius);
            GraphicsState saved = g.Save();
            g.SetClip(dialPath);

            Color topFace, botFace;
            if (modernDark)
            {
                topFace = _isMuted ? Color.FromArgb(14, 16, 20) : Color.FromArgb(14, 17, 23);
                botFace = _isMuted ? Color.FromArgb(9, 10, 13) : Color.FromArgb(7, 8, 11);
            }
            else
            {
                topFace = _isMuted ? Color.FromArgb(92, 84, 68) : Color.FromArgb(242, 206, 126);
                botFace = _isMuted ? Color.FromArgb(62, 56, 46) : Color.FromArgb(184, 130, 52);
            }

            using (var faceGrad = new LinearGradientBrush(new PointF(x, y), new PointF(x, y + h), topFace, botFace))
            {
                g.FillRectangle(faceGrad, dialRect);
            }

            if (!_isMuted && dialGlow)
            {
                using var glowPath = new GraphicsPath();
                glowPath.AddEllipse(x + w * 0.08f, y + h * 0.04f, w * 0.84f, h * 0.88f);
                using var pgb = new PathGradientBrush(glowPath)
                {
                    CenterColor = modernDark
                        ? Color.FromArgb(34, 64, 178, 196)
                        : Color.FromArgb(120, 255, 245, 200),
                    SurroundColors = modernDark
                        ? [Color.FromArgb(0, 10, 14, 22)]
                        : [Color.FromArgb(0, 200, 150, 68)]
                };
                g.FillPath(pgb, glowPath);
            }

            float pivX = x + (w * 0.5f);
            float pivY = y + (h * 1.18f);
            float arcR = MathF.Min(w * 0.46f, h * 0.92f);

            const float startDeg = -136f;
            const float endDeg = -44f;
            const float zeroDeg = -68f;

            Color inkNormal = modernDark
                ? (_isMuted ? Color.FromArgb(85, 92, 110, 126) : Color.FromArgb(220, 74, 196, 192))
                : (_isMuted ? Color.FromArgb(150, 28, 24, 20) : Color.FromArgb(220, 42, 30, 18));
            Color inkRed = modernDark
                ? (_isMuted ? Color.FromArgb(100, 160, 64, 68) : Color.FromArgb(240, 238, 76, 82))
                : (_isMuted ? Color.FromArgb(145, 136, 46, 42) : Color.FromArgb(235, 198, 34, 30));
            Color tickNormal = modernDark
                ? (_isMuted ? Color.FromArgb(80, 120, 132, 148) : Color.FromArgb(185, 186, 204, 222))
                : inkNormal;

            var arcBox = new RectangleF(pivX - arcR, pivY - arcR, arcR * 2f, arcR * 2f);
            if (modernDark && !_isMuted)
            {
                using var normGlow = new Pen(Color.FromArgb(52, 74, 196, 192), 3.6f * scale);
                using var redGlow = new Pen(Color.FromArgb(62, 238, 76, 82), 4.0f * scale);
                g.DrawArc(normGlow, arcBox, startDeg, zeroDeg - startDeg);
                g.DrawArc(redGlow, arcBox, zeroDeg, endDeg - zeroDeg);
            }

            using (var normPen = new Pen(inkNormal, 1.25f * scale))
            using (var redPen = new Pen(inkRed, 2.0f * scale))
            {
                g.DrawArc(normPen, arcBox, startDeg, zeroDeg - startDeg);
                g.DrawArc(redPen, arcBox, zeroDeg, endDeg - zeroDeg);
            }

            const int ticks = 11;
            using (var majorTickPen = new Pen(tickNormal, 1.15f * scale))
            using (var minorTickPen = new Pen(tickNormal, 0.8f * scale))
            using (var redTickPen = new Pen(inkRed, 1.2f * scale))
            {
                for (int i = 0; i < ticks; i++)
                {
                    float frac = i / (float)(ticks - 1);
                    float deg = startDeg + ((endDeg - startDeg) * frac);
                    float rad = deg * (MathF.PI / 180f);
                    bool major = (i % 2 == 0);
                    bool inRed = deg >= zeroDeg;

                    float r0 = arcR - ((major ? 5.0f : 3.0f) * scale);
                    float r1 = arcR + ((major ? 1.8f : 0.8f) * scale);
                    Pen pen = inRed ? redTickPen : (major ? majorTickPen : minorTickPen);

                    g.DrawLine(
                        pen,
                        pivX + MathF.Cos(rad) * r0,
                        pivY + MathF.Sin(rad) * r0,
                        pivX + MathF.Cos(rad) * r1,
                        pivY + MathF.Sin(rad) * r1);
                }
            }

            Color chTextCol = modernDark
                ? Color.FromArgb(_isMuted ? 90 : 185, 168, 184, 206)
                : Color.FromArgb(_isMuted ? 120 : 185, 42, 30, 18);
            Color vuTextCol = modernDark
                ? Color.FromArgb(_isMuted ? 60 : 120, 128, 146, 170)
                : Color.FromArgb(_isMuted ? 85 : 135, 58, 40, 22);

            using (var chBrush = new SolidBrush(chTextCol))
            using (var vuBrush = new SolidBrush(vuTextCol))
            {
                g.DrawString(channelLabel, _vuBadgeFont, chBrush, x + (4f * scale), y + (2.5f * scale));
                g.DrawString("VU", _vuBadgeFont, vuBrush, new RectangleF(x, y + h * 0.48f, w, h * 0.28f), _centerSf);
            }

            // Unlit Peak LED base in static cache
            float ledX = x + w - (7.5f * scale);
            float ledY = y + (7f * scale);
            float ledR = 2.4f * scale;
            Color offCol = modernDark ? Color.FromArgb(140, 44, 32, 36) : Color.FromArgb(150, 96, 44, 34);
            using (var offLed = new SolidBrush(offCol))
            {
                g.FillEllipse(offLed, ledX - ledR, ledY - ledR, ledR * 2f, ledR * 2f);
            }

            g.Restore(saved);

            Color bezelCol = modernDark ? Color.FromArgb(215, 42, 48, 62) : Color.FromArgb(165, 62, 52, 34);
            using var bezelPen = new Pen(bezelCol, 1f);
            g.DrawPath(bezelPen, dialPath);
        }

        private void DrawCompactVuMeters(Graphics g, float scale, bool showPeakHold, bool showClipLed, bool dialGlow, bool modernDark)
        {
            EnsureVuFaceCache(scale, dialGlow, modernDark);
            EnsureVuDynamicPens(scale);

            if (_vuFaceCache != null)
            {
                g.DrawImageUnscaled(_vuFaceCache, 0, 0);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;

            float padX = 5f * scale;
            float padY = 4.5f * scale;
            float gap = 6f * scale;
            float dialW = (Width - (padX * 2f) - gap) * 0.5f;
            float dialH = Height - (padY * 2f);

            DrawCompactVuDynamicOverlay(g, padX, padY, dialW, dialH, _vuLeftPos, _vuLeftPeak, showClipLed && _vuLeftClipHold > 0f, showPeakHold, modernDark, scale);
            DrawCompactVuDynamicOverlay(g, padX + dialW + gap, padY, dialW, dialH, _vuRightPos, _vuRightPeak, showClipLed && _vuRightClipHold > 0f, showPeakHold, modernDark, scale);
        }

        private void DrawCompactVuDynamicOverlay(
            Graphics g,
            float x,
            float y,
            float w,
            float h,
            float needlePos,
            float peakPos,
            bool clipLit,
            bool showPeakHold,
            bool modernDark,
            float scale)
        {
            float pivX = x + (w * 0.5f);
            float pivY = y + (h * 1.18f);
            float arcR = MathF.Min(w * 0.46f, h * 0.92f);

            const float startDeg = -136f;
            const float endDeg = -44f;

            // Lit Peak LED lamp overlay (zero allocations)
            if (clipLit && !_isMuted)
            {
                float ledX = x + w - (7.5f * scale);
                float ledY = y + (7f * scale);
                float ledR = 2.4f * scale;
                g.FillEllipse(_vuLedHaloBrush, ledX - ledR * 2.1f, ledY - ledR * 2.1f, ledR * 4.2f, ledR * 4.2f);
                g.FillEllipse(_vuLedCoreBrush, ledX - ledR, ledY - ledR, ledR * 2f, ledR * 2f);
            }

            float hoodW = w * 0.24f;
            float hoodH = h * 0.16f;
            float baseR = MathF.Max(6f * scale, (pivY - (y + h)) + (hoodH * 0.55f));
            float tipR = arcR + (3.2f * scale);

            // Optional Peak-Hold trailing needle + arc pip
            if (showPeakHold && peakPos > 0.02f)
            {
                float pkDeg = startDeg + ((endDeg - startDeg) * Math.Clamp(peakPos, 0f, 1f));
                float pkRad = pkDeg * (MathF.PI / 180f);
                Pen pkPen = _isMuted ? _vuPkMutedPen! : (modernDark ? _vuPkModernPen! : _vuPkAnalogPen!);
                SolidBrush pkDot = _isMuted ? _vuPkMutedBrush : (modernDark ? _vuPkModernBrush : _vuPkAnalogBrush);
                float px0 = pivX + MathF.Cos(pkRad) * baseR;
                float py0 = pivY + MathF.Sin(pkRad) * baseR;
                float px1 = pivX + MathF.Cos(pkRad) * (arcR + 1.5f * scale);
                float py1 = pivY + MathF.Sin(pkRad) * (arcR + 1.5f * scale);
                g.DrawLine(pkPen, px0, py0, px1, py1);
                g.FillEllipse(pkDot, px1 - 1.5f * scale, py1 - 1.5f * scale, 3f * scale, 3f * scale);
            }

            // Main VU needle
            float nDeg = startDeg + ((endDeg - startDeg) * Math.Clamp(needlePos, 0f, 1f));
            float nRad = nDeg * (MathF.PI / 180f);
            float nx0 = pivX + MathF.Cos(nRad) * baseR;
            float ny0 = pivY + MathF.Sin(nRad) * baseR;
            float nx1 = pivX + MathF.Cos(nRad) * tipR;
            float ny1 = pivY + MathF.Sin(nRad) * tipR;

            if (modernDark)
            {
                if (!_isMuted)
                {
                    g.DrawLine(_vuNeedleModernGlowPen!, nx0, ny0, nx1, ny1);
                }
                g.DrawLine(_isMuted ? _vuNeedleMutedPen! : _vuNeedleModernPen!, nx0, ny0, nx1, ny1);
            }
            else
            {
                g.DrawLine(_vuNeedleAnalogShadowPen!, nx0 + 1.2f * scale, ny0 + 1.2f * scale, nx1 + 1.2f * scale, ny1 + 1.2f * scale);
                g.DrawLine(_vuNeedleAnalogPen!, nx0, ny0, nx1, ny1);
            }

            // Pivot hood clipped cleanly at bottom edge (ellipse segment, zero GraphicsPath allocation)
            float hoodX = pivX - (hoodW * 0.5f);
            float hoodY = y + h - (hoodH * 0.92f);
            g.FillPie(modernDark ? _vuHoodModernBrush : _vuHoodAnalogBrush, hoodX, hoodY, hoodW, hoodH * 1.84f, 180f, 180f);
            if (modernDark)
            {
                g.DrawArc(_vuHoodRimPen!, hoodX, hoodY, hoodW, hoodH * 1.84f, 180f, 180f);
            }
        }

        private void DrawSegmentedRow(
            Graphics g,
            float x,
            float y,
            float width,
            float height,
            float[] bands,
            float[] peaks,
            bool showPeakHold,
            bool growUpward)
        {
            if (width <= 0 || height <= 0) return;

            const float colGap = 2f;
            const float segGap = 1f;

            float colW = (width - (colGap * (Bands - 1))) / Bands;
            if (colW < 2f) colW = 2f;

            float segH = (height - (segGap * (SegmentsPerBand - 1))) / SegmentsPerBand;
            if (segH < 1.5f) segH = 1.5f;

            SolidBrush low = _isMuted ? _lowMutedBrush : _lowBrush;
            SolidBrush mid = _isMuted ? _midMutedBrush : _midBrush;
            SolidBrush high = _isMuted ? _highMutedBrush : _highBrush;
            SolidBrush peak = _isMuted ? _peakMutedBrush : _peakBrush;

            for (int b = 0; b < Bands; b++)
            {
                float bx = x + b * (colW + colGap);
                float level = Math.Clamp(bands[b], 0f, 1f);
                float peakVal = Math.Clamp(peaks[b], 0f, 1f);

                int litCount = level > 0.025f
                    ? Math.Clamp((int)MathF.Ceiling(level * SegmentsPerBand), 0, SegmentsPerBand)
                    : 0;

                int peakSeg = (showPeakHold && peakVal > 0.04f)
                    ? Math.Clamp((int)MathF.Ceiling(peakVal * SegmentsPerBand) - 1, 0, SegmentsPerBand - 1)
                    : -1;

                for (int s = 0; s < SegmentsPerBand; s++)
                {
                    float sy = growUpward
                        ? (y + height) - ((s + 1) * segH) - (s * segGap)
                        : y + (s * (segH + segGap));

                    SolidBrush brush;
                    if (s < litCount)
                    {
                        float ratio = (s + 1f) / SegmentsPerBand;
                        brush = ratio <= 0.58f ? low : ratio <= 0.86f ? mid : high;
                    }
                    else if (s == peakSeg)
                    {
                        brush = peak;
                    }
                    else
                    {
                        brush = _unlitBrush;
                    }

                    g.FillRectangle(brush, bx, sy, colW, segH);
                }
            }
        }

        private void DrawSmoothRow(
            Graphics g,
            float x,
            float y,
            float width,
            float height,
            float[] bands,
            float[] peaks,
            bool showPeakHold,
            bool growUpward)
        {
            if (width <= 0 || height <= 0) return;

            const float colGap = 2.5f;
            float colW = (width - (colGap * (Bands - 1))) / Bands;
            if (colW < 2f) colW = 2f;

            (Color lowCol, _, Color highCol, _) = GetActivePalette();
            Color bottomCol = _isMuted ? Color.FromArgb(68, lowCol) : lowCol;
            Color topCol = _isMuted ? Color.FromArgb(68, highCol) : highCol;
            SolidBrush peak = _isMuted ? _peakMutedBrush : _peakBrush;

            using var barGrad = new LinearGradientBrush(
                growUpward ? new PointF(x, y + height) : new PointF(x, y),
                growUpward ? new PointF(x, y) : new PointF(x, y + height),
                bottomCol,
                topCol);

            for (int b = 0; b < Bands; b++)
            {
                float bx = x + b * (colW + colGap);

                g.FillRectangle(_unlitBrush, bx, y, colW, height);

                float level = Math.Clamp(bands[b], 0f, 1f);
                if (level > 0.02f)
                {
                    float barH = Math.Max(2f, level * height);
                    float by = growUpward ? (y + height) - barH : y;
                    g.FillRectangle(barGrad, bx, by, colW, barH);
                }

                if (showPeakHold)
                {
                    float peakVal = Math.Clamp(peaks[b], 0f, 1f);
                    if (peakVal > 0.03f)
                    {
                        float py = growUpward
                            ? (y + height) - Math.Max(2f, peakVal * height)
                            : Math.Clamp(y + Math.Max(2f, peakVal * height) - 1.8f, y, y + height - 1.8f);
                        g.FillRectangle(peak, bx, py, colW, 1.8f);
                    }
                }
            }
        }

        private void DrawModeOverlayIfVisible(Graphics g, float scale)
        {
            long elapsed = Environment.TickCount64 - _overlayShownAtTick;
            if (elapsed < 0 || elapsed >= OverlayHoldMs + OverlayFadeMs) return;

            float alphaFactor = elapsed <= OverlayHoldMs
                ? 1f
                : 1f - ((elapsed - OverlayHoldMs) / (float)OverlayFadeMs);
            alphaFactor = Math.Clamp(alphaFactor, 0f, 1f);

            int bgAlpha = (int)(220 * alphaFactor);
            int borderAlpha = (int)(200 * alphaFactor);
            int textAlpha = (int)(245 * alphaFactor);
            if (textAlpha <= 5) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            string label = CurrentPreset.DisplayName;
            SizeF textSize = g.MeasureString(label, _overlayFont);

            float padH = 7f * scale;
            float pillW = textSize.Width + (padH * 2f);
            float pillH = Math.Max(16f * scale, textSize.Height + (3f * scale));
            float pillX = (Width - pillW) * 0.5f;
            float pillY = (Height - pillH) * 0.5f;

            var pillRect = new RectangleF(pillX, pillY, pillW, pillH);
            using var pillPath = Theme.CreateRoundedRect(pillRect, pillH * 0.45f);
            using var bgBrush = new SolidBrush(Color.FromArgb(bgAlpha, 18, 21, 27));
            using var borderPen = new Pen(Color.FromArgb(borderAlpha, Theme.AccentTeal), 1f);
            using var textBrush = new SolidBrush(Color.FromArgb(textAlpha, Theme.TextPrimary));
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };

            g.FillPath(bgBrush, pillPath);
            g.DrawPath(borderPen, pillPath);
            g.DrawString(label, _overlayFont, textBrush, pillRect, sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _vuFaceCache?.Dispose();
                _vuFaceCache = null;
                _cachedOuterPath?.Dispose();
                _cachedOuterPath = null;
                DisposeVuDynamicPens();
                _vuLedHaloBrush.Dispose();
                _vuLedCoreBrush.Dispose();
                _vuHoodModernBrush.Dispose();
                _vuHoodAnalogBrush.Dispose();
                _vuPkModernBrush.Dispose();
                _vuPkAnalogBrush.Dispose();
                _vuPkMutedBrush.Dispose();
                _centerSf.Dispose();
                _bgBrush.Dispose();
                _borderPen.Dispose();
                _dividerPen.Dispose();
                _channelFont.Dispose();
                _overlayFont.Dispose();
                _vuBadgeFont.Dispose();
                _channelBrush.Dispose();
                _unlitBrush.Dispose();
                _lowBrush.Dispose();
                _midBrush.Dispose();
                _highBrush.Dispose();
                _peakBrush.Dispose();
                _lowMutedBrush.Dispose();
                _midMutedBrush.Dispose();
                _highMutedBrush.Dispose();
                _peakMutedBrush.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

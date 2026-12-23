using System.ComponentModel;
using System.Drawing.Drawing2D;
using Soundflower.Audio;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    public enum LargeVisualizerStyle
    {
        MeshGrid = 0,
        EqualizerRings = 1,
        WavyForm = 2,
        TexturedSphere = 3,
        DotGrid = 4,
        ParticleDance = 5,
        AudioTunnel = 6,
        FrequencyHallway = 7,
        PolarCurves = 8,
        LightFall = 9,
        ClassicSpectrum = 10,
        Nostalgia = 11,
        Vectorscope = 12,
        AnalogVuMeters = 13,
        ModernVuMeters = 14,
        RadialSunburst = 15,
        AuroraBorealis = 16,
        SilkWaves = 17,
        StarfieldWarp = 18,
        SynthwaveHorizon = 19,
        DnaHelix = 20,
        FireEmbers = 21,
        DigitalRain = 22,
        Oscilloscope = 23,
        ThermalSpectrogram = 24,
        RtaMasteringAnalyzer = 25,
        AudioTerrain3D = 26
    }

    internal sealed partial class LargeVisualizerControl : Control
    {
        public static readonly string[] StyleNames =
        [
            "Mesh Grid",
            "Equalizer Rings",
            "Wavy Form",
            "Textured Sphere",
            "Dot Grid",
            "Particle Dance",
            "Audio Tunnel",
            "Frequency Hallway",
            "Polar Curves",
            "Light Fall",
            "Classic Spectrum",
            "Nostalgia",
            "Vectorscope",
            "Analog VU Meters",
            "Modern VU Meters",
            "Radial Sunburst",
            "Aurora Borealis",
            "Silk Waves",
            "Starfield Warp",
            "Synthwave Horizon",
            "DNA Double Helix",
            "Fire & Embers",
            "Digital Rain",
            "Oscilloscope (X-Y)",
            "Thermal Spectrogram",
            "RTA 1/3-Octave Analyzer",
            "3D Audio Terrain"
        ];

        private const int HistoryDepth = 24;
        private const int Bands = VisualizerFrame.SpectrumBands;
        private const long OverlayHoldMs = 1200;
        private const long OverlayFadeMs = 450;

        private readonly Direct2DRenderer _d2d = new();
        private readonly ThemedVisualizerSurface _themedSurface = new();

        // Rolling spectrum history ring buffer
        private readonly float[,] _histMono = new float[HistoryDepth, Bands];
        private readonly float[,] _histLeft = new float[HistoryDepth, Bands];
        private readonly float[,] _histRight = new float[HistoryDepth, Bands];
        private int _histHead;
        private float _histAccum;

        // Latest audio frame snapshot
        private readonly float[] _spec = new float[Bands];
        private readonly float[] _specPeaks = new float[Bands];
        private readonly float[] _specLeft = new float[Bands];
        private readonly float[] _specRight = new float[Bands];
        private readonly float[] _waveLeft = new float[VisualizerFrame.WaveformSamples];
        private readonly float[] _waveRight = new float[VisualizerFrame.WaveformSamples];
        private readonly float[] _oscLeft = new float[VisualizerFrame.OscilloscopeSamples];
        private readonly float[] _oscRight = new float[VisualizerFrame.OscilloscopeSamples];
        private int _oscSampleCount;
        private float _lastDt = 0.016f;
        private float _bass;
        private float _mid;
        private float _treble;
        private float _energy;
        private float _beat;

        // Animation clock & UI state (double accumulator wrapped periodically so multi-day runs never lose float precision)
        private const double TimeWrapPeriod = 3600.0 * Math.PI;
        private double _timeAccum;
        private float _time;
        private int _styleIndex;
        private bool _isMuted;
        private bool _isHovered;
        private bool _isFullScreen;
        private bool _isUndocked;
        private bool _isAmbientOverlay;
        private bool _isFullScreenBtnHovered;
        private bool _isMonitorBtnHovered;
        private bool _isUndockBtnHovered;
        private bool _gpuAcceleration = true;
        private OscilloscopeCrtOptions _crtOptions = OscilloscopeCrtOptions.Default;
        private LargeVisualizerOptions _largeOptions = LargeVisualizerOptions.Default;
        private long _overlayShownAtTick = -10_000;
        private string? _customOverlayText;

        // Pre-allocated geometry & particle tables (zero per-frame allocations)
        private const int MeshPlaneRows = 18;
        private const int MeshPlaneCols = 28;
        private const int MeshSphereRows = 46;
        private const int MeshSphereCols = 80;
        private readonly PointF[,] _meshPts = new PointF[MeshSphereRows, MeshSphereCols];
        private readonly float[,] _meshHeight = new float[MeshSphereRows, MeshSphereCols];
        private readonly float[,] _meshDepth = new float[MeshSphereRows, MeshSphereCols];
        private readonly PointF[] _ringPts = new PointF[64];
        private readonly PointF[] _wavePts = new PointF[32];
        private readonly PointF[] _wavePts2 = new PointF[64];
        private readonly PointF[] _wavePts3 = new PointF[64];
        private const int WavyRows = 72;
        private const int WavyCols = 96;
        private readonly float[,] _wavyHist = new float[WavyRows, WavyCols];
        private readonly float[] _wavyRowEnergy = new float[WavyRows];
        private readonly PointF[] _wavyPts = new PointF[WavyCols];
        private int _wavyHead;
        private float _wavyScrollAccum;
        private float _wavyFloorBounce;

        // Precomputed static planetary dome LUT for Mesh Grid (Sphere) — eliminates ~50,000 trig/exp calls per frame
        private readonly struct MeshSphereNode
        {
            public readonly float Nx, Ny, Nz, RadialDist, LimbTaper, CenterEnv, CraterEnv, HaloEnv, RippleFalloff, SpecFalloff, OuterMask;
            public readonly int RadialHistOffset, RadialBand;
            public MeshSphereNode(float nx, float ny, float nz, float radialDist, float limbTaper, float centerEnv, float craterEnv, float haloEnv, float rippleFalloff, float specFalloff, float outerMask, int radialHistOffset, int radialBand)
            {
                Nx = nx; Ny = ny; Nz = nz; RadialDist = radialDist; LimbTaper = limbTaper;
                CenterEnv = centerEnv; CraterEnv = craterEnv; HaloEnv = haloEnv;
                RippleFalloff = rippleFalloff; SpecFalloff = specFalloff; OuterMask = outerMask;
                RadialHistOffset = radialHistOffset; RadialBand = radialBand;
            }
        }
        private static readonly MeshSphereNode[,] MeshSphereLut = BuildMeshSphereLut();
        private static readonly float[] MeshSphereHorizonBoost = BuildMeshSphereHorizonBoost();

        private static MeshSphereNode[,] BuildMeshSphereLut()
        {
            const float latFar = -0.17f;
            const float latNear = 0.36f;
            const float lonHalfSpan = 0.56f;
            const float latCenter = -0.025f;
            var lut = new MeshSphereNode[MeshSphereRows, MeshSphereCols];
            for (int r = 0; r < MeshSphereRows; r++)
            {
                float zn = r / (float)(MeshSphereRows - 1);
                float lat = latFar + ((latNear - latFar) * zn);
                float cosLat = MathF.Cos(lat);
                float sinLat = MathF.Sin(lat);
                float limbTaper = MathF.Min(1f, (zn * 5.0f) + 0.12f);
                for (int c = 0; c < MeshSphereCols; c++)
                {
                    float xn = ((c / (float)(MeshSphereCols - 1)) * 2f) - 1f;
                    float lon = xn * lonHalfSpan;
                    float nx = MathF.Sin(lon) * cosLat;
                    float ny = MathF.Cos(lon) * cosLat;
                    float nz = sinLat;
                    float dLon = lon * 1.08f;
                    float dLat = (lat - latCenter) * 1.15f;
                    float radialDist = MathF.Sqrt((dLon * dLon) + (dLat * dLat));
                    float normDist = Math.Clamp(radialDist / 0.56f, 0f, 1f);
                    int histOff = Math.Clamp((int)(normDist * (HistoryDepth - 1)), 0, HistoryDepth - 1);
                    int band = Math.Clamp((int)(normDist * (Bands - 1)), 0, Bands - 1);
                    float centerEnv = MathF.Exp(-(radialDist * radialDist) / 0.0052f);
                    float cDiff = (radialDist - 0.105f) / 0.032f;
                    float craterEnv = MathF.Exp(-(cDiff * cDiff)) * 0.24f;
                    float hDiff = (radialDist - 0.195f) / 0.068f;
                    float haloEnv = MathF.Exp(-(hDiff * hDiff));
                    float rippleFalloff = MathF.Exp(-radialDist * 1.20f);
                    float specFalloff = MathF.Exp(-radialDist * 1.05f) * 0.28f;
                    float outerMask = 0.35f + (0.65f * (1f - MathF.Exp(-radialDist * 5.5f)));
                    lut[r, c] = new MeshSphereNode(nx, ny, nz, radialDist, limbTaper, centerEnv, craterEnv, haloEnv, rippleFalloff, specFalloff, outerMask, histOff, band);
                }
            }
            return lut;
        }

        private static float[] BuildMeshSphereHorizonBoost()
        {
            var arr = new float[MeshSphereRows];
            for (int r = 0; r < MeshSphereRows; r++)
            {
                float zn = r / (float)(MeshSphereRows - 1);
                arr[r] = MathF.Pow(1f - zn, 1.45f);
            }
            return arr;
        }

        // Geodesic Textured Sphere 3D wireframe-over-black-core renderer (lazily instantiated on first use)
        private TexturedSphereRenderer? _texturedSphere;

        // Particle Dance state (pre-allocated up to Dense 200)
        private const int DanceCount = 200;
        private readonly float[] _pAngle = new float[DanceCount];
        private readonly float[] _pRadius = new float[DanceCount];
        private readonly float[] _pSpeed = new float[DanceCount];
        private readonly float[] _pSize = new float[DanceCount];
        private readonly float[] _pPhase = new float[DanceCount];
        private readonly float[] _pDepth = new float[DanceCount];

        // Audio Tunnel state
        private const int TunnelCount = 360;
        private readonly float[] _tZ = new float[TunnelCount];
        private readonly float[] _tArm = new float[TunnelCount];
        private readonly float[] _tJitter = new float[TunnelCount];
        private readonly float[] _tSize = new float[TunnelCount];

        // Polar Curves starfield
        private const int StarCount = 70;
        private readonly float[] _starX = new float[StarCount];
        private readonly float[] _starY = new float[StarCount];
        private readonly float[] _starAlpha = new float[StarCount];

        // Light Fall streams (pre-allocated up to Dense 120)
        private const int FallCount = 120;
        private readonly float[] _fallX = new float[FallCount];
        private readonly float[] _fallSpeed = new float[FallCount];
        private readonly float[] _fallPhase = new float[FallCount];
        private readonly float[] _fallHue = new float[FallCount];

        // Fallback GDI+ fonts
        private readonly Font _overlayFont = new("Segoe UI Semibold", 8.2f, FontStyle.Regular);
        private readonly Font _captionFont = new("Segoe UI", 7.4f, FontStyle.Regular);

        public event EventHandler? VisualizerStyleChanged;
        public event EventHandler? FullScreenToggleRequested;
        public event EventHandler? UndockToggleRequested;
        public event EventHandler? SwitchMonitorRequested;
        public event EventHandler? BackendChanged;

        public static int StyleCount => StyleNames.Length;

        public DirectXBackendMode ActiveBackend => _d2d.BackendMode;

        public string ActiveBackendName => _d2d.BackendDisplayName;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool GpuAcceleration
        {
            get => _gpuAcceleration;
            set
            {
                if (_gpuAcceleration != value)
                {
                    _gpuAcceleration = value;
                    _d2d.ReleaseDeviceResources();
                    if (IsHandleCreated && Visible)
                    {
                        _d2d.EnsureTarget(Handle, Width, Height, _gpuAcceleration, DeviceDpi / 96f);
                        BackendChanged?.Invoke(this, EventArgs.Empty);
                    }
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public OscilloscopeCrtOptions CrtOptions
        {
            get => _crtOptions;
            set
            {
                if (_crtOptions != value)
                {
                    bool clearBurnIn = _crtOptions.BurnInEnabled && !value.BurnInEnabled;
                    _crtOptions = value;
                    if (clearBurnIn && _oscBurnIn != null)
                    {
                        Array.Clear(_oscBurnIn);
                    }
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public LargeVisualizerOptions LargeOptions
        {
            get => _largeOptions;
            set
            {
                if (_largeOptions != value)
                {
                    _largeOptions = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsFullScreen
        {
            get => _isFullScreen;
            set
            {
                if (_isFullScreen != value)
                {
                    _isFullScreen = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsUndocked
        {
            get => _isUndocked;
            set
            {
                if (_isUndocked != value)
                {
                    _isUndocked = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsAmbientOverlay
        {
            get => _isAmbientOverlay;
            set
            {
                if (_isAmbientOverlay != value)
                {
                    _isAmbientOverlay = value;
                    Invalidate();
                }
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int StyleIndex
        {
            get => _styleIndex;
            set
            {
                int normalized = ((value % StyleNames.Length) + StyleNames.Length) % StyleNames.Length;
                if (_styleIndex != normalized)
                {
                    _styleIndex = normalized;
                    ReleaseInactiveStyleBuffers(CurrentStyle);
                    if (CurrentStyle == LargeVisualizerStyle.Oscilloscope)
                    {
                        ResetOscilloscopePhosphor();
                    }
                    Invalidate();
                }
            }
        }

        public LargeVisualizerStyle CurrentStyle => (LargeVisualizerStyle)_styleIndex;

        public string CurrentStyleName => StyleNames[_styleIndex];

        public bool IsOverlayActive => (Environment.TickCount64 - _overlayShownAtTick) < (OverlayHoldMs + OverlayFadeMs);

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted != value)
                {
                    _isMuted = value;
                    if (IsHandleCreated && Visible)
                    {
                        if (!RenderDirectXFrame())
                        {
                            Invalidate();
                        }
                    }
                    else
                    {
                        Invalidate();
                    }
                }
            }
        }

        public LargeVisualizerControl()
        {
            // Direct2D owns the HWND swapchain; omit OptimizedDoubleBuffer so WinForms GDI doesn't blit over DirectX
            SetStyle(
                ControlStyles.Opaque |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = Color.FromArgb(6, 7, 10);
            Size = new Size(462, 220);

            InitializeProceduralTables();
            InitializeExtraProceduralTables();
        }

        private void InitializeProceduralTables()
        {
            var rng = new Random(4242);

            for (int i = 0; i < DanceCount; i++)
            {
                _pAngle[i] = (float)(rng.NextDouble() * Math.PI * 2.0);
                _pRadius[i] = 0.06f + (float)Math.Pow(rng.NextDouble(), 0.72) * 0.88f;
                _pSpeed[i] = (rng.NextDouble() > 0.5 ? 1f : -1f) * (0.25f + (float)rng.NextDouble() * 0.75f);
                _pSize[i] = 1.6f + (float)Math.Pow(rng.NextDouble(), 1.9) * 8.5f;
                _pPhase[i] = (float)(rng.NextDouble() * Math.PI * 2.0);
                _pDepth[i] = 0.25f + (float)rng.NextDouble() * 0.75f;
            }

            for (int i = 0; i < TunnelCount; i++)
            {
                _tZ[i] = 0.02f + (float)rng.NextDouble() * 0.98f;
                _tArm[i] = i % 3;
                bool isScatter = (i % 5) == 0;
                _tJitter[i] = ((float)rng.NextDouble() - 0.5f) * (isScatter ? 1.85f : 0.26f);
                _tSize[i] = 0.55f + (float)rng.NextDouble() * 1.15f;
            }

            for (int i = 0; i < StarCount; i++)
            {
                _starX[i] = (float)rng.NextDouble();
                _starY[i] = (float)rng.NextDouble();
                _starAlpha[i] = 0.2f + (float)rng.NextDouble() * 0.8f;
            }

            for (int i = 0; i < FallCount; i++)
            {
                _fallX[i] = ((i / (float)(FallCount - 1)) * 2f) - 1f;
                _fallSpeed[i] = 0.45f + (float)rng.NextDouble() * 1.15f;
                _fallPhase[i] = (float)rng.NextDouble();
                _fallHue[i] = (float)rng.NextDouble();
            }
        }

        public void CycleStyle()
        {
            SelectStyle(_styleIndex + 1, showOverlay: true);
        }

        public void SelectStyle(int index, bool showOverlay = true)
        {
            _styleIndex = ((index % StyleNames.Length) + StyleNames.Length) % StyleNames.Length;
            if (CurrentStyle == LargeVisualizerStyle.Oscilloscope)
            {
                ResetOscilloscopePhosphor();
            }
            if (showOverlay)
            {
                _customOverlayText = null;
                _overlayShownAtTick = Environment.TickCount64;
            }
            Invalidate();
            VisualizerStyleChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ShowTransientNotice(string message)
        {
            _customOverlayText = message;
            _overlayShownAtTick = Environment.TickCount64;
            Invalidate();
        }

        public void UpdateFrame(float deltaSeconds, VisualizerFrame frame)
        {
            float dt = Math.Clamp(deltaSeconds, 0.002f, 0.1f);
            float speedMul = _largeOptions.SpeedMultiplier;
            float gain = _largeOptions.SensitivityGain;
            bool mirror = _largeOptions.MirrorSymmetryEnabled;

            _lastDt = dt;
            _timeAccum += dt * speedMul * (0.65 + MathF.Min(1.2f, frame.Energy * gain) * 1.35);
            if (_timeAccum >= TimeWrapPeriod)
            {
                _timeAccum -= TimeWrapPeriod;
            }
            _time = (float)_timeAccum;

            for (int b = 0; b < Bands; b++)
            {
                int src = mirror
                    ? (b < (Bands / 2) ? ((Bands / 2 - 1 - b) * 2) : ((b - (Bands / 2)) * 2))
                    : b;
                src = Math.Clamp(src, 0, Bands - 1);

                _spec[b] = Math.Clamp(frame.Spectrum[src] * gain, 0f, 1f);
                _specPeaks[b] = Math.Clamp(frame.SpectrumPeaks[src] * gain, 0f, 1f);
                _specLeft[b] = Math.Clamp(frame.LeftSpectrum[src] * gain, 0f, 1f);
                _specRight[b] = Math.Clamp(frame.RightSpectrum[src] * gain, 0f, 1f);
            }

            if (MathF.Abs(gain - 1f) < 0.01f)
            {
                Array.Copy(frame.LeftWave, _waveLeft, VisualizerFrame.WaveformSamples);
                Array.Copy(frame.RightWave, _waveRight, VisualizerFrame.WaveformSamples);
            }
            else
            {
                for (int i = 0; i < VisualizerFrame.WaveformSamples; i++)
                {
                    _waveLeft[i] = Math.Clamp(frame.LeftWave[i] * gain, -1f, 1f);
                    _waveRight[i] = Math.Clamp(frame.RightWave[i] * gain, -1f, 1f);
                }
            }

            LargeVisualizerStyle activeStyle = CurrentStyle;

            if (activeStyle == LargeVisualizerStyle.Oscilloscope)
            {
                _oscSampleCount = Math.Clamp(frame.OscSampleCount, 0, VisualizerFrame.OscilloscopeSamples);
                if (_oscSampleCount > 0)
                {
                    Array.Copy(frame.OscLeft, _oscLeft, _oscSampleCount);
                    Array.Copy(frame.OscRight, _oscRight, _oscSampleCount);
                }
            }
            else
            {
                _oscSampleCount = 0;
            }

            _bass = Math.Clamp(frame.Bass * gain, 0f, 1.25f);
            _mid = Math.Clamp(frame.Mid * gain, 0f, 1.25f);
            _treble = Math.Clamp(frame.Treble * gain, 0f, 1.25f);
            _energy = Math.Clamp(frame.Energy * gain, 0f, 1.25f);
            _beat = _largeOptions.BeatReactivityEnabled ? Math.Clamp(frame.BeatImpulse * gain, 0f, 1.35f) : 0f;

            // Only advance rolling history buffer for styles that read it
            if (activeStyle is LargeVisualizerStyle.MeshGrid
                or LargeVisualizerStyle.EqualizerRings
                or LargeVisualizerStyle.DotGrid
                or LargeVisualizerStyle.FrequencyHallway
                or LargeVisualizerStyle.Nostalgia
                or LargeVisualizerStyle.SynthwaveHorizon)
            {
                _histAccum += dt * speedMul;
                if (_histAccum >= 0.032f)
                {
                    _histAccum = 0f;
                    _histHead = (_histHead - 1 + HistoryDepth) % HistoryDepth;
                    for (int b = 0; b < Bands; b++)
                    {
                        _histMono[_histHead, b] = _spec[b];
                        _histLeft[_histHead, b] = _specLeft[b];
                        _histRight[_histHead, b] = _specRight[b];
                    }
                }
            }

            // Continuous back-to-front 3D waterfall buffer for Wavy Form
            if (activeStyle == LargeVisualizerStyle.WavyForm)
            {
                float targetBounce = Math.Clamp((_bass * 0.72f) + (_beat * 0.58f) + (_energy * 0.28f), 0f, 1.35f);
                float bounceRate = targetBounce > _wavyFloorBounce ? 26f : 11f;
                _wavyFloorBounce += (targetBounce - _wavyFloorBounce) * MathF.Min(1f, dt * bounceRate);

                float wavyRate = (60f + (_bass * 26f) + (_beat * 20f)) * speedMul;
                _wavyScrollAccum += dt * wavyRate;
                int pushSteps = Math.Min(6, (int)_wavyScrollAccum);
                _wavyScrollAccum -= (int)_wavyScrollAccum;
                for (int sStep = 0; sStep < pushSteps; sStep++)
                {
                    PushWavyFormRow();
                }
            }
            else if (activeStyle == LargeVisualizerStyle.AudioTunnel)
            {
                float tunnelSpeed = (0.38f + _bass * 0.95f + _beat * 0.55f) * dt * speedMul;
                bool reverseTunnel = _largeOptions.CustomToggleB;
                for (int i = 0; i < TunnelCount; i++)
                {
                    float step = tunnelSpeed * (0.7f + 0.3f * _tSize[i]);
                    if (reverseTunnel)
                    {
                        _tZ[i] += step;
                        if (_tZ[i] >= 1.0f) _tZ[i] -= 0.98f;
                    }
                    else
                    {
                        _tZ[i] -= step;
                        if (_tZ[i] <= 0.02f) _tZ[i] += 0.98f;
                    }
                }
            }

            UpdateExtraStyleState(dt);

            // Direct immediate render on DirectX HWND avoids WM_PAINT coalescing latency for silky 60+ FPS
            if (IsHandleCreated && Visible && Width > 0 && Height > 0)
            {
                if (!RenderDirectXFrame())
                {
                    Invalidate();
                }
            }
        }

        public bool RenderDirectXFrame()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return false;

            DirectXBackendMode prevBackend = _d2d.BackendMode;
            if (!_d2d.EnsureTarget(Handle, Width, Height, _gpuAcceleration, DeviceDpi / 96f))
            {
                return false;
            }

            if (_d2d.BackendMode != prevBackend)
            {
                BackendChanged?.Invoke(this, EventArgs.Empty);
            }

            // Skip GPU work cleanly while monitor is asleep or workstation is locked
            if (_d2d.IsWindowOccluded())
            {
                return true;
            }

            if (!_d2d.BeginDraw())
            {
                return false;
            }

            try
            {
                RenderScene(_d2d, Width, Height);
            }
            finally
            {
                _d2d.EndDraw();
            }

            return true;
        }

        private void ResetOscilloscopePhosphor()
        {
            if (_oscCore != null) Array.Clear(_oscCore);
            if (_oscBurnIn != null) Array.Clear(_oscBurnIn);
            if (_oscBloom != null) Array.Clear(_oscBloom);
            _oscHasPrev = false;
        }

        public void ReleaseGpuResources()
        {
            _d2d.ReleaseDeviceResources();
            ReleaseAllStyleBuffers();
        }

        private void ReleaseInactiveStyleBuffers(LargeVisualizerStyle activeStyle)
        {
            if (activeStyle != LargeVisualizerStyle.Oscilloscope)
            {
                ReleaseOscilloscopeBuffers();
            }
            if (activeStyle != LargeVisualizerStyle.TexturedSphere)
            {
                _texturedSphere?.ReleaseBuffers();
            }
            if (activeStyle is not (LargeVisualizerStyle.AnalogVuMeters or LargeVisualizerStyle.ModernVuMeters))
            {
                _studioVu?.ReleaseBuffers();
            }
            if (activeStyle != LargeVisualizerStyle.RtaMasteringAnalyzer)
            {
                _proVisualizers?.ReleaseBuffers();
            }
        }

        private void ReleaseAllStyleBuffers()
        {
            ReleaseOscilloscopeBuffers();
            _texturedSphere?.ReleaseBuffers();
            _studioVu?.ReleaseBuffers();
            _proVisualizers?.ReleaseBuffers();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                // Release GPU swapchain, VRAM, and large renderer caches while hidden or minimized to tray
                ReleaseGpuResources();
            }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            _d2d.ReleaseDeviceResources();
            base.OnHandleDestroyed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHandleCreated && Width > 0 && Height > 0)
            {
                _d2d.EnsureTarget(Handle, Width, Height, _gpuAcceleration, DeviceDpi / 96f);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // No-op: DirectX clears the full surface each frame
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (RenderDirectXFrame())
            {
                return;
            }

            // Automatic double-buffered GDI+ fallback if DirectX is unavailable
            using var buf = BufferedGraphicsManager.Current.Allocate(e.Graphics, ClientRectangle);
            var surface = new GdiVisualizerSurface(buf.Graphics, _overlayFont, _captionFont);
            RenderScene(surface, Width, Height);
            buf.Render(e.Graphics);
        }

        protected override void OnPrint(PaintEventArgs e)
        {
            // Supports DrawToBitmap / WM_PRINT cleanly via the shared IVisualizerSurface renderer
            var surface = new GdiVisualizerSurface(e.Graphics, _overlayFont, _captionFont);
            RenderScene(surface, Width, Height);
        }

        private RectangleF GetFullScreenButtonRect()
        {
            float scale = DeviceDpi / 96f;
            float size = (_isFullScreen ? 30f : 22f) * scale;
            float margin = (_isFullScreen ? 14f : 7f) * scale;
            return new RectangleF(Width - size - margin, margin, size, size);
        }

        private RectangleF GetSwitchMonitorButtonRect()
        {
            float scale = DeviceDpi / 96f;
            RectangleF fsRect = GetFullScreenButtonRect();
            float gap = 8f * scale;
            return new RectangleF(fsRect.X - fsRect.Width - gap, fsRect.Y, fsRect.Width, fsRect.Height);
        }

        private RectangleF GetUndockButtonRect()
        {
            float scale = DeviceDpi / 96f;
            RectangleF fsRect = GetFullScreenButtonRect();
            float gap = 6f * scale;
            return new RectangleF(fsRect.X - fsRect.Width - gap, fsRect.Y, fsRect.Width, fsRect.Height);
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
            _isFullScreenBtnHovered = false;
            _isMonitorBtnHovered = false;
            _isUndockBtnHovered = false;
            Cursor = Cursors.Default;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool overFs = GetFullScreenButtonRect().Contains(e.Location);
            bool overMon = _isFullScreen && GetSwitchMonitorButtonRect().Contains(e.Location);
            bool overUndock = !_isFullScreen && GetUndockButtonRect().Contains(e.Location);

            if (overFs != _isFullScreenBtnHovered || overMon != _isMonitorBtnHovered || overUndock != _isUndockBtnHovered)
            {
                _isFullScreenBtnHovered = overFs;
                _isMonitorBtnHovered = overMon;
                _isUndockBtnHovered = overUndock;
                Cursor = (overFs || overMon || overUndock) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                CycleStyle();
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (_isFullScreen && GetSwitchMonitorButtonRect().Contains(e.Location))
                {
                    SwitchMonitorRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }

                if (!_isFullScreen && GetUndockButtonRect().Contains(e.Location))
                {
                    UndockToggleRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }

                if (GetFullScreenButtonRect().Contains(e.Location))
                {
                    FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }

            base.OnMouseDown(e);
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            Point pt = PointToClient(Cursor.Position);
            if (GetFullScreenButtonRect().Contains(pt)
                || (_isFullScreen && GetSwitchMonitorButtonRect().Contains(pt))
                || (!_isFullScreen && GetUndockButtonRect().Contains(pt)))
            {
                return;
            }

            base.OnDoubleClick(e);
            FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
        }

        private void RenderScene(IVisualizerSurface s, float w, float h)
        {
            if (w <= 1f || h <= 1f) return;

            float rs = Math.Clamp(MathF.Min(w / 462f, h / 220f), 1f, 3.0f);
            s.SetAntialias(true);
            s.Clear(6, 7, 10);

            bool applyThemeSurface =
                (_largeOptions.ColorTheme != LargeVisualizerColorTheme.StyleNative || _largeOptions.HighGlowEnabled)
                && CurrentStyle != LargeVisualizerStyle.Oscilloscope
                && CurrentStyle != LargeVisualizerStyle.AnalogVuMeters
                && CurrentStyle != LargeVisualizerStyle.ModernVuMeters;

            IVisualizerSurface drawSurf = s;
            if (applyThemeSurface)
            {
                _themedSurface.Configure(s, _largeOptions.ColorTheme, _largeOptions.HighGlowEnabled);
                drawSurf = _themedSurface;
            }

            switch (CurrentStyle)
            {
                case LargeVisualizerStyle.MeshGrid:
                    DrawMeshGrid(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.EqualizerRings:
                    DrawEqualizerRings(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.WavyForm:
                    DrawWavyForm(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.TexturedSphere:
                    DrawTexturedSphere(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.DotGrid:
                    DrawDotGrid(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.ParticleDance:
                    DrawParticleDance(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.AudioTunnel:
                    DrawAudioTunnel(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.FrequencyHallway:
                    DrawFrequencyHallway(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.PolarCurves:
                    DrawPolarCurves(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.LightFall:
                    DrawLightFall(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.ClassicSpectrum:
                    DrawClassicSpectrum(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.Nostalgia:
                    DrawNostalgia(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.Vectorscope:
                    DrawVectorscope(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.AnalogVuMeters:
                    DrawAnalogVuMeters(s, w, h, rs, modernDark: false);
                    break;
                case LargeVisualizerStyle.ModernVuMeters:
                    DrawAnalogVuMeters(s, w, h, rs, modernDark: true);
                    break;
                case LargeVisualizerStyle.RadialSunburst:
                    DrawRadialSunburst(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.AuroraBorealis:
                    DrawAuroraBorealis(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.SilkWaves:
                    DrawSilkWaves(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.StarfieldWarp:
                    DrawStarfieldWarp(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.SynthwaveHorizon:
                    DrawSynthwaveHorizon(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.DnaHelix:
                    DrawDnaHelix(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.FireEmbers:
                    DrawFireEmbers(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.DigitalRain:
                    DrawDigitalRain(drawSurf, w, h, rs);
                    break;
                case LargeVisualizerStyle.Oscilloscope:
                    DrawOscilloscopeXY(s, w, h, rs);
                    break;
                case LargeVisualizerStyle.ThermalSpectrogram:
                    (_proVisualizers ??= new ProVisualizersRenderer()).RenderThermalSpectrogram(s, w, h, rs, _largeOptions);
                    break;
                case LargeVisualizerStyle.RtaMasteringAnalyzer:
                    (_proVisualizers ??= new ProVisualizersRenderer()).RenderRtaAnalyzer(drawSurf, w, h, rs, _largeOptions);
                    break;
                case LargeVisualizerStyle.AudioTerrain3D:
                    (_proVisualizers ??= new ProVisualizersRenderer()).RenderAudioTerrain3D(s, w, h, rs, _time, _energy, _largeOptions);
                    break;
            }

            if (_isMuted)
            {
                s.FillRect(0, 0, w, h, Color.FromArgb(135, 10, 12, 16));
                DrawMutedIconOverlay(s, w, h, rs);
            }

            if (!_isAmbientOverlay)
            {
                DrawHoverCaption(s, w, h);
                DrawFullScreenButton(s);
                DrawModeOverlayIfVisible(s, w, h);

                if (!_isFullScreen)
                {
                    s.DrawRoundedRect(0.5f, 0.5f, w - 1f, h - 1f, 6f, Theme.BorderSubtle, 1f);
                }
            }
        }

        // 1. MESH GRID: 3D perspective rippling wireframe terrain (Plane) OR low-orbit planetary horizon (Sphere)
        private void DrawMeshGrid(IVisualizerSurface s, float w, float h, float rs)
        {
            float waveHeightMul = _largeOptions.CustomMode3 switch
            {
                0 => 0.55f,
                2 => 1.60f,
                3 => 2.20f,
                _ => 1.0f
            };
            bool rippleEnabled = _largeOptions.CustomToggleA;
            int meshMode = _largeOptions.CustomMode;  // 0 = Wireframe Grid, 1 = Horizontal Lines, 2 = Cross-Mesh Peaks
            bool sphereShape = _largeOptions.CustomMode2 == 1;

            if (sphereShape)
            {
                DrawMeshSphere(s, w, h, rs, meshMode, waveHeightMul, rippleEnabled);
                return;
            }

            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(14, 10, 42), Color.FromArgb(4, 4, 10));

            const int rows = MeshPlaneRows;
            const int cols = MeshPlaneCols;
            float cx = w * 0.5f;
            float horizonY = h * 0.14f;
            float audioDrive = Math.Clamp((_energy * 0.75f) + (_bass * 0.65f), 0f, 1.35f);

            for (int r = 0; r < rows; r++)
            {
                float zn = r / (float)(rows - 1);
                float persp = 0.28f + (zn * zn * 0.88f);
                float baseY = horizonY + (MathF.Pow(zn, 1.38f) * (h * 0.92f));
                int histRow = (_histHead + ((rows - 1 - r) % HistoryDepth)) % HistoryDepth;

                for (int c = 0; c < cols; c++)
                {
                    float xn = ((c / (float)(cols - 1)) * 2f) - 1f;
                    float distFromCenter = MathF.Sqrt((xn * xn) + ((zn - 0.42f) * (zn - 0.42f) * 2.2f));

                    int band = Math.Clamp((int)(MathF.Abs(xn) * (Bands - 1)), 0, Bands - 1);
                    float specVal = _histMono[histRow, band];

                    float centerEnv = MathF.Exp(-(distFromCenter * distFromCenter) * 9.5f);
                    float centerPeak = centerEnv * ((_bass * 0.95f) + (specVal * 0.45f));

                    float rippleTerm = 0f;
                    if (rippleEnabled && audioDrive > 0.005f)
                    {
                        float ripple = MathF.Sin((distFromCenter * 15f) - (_time * 4.5f)) * 0.5f + 0.5f;
                        float peakEnvelope = MathF.Exp(-distFromCenter * 1.85f);
                        rippleTerm = ripple * ripple * peakEnvelope * ((specVal * 0.65f) + (_bass * 0.75f));
                    }

                    float rawElev = (specVal * 0.55f + rippleTerm + centerPeak) * (0.45f + 0.55f * (1f - zn * 0.35f));
                    float elevation = rawElev * waveHeightMul;

                    float px = cx + (xn * w * 0.72f * persp);
                    float py = baseY - (elevation * h * 0.34f * (0.4f + 0.6f * persp));

                    _meshPts[r, c] = new PointF(px, py);
                    // Shared color reactivity scale with Sphere: deep violet valleys -> ice-cyan crests -> neon chartreuse-lime peaks
                    _meshHeight[r, c] = MathF.Max(0f, (rawElev * 0.82f) + (centerPeak * 0.52f) + (rippleTerm * 0.32f));
                }
            }

            for (int r = 0; r < rows; r++)
            {
                float zn = r / (float)(rows - 1);
                float horizonBoost = MathF.Pow(1f - zn, 1.45f);
                float stroke = (0.85f + zn * 0.55f) * rs;
                for (int c = 0; c < cols - 1; c++)
                {
                    float elev = (_meshHeight[r, c] + _meshHeight[r, c + 1]) * 0.5f;
                    Color lineCol = MeshSphereColor(elev, horizonBoost);
                    PointF a = _meshPts[r, c];
                    PointF b = _meshPts[r, c + 1];
                    s.DrawLine(a.X, a.Y, b.X, b.Y, lineCol, stroke);

                    if (meshMode != 1 && r < rows - 1)
                    {
                        PointF d = _meshPts[r + 1, c];
                        float vElev = (_meshHeight[r, c] + _meshHeight[r + 1, c]) * 0.5f;
                        Color vCol = MeshSphereColor(vElev, horizonBoost);
                        s.DrawLine(a.X, a.Y, d.X, d.Y, vCol, stroke);
                        if (meshMode == 2)
                        {
                            PointF diag = _meshPts[r + 1, c + 1];
                            float dElev = (_meshHeight[r, c] + _meshHeight[r + 1, c + 1]) * 0.5f;
                            Color dCol = MeshSphereColor(dElev, horizonBoost);
                            s.DrawLine(a.X, a.Y, diag.X, diag.Y, Color.FromArgb((int)(dCol.A * 0.82f), dCol.R, dCol.G, dCol.B), stroke * 0.78f);
                        }
                    }
                }

                // Close the far-right vertical edge cleanly so left and right grid boundaries are symmetric
                if (meshMode != 1 && r < rows - 1)
                {
                    PointF ra = _meshPts[r, cols - 1];
                    PointF rd = _meshPts[r + 1, cols - 1];
                    float rElev = (_meshHeight[r, cols - 1] + _meshHeight[r + 1, cols - 1]) * 0.5f;
                    s.DrawLine(ra.X, ra.Y, rd.X, rd.Y, MeshSphereColor(rElev, horizonBoost), stroke);
                }
            }
        }

        private void DrawMeshSphere(IVisualizerSurface s, float w, float h, float rs, int meshMode, float waveHeightMul, bool rippleEnabled)
        {
            // Pitch-black deep-space sky (matches vizz.fm Mesh Grid planetary horizon)
            s.Clear(1, 1, 3);

            const int rows = MeshSphereRows;
            const int cols = MeshSphereCols;
            float cx = w * 0.5f;

            // Low-orbit 3D camera looking cleanly across the curved upper hemisphere (zero fold-over past tangent limb)
            const float planetRadius = 4.2f;
            const float camY = 0.80f;
            const float camZ = 2.55f;
            const float camPitch = 0.225f;
            float cosP = MathF.Cos(camPitch);
            float sinP = MathF.Sin(camPitch);
            float focal = MathF.Max(w * 0.86f, h * 1.48f);
            float screenCenterY = h * 0.42f;

            float audioDrive = Math.Clamp((_energy * 0.75f) + (_bass * 0.65f), 0f, 1.35f);
            bool doRipple = rippleEnabled && audioDrive > 0.005f;
            float peakCrestY = h;
            float leftEdgeY = h;
            float rightEdgeY = h;
            float timeRipple = _time * 4.8f;
            float timeH1 = _time * 2.6f;
            float timeH2 = _time * 1.8f;
            float timeH3 = _time * 3.4f;
            float radialScale = 0.108f * waveHeightMul;
            float bassAndTreble = (_bass * 0.68f) + (_treble * 0.38f);
            float audioDriveScaled = audioDrive * 0.28f;
            float bass115 = _bass * 1.15f;
            float bass062 = _bass * 0.62f;
            float mid034 = _mid * 0.34f;

            for (int r = 0; r < rows; r++)
            {
                float r287 = r * 2.87f;
                float r211 = r * 2.11f;
                float r419 = r * 4.19f;
                float zn = r / (float)(rows - 1);

                for (int c = 0; c < cols; c++)
                {
                    ref readonly MeshSphereNode node = ref MeshSphereLut[r, c];

                    int radialHistRow = (_histHead + node.RadialHistOffset) % HistoryDepth;
                    float radialSpec = _histMono[radialHistRow, node.RadialBand];

                    float centerPeak = node.CenterEnv * (bass115 + (radialSpec * 0.50f));

                    float haloRing = 0f;
                    float outerRipples = 0f;
                    float craterDip = 0f;
                    if (doRipple)
                    {
                        float ringWave = 0.5f + (0.5f * MathF.Sin((node.RadialDist * 30f) - timeRipple));
                        float crispRing = ringWave * ringWave;
                        craterDip = node.CraterEnv * audioDrive;
                        haloRing = node.HaloEnv * (0.52f + (0.48f * crispRing)) * ((radialSpec * 0.85f) + bass062);
                        outerRipples = crispRing * node.RippleFalloff * ((radialSpec * 0.68f) + mid034);
                    }

                    float h1 = MathF.Sin((c * 1.93f) + r287 - timeH1);
                    float h2 = MathF.Cos((c * 3.17f) - r211 + timeH2);
                    float h3 = MathF.Sin((c * 4.73f) + r419 + timeH3);
                    float spike = (h1 * h2) + (0.50f * h3);
                    float detailJagged = spike * ((radialSpec * 0.42f) + audioDriveScaled) * node.OuterMask;
                    float centerSpikes = spike > 0f ? (spike * node.CenterEnv * bassAndTreble) : 0f;

                    float rawElev = (radialSpec * node.SpecFalloff)
                                  + centerPeak + haloRing + outerRipples + detailJagged + centerSpikes - craterDip;
                    float radial = planetRadius + (rawElev * radialScale * node.LimbTaper);

                    float wx = node.Nx * radial;
                    float wy = (node.Ny * radial) - planetRadius;
                    float wz = node.Nz * radial;

                    float dy = wy - camY;
                    float dz = camZ - wz;
                    if (dz < 0.15f) dz = 0.15f;

                    float ry = (dy * cosP) + (dz * sinP);
                    float rz = (-dy * sinP) + (dz * cosP);
                    if (rz < 0.15f) rz = 0.15f;

                    float proj = focal / rz;
                    float sx = cx + (wx * proj);
                    float sy = screenCenterY - (ry * proj);
                    _meshPts[r, c] = new PointF(sx, sy);

                    float cyanRidge = detailJagged > 0f ? (detailJagged * 0.85f) : 0f;
                    float colorElev = (rawElev * 0.64f) + cyanRidge + (haloRing * 0.45f) + (centerPeak * 0.58f) + (centerSpikes * 0.55f);
                    _meshHeight[r, c] = colorElev > 0f ? colorElev : 0f;
                    _meshDepth[r, c] = zn;

                    if (c == cols / 2 && sy < peakCrestY) peakCrestY = sy;
                    if (r == 0 && c == 0) leftEdgeY = sy;
                    if (r == 0 && c == cols - 1) rightEdgeY = sy;
                }
            }

            // Twinkling deep-space stars strictly ABOVE the curved planetary horizon silhouette
            float edgeY = (leftEdgeY + rightEdgeY) * 0.5f;
            for (int i = 0; i < StarCount; i++)
            {
                float sx = _starX[i] * w;
                float sy = _starY[i] * h;
                float nx = ((_starX[i] * 2f) - 1f);
                float approxHorizonY = peakCrestY + ((edgeY - peakCrestY) * (nx * nx));
                if (sy >= approxHorizonY - (10f * rs)) continue;

                int a = (int)((45 + 145 * _starAlpha[i]) * (0.65f + 0.35f * MathF.Sin((_time * 1.4f) + (i * 2.1f))));
                float sz = (0.70f + (_starAlpha[i] * 0.55f)) * rs;
                s.FillEllipse(sx, sy, sz, sz, Color.FromArgb(Math.Clamp(a, 18, 215), 220, 226, 250));
            }

            // Use fast aliased line rendering for the ultra-dense wireframe mesh (3-5x faster on Adreno GPU & WARP)
            s.SetAntialias(false);
            for (int r = 0; r < rows; r++)
            {
                float zn = r / (float)(rows - 1);
                float horizonBoost = MeshSphereHorizonBoost[r];
                float stroke = (0.58f + zn * 0.36f) * rs;

                for (int c = 0; c < cols - 1; c++)
                {
                    PointF a = _meshPts[r, c];
                    PointF b = _meshPts[r, c + 1];
                    if ((a.X < -30f && b.X < -30f) || (a.X > w + 30f && b.X > w + 30f)) continue;
                    if (a.Y > h + 30f && b.Y > h + 30f) continue;

                    float elev = (_meshHeight[r, c] + _meshHeight[r, c + 1]) * 0.5f;
                    Color lineCol = MeshSphereColor(elev, horizonBoost);

                    s.DrawLine(a.X, a.Y, b.X, b.Y, lineCol, stroke);

                    if (meshMode != 1 && r < rows - 1)
                    {
                        PointF d = _meshPts[r + 1, c];
                        float vElev = (_meshHeight[r, c] + _meshHeight[r + 1, c]) * 0.5f;
                        Color vCol = MeshSphereColor(vElev, horizonBoost);
                        s.DrawLine(a.X, a.Y, d.X, d.Y, vCol, stroke);

                        PointF diag = _meshPts[r + 1, c + 1];
                        float dElev = (_meshHeight[r, c] + _meshHeight[r + 1, c + 1]) * 0.5f;
                        Color dCol = MeshSphereColor(dElev, horizonBoost);
                        int diagAlpha = meshMode == 2 ? (int)(dCol.A * 0.90f) : (int)(dCol.A * 0.72f);
                        s.DrawLine(a.X, a.Y, diag.X, diag.Y, Color.FromArgb(diagAlpha, dCol.R, dCol.G, dCol.B), stroke * 0.78f);
                    }
                }
            }
            s.SetAntialias(true);
        }

        private static Color MeshSphereColor(float elev, float horizonBoost)
        {
            // Quiet/low valleys = rich electric indigo-violet; wave crests & halo = blazing ice-cyan; central tallest peaks = neon chartreuse-lime
            float t = Math.Clamp(elev, 0f, 1.35f);
            int alpha = (int)Math.Clamp(88 + (horizonBoost * 112) + (MathF.Min(t, 1f) * 140), 72, 255);

            int r, g, b;
            if (t < 0.36f)
            {
                // Electric violet-indigo -> luminous azure-cyan
                float f = t / 0.36f;
                r = (int)Lerp(86 + horizonBoost * 38f, 52, f);
                g = (int)Lerp(60 + horizonBoost * 34f, 186, f);
                b = (int)Lerp(235 + horizonBoost * 20f, 255, f);
            }
            else if (t < 0.82f)
            {
                // Blazing ice-cyan -> luminous white-aqua halo ring
                float f = (t - 0.36f) / 0.46f;
                r = (int)Lerp(52, 138, f);
                g = (int)Lerp(186, 252, f);
                b = (int)Lerp(255, 248, f);
            }
            else
            {
                // Incandescent neon chartreuse / lime-yellow ONLY at tallest central crest peaks
                float f = Math.Clamp((t - 0.82f) / 0.42f, 0f, 1f);
                r = (int)Lerp(138, 212, f);
                g = (int)Lerp(252, 255, f);
                b = (int)Lerp(248, 66, f);
            }

            return Color.FromArgb(alpha, Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
        }

        // 2. EQUALIZER RINGS: Concentric rainbow 3D funnel of audio-reactive rings
        private void DrawEqualizerRings(IVisualizerSurface s, float w, float h, float rs)
        {
            int ringCount = _largeOptions.CustomMode switch { 0 => 10, 2 => 24, _ => 16 };
            bool waveWobble = _largeOptions.CustomToggleA;
            bool rainbowCycle = _largeOptions.CustomToggleB;
            const int segs = 64;
            float cx = w * 0.5f;
            float cy = h * 0.54f;
            float maxRx = w * 0.52f;
            float maxRy = h * 0.56f;

            for (int r = 0; r < ringCount; r++)
            {
                float t = (r + 1f) / ringCount;
                float depthCurve = MathF.Pow(t, 1.55f);
                float rx = 6f + (depthCurve * maxRx);
                float ry = 4f + (depthCurve * maxRy);
                float ringCenterY = cy + ((1f - t) * h * 0.22f) - (h * 0.08f);
                int histIdx = (_histHead + ((ringCount - 1 - r) % HistoryDepth)) % HistoryDepth;

                for (int k = 0; k < segs; k++)
                {
                    float angle = (k / (float)segs) * MathF.PI * 2f;
                    float sym = MathF.Abs(((k / (float)segs) * 2f) - 1f);
                    int band = Math.Clamp((int)(sym * (Bands - 1)), 0, Bands - 1);
                    float amp = _histMono[histIdx, band];
                    float wave = waveWobble ? _waveLeft[(k * 2) % VisualizerFrame.WaveformSamples] : 0f;

                    float radialBoost = 1f + (amp * 0.28f) + (_beat * 0.06f) + (wave * 0.14f * t);
                    float px = cx + (MathF.Cos(angle) * rx * radialBoost);
                    float py = ringCenterY + (MathF.Sin(angle) * ry * radialBoost) - (amp * 14f * t);
                    _ringPts[k] = new PointF(px, py);
                }

                float hue = rainbowCycle
                    ? ((r * (384f / ringCount)) + (_time * 36f)) % 360f
                    : (185f + (t * 115f)) % 360f;
                Color col = HsvToColor(hue, 0.72f, 0.55f + (t * 0.45f), (int)(95 + t * 150));
                s.DrawPolyline(_ringPts, segs, col, (0.9f + t * 0.9f) * rs, closed: true, roundCap: true);
            }
        }

        // 3. WAVY FORM: 3D perspective waterfall of dense glowing waveform ribbons streaming back-to-front toward the viewer
        private void PushWavyFormRow()
        {
            _wavyHead = (_wavyHead - 1 + WavyRows) % WavyRows;
            bool symmetric = _largeOptions.MirrorSymmetryEnabled;

            float peakSum = 0f;
            float rowMax = 0f;
            for (int c = 0; c < WavyCols; c++)
            {
                float u = c / (float)(WavyCols - 1);
                float xn = (u * 2f) - 1f;
                float absX = MathF.Abs(xn);

                // Map center to rich bass/low-mid and outer flanks to upper-mid/treble
                float bandF = MathF.Pow(absX, 0.88f) * (Bands - 1);
                int b0 = Math.Clamp((int)bandF, 0, Bands - 1);
                int b1 = Math.Min(Bands - 1, b0 + 1);
                float bf = bandF - b0;

                float specVal;
                if (symmetric)
                {
                    specVal = Lerp(_spec[b0], _spec[b1], bf);
                }
                else
                {
                    float[] src = xn < 0f ? _specLeft : _specRight;
                    float stereo = Lerp(src[b0], src[b1], bf);
                    float mono = Lerp(_spec[b0], _spec[b1], bf);
                    specVal = (stereo * 0.72f) + (mono * 0.28f);
                }

                // Crisp waveform detail + sharp spiky ridge harmonics whose valleys dip cleanly back down to the floor
                int wIdx = (c * (VisualizerFrame.WaveformSamples - 1)) / (WavyCols - 1);
                float waveSample = MathF.Abs((_waveLeft[wIdx] + _waveRight[wIdx]) * 0.5f);

                float canyon = MathF.Pow(MathF.Abs(MathF.Sin((xn * 7.5f) + (_time * 1.15f))), 1.40f);
                float spike1 = MathF.Pow(MathF.Abs(MathF.Sin((xn * 18.5f) + (_time * 3.1f))), 2.0f);
                float spike2 = MathF.Pow(MathF.Abs(MathF.Cos((xn * 37.0f) - (_time * 4.2f))), 2.2f);
                float needle = (canyon * 0.52f) + (spike1 * 0.60f) + (spike2 * 0.48f);

                float spireSharp = MathF.Pow(specVal, 1.32f) * needle;

                // Dramatic narrow central spire needle + organic flanking ridges
                float centerNeedle = MathF.Exp(-MathF.Pow((xn + (0.09f * MathF.Sin(_time * 0.85f))) / 0.036f, 2f)) * (_bass * 0.90f + _beat * 0.72f);
                float centerWeight = 0.68f + (0.60f * MathF.Exp(-(xn * xn) * 2.6f));
                float amp = ((spireSharp * 1.18f) + (waveSample * 0.30f * (0.20f + specVal)) + centerNeedle) * centerWeight;

                // Soft-knee cap preserves razor-sharp pointed peaks cleanly inside the viewport without clipping top edge
                float shaped = 1.48f * (1f - MathF.Exp(-amp / 1.10f));
                _wavyHist[_wavyHead, c] = shaped;
                peakSum += shaped;
                if (shaped > rowMax) rowMax = shaped;
            }

            _wavyRowEnergy[_wavyHead] = Math.Clamp(((peakSum / WavyCols) * 0.72f) + (rowMax * 0.42f), 0f, 1.35f);
        }

        private void DrawWavyForm(IVisualizerSurface s, float w, float h, float rs)
        {
            // Deep obsidian-umber night sky fading into dark slate-emerald beneath the perspective floor
            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(14, 5, 3), Color.FromArgb(8, 17, 15));

            float cx = w * 0.5f;
            float bounce = _wavyFloorBounce;
            // Whole-stage bass/beat bounce: the horizon and perspective floor visibly heave & breathe with the beat
            // while keeping foreground rows anchored cleanly down to the bottom edge of the viewport!
            float horizonScreenY = h * (0.265f - (bounce * 0.030f));
            const float zFar = 5.6f;
            const float zNear = 0.68f;
            float camY = 1.32f - (bounce * 0.14f);
            float focalY = h * (0.80f + (bounce * 0.03f));
            float focalX = w * 0.56f;
            const float halfWorldW = 4.90f;

            bool raysEnabled = _largeOptions.CustomToggleA;
            bool horizonBloom = _largeOptions.CustomToggleB;
            float glowMul = _largeOptions.HighGlowEnabled ? 1.28f : 1.0f;

            // 1. Warm luminous horizon bloom sitting behind the far edge where new waves spawn
            if (horizonBloom)
            {
                float farY = horizonScreenY + ((camY / zFar) * focalY);
                int outerA = Math.Clamp((int)((78 + (_energy * 95) + (_beat * 40)) * glowMul), 50, 230);
                s.FillRadialGlow(
                    cx, farY - (h * 0.01f), w * (0.54f + (bounce * 0.08f)), h * (0.26f + (bounce * 0.07f)),
                    Color.FromArgb(outerA, 255, 244, 218),
                    Color.FromArgb(0, 120, 48, 22));

                // Subtle pastel rose-magenta highlight on the upper right crest & warm cream-gold flank
                int roseA = Math.Clamp((int)((56 + (_mid * 85)) * glowMul), 32, 180);
                s.FillRadialGlow(
                    cx + (w * 0.22f), farY - (h * 0.02f), w * 0.26f, h * (0.14f + (bounce * 0.03f)),
                    Color.FromArgb(roseA, 255, 198, 246),
                    Color.FromArgb(0, 155, 68, 115));

                int goldA = Math.Clamp((int)((52 + (_treble * 75)) * glowMul), 28, 165);
                s.FillRadialGlow(
                    cx + (w * 0.36f), farY + (h * 0.02f), w * 0.24f, h * 0.14f,
                    Color.FromArgb(goldA, 255, 242, 158),
                    Color.FromArgb(0, 130, 95, 20));

                int mintA = Math.Clamp((int)((48 + (_bass * 80)) * glowMul), 28, 170);
                s.FillRadialGlow(
                    cx - (w * 0.18f), farY + (h * 0.04f), w * 0.38f, h * 0.18f,
                    Color.FromArgb(mintA, 210, 255, 236),
                    Color.FromArgb(0, 40, 110, 85));
            }

            // 2. Optional subtle 3D perspective radial guide filaments fanning from the horizon toward the bottom foreground
            if (raysEnabled)
            {
                const int rayCount = 24;
                float farFloorY = horizonScreenY + ((camY / zFar) * focalY);
                float nearFloorY = horizonScreenY + ((camY / zNear) * focalY);
                for (int i = 0; i < rayCount; i++)
                {
                    float xn = ((i / (float)(rayCount - 1)) * 2f) - 1f;
                    float wx = xn * halfWorldW;
                    float xFar = cx + ((wx / zFar) * focalX);
                    float xNear = cx + ((wx / zNear) * focalX);
                    int band = Math.Clamp((int)(MathF.Abs(xn) * (Bands - 1)), 0, Bands - 1);
                    float amp = _spec[band];
                    int a = Math.Clamp((int)((10 + (amp * 36)) * glowMul), 8, 70);
                    s.DrawLine(xFar, farFloorY, xNear, nearFloorY, Color.FromArgb(a, 220, 252, 240), 0.75f * rs);
                }
            }

            // 3. Render dense 3D perspective waveform rows BACK-TO-FRONT (r = 0 far horizon -> r = WavyRows-1 near bottom)
            //    Historical crests surge forward from horizon to viewer WHILE the entire floor bounces & swells live with the audio!
            float subRow = _wavyScrollAccum;
            float liveFloorSwellAmp = 0.04f + (_bass * 0.16f) + (_beat * 0.10f);
            float midRippleAmp = 0.012f + (_mid * 0.024f);
            float time48 = _time * 4.8f;
            float time52 = _time * 5.2f;
            float time76 = _time * 7.6f;
            float invWavyColsM1 = 1f / (WavyCols - 1);

            // Precompute per-column live wave & spectrum pulse once per frame (eliminates WavyRows * WavyCols redundant trig/lookups!)
            Span<float> colWx = stackalloc float[WavyCols];
            Span<float> colLivePulseBase = stackalloc float[WavyCols];
            for (int c = 0; c < WavyCols; c++)
            {
                float xn = ((c * invWavyColsM1) * 2f) - 1f;
                colWx[c] = xn * halfWorldW;
                int wIdx = (c * (VisualizerFrame.WaveformSamples - 1)) / (WavyCols - 1);
                float liveWave = (_waveLeft[wIdx] + _waveRight[wIdx]) * 0.5f;
                int liveBand = Math.Clamp((int)(MathF.Abs(xn) * (Bands - 1)), 0, Bands - 1);
                colLivePulseBase[c] = (liveWave * 0.12f) + (_spec[liveBand] * 0.10f * MathF.Sin((xn * 9f) + time48));
            }

            s.SetAntialias(false);
            for (int r = 0; r < WavyRows; r++)
            {
                float progress = (r + subRow) / (float)WavyRows; // 0 = farthest horizon (newest), 1 = closest foreground (oldest)
                float wz = Lerp(zFar, zNear, progress);
                int histIdx = (_wavyHead + r) % WavyRows;
                float rowEnergy = _wavyRowEnergy[histIdx];

                float invZ = 1f / wz;
                float projX = focalX * invZ;
                float projY = focalY * invZ;
                float floorScreenY = horizonScreenY + (camY * projY);

                if (floorScreenY > h + (h * 0.45f)) continue;

                float exitFade = progress > 0.92f ? Math.Clamp((1f - progress) / 0.08f, 0.35f, 1f) : 1f;
                float rowLiftScale = (1.18f + (bounce * 0.20f)) * (1.12f - (0.58f * progress));
                float rowFloorSwell = MathF.Sin((progress * 12.5f) - time76) * liveFloorSwellAmp * (0.35f + (0.65f * progress));
                float rowBounceLift = (bounce * 0.11f * MathF.Sin(progress * MathF.PI)) + rowFloorSwell;
                float liveWeight = 0.25f + (0.75f * progress);
                float rowRipplePhase = (histIdx * 0.32f) - time52;

                for (int c = 0; c < WavyCols; c++)
                {
                    float amp = _wavyHist[histIdx, c];
                    float ripple = MathF.Sin((c * 1.15f) + rowRipplePhase) * midRippleAmp;
                    float wy = (amp * rowLiftScale) + rowBounceLift + (colLivePulseBase[c] * liveWeight) + ripple;

                    _wavyPts[c] = new PointF(cx + (colWx[c] * projX), horizonScreenY + ((camY - wy) * projY));
                }

                float invProg = 1f - progress;
                float horizonGlow = invProg * MathF.Sqrt(invProg); // fast approx of (1-p)^1.35..1.5
                float heat = Math.Clamp((rowEnergy * 0.82f) + (horizonGlow * 0.56f) + (bounce * 0.16f), 0f, 1f);
                float heatSoft = MathF.Sqrt(heat);

                int cr = (int)Lerp(158, 255, heatSoft);
                int cg = (int)Lerp(230, 255, heatSoft);
                int cb = (int)Lerp(212, 248, heat);

                // Tight radiant incandescent bloom pass on energetic rows & beat pulses
                if ((rowEnergy > 0.24f || bounce > 0.50f) && (r % 2 == 0))
                {
                    int wideA = Math.Clamp((int)((16 + (heat * 48) + (rowEnergy * 34) + (bounce * 20)) * exitFade * glowMul), 10, 135);
                    float wideW = (2.2f + (rowEnergy * 2.4f) + (bounce * 0.9f) + (progress * 0.7f)) * rs;
                    s.DrawPolyline(_wavyPts, WavyCols, Color.FromArgb(wideA, 244, 255, 244), wideW, closed: false, roundCap: false);
                }

                // Razor-crisp core perspective waveform line
                int lineA = Math.Clamp((int)((84 + (heat * 148) + (progress * 26)) * exitFade * glowMul), 58, 252);
                float lineW = (0.68f + (progress * 0.36f) + (rowEnergy * 0.22f) + (bounce * 0.12f)) * rs;
                s.DrawPolyline(_wavyPts, WavyCols, Color.FromArgb(lineA, cr, cg, cb), lineW, closed: false, roundCap: false);
            }
            s.SetAntialias(true);
        }

        // 4. TEXTURED SPHERE: 3D geodesic wireframe-over-black-core coral sphere with organic audio-reactive spikes
        private void DrawTexturedSphere(IVisualizerSurface s, float w, float h, float rs)
        {
            s.Clear(0, 0, 0, 255);
            (_texturedSphere ??= new TexturedSphereRenderer()).Render(s, w, h, _time, _spec, _bass, _mid, _energy, _beat, _largeOptions);
        }

        // 5. DOT GRID: Cyan -> emerald -> olive-gold frequency dot matrix
        private void DrawDotGrid(IVisualizerSurface s, float w, float h, float rs)
        {
            const int cols = 38;
            const int rows = 22;
            int shapeMode = _largeOptions.CustomMode; // 0 = Circles, 1 = LED Squares, 2 = Diamonds
            bool shimmerEnabled = _largeOptions.CustomToggleA;

            float gridW = MathF.Min(w * 0.62f, h * 1.35f);
            float gridH = h * 0.86f;
            float startX = (w - gridW) * 0.5f;
            float startY = (h - gridH) * 0.5f;
            float stepX = gridW / (cols - 1);
            float stepY = gridH / (rows - 1);

            for (int r = 0; r < rows; r++)
            {
                float yn = r / (float)(rows - 1);
                int histRow = (_histHead + (r % HistoryDepth)) % HistoryDepth;

                Color rowColor = yn < 0.45f
                    ? LerpColor(Color.FromArgb(108, 198, 224), Color.FromArgb(110, 196, 118), yn / 0.45f)
                    : LerpColor(Color.FromArgb(110, 196, 118), Color.FromArgb(172, 168, 72), (yn - 0.45f) / 0.55f);

                for (int c = 0; c < cols; c++)
                {
                    float xn = c / (float)(cols - 1);
                    int band = Math.Clamp((int)(xn * (Bands - 1)), 0, Bands - 1);
                    float energy = _histMono[histRow, band];
                    float shimmer = shimmerEnabled ? (0.5f + 0.5f * MathF.Sin((xn * 12f) + (yn * 8f) - (_time * 4f))) : 0f;
                    float intensity = Math.Clamp(0.14f + (energy * 0.78f) + (shimmer * 0.14f * (0.3f + _energy)), 0.08f, 1f);

                    float radius = (0.7f + (intensity * 2.15f)) * rs;
                    float px = startX + (c * stepX);
                    float py = startY + (r * stepY);
                    Color dotCol = Color.FromArgb((int)(35 + intensity * 215), rowColor);

                    if (shapeMode == 1)
                    {
                        s.FillRect(px - radius, py - radius, radius * 2f, radius * 2f, dotCol);
                    }
                    else if (shapeMode == 2)
                    {
                        float d = radius * 1.15f;
                        s.DrawLine(px - d, py, px, py - d, dotCol, 1.35f * rs);
                        s.DrawLine(px, py - d, px + d, py, dotCol, 1.35f * rs);
                        s.DrawLine(px + d, py, px, py + d, dotCol, 1.35f * rs);
                        s.DrawLine(px, py + d, px - d, py, dotCol, 1.35f * rs);
                    }
                    else
                    {
                        s.FillEllipse(px, py, radius, radius, dotCol);
                    }
                }
            }
        }

        // 6. PARTICLE DANCE: Floating luminous white bokeh orbs swirling and pulsing with music
        private void DrawParticleDance(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float scale = MathF.Min(w, h) * 0.48f;
            int activeCount = _largeOptions.CustomMode switch { 0 => 60, 2 => DanceCount, _ => 130 };
            bool bokehHalos = _largeOptions.CustomToggleA;

            for (int i = 0; i < activeCount; i++)
            {
                int band = i % Bands;
                float bandAmp = _spec[band];
                float angle = _pAngle[i] + (_time * _pSpeed[i] * (0.45f + _mid * 0.65f));
                float rPulse = _pRadius[i] * (0.84f + (_bass * 0.28f) + (bandAmp * 0.22f) + (_beat * 0.10f));
                float swirlX = MathF.Cos(angle) * rPulse * scale * 1.38f;
                float swirlY = MathF.Sin(angle + MathF.Sin(_time * 0.7f + _pPhase[i]) * 0.35f) * rPulse * scale * 0.92f;

                float px = cx + swirlX;
                float py = cy + swirlY;
                float radius = _pSize[i] * (0.58f + bandAmp * 0.68f + _beat * 0.25f) * rs;

                if (bokehHalos)
                {
                    int haloAlpha = (int)Math.Clamp((22 + bandAmp * 78) * _pDepth[i], 10, 120);
                    float hr = radius * 1.65f;
                    s.FillEllipse(px, py, hr, hr, Color.FromArgb(haloAlpha, 224, 234, 248));
                }

                int coreAlpha = (int)Math.Clamp((85 + bandAmp * 165) * _pDepth[i], 35, 255);
                s.FillEllipse(px, py, radius, radius, Color.FromArgb(coreAlpha, 248, 250, 255));
            }
        }

        // 7. AUDIO TUNNEL: Spiraling 3D golden/amber particle vortex with rainbow center core
        private void DrawAudioTunnel(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float cy = h * 0.52f;
            float maxR = MathF.Sqrt(cx * cx + cy * cy);
            int armCount = _largeOptions.CustomMode switch { 0 => 2, 2 => 5, _ => 3 };
            bool showVortexRings = _largeOptions.CustomToggleA;

            if (showVortexRings)
            {
                for (int ring = 5; ring >= 1; ring--)
                {
                    float rr = ring * (2.6f + _bass * 3.2f) * rs;
                    float hue = ((ring * 62f) + (_time * 120f)) % 360f;
                    s.DrawEllipse(cx, cy, rr, rr, HsvToColor(hue, 0.85f, 0.95f, 180), 1.4f * rs);
                }
            }

            float armStep = (MathF.PI * 2f) / armCount;
            for (int i = 0; i < TunnelCount; i++)
            {
                float z = _tZ[i];
                float invZ = 1f - z;
                float dist = MathF.Pow(invZ, 1.95f) * maxR * 1.15f;

                float armBase = ((i % armCount) * armStep) + (_time * 0.75f);
                float spiralTwist = invZ * 5.2f;
                float angle = armBase + spiralTwist + (_tJitter[i] * (0.18f + invZ * 0.72f));

                int band = (int)(invZ * (Bands - 1));
                float amp = _spec[Math.Clamp(band, 0, Bands - 1)];

                float px = cx + MathF.Cos(angle) * dist;
                float py = cy + MathF.Sin(angle) * dist * 0.82f;
                float rad = (0.7f + MathF.Pow(invZ, 2.2f) * 6.5f) * _tSize[i] * (0.85f + amp * 0.55f) * rs;

                Color particleCol = invZ < 0.25f
                    ? LerpColor(Color.FromArgb(145, 220, 255), Color.FromArgb(255, 232, 130), invZ / 0.25f)
                    : LerpColor(Color.FromArgb(255, 224, 118), Color.FromArgb(236, 152, 68), (invZ - 0.25f) / 0.75f);

                int alpha = (int)Math.Clamp(60 + invZ * 190, 35, 250);
                s.FillEllipse(px, py, rad, rad, Color.FromArgb(alpha, particleCol));
            }
        }

        // 8. FREQUENCY HALLWAY: Perspective corridor of glowing electric-blue/violet monoliths with floor reflection
        private void DrawFrequencyHallway(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            bool floorReflection = _largeOptions.CustomToggleA;
            bool horizonGlow = _largeOptions.CustomToggleB;
            float horizonY = floorReflection ? h * 0.56f : h * 0.86f;
            const int pillars = 12;

            if (horizonGlow)
            {
                s.FillLinearGradientRect(0, horizonY - 26f * rs, w, 26f * rs, Color.FromArgb(0, 80, 60, 220), Color.FromArgb(40, 120, 85, 255));
            }

            for (int p = pillars - 1; p >= 0; p--)
            {
                float depth = 1f - (p / (float)(pillars - 1));
                float persp = 0.08f + MathF.Pow(depth, 1.85f) * 0.92f;
                float offsetX = w * 0.06f + (persp * w * 0.44f);
                float baseColW = (3f + (persp * 26f)) * rs;
                float maxTowerH = h * (floorReflection ? (0.14f + persp * 0.48f) : (0.20f + persp * 0.62f));

                int histIdx = (_histHead + (p % HistoryDepth)) % HistoryDepth;

                DrawHallwayTower(s, cx - offsetX, horizonY, baseColW, maxTowerH, histIdx, _histLeft, depth, floorReflection);
                DrawHallwayTower(s, cx + offsetX, horizonY, baseColW, maxTowerH, histIdx, _histRight, depth, floorReflection);
            }

            if (horizonGlow)
            {
                s.DrawLine(0, horizonY, w, horizonY, Color.FromArgb(95, 130, 145, 255), 1f * rs);
            }
        }

        private static void DrawHallwayTower(
            IVisualizerSurface s,
            float centerX,
            float horizonY,
            float baseW,
            float maxH,
            int histIdx,
            float[,] hist,
            float depth,
            bool floorReflection)
        {
            const int tiers = 10;
            float tierH = maxH / tiers;

            for (int t = 0; t < tiers; t++)
            {
                int band = Math.Clamp((t * 3), 0, Bands - 1);
                float amp = hist[histIdx, band];
                float tierW = baseW * (0.28f + amp * 1.15f);
                float yUp = horizonY - ((t + 1) * tierH);

                float ratio = t / (float)(tiers - 1);
                Color col = LerpColor(Color.FromArgb(158, 120, 255), Color.FromArgb(52, 92, 245), ratio);

                int alpha = (int)Math.Clamp((70 + depth * 155) * (0.45f + amp * 0.55f), 25, 240);
                s.FillRect(centerX - tierW * 0.5f, yUp, tierW, tierH - 0.8f, Color.FromArgb(alpha, col));

                if (floorReflection)
                {
                    float yRef = horizonY + (t * tierH * 0.72f);
                    int refAlpha = (int)(alpha * 0.42f * (1f - ratio * 0.5f));
                    s.FillRect(centerX - tierW * 0.5f, yRef, tierW, tierH * 0.72f - 0.6f, Color.FromArgb(Math.Max(8, refAlpha), col));
                }
            }
        }

        // 9. POLAR CURVES: Neon emerald harmonic polar curves & orbital dots over a deep starfield
        private void DrawPolarCurves(IVisualizerSurface s, float w, float h, float rs)
        {
            if (_largeOptions.CustomToggleA)
            {
                for (int i = 0; i < StarCount; i++)
                {
                    int a = (int)((45 + 90 * _starAlpha[i]) * (0.7f + 0.3f * MathF.Sin(_time * 2f + i)));
                    float starSz = 1.3f * rs;
                    s.FillRect(_starX[i] * w, _starY[i] * h, starSz, starSz, Color.FromArgb(Math.Clamp(a, 15, 160), 170, 210, 185));
                }
            }

            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float maxR = MathF.Min(w, h) * 0.44f;
            int harmonicBase = _largeOptions.CustomMode switch { 0 => 1, 2 => 4, _ => 2 };
            bool showNodes = _largeOptions.CustomToggleB;
            const int orbits = 7;
            const int pts = 64;

            for (int o = 0; o < orbits; o++)
            {
                float frac = (o + 1f) / orbits;
                float baseR = maxR * (0.16f + frac * 0.84f);
                int bandOffset = (o * 4) % Bands;
                float spin = _time * (0.65f + (o % 2 == 0 ? 0.35f : -0.35f));

                for (int k = 0; k < pts; k++)
                {
                    float theta = (k / (float)pts) * MathF.PI * 2f;
                    int band = (bandOffset + (k / 4)) % Bands;
                    float amp = _spec[band];
                    float harmonic = MathF.Sin((theta * (harmonicBase + (o % 3))) + spin) * (0.12f + amp * 0.26f);
                    float r = baseR * (1f + harmonic + (_bass * 0.14f) + (_beat * 0.05f));

                    float px = cx + MathF.Cos(theta + spin * 0.4f) * r * 1.18f;
                    float py = cy + MathF.Sin(theta + spin * 0.4f) * r * 0.90f;
                    _ringPts[k] = new PointF(px, py);
                }

                int glowAlpha = (int)(45 + frac * 65);
                s.DrawPolyline(_ringPts, pts, Color.FromArgb(glowAlpha, 44, 218, 92), 3.4f * rs, closed: true, roundCap: true);

                int coreAlpha = (int)(135 + frac * 115);
                s.DrawPolyline(_ringPts, pts, Color.FromArgb(coreAlpha, 128, 252, 148), 1.3f * rs, closed: true, roundCap: true);

                if (showNodes)
                {
                    Color beadCol = Color.FromArgb(220, 178, 255, 184);
                    float beadR = 1.8f * rs;
                    for (int k = 0; k < pts; k += 8)
                    {
                        PointF pt = _ringPts[k];
                        s.FillEllipse(pt.X, pt.Y, beadR, beadR, beadCol);
                    }
                }
            }
        }

        // 10. LIGHT FALL: Cascading neon violet/cyan/magenta waterfall flaring outward at bottom
        private void DrawLightFall(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float neckHalfW = w * (0.14f + _bass * 0.04f);
            const int steps = 16;
            int streamCount = _largeOptions.CustomMode switch { 0 => 40, 2 => FallCount, _ => 80 };
            int stride = Math.Max(1, FallCount / streamCount);
            bool fallingSparks = _largeOptions.CustomToggleA;

            for (int i = 0; i < FallCount; i += stride)
            {
                float u = _fallX[i];
                int band = Math.Clamp((int)(MathF.Abs(u) * (Bands - 1)), 0, Bands - 1);
                float amp = _spec[band];

                float xTop = cx + (u * neckHalfW);
                float xBot = cx + (u * w * 0.72f);

                Color baseCol = _fallHue[i] < 0.45f
                    ? Color.FromArgb(106, 98, 252)
                    : _fallHue[i] < 0.78f
                        ? Color.FromArgb(72, 196, 255)
                        : Color.FromArgb(218, 96, 224);

                int alpha = (int)Math.Clamp(42 + (amp * 175) + (_energy * 35), 24, 240);
                Color lineCol = Color.FromArgb(alpha, baseCol);
                float stroke = (0.9f + amp * 1.4f) * rs;

                float prevX = xTop;
                float prevY = 0f;
                for (int k = 1; k <= steps; k++)
                {
                    float t = k / (float)steps;
                    float curve = MathF.Pow(t, 2.55f);
                    float curX = xTop + ((xBot - xTop) * curve);
                    float curY = t * h;
                    s.DrawLine(prevX, prevY, curX, curY, lineCol, stroke);
                    prevX = curX;
                    prevY = curY;
                }

                if (fallingSparks)
                {
                    float pulseT = (_fallPhase[i] + (_time * _fallSpeed[i] * (0.55f + _energy * 0.9f))) % 1f;
                    float px = xTop + ((xBot - xTop) * MathF.Pow(pulseT, 2.55f));
                    float py = pulseT * h;
                    float pNextT = MathF.Min(1f, pulseT + 0.08f);
                    float px2 = xTop + ((xBot - xTop) * MathF.Pow(pNextT, 2.55f));
                    float py2 = pNextT * h;

                    s.DrawLine(px, py, px2, py2, Color.FromArgb((int)(120 + amp * 135), 220, 232, 255), 1.5f * rs, roundCap: true);
                }
            }
        }

        // 11. CLASSIC SPECTRUM: Centered 32-band studio green -> yellow -> orange-red analyzer
        private void DrawClassicSpectrum(IVisualizerSurface s, float w, float h, float rs)
        {
            int barStyle = _largeOptions.CustomMode; // 0 = Segmented LED, 1 = Solid Bars, 2 = Slim Bars
            const int segRows = 15;
            float padX = w * 0.10f;
            float padY = h * 0.14f;
            float areaW = w - (padX * 2f);
            float areaH = h - (padY * 2f);

            float colGap = (barStyle == 2 ? 4.4f : 2.4f) * rs;
            float rowGap = 1.8f * rs;
            float colW = MathF.Max(2f, (areaW - (colGap * (Bands - 1))) / Bands);
            float segH = MathF.Max(2f, (areaH - (rowGap * (segRows - 1))) / segRows);

            s.SetAntialias(false);

            for (int b = 0; b < Bands; b++)
            {
                float bx = padX + (b * (colW + colGap));
                float level = Math.Clamp(_spec[b], 0f, 1f);
                float peak = Math.Clamp(_specPeaks[b], 0f, 1f);

                if (barStyle == 0)
                {
                    int lit = level > 0.02f ? Math.Clamp((int)MathF.Ceiling(level * segRows), 0, segRows) : 0;
                    int peakSeg = (_largeOptions.PeakHoldEnabled && peak > 0.04f)
                        ? Math.Clamp((int)MathF.Ceiling(peak * segRows) - 1, 0, segRows - 1)
                        : -1;

                    for (int r = 0; r < segRows; r++)
                    {
                        float sy = (padY + areaH) - ((r + 1) * segH) - (r * rowGap);
                        float ratio = (r + 1f) / segRows;

                        Color segCol = ratio <= 0.48f
                            ? LerpColor(Color.FromArgb(52, 188, 72), Color.FromArgb(148, 212, 62), ratio / 0.48f)
                            : ratio <= 0.78f
                                ? LerpColor(Color.FromArgb(182, 206, 56), Color.FromArgb(236, 152, 42), (ratio - 0.48f) / 0.30f)
                                : LerpColor(Color.FromArgb(238, 128, 42), Color.FromArgb(232, 62, 48), (ratio - 0.78f) / 0.22f);

                        Color drawCol = r < lit
                            ? segCol
                            : r == peakSeg
                                ? Color.FromArgb(230, segCol)
                                : Color.FromArgb(22, segCol);

                        s.FillRect(bx, sy, colW, segH, drawCol);
                    }
                }
                else
                {
                    float drawW = barStyle == 2 ? MathF.Max(2f, colW * 0.55f) : colW;
                    float drawX = bx + ((colW - drawW) * 0.5f);
                    float barH = level * areaH;
                    float barTop = (padY + areaH) - barH;

                    s.FillRect(drawX, padY, drawW, areaH, Color.FromArgb(18, 120, 180, 90));
                    if (barH > 1f)
                    {
                        Color topCol = level > 0.78f
                            ? Color.FromArgb(238, 78, 52)
                            : level > 0.48f
                                ? Color.FromArgb(236, 178, 46)
                                : Color.FromArgb(128, 212, 68);
                        s.FillLinearGradientRect(drawX, barTop, drawW, barH, topCol, Color.FromArgb(52, 188, 72));
                    }

                    if (_largeOptions.PeakHoldEnabled && peak > 0.04f)
                    {
                        float py = (padY + areaH) - (peak * areaH);
                        s.FillRect(drawX, py - (2.2f * rs), drawW, 2.2f * rs, Color.FromArgb(235, 244, 248, 255));
                    }
                }
            }

            s.SetAntialias(true);
        }

        // 12. NOSTALGIA: Classic swirling ice-cyan S-curve ribbon + twin glowing oscilloscope trails
        private void DrawNostalgia(IVisualizerSurface s, float w, float h, float rs)
        {
            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(8, 26, 28), Color.FromArgb(6, 16, 19), horizontal: true);

            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float ampScale = h * 0.24f;

            if (_largeOptions.CustomToggleB)
            {
                s.FillRadialGlow(cx, cy, w * 0.28f, h * 0.34f, Color.FromArgb((int)(55 + _energy * 75), 115, 232, 242), Color.FromArgb(0, 12, 36, 42));
            }

            for (int layer = 0; layer < 8; layer++)
            {
                float phase = _time * 1.15f - (layer * 0.14f);
                float alphaFrac = 1f - (layer / 8f);

                for (int i = 0; i < 64; i++)
                {
                    float t = (i / 63f) * 2f - 1f;
                    int band = Math.Clamp((int)((i / 63f) * (Bands - 1)), 0, Bands - 1);
                    float sVal = _spec[band];

                    float angle = t * MathF.PI * 1.15f + MathF.Sin(phase) * 0.25f;
                    float rx = MathF.Sin(angle) * w * (0.16f + 0.06f * layer * 0.2f + _bass * 0.05f);
                    float ry = t * h * 0.34f + MathF.Cos(angle * 1.5f + phase) * 14f * rs * (0.4f + sVal);

                    _wavePts2[i] = new PointF(cx + rx, cy + ry);
                }

                int alpha = (int)(26 + alphaFrac * 78);
                s.DrawPolyline(_wavePts2, 64, Color.FromArgb(alpha, 138, 224, 232), (7f + (1f - alphaFrac) * 10f) * rs, closed: false, roundCap: true);
            }

            if (_largeOptions.CustomToggleA)
            {
                float leftEdge = w * 0.18f;
                float spanW = w * 0.64f;
                float topY = h * 0.24f;
                float botY = h * 0.76f;

                for (int i = 0; i < 64; i++)
                {
                    float x = leftEdge + ((i / 63f) * spanW);
                    float wl = _waveLeft[i * 2];
                    float wr = _waveRight[i * 2];
                    float idleWave = MathF.Sin((i * 0.28f) + (_time * 4f)) * 0.06f;

                    _wavePts2[i] = new PointF(x, topY + (wl + idleWave) * ampScale);
                    _wavePts3[i] = new PointF(x, botY + (wr - idleWave) * ampScale);
                }

                s.DrawPolyline(_wavePts2, 64, Color.FromArgb(65, 110, 230, 238), 4.5f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_wavePts3, 64, Color.FromArgb(65, 110, 230, 238), 4.5f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_wavePts2, 64, Color.FromArgb(225, 220, 250, 255), 1.35f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_wavePts3, 64, Color.FromArgb(225, 220, 250, 255), 1.35f * rs, closed: false, roundCap: true);
            }
        }

        private static void DrawMutedIconOverlay(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float badgeR = 26f * rs;

            // Subtle dark glass medallion with warm coral ring
            s.FillEllipse(cx, cy, badgeR, badgeR, Color.FromArgb(215, 16, 19, 26));
            s.DrawEllipse(cx, cy, badgeR, badgeR, Color.FromArgb(215, Theme.MuteBorder), 1.5f * rs);

            float sz = 28f * rs;
            Color spkCol = Theme.TextPrimary;

            // Speaker body rectangle
            float x0 = cx - sz * 0.36f;
            float coneBackX = cx - sz * 0.16f;
            float coneFrontX = cx + sz * 0.04f;
            float bodyHalfH = sz * 0.15f;
            float coneHalfH = sz * 0.32f;

            s.FillRect(x0, cy - bodyHalfH, coneBackX - x0, bodyHalfH * 2f, spkCol);

            // Smooth filled trapezoidal speaker cone using crisp vertical strips (100% DirectX GPU native)
            const int coneSteps = 14;
            float coneW = coneFrontX - coneBackX;
            float stripW = (coneW / coneSteps) + 0.6f;
            for (int i = 0; i < coneSteps; i++)
            {
                float t = (i + 0.5f) / coneSteps;
                float hh = Lerp(bodyHalfH, coneHalfH, t);
                float sx = coneBackX + (i * (coneW / coneSteps));
                s.FillRect(sx, cy - hh, stripW, hh * 2f, spkCol);
            }

            // Bold coral-red mute X beside speaker cone
            float mx0 = cx + sz * 0.15f;
            float mx1 = cx + sz * 0.38f;
            float my0 = cy - sz * 0.13f;
            float my1 = cy + sz * 0.13f;
            float xStroke = 2.4f * rs;
            s.DrawLine(mx0, my0, mx1, my1, Theme.MuteAccent, xStroke, roundCap: true);
            s.DrawLine(mx1, my0, mx0, my1, Theme.MuteAccent, xStroke, roundCap: true);
        }

        private void DrawHoverCaption(IVisualizerSurface s, float w, float h)
        {
            if (!_isHovered || IsOverlayActive) return;

            float dpiScale = DeviceDpi / 96f;
            string text;
            if (_isUndockBtnHovered)
            {
                text = _isUndocked ? "Dock visualizer back into Soundflower" : "Undock visualizer into resizable window";
            }
            else if (_isFullScreenBtnHovered)
            {
                text = _isFullScreen ? "Exit Full Screen (Esc)" : "Full Screen Visualizer";
            }
            else if (_isMonitorBtnHovered)
            {
                text = "Move Full Screen to next monitor (Tab)";
            }
            else if (_isFullScreen)
            {
                text = $"{CurrentStyleName}  \u2022  {ActiveBackendName}  \u2022  Right-click / Arrows to switch  \u2022  Esc to exit";
            }
            else if (_isUndocked)
            {
                text = $"{CurrentStyleName}  \u2022  {ActiveBackendName}  \u2022  Right-click to switch  \u2022  Drag edges to resize";
            }
            else
            {
                text = $"{CurrentStyleName}  \u2022  {ActiveBackendName}  \u2022  Right-click to switch";
            }

            float pad = (_isFullScreen ? 14f : 8f) * dpiScale;
            s.DrawCaptionText(text, pad, h - pad, Color.FromArgb(208, 218, 232), Color.FromArgb(155, 12, 14, 19), dpiScale);
        }

        private void DrawFullScreenButton(IVisualizerSurface s)
        {
            // In windowed mode show on hover; in full-screen keep corner controls subtly visible and brighten on hover
            if (!_isFullScreen && !_isHovered && !_isFullScreenBtnHovered && !_isUndockBtnHovered) return;

            float dpiScale = DeviceDpi / 96f;
            float stroke = 1.35f * dpiScale;

            // Switch Monitor button (visible in Full Screen right next to Exit Full Screen)
            if (_isFullScreen)
            {
                RectangleF monRect = GetSwitchMonitorButtonRect();
                Color monBg = _isMonitorBtnHovered
                    ? Color.FromArgb(225, 44, 52, 68)
                    : _isHovered ? Color.FromArgb(150, 16, 19, 26) : Color.FromArgb(72, 16, 19, 26);
                Color monBorder = _isMonitorBtnHovered
                    ? Theme.AccentTeal
                    : Color.FromArgb(_isHovered ? 120 : 65, Theme.BorderSubtle);
                Color monFg = _isMonitorBtnHovered
                    ? Color.White
                    : Color.FromArgb(_isHovered ? 210 : 125, 212, 224, 238);

                s.FillRoundedRect(monRect.X, monRect.Y, monRect.Width, monRect.Height, 6f * dpiScale, monBg);
                s.DrawRoundedRect(monRect.X, monRect.Y, monRect.Width, monRect.Height, 6f * dpiScale, monBorder, 1f);
                DrawSwitchMonitorGlyph(s, monRect, monFg, stroke);
            }
            else
            {
                // Undock / Dock button (visible on mouse hover when not full screen)
                RectangleF undockRect = GetUndockButtonRect();
                Color uBg = _isUndockBtnHovered
                    ? Color.FromArgb(225, 44, 52, 68)
                    : Color.FromArgb(150, 16, 19, 26);
                Color uBorder = _isUndockBtnHovered
                    ? Theme.AccentTeal
                    : Color.FromArgb(120, Theme.BorderSubtle);
                Color uFg = _isUndockBtnHovered
                    ? Color.White
                    : Color.FromArgb(210, 212, 224, 238);

                s.FillRoundedRect(undockRect.X, undockRect.Y, undockRect.Width, undockRect.Height, 5f * dpiScale, uBg);
                s.DrawRoundedRect(undockRect.X, undockRect.Y, undockRect.Width, undockRect.Height, 5f * dpiScale, uBorder, 1f);
                DrawUndockDockGlyph(s, undockRect, uFg, stroke, isUndocked: _isUndocked);
            }

            RectangleF rect = GetFullScreenButtonRect();
            Color bg = _isFullScreenBtnHovered
                ? Color.FromArgb(225, 44, 52, 68)
                : _isHovered ? Color.FromArgb(150, 16, 19, 26) : Color.FromArgb(72, 16, 19, 26);
            Color border = _isFullScreenBtnHovered
                ? Theme.AccentTeal
                : Color.FromArgb(_isHovered ? 120 : 65, Theme.BorderSubtle);
            Color fg = _isFullScreenBtnHovered
                ? Color.White
                : Color.FromArgb(_isHovered ? 210 : 125, 212, 224, 238);

            s.FillRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, (_isFullScreen ? 6f : 5f) * dpiScale, bg);
            s.DrawRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, (_isFullScreen ? 6f : 5f) * dpiScale, border, 1f);

            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float d = rect.Width * 0.24f;
            float arm = d * 0.65f;

            if (_isFullScreen)
            {
                DrawCorner(s, cx - d, cy - d + arm, cx - d + arm, cy - d + arm, cx - d + arm, cy - d, fg, stroke);
                DrawCorner(s, cx + d, cy - d + arm, cx + d - arm, cy - d + arm, cx + d - arm, cy - d, fg, stroke);
                DrawCorner(s, cx - d, cy + d - arm, cx - d + arm, cy + d - arm, cx - d + arm, cy + d, fg, stroke);
                DrawCorner(s, cx + d, cy + d - arm, cx + d - arm, cy + d - arm, cx + d - arm, cy + d, fg, stroke);
            }
            else
            {
                DrawCorner(s, cx - d, cy - d + arm, cx - d, cy - d, cx - d + arm, cy - d, fg, stroke);
                DrawCorner(s, cx + d - arm, cy - d, cx + d, cy - d, cx + d, cy - d + arm, fg, stroke);
                DrawCorner(s, cx - d, cy + d - arm, cx - d, cy + d, cx - d + arm, cy + d, fg, stroke);
                DrawCorner(s, cx + d - arm, cy + d, cx + d, cy + d, cx + d, cy + d - arm, fg, stroke);
            }
        }

        private static void DrawUndockDockGlyph(IVisualizerSurface s, RectangleF rect, Color col, float stroke, bool isUndocked)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float half = rect.Width * 0.25f;
            float left = cx - half;
            float top = cy - half;
            float right = cx + half;
            float bottom = cy + half;

            if (!isUndocked)
            {
                // Pop-out / Undock glyph: open frame with outward up-right arrow
                s.DrawLine(left, top + half * 0.35f, left, bottom, col, stroke, roundCap: true);
                s.DrawLine(left, bottom, right - half * 0.35f, bottom, col, stroke, roundCap: true);
                s.DrawLine(left, top + half * 0.35f, cx - half * 0.05f, top + half * 0.35f, col, stroke, roundCap: true);
                s.DrawLine(right - half * 0.35f, bottom, right - half * 0.35f, cy + half * 0.05f, col, stroke, roundCap: true);

                // Diagonal arrow pointing up-right
                s.DrawLine(cx - half * 0.15f, cy + half * 0.15f, right, top, col, stroke, roundCap: true);
                s.DrawLine(right - half * 0.65f, top, right, top, col, stroke, roundCap: true);
                s.DrawLine(right, top, right, top + half * 0.65f, col, stroke, roundCap: true);
            }
            else
            {
                // Dock-back glyph: bottom dock container with inward down-left arrow
                s.DrawLine(left, top + half * 0.4f, left, bottom, col, stroke, roundCap: true);
                s.DrawLine(left, bottom, right - half * 0.25f, bottom, col, stroke, roundCap: true);
                s.DrawLine(right - half * 0.25f, bottom, right - half * 0.25f, cy + half * 0.15f, col, stroke, roundCap: true);

                // Diagonal arrow pointing down-left into dock
                float tipX = cx - half * 0.35f;
                float tipY = cy + half * 0.35f;
                s.DrawLine(right, top, tipX, tipY, col, stroke, roundCap: true);
                s.DrawLine(tipX, tipY - half * 0.6f, tipX, tipY, col, stroke, roundCap: true);
                s.DrawLine(tipX, tipY, tipX + half * 0.6f, tipY, col, stroke, roundCap: true);
            }
        }

        private static void DrawSwitchMonitorGlyph(IVisualizerSurface s, RectangleF rect, Color col, float stroke)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float mw = rect.Width * 0.54f;
            float mh = rect.Height * 0.38f;
            float mx = cx - mw * 0.5f;
            float my = cy - mh * 0.58f;

            // Monitor bezel + stand
            s.DrawRoundedRect(mx, my, mw, mh, 1.8f, col, stroke);
            float standTop = my + mh;
            float standBot = standTop + (rect.Height * 0.14f);
            s.DrawLine(cx, standTop, cx, standBot, col, stroke, roundCap: true);
            s.DrawLine(cx - mw * 0.28f, standBot, cx + mw * 0.28f, standBot, col, stroke, roundCap: true);

            // Clean right-pointing switch arrow inside monitor
            float ay = my + mh * 0.5f;
            float ax0 = cx - mw * 0.22f;
            float ax1 = cx + mw * 0.22f;
            float head = mw * 0.14f;
            s.DrawLine(ax0, ay, ax1, ay, col, stroke, roundCap: true);
            s.DrawLine(ax1 - head, ay - head, ax1, ay, col, stroke, roundCap: true);
            s.DrawLine(ax1 - head, ay + head, ax1, ay, col, stroke, roundCap: true);
        }

        private static void DrawCorner(IVisualizerSurface s, float x0, float y0, float x1, float y1, float x2, float y2, Color col, float stroke)
        {
            s.DrawLine(x0, y0, x1, y1, col, stroke, roundCap: true);
            s.DrawLine(x1, y1, x2, y2, col, stroke, roundCap: true);
        }

        private void DrawModeOverlayIfVisible(IVisualizerSurface s, float w, float h)
        {
            long elapsed = Environment.TickCount64 - _overlayShownAtTick;
            if (elapsed < 0 || elapsed >= OverlayHoldMs + OverlayFadeMs) return;

            float alphaFactor = elapsed <= OverlayHoldMs
                ? 1f
                : 1f - ((elapsed - OverlayHoldMs) / (float)OverlayFadeMs);
            alphaFactor = Math.Clamp(alphaFactor, 0f, 1f);

            int textAlpha = (int)(248 * alphaFactor);
            if (textAlpha <= 5) return;

            string label = _customOverlayText ?? $"{CurrentStyleName}  ({(_styleIndex + 1)}/{StyleNames.Length})";
            s.DrawCenteredOverlayText(
                label,
                w * 0.5f,
                h * 0.5f,
                w,
                h,
                Color.FromArgb(textAlpha, Theme.TextPrimary),
                Color.FromArgb((int)(225 * alphaFactor), 16, 19, 25),
                Color.FromArgb((int)(210 * alphaFactor), Theme.AccentTeal),
                DeviceDpi / 96f);
        }

        private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

        private static Color LerpColor(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            return Color.FromArgb(
                (int)Lerp(a.R, b.R, t),
                (int)Lerp(a.G, b.G, t),
                (int)Lerp(a.B, b.B, t));
        }

        private static Color HsvToColor(float hue, float sat, float val, int alpha)
        {
            float c = val * sat;
            float x = c * (1f - MathF.Abs(((hue / 60f) % 2f) - 1f));
            float m = val - c;

            float r, g, b;
            if (hue < 60f) { r = c; g = x; b = 0; }
            else if (hue < 120f) { r = x; g = c; b = 0; }
            else if (hue < 180f) { r = 0; g = c; b = x; }
            else if (hue < 240f) { r = 0; g = x; b = c; }
            else if (hue < 300f) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }

            return Color.FromArgb(
                Math.Clamp(alpha, 0, 255),
                Math.Clamp((int)((r + m) * 255f), 0, 255),
                Math.Clamp((int)((g + m) * 255f), 0, 255),
                Math.Clamp((int)((b + m) * 255f), 0, 255));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _d2d.Dispose();
                _overlayFont.Dispose();
                _captionFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

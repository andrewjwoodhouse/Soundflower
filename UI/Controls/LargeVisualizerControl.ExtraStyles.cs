using Soundflower.Audio;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    internal sealed partial class LargeVisualizerControl
    {
        // Vectorscope persistence ring buffer (pre-allocated up to Long 7 trailing frames of 64 points)
        private const int VectorTrailFrames = 7;
        private const int VectorSamples = 64;
        private readonly PointF[,] _vecTrail = new PointF[VectorTrailFrames, VectorSamples];
        private readonly PointF[] _vecDrawBuf = new PointF[VectorSamples];
        private int _vecTrailHead;

        // Analog & Modern Studio Dual VU needle physics (needle position 0..1, peak-hold ghost needle, clip LED hold)
        private StudioVuMeterRenderer? _studioVu;
        private float _vuLeftPos;
        private float _vuLeftVel;
        private float _vuRightPos;
        private float _vuRightVel;
        private float _vuLeftClipHold;
        private float _vuRightClipHold;
        private float _vuLeftPeakPos;
        private float _vuLeftPeakTimer;
        private float _vuRightPeakPos;
        private float _vuRightPeakTimer;

        // Starfield Warp state
        private const int WarpStarCount = 190;
        private readonly float[] _warpX = new float[WarpStarCount];
        private readonly float[] _warpY = new float[WarpStarCount];
        private readonly float[] _warpZ = new float[WarpStarCount];
        private readonly float[] _warpPrevZ = new float[WarpStarCount];
        private readonly float[] _warpTint = new float[WarpStarCount];

        // Realistic multi-layered log fire & swirling ember spark renderer (lazily instantiated)
        private LogFireRenderer? _logFire;

        // Pro visualizers (Thermal Spectrogram, RTA 1/3-Octave Mastering Analyzer, 3D Audio Terrain; lazily instantiated)
        private ProVisualizersRenderer? _proVisualizers;

        // Digital Rain column state
        private const int RainCols = 42;
        private readonly float[] _rainHead = new float[RainCols];
        private readonly float[] _rainSpeed = new float[RainCols];
        private readonly int[] _rainLen = new int[RainCols];

        // Scratch polyline buffers for Silk Waves, DNA, Synthwave
        private readonly PointF[] _extraCurveA = new PointF[64];
        private readonly PointF[] _extraCurveB = new PointF[64];

        // High-resolution CRT Phosphor X-Y Oscilloscope framebuffer (Left = X sideways, Right = Y up/down)
        private const int PhosphorLutSize = 4096;
        private static readonly uint[][] PhosphorLuts = BuildAllPhosphorLuts();

        private int _oscBufSize;
        private int _oscBloomSize;
        private int[]? _oscCore;
        private int[]? _oscBurnIn;
        private int[]? _oscBloom;
        private int[]? _oscBloomTemp;
        private uint[]? _oscPixels;
        private float _oscPrev0X, _oscPrev0Y;
        private float _oscPrev1X, _oscPrev1Y;
        private float _oscPrev2X, _oscPrev2Y;
        private bool _oscHasPrev;
        private float _oscPeakEnv = 0.85f;
        private float _oscSilentTime = 1.0f;
        private bool _oscFrameConsumed;

        private static uint[][] BuildAllPhosphorLuts()
        {
            return
            [
                // P31 Green (Classic Tektronix emerald green -> mint-white hot core)
                BuildPhosphorLut(bgR: 2, bgG: 5, bgB: 3, midR: 26, midG: 242, midB: 72, hotR: 226, hotG: 14, hotB: 180),
                // P11 Blue (High-speed lab blue -> electric ice-white hot core)
                BuildPhosphorLut(bgR: 2, bgG: 4, bgB: 8, midR: 38, midG: 162, midB: 252, hotR: 214, hotG: 90, hotB: 4),
                // P3 Amber (Warm vintage HP/terminal amber-gold -> incandescent warm white)
                BuildPhosphorLut(bgR: 6, bgG: 3, bgB: 1, midR: 252, midG: 158, midB: 24, hotR: 4, hotG: 96, hotB: 214),
                // P4 White (Crisp broadcast/clinical monochrome white)
                BuildPhosphorLut(bgR: 4, bgG: 4, bgB: 5, midR: 208, midG: 220, midB: 235, hotR: 46, hotG: 34, hotB: 20),
                // P28 Cyan (Vintage radar/avionics turquoise -> pale aqua-white)
                BuildPhosphorLut(bgR: 1, bgG: 5, bgB: 6, midR: 24, midG: 236, midB: 218, hotR: 224, hotG: 19, hotB: 36)
            ];
        }

        private static uint[] BuildPhosphorLut(
            float bgR, float bgG, float bgB,
            float midR, float midG, float midB,
            float hotR, float hotG, float hotB)
        {
            var lut = new uint[PhosphorLutSize];
            for (int i = 0; i < PhosphorLutSize; i++)
            {
                // Filmic CRT phosphor curve: obsidian CRT glass -> rich phosphor bloom -> electric trace -> incandescent white core
                float e = i / 360f;
                float glow = 1f - MathF.Exp(-e * 0.95f);
                float glowBright = MathF.Pow(glow, 0.80f);
                float core = 1f - MathF.Exp(-MathF.Max(0f, e - 0.62f) * 0.65f);
                float core2 = core * core;

                int r = (int)Math.Clamp(bgR + (glowBright * midR) + (core2 * hotR), 0f, 255f);
                int g = (int)Math.Clamp(bgG + (glowBright * midG) + (core2 * hotG), 0f, 255f);
                int b = (int)Math.Clamp(bgB + (glowBright * midB) + (core2 * hotB), 0f, 255f);
                lut[i] = 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
            }
            return lut;
        }

        private static (byte R, byte G, byte B) GetPhosphorAccentRgb(OscilloscopePhosphorColor color) => color switch
        {
            OscilloscopePhosphorColor.P11Blue => (78, 178, 255),
            OscilloscopePhosphorColor.P3Amber => (255, 176, 56),
            OscilloscopePhosphorColor.P4White => (205, 218, 232),
            OscilloscopePhosphorColor.P28Cyan => (54, 236, 218),
            _ => (68, 206, 118)
        };

        private void InitializeExtraProceduralTables()
        {
            var rng = new Random(9001);

            for (int i = 0; i < WarpStarCount; i++)
            {
                RespawnWarpStar(rng, i, randomZ: true);
            }

            for (int i = 0; i < RainCols; i++)
            {
                _rainHead[i] = (float)(rng.NextDouble() * 24.0);
                _rainSpeed[i] = 7.5f + (float)rng.NextDouble() * 11.0f;
                _rainLen[i] = 6 + rng.Next(11);
            }
        }

        private void RespawnWarpStar(Random rng, int i, bool randomZ)
        {
            float angle = (float)(rng.NextDouble() * Math.PI * 2.0);
            float rad = 0.08f + (float)Math.Pow(rng.NextDouble(), 0.65) * 0.92f;
            _warpX[i] = MathF.Cos(angle) * rad;
            _warpY[i] = MathF.Sin(angle) * rad;
            _warpZ[i] = randomZ ? (0.06f + (float)rng.NextDouble() * 0.94f) : 1.0f;
            _warpPrevZ[i] = _warpZ[i];
            _warpTint[i] = (float)rng.NextDouble();
        }

        private void ReleaseOscilloscopeBuffers()
        {
            _oscCore = null;
            _oscBurnIn = null;
            _oscBloom = null;
            _oscBloomTemp = null;
            _oscPixels = null;
            _oscBufSize = 0;
            _oscBloomSize = 0;
            _oscHasPrev = false;
        }

        private void UpdateExtraStyleState(float dt)
        {
            LargeVisualizerStyle activeStyle = CurrentStyle;
            float speedMul = _largeOptions.SpeedMultiplier;

            switch (activeStyle)
            {
                case LargeVisualizerStyle.Vectorscope:
                    // Vectorscope persistence trail snapshot (normalized stereo coordinates rotated 45 deg)
                    _vecTrailHead = (_vecTrailHead + 1) % VectorTrailFrames;
                    for (int i = 0; i < VectorSamples; i++)
                    {
                        float l = _waveLeft[i * 2];
                        float r = _waveRight[i * 2];
                        float vx = (l - r) * 0.7071f;
                        float vy = (l + r) * 0.7071f;
                        _vecTrail[_vecTrailHead, i] = new PointF(vx, vy);
                    }
                    break;

                case LargeVisualizerStyle.AnalogVuMeters:
                case LargeVisualizerStyle.ModernVuMeters:
                {
                    float leftRms = 0f, rightRms = 0f;
                    for (int b = 0; b < 12; b++)
                    {
                        leftRms += _specLeft[b];
                        rightRms += _specRight[b];
                    }
                    float targetL = Math.Clamp((leftRms / 12f) * 1.18f, 0f, 1.05f);
                    float targetR = Math.Clamp((rightRms / 12f) * 1.18f, 0f, 1.05f);

                    UpdateVuNeedle(targetL, ref _vuLeftPos, ref _vuLeftVel, ref _vuLeftClipHold, ref _vuLeftPeakPos, ref _vuLeftPeakTimer, dt, _largeOptions.VuBallistics);
                    UpdateVuNeedle(targetR, ref _vuRightPos, ref _vuRightVel, ref _vuRightClipHold, ref _vuRightPeakPos, ref _vuRightPeakTimer, dt, _largeOptions.VuBallistics);
                    break;
                }

                case LargeVisualizerStyle.StarfieldWarp:
                {
                    float warpSpeed = (0.45f + (_bass * 1.65f) + (_beat * 1.25f)) * dt * speedMul;
                    for (int i = 0; i < WarpStarCount; i++)
                    {
                        _warpPrevZ[i] = _warpZ[i];
                        _warpZ[i] -= warpSpeed * (0.65f + 0.55f * _warpTint[i]);
                        if (_warpZ[i] <= 0.03f)
                        {
                            float seed = (_time * 17.3f + i * 2.39996f);
                            float rad = 0.08f + ((MathF.Sin(seed * 3.1f) * 0.5f + 0.5f) * 0.90f);
                            _warpX[i] = MathF.Cos(seed) * rad;
                            _warpY[i] = MathF.Sin(seed) * rad;
                            _warpZ[i] = 1.0f;
                            _warpPrevZ[i] = 1.0f;
                        }
                    }
                    break;
                }

                case LargeVisualizerStyle.FireEmbers:
                    (_logFire ??= new LogFireRenderer()).Update(dt, _bass, _mid, _energy, _beat, _largeOptions);
                    break;

                case LargeVisualizerStyle.ThermalSpectrogram:
                case LargeVisualizerStyle.RtaMasteringAnalyzer:
                case LargeVisualizerStyle.AudioTerrain3D:
                    (_proVisualizers ??= new ProVisualizersRenderer()).Update(dt, _time, _spec, _specLeft, _specRight, _bass, _mid, _beat, activeStyle, _largeOptions);
                    break;

                case LargeVisualizerStyle.DigitalRain:
                    for (int c = 0; c < RainCols; c++)
                    {
                        int band = (c * Bands) / RainCols;
                        float bandEnergy = _spec[band];
                        _rainHead[c] += (_rainSpeed[c] * (0.45f + bandEnergy * 1.65f)) * dt * speedMul;
                        if (_rainHead[c] - _rainLen[c] > 22f)
                        {
                            _rainHead[c] = -2f - (c % 5);
                        }
                    }
                    break;

                case LargeVisualizerStyle.Oscilloscope:
                    _oscFrameConsumed = false;
                    if (_oscSampleCount > 0)
                    {
                        float peak = 0f;
                        for (int i = 0; i < _oscSampleCount; i++)
                        {
                            float ax = MathF.Abs(_oscLeft[i]);
                            float ay = MathF.Abs(_oscRight[i]);
                            if (ax > peak) peak = ax;
                            if (ay > peak) peak = ay;
                        }

                        if (peak > 0.0025f)
                        {
                            _oscSilentTime = 0f;
                            float rate = peak > _oscPeakEnv ? 14f : 0.28f;
                            _oscPeakEnv += (peak - _oscPeakEnv) * MathF.Min(1f, dt * rate);
                        }
                        else
                        {
                            _oscSilentTime += dt;
                        }
                    }
                    else
                    {
                        _oscSilentTime += dt;
                    }
                    break;
            }
        }

        private static void UpdateVuNeedle(
            float target,
            ref float pos,
            ref float vel,
            ref float clipHold,
            ref float peakPos,
            ref float peakTimer,
            float dt,
            VuMeterBallistics ballistics)
        {
            (float stiffness, float damping) = ballistics switch
            {
                VuMeterBallistics.VintageSmooth => (68f, 13.5f),
                VuMeterBallistics.FastPeakPpm => (330f, 26.5f),
                _ => (135f, 17.5f)
            };

            float accel = ((target - pos) * stiffness) - (vel * damping);
            vel += accel * dt;
            pos = Math.Clamp(pos + vel * dt, 0f, 1.04f);

            // Clip LED triggers when crossing 0 dB VU (~0.744 on authentic scale)
            if (pos > 0.78f)
            {
                clipHold = 0.45f;
            }
            else if (clipHold > 0f)
            {
                clipHold = MathF.Max(0f, clipHold - dt);
            }

            // Crimson peak-hold ghost needle with 1.8s hold + smooth studio decay
            if (pos >= peakPos)
            {
                peakPos = pos;
                peakTimer = 1.8f;
            }
            else if (peakTimer > 0f)
            {
                peakTimer -= dt;
            }
            else
            {
                peakPos = MathF.Max(pos, peakPos - (dt * 0.28f));
            }
        }

        // 13. VECTORSCOPE (Lissajous X-Y Stereo Phase CRT Scope)
        private void DrawVectorscope(IVisualizerSurface s, float w, float h, float rs)
        {
            s.FillRadialGlow(w * 0.5f, h * 0.5f, w * 0.55f, h * 0.65f, Color.FromArgb(255, 8, 24, 22), Color.FromArgb(255, 3, 8, 9));

            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float radius = MathF.Min(w, h) * 0.42f;
            int trailFrames = _largeOptions.CustomMode switch { 0 => 2, 2 => VectorTrailFrames, _ => 4 };
            bool showGraticule = _largeOptions.CustomToggleA;
            bool showNodes = _largeOptions.CustomToggleB;

            if (showGraticule)
            {
                // Studio CRT graticule (outer ring, inner ring, crosshairs, diagonal L/R axes)
                Color gridCol = Color.FromArgb(46, 72, 185, 162);
                s.DrawEllipse(cx, cy, radius, radius, gridCol, 1f * rs);
                s.DrawEllipse(cx, cy, radius * 0.5f, radius * 0.5f, Color.FromArgb(30, 72, 185, 162), 0.9f * rs);
                s.DrawLine(cx - radius * 1.08f, cy, cx + radius * 1.08f, cy, gridCol, 0.9f * rs);
                s.DrawLine(cx, cy - radius * 1.08f, cx, cy + radius * 1.08f, gridCol, 0.9f * rs);

                float diag = radius * 0.76f;
                Color diagCol = Color.FromArgb(36, 72, 185, 162);
                s.DrawLine(cx - diag, cy - diag, cx + diag, cy + diag, diagCol, 0.85f * rs);
                s.DrawLine(cx - diag, cy + diag, cx + diag, cy - diag, diagCol, 0.85f * rs);
            }

            // Draw trailing phosphor echo frames oldest -> newest
            float gain = radius * (1.15f + _energy * 0.35f);
            for (int age = trailFrames - 1; age >= 0; age--)
            {
                int slot = (_vecTrailHead - age + VectorTrailFrames) % VectorTrailFrames;
                float freshness = 1f - (age / (float)trailFrames);

                for (int i = 0; i < VectorSamples; i++)
                {
                    PointF raw = _vecTrail[slot, i];
                    // Add subtle harmonic Lissajous whisper when audio is very quiet so the scope feels alive
                    float idle = _energy < 0.03f ? 0.10f : 0f;
                    float ix = raw.X + (idle * MathF.Sin((i * 0.2f) + (_time * 2.4f)));
                    float iy = raw.Y + (idle * MathF.Cos((i * 0.3f) - (_time * 1.9f)));

                    _vecDrawBuf[i] = new PointF(
                        cx + Math.Clamp(ix * gain, -radius * 1.15f, radius * 1.15f),
                        cy - Math.Clamp(iy * gain, -radius * 1.05f, radius * 1.05f));
                }

                // Wide phosphor bloom + crisp bright trace on newest frame
                int haloAlpha = (int)(24 + freshness * 72);
                s.DrawPolyline(_vecDrawBuf, VectorSamples, Color.FromArgb(haloAlpha, 44, 232, 188), (4.2f - (1f - freshness) * 2.2f) * rs, closed: false, roundCap: true);

                int coreAlpha = (int)(65 + freshness * 185);
                Color coreCol = age == 0
                    ? Color.FromArgb(coreAlpha, 198, 255, 242)
                    : Color.FromArgb(coreAlpha, 76, 238, 198);
                s.DrawPolyline(_vecDrawBuf, VectorSamples, coreCol, (1.5f - (1f - freshness) * 0.7f) * rs, closed: false, roundCap: true);
            }

            if (showNodes)
            {
                // Bright phosphor spot nodes along newest trace
                float dotR = 1.6f * rs;
                Color nodeCol = Color.FromArgb(200, 215, 255, 246);
                for (int i = 0; i < VectorSamples; i += 4)
                {
                    s.FillEllipse(_vecDrawBuf[i].X, _vecDrawBuf[i].Y, dotR, dotR, nodeCol);
                }
            }
        }

        // 14 & 15. ANALOG & MODERN VU METERS: Broadcast-grade recessed dual studio VU meters
        private void DrawAnalogVuMeters(IVisualizerSurface s, float w, float h, float rs, bool modernDark)
        {
            bool showPeak = _largeOptions.PeakHoldEnabled;
            (_studioVu ??= new StudioVuMeterRenderer()).Render(
                s, w, h, rs,
                _vuLeftPos, _vuRightPos,
                _vuLeftPeakPos, _vuRightPeakPos,
                showPeak && _vuLeftClipHold > 0f,
                showPeak && _vuRightClipHold > 0f,
                modernDark,
                _largeOptions);
        }

        // 15. CIRCULAR RADIAL EQ (Sunburst): 64 glowing radial bars around a beat-pulsing ring
        private void DrawRadialSunburst(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float minDim = MathF.Min(w, h);
            float innerR = minDim * (0.21f + _bass * 0.035f + _beat * 0.02f);
            float maxBarLen = minDim * 0.25f;

            // Core beat halo
            s.FillRadialGlow(
                cx, cy, innerR * 1.45f, innerR * 1.45f,
                Color.FromArgb((int)(55 + _bass * 85), 88, 172, 245),
                Color.FromArgb(0, 120, 56, 210));

            int rayCount = _largeOptions.CustomMode switch { 0 => 32, 2 => 96, _ => 64 };
            bool innerReflection = _largeOptions.CustomToggleA;
            float rot = _time * 0.22f;

            for (int i = 0; i < rayCount; i++)
            {
                // Symmetric stereo wrap: right half = Right channel, left half = Left channel
                bool isLeftHalf = i >= (rayCount / 2);
                int halfIdx = isLeftHalf ? (rayCount - 1 - i) : i;
                int band = Math.Clamp((halfIdx * Bands) / (rayCount / 2), 0, Bands - 1);

                float amp = isLeftHalf ? _specLeft[band] : _specRight[band];
                float peak = _specPeaks[band];

                float angle = ((i / (float)rayCount) * MathF.PI * 2f) - (MathF.PI * 0.5f) + rot;
                float cos = MathF.Cos(angle);
                float sin = MathF.Sin(angle);

                float hue = ((halfIdx / (float)(rayCount / 2)) * 165f + 178f + (_time * 18f)) % 360f;
                Color barCol = HsvToColor(hue, 0.78f, 0.96f, 235);

                float outLen = (3f * rs) + (amp * maxBarLen);
                float x0 = cx + cos * innerR;
                float y0 = cy + sin * innerR;
                float x1 = cx + cos * (innerR + outLen);
                float y1 = cy + sin * (innerR + outLen);
                s.DrawLine(x0, y0, x1, y1, barCol, (rayCount == 96 ? 1.8f : rayCount == 32 ? 3.2f : 2.3f) * rs, roundCap: true);

                // Subtle inward reflection ray
                if (innerReflection)
                {
                    float inLen = amp * innerR * 0.42f;
                    if (inLen > 2f)
                    {
                        s.DrawLine(x0, y0, cx + cos * (innerR - inLen), cy + sin * (innerR - inLen), Color.FromArgb(72, barCol), 1.5f * rs, roundCap: true);
                    }
                }

                // Floating peak pip
                if (_largeOptions.PeakHoldEnabled)
                {
                    float pkR = innerR + (4f * rs) + (peak * maxBarLen) + (3f * rs);
                    s.FillEllipse(cx + cos * pkR, cy + sin * pkR, 1.4f * rs, 1.4f * rs, Color.FromArgb(210, 235, 245, 255));
                }
            }

            s.DrawEllipse(cx, cy, innerR, innerR, Color.FromArgb(180, 170, 224, 255), 1.4f * rs);
        }

        // 16. AURORA BOREALIS: Sweeping translucent northern lights curtains across a starry midnight sky
        private void DrawAuroraBorealis(IVisualizerSurface s, float w, float h, float rs)
        {
            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(4, 10, 24), Color.FromArgb(8, 26, 36));

            if (_largeOptions.CustomToggleA)
            {
                // Gentle northern stars
                for (int i = 0; i < StarCount; i++)
                {
                    if (_starY[i] > 0.78f) continue;
                    int a = (int)((45 + 100 * _starAlpha[i]) * (0.65f + 0.35f * MathF.Sin(_time * 1.8f + i)));
                    float sz = 1.2f * rs;
                    s.FillEllipse(_starX[i] * w, _starY[i] * h, sz, sz, Color.FromArgb(Math.Clamp(a, 15, 175), 210, 232, 255));
                }
            }

            int curtains = _largeOptions.CustomMode switch { 0 => 2, 2 => 6, _ => 4 };
            const int shafts = 32;

            for (int c = 0; c < curtains; c++)
            {
                float cFrac = curtains > 1 ? c / (float)(curtains - 1) : 0f;
                float baseY = h * (0.64f - cFrac * 0.14f);
                float shaftW = (w / shafts) * 1.38f;

                for (int i = 0; i < shafts; i++)
                {
                    float xn = i / (float)(shafts - 1);
                    int band = Math.Clamp((int)(xn * (Bands - 1)), 0, Bands - 1);
                    float spec = _spec[band];

                    float wave = MathF.Sin((xn * 5.2f) + (_time * (0.45f + c * 0.12f)) + (c * 1.7f));
                    float ripple = MathF.Cos((xn * 10.5f) - (_time * 0.85f) + (c * 2.1f));

                    float px = xn * w;
                    float skirtY = baseY + (wave * h * 0.12f) + (ripple * h * 0.04f);
                    float curtainH = h * (0.24f + (spec * 0.34f) + ((wave * 0.5f + 0.5f) * 0.14f));
                    float topY = skirtY - curtainH;

                    int alpha = (int)Math.Clamp((22 + (spec * 68) + (0.5f + 0.5f * ripple) * 28) * (1f - cFrac * 0.25f), 12, 125);

                    // Lower emerald glow -> mid teal -> upper violet-magenta shimmer
                    Color skirtCol = c % 2 == 0
                        ? Color.FromArgb(alpha, 46, 224, 152)
                        : Color.FromArgb(alpha, 56, 198, 224);
                    Color topCol = c < (curtains / 2)
                        ? Color.FromArgb(Math.Max(6, alpha / 2), 142, 82, 238)
                        : Color.FromArgb(Math.Max(6, alpha / 2), 192, 88, 218);

                    s.DrawLine(px, skirtY, px + (wave * 10f * rs), topY + curtainH * 0.42f, skirtCol, shaftW, roundCap: false);
                    s.DrawLine(px + (wave * 10f * rs), topY + curtainH * 0.42f, px + (wave * 18f * rs), topY, topCol, shaftW * 0.85f, roundCap: false);
                }
            }
        }

        // 17. SILK WAVES: Layered smooth translucent fluid wave ribbons in sapphire, cyan & magenta
        private void DrawSilkWaves(IVisualizerSurface s, float w, float h, float rs)
        {
            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(6, 10, 24), Color.FromArgb(14, 12, 32));

            int layers = _largeOptions.CustomMode switch { 0 => 4, 2 => 10, _ => 7 };
            bool waveRipple = _largeOptions.CustomToggleA;
            const int pts = 64;
            float midY = h * 0.52f;

            for (int l = 0; l < layers; l++)
            {
                float frac = layers > 1 ? l / (float)(layers - 1) : 0.5f;
                float freq1 = 2.1f + (l * 0.45f);
                float freq2 = 4.6f - (l * 0.32f);
                float speed = 0.72f + (l * 0.16f);
                float yOffset = (frac - 0.5f) * h * 0.30f;

                int bandA = (l * 4) % Bands;
                int bandB = (l * 4 + 12) % Bands;
                float layerAmp = 0.28f + (_spec[bandA] * 0.65f) + (_spec[bandB] * 0.35f);

                for (int i = 0; i < pts; i++)
                {
                    float xn = i / (float)(pts - 1);
                    float envelope = MathF.Sin(xn * MathF.PI); // tapers gracefully toward edges
                    float w1 = MathF.Sin((xn * MathF.PI * freq1) + (_time * speed) + (l * 1.1f));
                    float w2 = MathF.Cos((xn * MathF.PI * freq2) - (_time * speed * 0.65f) + (l * 0.7f));
                    float audioRipple = waveRipple ? (_waveLeft[i * 2] * 0.28f * envelope) : 0f;

                    float py = midY + yOffset + ((w1 * 0.62f + w2 * 0.38f) * layerAmp * h * 0.24f * (0.35f + 0.65f * envelope)) + (audioRipple * h * 0.24f);
                    _extraCurveA[i] = new PointF(xn * w, py);
                }

                Color col = frac < 0.5f
                    ? LerpColor(Color.FromArgb(64, 138, 248), Color.FromArgb(72, 224, 218), frac * 2f)
                    : LerpColor(Color.FromArgb(72, 224, 218), Color.FromArgb(218, 92, 212), (frac - 0.5f) * 2f);

                // Soft broad silk veil + bright specular rim line
                s.DrawPolyline(_extraCurveA, pts, Color.FromArgb(32, col), (14f + l * 1.2f) * rs, closed: false, roundCap: true);
                s.DrawPolyline(_extraCurveA, pts, Color.FromArgb(76, col), 5.2f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_extraCurveA, pts, Color.FromArgb(195, LerpColor(col, Color.White, 0.45f)), 1.35f * rs, closed: false, roundCap: true);
            }
        }

        // 18. STARFIELD WARP: Hyperspace star streaks surging with bass & beat impulses
        private void DrawStarfieldWarp(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            float proj = MathF.Min(w, h) * 0.68f;
            float streakMul = _largeOptions.CustomMode switch { 0 => 0.15f, 2 => 2.4f, _ => 1.0f };

            if (_largeOptions.CustomToggleA)
            {
                // Subtle deep-space warp glow at center
                s.FillRadialGlow(
                    cx, cy, w * 0.24f, h * 0.28f,
                    Color.FromArgb((int)(22 + _bass * 55 + _beat * 35), 96, 138, 255),
                    Color.FromArgb(0, 20, 12, 48));
            }

            for (int i = 0; i < WarpStarCount; i++)
            {
                float z = MathF.Max(0.03f, _warpZ[i]);
                float tailBoost = (0.04f + _bass * 0.10f + _beat * 0.08f) * streakMul;
                float pz = MathF.Max(z, _warpPrevZ[i] + tailBoost);

                float x1 = cx + (_warpX[i] / z) * proj;
                float y1 = cy + (_warpY[i] / z) * proj;
                float x0 = cx + (_warpX[i] / pz) * proj;
                float y0 = cy + (_warpY[i] / pz) * proj;

                if (x0 < -40 || x0 > w + 40 || y0 < -40 || y0 > h + 40) continue;

                float closeness = Math.Clamp(1f - z, 0f, 1f);
                Color starCol = _warpTint[i] < 0.35f
                    ? Color.FromArgb(156, 212, 255)
                    : _warpTint[i] < 0.60f
                        ? Color.FromArgb(198, 168, 255)
                        : Color.FromArgb(245, 248, 255);

                int alpha = (int)Math.Clamp(40 + closeness * 215, 25, 255);
                float stroke = (0.7f + closeness * 2.1f) * rs;

                s.DrawLine(x0, y0, x1, y1, Color.FromArgb(alpha, starCol), stroke, roundCap: true);
                if (closeness > 0.55f || _largeOptions.CustomMode == 0)
                {
                    float headR = (0.9f + closeness * 1.4f) * rs;
                    s.FillEllipse(x1, y1, headR, headR, Color.FromArgb(alpha, 255, 255, 255));
                }
            }
        }

        // 19. SYNTHWAVE HORIZON: Retro striped sunset sun, mountains & scrolling neon perspective laser grid
        private void DrawSynthwaveHorizon(IVisualizerSurface s, float w, float h, float rs)
        {
            float cx = w * 0.5f;
            float horizonY = h * 0.54f;

            // Outrun twilight sky
            s.FillLinearGradientRect(0, 0, w, horizonY, Color.FromArgb(20, 10, 56), Color.FromArgb(138, 28, 104));
            // Dark floor below horizon
            s.FillLinearGradientRect(0, horizonY, w, h - horizonY, Color.FromArgb(26, 8, 44), Color.FromArgb(8, 5, 18));

            if (_largeOptions.CustomToggleA)
            {
                // Glowing retro sunset sun
                float sunR = MathF.Min(w, h) * (0.28f + _bass * 0.032f + _beat * 0.015f);
                float sunY = horizonY - (sunR * 0.32f);

                s.FillRadialGlow(cx, sunY, sunR * 1.55f, sunR * 1.35f, Color.FromArgb(115, 255, 92, 148), Color.FromArgb(0, 140, 20, 110));

                // Render striped sunset disc via horizontal slices (golden top -> orange mid -> hot pink bottom, scanline cutouts)
                int sunSlices = 22;
                float sliceH = (sunR * 2f) / sunSlices;
                for (int i = 0; i < sunSlices; i++)
                {
                    float frac = i / (float)(sunSlices - 1);
                    float sy = (sunY - sunR) + (i * sliceH);
                    if (sy > horizonY) break;

                    float dy = (sy + sliceH * 0.5f) - sunY;
                    float halfW = MathF.Sqrt(MathF.Max(0f, (sunR * sunR) - (dy * dy)));
                    if (halfW < 1f) continue;

                    // Classic Synthwave horizontal scanline gaps in lower half of the sun
                    float gapFactor = frac > 0.45f ? (frac - 0.45f) * 0.82f : 0f;
                    float drawH = MathF.Max(1f, sliceH * (1f - gapFactor));

                    Color sunCol = frac < 0.5f
                        ? LerpColor(Color.FromArgb(255, 232, 92), Color.FromArgb(255, 128, 62), frac * 2f)
                        : LerpColor(Color.FromArgb(255, 128, 62), Color.FromArgb(245, 42, 138), (frac - 0.5f) * 2f);

                    s.FillRect(cx - halfW, sy, halfW * 2f, MathF.Min(drawH, horizonY - sy), sunCol);
                }
            }

            if (_largeOptions.CustomToggleB)
            {
                // Audio-reactive mountain range silhouettes framing the sun
                const int mCols = 48;
                float mStep = w / (mCols - 1);
                for (int i = 0; i < mCols; i++)
                {
                    float xn = (i / (float)(mCols - 1)) * 2f - 1f;
                    float sideMask = MathF.Min(1f, MathF.Abs(xn) * 1.35f); // valley in center framing the sun
                    int band = Math.Clamp((int)(MathF.Abs(xn) * (Bands - 1)), 0, Bands - 1);
                    float ridge = (0.18f + 0.45f * MathF.Abs(MathF.Sin(xn * 7.5f)) + (_spec[band] * 0.55f)) * sideMask;
                    float mh = ridge * h * 0.24f;
                    float px = i * mStep;
                    s.FillRect(px - mStep * 0.55f, horizonY - mh, mStep * 1.15f, mh + 1f, Color.FromArgb(245, 18, 10, 38));
                    _extraCurveA[i] = new PointF(px, horizonY - mh);
                }
                s.DrawPolyline(_extraCurveA, mCols, Color.FromArgb(190, 92, 234, 255), 1.3f * rs);
            }

            // Scrolling 3D neon magenta & cyan perspective laser grid
            float floorH = h - horizonY;
            const int hLines = 11;
            float scroll = (_time * 1.35f) % 1f;
            for (int r = 0; r < hLines; r++)
            {
                float t = (r + scroll) / hLines;
                float y = horizonY + (MathF.Pow(t, 2.05f) * floorH);
                int alpha = (int)(55 + t * 180);
                s.DrawLine(0, y, w, y, Color.FromArgb(alpha, 238, 62, 212), (0.85f + t * 0.9f) * rs);
            }

            const int vLines = 18;
            for (int c = 0; c < vLines; c++)
            {
                float xn = ((c / (float)(vLines - 1)) * 2f) - 1f;
                float xTop = cx + (xn * w * 0.22f);
                float xBot = cx + (xn * w * 1.35f);
                Color vCol = MathF.Abs(xn) < 0.25f ? Color.FromArgb(165, 86, 232, 255) : Color.FromArgb(150, 224, 58, 210);
                s.DrawLine(xTop, horizonY, xBot, h, vCol, 1.0f * rs);
            }

            // Bright neon horizon laser seam
            s.DrawLine(0, horizonY, w, horizonY, Color.FromArgb(240, 255, 142, 228), 1.6f * rs);
        }

        // 20. DNA DOUBLE HELIX: Rotating 3D stereo double helix with frequency-pulsing base pairs
        private void DrawDnaHelix(IVisualizerSurface s, float w, float h, float rs)
        {
            s.FillLinearGradientRect(0, 0, w, h, Color.FromArgb(7, 10, 24), Color.FromArgb(12, 8, 22));

            float padX = w * 0.08f;
            float spanW = w - (padX * 2f);
            float cy = h * 0.5f;
            float ampY = h * (0.30f + _bass * 0.045f + _beat * 0.02f);
            float twistFreq = _largeOptions.CustomMode switch { 0 => 2.0f, 2 => 5.0f, _ => 3.2f };
            bool showRungs = _largeOptions.CustomToggleA;
            bool showOrbs = _largeOptions.CustomToggleB;

            const int pairs = 32;
            float spin = _time * 1.55f;

            // Compute strand A (Left channel - cyan) and strand B (Right channel - magenta)
            for (int i = 0; i < pairs; i++)
            {
                float frac = i / (float)(pairs - 1);
                float px = padX + (frac * spanW);
                float theta = (frac * MathF.PI * twistFreq) - spin;

                float sinT = MathF.Sin(theta);
                float cosT = MathF.Cos(theta);

                float ampA = 1f + (_specLeft[i] * 0.28f);
                float ampB = 1f + (_specRight[i] * 0.28f);

                float yA = cy + (sinT * ampY * ampA);
                float yB = cy - (sinT * ampY * ampB);

                _extraCurveA[i] = new PointF(px, yA);
                _extraCurveB[i] = new PointF(px, yB);

                if (showRungs)
                {
                    // Glowing base-pair rung connecting strand A and strand B
                    float energy = _spec[i];
                    float depthShade = 0.45f + 0.55f * MathF.Abs(cosT);
                    int rungAlpha = (int)Math.Clamp((48 + energy * 165) * depthShade, 25, 225);
                    Color rungCol = LerpColor(Color.FromArgb(72, 212, 240), Color.FromArgb(228, 96, 224), frac);
                    s.DrawLine(px, yA, px, yB, Color.FromArgb(rungAlpha, rungCol), (1.1f + energy * 1.4f) * rs, roundCap: true);
                }
            }

            // Soft glowing helix backbones
            s.DrawPolyline(_extraCurveA, pairs, Color.FromArgb(65, 56, 216, 242), 5.0f * rs, closed: false, roundCap: true);
            s.DrawPolyline(_extraCurveB, pairs, Color.FromArgb(65, 226, 86, 218), 5.0f * rs, closed: false, roundCap: true);
            s.DrawPolyline(_extraCurveA, pairs, Color.FromArgb(220, 128, 240, 255), 1.8f * rs, closed: false, roundCap: true);
            s.DrawPolyline(_extraCurveB, pairs, Color.FromArgb(220, 248, 152, 242), 1.8f * rs, closed: false, roundCap: true);

            if (showOrbs)
            {
                // Depth-shaded glowing nucleotide orbs along both strands
                for (int i = 0; i < pairs; i++)
                {
                    float frac = i / (float)(pairs - 1);
                    float cosT = MathF.Cos((frac * MathF.PI * twistFreq) - spin);

                    float scaleA = 0.7f + (cosT * 0.35f);
                    float scaleB = 0.7f - (cosT * 0.35f);

                    float rA = (2.1f + _specLeft[i] * 2.4f) * scaleA * rs;
                    float rB = (2.1f + _specRight[i] * 2.4f) * scaleB * rs;

                    s.FillEllipse(_extraCurveA[i].X, _extraCurveA[i].Y, rA, rA, Color.FromArgb((int)(145 + scaleA * 100), 156, 245, 255));
                    s.FillEllipse(_extraCurveB[i].X, _extraCurveB[i].Y, rB, rB, Color.FromArgb((int)(145 + scaleB * 100), 255, 162, 246));
                }
            }
        }

        // 21. FIRE & EMBERS: Realistic crackling wood-burning log fire with coal bed, charred timber, turbulent flames & swirling sparks
        private void DrawFireEmbers(IVisualizerSurface s, float w, float h, float rs)
        {
            (_logFire ??= new LogFireRenderer()).Render(s, w, h, rs, _time, _spec, _bass, _mid, _treble, _energy, _beat, _largeOptions);
        }

        // 22. DIGITAL RAIN: Cascading neon-emerald Matrix columns driven by frequency bands
        private void DrawDigitalRain(IVisualizerSurface s, float w, float h, float rs)
        {
            s.SetAntialias(false);

            const int rows = 20;
            float cellW = w / RainCols;
            float cellH = h / rows;
            float padX = MathF.Max(1.2f, cellW * 0.22f);
            float padY = MathF.Max(1.2f, cellH * 0.20f);
            float trailMul = _largeOptions.CustomMode switch { 0 => 0.55f, 2 => 1.65f, _ => 1.0f };
            bool brightLead = _largeOptions.CustomToggleA;
            bool shimmerEnabled = _largeOptions.CustomToggleB;

            for (int c = 0; c < RainCols; c++)
            {
                int band = (c * Bands) / RainCols;
                float amp = _spec[band];
                int headRow = (int)MathF.Floor(_rainHead[c]);
                int trail = Math.Max(3, (int)((_rainLen[c] + (amp * 6f)) * trailMul));
                float x = (c * cellW) + padX;
                float bw = MathF.Max(2f, cellW - (padX * 2f));
                float bh = MathF.Max(2f, cellH - (padY * 2f));

                for (int r = 0; r < rows; r++)
                {
                    int dist = headRow - r;
                    if (dist < 0 || dist > trail) continue;

                    float y = (r * cellH) + padY;

                    if (dist == 0 && brightLead)
                    {
                        // Incandescent mint-white leading cell
                        s.FillRect(x, y, bw, bh, Color.FromArgb(245, 215, 255, 226));
                    }
                    else
                    {
                        float fade = 1f - (dist / (float)(trail + 1));
                        // Pseudo-random per-cell flicker for classic digital-glyph shimmer
                        float flicker = shimmerEnabled ? (0.72f + 0.28f * MathF.Sin((c * 13.7f) + (r * 7.3f) + (_time * 9f))) : 1f;
                        int alpha = (int)Math.Clamp((fade * fade) * (155 + amp * 100) * flicker, 14, 245);
                        int gCol = (int)Math.Clamp(165 + (fade * 88) + (amp * 35), 110, 255);
                        int rCol = (int)(26 + fade * 42);
                        int bCol = (int)(44 + fade * 54);
                        s.FillRect(x, y, bw, bh, Color.FromArgb(alpha, rCol, gCol, bCol));
                    }
                }
            }

            s.SetAntialias(true);
        }

        private void EnsureOscilloscopeBuffer(int desiredSize)
        {
            int target = Math.Clamp((desiredSize + 3) & ~3, 384, 1024);
            if (_oscBufSize == target && _oscCore != null && _oscBurnIn != null && _oscBloom != null
                && _oscBloomTemp != null && _oscPixels != null)
            {
                return;
            }

            _oscBufSize = target;
            _oscBloomSize = target >> 2;
            int total = target * target;
            _oscCore = new int[total];
            _oscBurnIn = new int[total];
            _oscBloom = new int[_oscBloomSize * _oscBloomSize];
            _oscBloomTemp = new int[_oscBloomSize * _oscBloomSize];
            _oscPixels = new uint[total];
            _oscHasPrev = false;
        }

        // 23. OSCILLOSCOPE (X-Y): High-resolution CRT phosphor simulator with selectable phosphor colors,
        // persistence, optical glow, burn-in, scanlines, phosphor mask, and graticule.
        private unsafe void DrawOscilloscopeXY(IVisualizerSurface s, float w, float h, float rs)
        {
            OscilloscopeCrtOptions crt = _crtOptions;
            int phosphorIdx = Math.Clamp((int)crt.PhosphorColor, 0, PhosphorLuts.Length - 1);
            uint[] lut = PhosphorLuts[phosphorIdx];
            (byte accR, byte accG, byte accB) = GetPhosphorAccentRgb(crt.PhosphorColor);

            // Deep obsidian CRT chassis background across full canvas
            s.Clear(2, 3, 3);

            float pad = MathF.Max(4f * rs, MathF.Min(w, h) * 0.02f);
            float availW = MathF.Max(32f, w - (pad * 2f));
            float availH = MathF.Max(32f, h - (pad * 2f));
            float squareSize = MathF.Min(availW, availH);
            float dstX = (w - squareSize) * 0.5f;
            float dstY = (h - squareSize) * 0.5f;

            // Cap phosphor buffer at 640x640 (2.56x fewer CPU pixels on 2880x1920 OLED, upscaled smoothly via Direct2D linear filtering)
            int desiredBuf = Math.Clamp((int)MathF.Ceiling(squareSize), 384, 640);
            EnsureOscilloscopeBuffer(desiredBuf);

            int size = _oscBufSize;
            int bloomSize = _oscBloomSize;
            int[] core = _oscCore!;
            int[] burnIn = _oscBurnIn!;
            int[] bloom = _oscBloom!;
            int[] bloomTemp = _oscBloomTemp!;
            uint[] pixels = _oscPixels!;

            // Advance phosphor persistence + splat new audio samples once per UpdateFrame
            if (!_oscFrameConsumed)
            {
                _oscFrameConsumed = true;
                float dt = Math.Clamp(_lastDt, 0.002f, 0.06f);

                // Configurable CRT phosphor persistence (Short ~22ms, Medium ~50ms, Long ~140ms, Extra Long ~380ms)
                (float coreBase, float bloomBase) = crt.Persistence switch
                {
                    OscilloscopePersistence.Short => (0.0000008f, 0.00006f),
                    OscilloscopePersistence.Long => (0.015f, 0.045f),
                    OscilloscopePersistence.ExtraLong => (0.18f, 0.28f),
                    _ => (0.00008f, 0.0025f)
                };
                int coreDecay = Math.Clamp((int)(MathF.Pow(coreBase, dt) * 256f), 1, 252);
                int bloomDecay = Math.Clamp((int)(MathF.Pow(bloomBase, dt) * 256f), 1, 253);
                int burnDecay = Math.Clamp((int)(MathF.Pow(0.32f, dt) * 256f), 1, 255);

                fixed (int* pCore = core)
                fixed (int* pBurn = burnIn)
                fixed (int* pBloom = bloom)
                fixed (int* pTemp = bloomTemp)
                {
                    int coreCount = size * size;
                    if (crt.BurnInEnabled)
                    {
                        for (int i = 0; i < coreCount; i++)
                        {
                            int v = pCore[i];
                            if (v != 0)
                            {
                                v = (v * coreDecay) >> 8;
                                pCore[i] = v > 1 ? v : 0;
                            }
                            int bv = pBurn[i];
                            if (bv != 0)
                            {
                                bv = (bv * burnDecay) >> 8;
                                pBurn[i] = bv > 1 ? bv : 0;
                            }
                        }
                    }
                    else
                    {
                        for (int i = 0; i < coreCount; i++)
                        {
                            int v = pCore[i];
                            if (v != 0)
                            {
                                v = (v * coreDecay) >> 8;
                                pCore[i] = v > 1 ? v : 0;
                            }
                        }
                    }

                    if (crt.GlowEnabled)
                    {
                        int bCount = bloomSize * bloomSize;
                        for (int i = 0; i < bCount; i++)
                        {
                            int v = pBloom[i];
                            pBloom[i] = v > 1 ? (v * bloomDecay) >> 8 : 0;
                        }
                    }

                    // Trace 100% of incoming stereo samples with Catmull-Rom analog curve reconstruction & 1/velocity beam physics
                    if (_oscSampleCount > 0 && _oscSilentTime < 0.09f)
                    {
                        float half = size * 0.5f;
                        float gainNorm = Math.Clamp(0.88f / MathF.Max(0.18f, _oscPeakEnv), 0.88f, 3.8f);
                        float scale = (size * 0.455f) * gainNorm;
                        float baseCharge = 760f * (size / 640f);
                        float jumpLinearThreshold = size * 0.16f;
                        int maxCoord = size - 2;
                        int bloomMax = bloomSize - 1;
                        bool doGlow = crt.GlowEnabled;
                        bool doBurn = crt.BurnInEnabled;

                        float x0 = _oscHasPrev ? _oscPrev2X : _oscLeft[0];
                        float y0 = _oscHasPrev ? _oscPrev2Y : _oscRight[0];
                        float x1 = _oscHasPrev ? _oscPrev1X : _oscLeft[0];
                        float y1 = _oscHasPrev ? _oscPrev1Y : _oscRight[0];
                        float x2 = _oscHasPrev ? _oscPrev0X : _oscLeft[0];
                        float y2 = _oscHasPrev ? _oscPrev0Y : _oscRight[0];

                        for (int i = 0; i < _oscSampleCount; i++)
                        {
                            float x3 = _oscLeft[i];
                            float y3 = _oscRight[i];

                            float sx1 = half + (x1 * scale);
                            float sy1 = half - (y1 * scale);
                            float sx2 = half + (x2 * scale);
                            float sy2 = half - (y2 * scale);

                            float dx = sx2 - sx1;
                            float dy = sy2 - sy1;
                            float distSq = (dx * dx) + (dy * dy);

                            if (distSq < 0.55f)
                            {
                                float mx = (sx1 + sx2) * 0.5f;
                                float my = (sy1 + sy2) * 0.5f;
                                int energy = (int)MathF.Min(2800f, baseCharge / (0.45f + MathF.Sqrt(distSq)));
                                SplatCoreBilinear(pCore, size, maxCoord, mx, my, energy);
                                if (doBurn)
                                {
                                    SplatBurnIn(pBurn, size, maxCoord, mx, my, energy >> 4);
                                }
                                if (doGlow)
                                {
                                    SplatBloom(pBloom, bloomSize, bloomMax, mx * 0.25f, my * 0.25f, energy >> 1);
                                }
                            }
                            else
                            {
                                float dist = MathF.Sqrt(distSq);
                                int stepEnergy = (int)(baseCharge / (0.65f + dist));
                                if (stepEnergy >= 3)
                                {
                                    int steps = Math.Clamp((int)MathF.Ceiling(dist * 1.35f), 2, 112);
                                    float invSteps = 1f / steps;
                                    int burnEnergy = Math.Max(1, stepEnergy >> 4);
                                    int bloomEnergy = Math.Max(1, stepEnergy >> 2);
                                    int bloomStride = Math.Max(1, steps >> 2);

                                    if (dist < jumpLinearThreshold)
                                    {
                                        float sx0 = half + (x0 * scale);
                                        float sy0 = half - (y0 * scale);
                                        float sx3 = half + (x3 * scale);
                                        float sy3 = half - (y3 * scale);

                                        for (int k = 0; k < steps; k++)
                                        {
                                            float t = (k + 0.5f) * invSteps;
                                            float t2 = t * t;
                                            float t3 = t2 * t;

                                            float px = 0.5f * ((2f * sx1)
                                                + (-sx0 + sx2) * t
                                                + ((2f * sx0) - (5f * sx1) + (4f * sx2) - sx3) * t2
                                                + (-sx0 + (3f * sx1) - (3f * sx2) + sx3) * t3);
                                            float py = 0.5f * ((2f * sy1)
                                                + (-sy0 + sy2) * t
                                                + ((2f * sy0) - (5f * sy1) + (4f * sy2) - sy3) * t2
                                                + (-sy0 + (3f * sy1) - (3f * sy2) + sy3) * t3);

                                            SplatCoreBilinear(pCore, size, maxCoord, px, py, stepEnergy);
                                            if (doBurn)
                                            {
                                                SplatBurnIn(pBurn, size, maxCoord, px, py, burnEnergy);
                                            }
                                            if (doGlow && (k % bloomStride) == 0)
                                            {
                                                SplatBloom(pBloom, bloomSize, bloomMax, px * 0.25f, py * 0.25f, bloomEnergy);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        for (int k = 0; k < steps; k++)
                                        {
                                            float t = (k + 0.5f) * invSteps;
                                            float px = sx1 + (dx * t);
                                            float py = sy1 + (dy * t);
                                            SplatCoreBilinear(pCore, size, maxCoord, px, py, stepEnergy);
                                        }
                                    }
                                }
                            }

                            x0 = x1; y0 = y1;
                            x1 = x2; y1 = y2;
                            x2 = x3; y2 = y3;
                        }

                        _oscPrev2X = x0; _oscPrev2Y = y0;
                        _oscPrev1X = x1; _oscPrev1Y = y1;
                        _oscPrev0X = x2; _oscPrev0Y = y2;
                        _oscHasPrev = true;
                    }
                    else
                    {
                        _oscHasPrev = false;
                        float c = size * 0.5f;
                        SplatCoreBilinear(pCore, size, size - 2, c, c, 1200);
                        if (crt.BurnInEnabled)
                        {
                            SplatBurnIn(pBurn, size, size - 2, c, c, 32);
                        }
                        if (crt.GlowEnabled)
                        {
                            SplatBloom(pBloom, bloomSize, bloomSize - 1, c * 0.25f, c * 0.25f, 950);
                        }
                    }

                    if (crt.GlowEnabled)
                    {
                        BlurBloomSeparable(pBloom, pTemp, bloomSize);
                        BlurBloomSeparable(pBloom, pTemp, bloomSize);
                        BlurBloomSeparable(pBloom, pTemp, bloomSize);
                    }

                    // Final single-pass phosphor composition: core + burn-in + glow + scanlines + phosphor mask
                    fixed (uint* pPixels = pixels)
                    fixed (uint* pLut = lut)
                    {
                        const int maxLut = PhosphorLutSize - 1;
                        bool doGlow = crt.GlowEnabled;
                        bool doBurn = crt.BurnInEnabled;
                        bool doScan = crt.ScanlinesEnabled;
                        bool doMask = crt.PhosphorMaskEnabled;
                        int scanShift = size >= 640 ? 1 : 0;

                        for (int y = 0; y < size; y++)
                        {
                            int rowOff = y * size;
                            int bRowOff = (y >> 2) * bloomSize;

                            // Authentic horizontal CRT scanline modulation (~22% alternating trough)
                            int scanMul = (!doScan || (((y >> scanShift) & 1) == 0)) ? 256 : 198;
                            int maskPhaseY = y & 1;

                            for (int x = 0; x < size; x++)
                            {
                                int idx = rowOff + x;
                                int e = pCore[idx];

                                if (doBurn)
                                {
                                    // Long-persistence burn-in ghost trail (capped softly beneath the hot live beam)
                                    int b = pBurn[idx];
                                    if (b > 0)
                                    {
                                        e += (b * 9) >> 4;
                                    }
                                }

                                if (doGlow)
                                {
                                    e += (pBloom[bRowOff + (x >> 2)] * 5) >> 3;
                                }

                                if (doScan && e > 0)
                                {
                                    e = (e * scanMul) >> 8;
                                }

                                if (doMask && e > 0)
                                {
                                    // Subtle staggered CRT shadow-mask / aperture-grille phosphor grain
                                    int slot = (x + maskPhaseY) % 3;
                                    int maskMul = slot == 0 ? 268 : (slot == 1 ? 248 : 230);
                                    e = (e * maskMul) >> 8;
                                }

                                if (e > maxLut) e = maxLut;
                                pPixels[idx] = pLut[e];
                            }
                        }
                    }
                }
            }

            // Blit the high-resolution CRT phosphor texture directly via Direct2D GPU (1 single draw call!)
            s.DrawBgraBuffer(pixels, size, size, dstX, dstY, squareSize, squareSize);

            // Optional illuminated Tektronix-style etched graticule
            if (crt.GraticuleEnabled)
            {
                float cx = dstX + (squareSize * 0.5f);
                float cy = dstY + (squareSize * 0.5f);
                float div = (squareSize * 0.455f) * 0.25f;
                Color faintGrid = Color.FromArgb(18, accR, accG, accB);
                Color faintAxis = Color.FromArgb(38, accR, accG, accB);

                // Subtle division grid lines
                for (int d = -3; d <= 3; d++)
                {
                    if (d == 0) continue;
                    float gx = cx + (d * div);
                    float gy = cy + (d * div);
                    s.DrawLine(gx, dstY + 8f * rs, gx, dstY + squareSize - 8f * rs, faintGrid, 0.75f * rs);
                    s.DrawLine(dstX + 8f * rs, gy, dstX + squareSize - 8f * rs, gy, faintGrid, 0.75f * rs);
                }

                // Center X (Left) and Y (Right) axes + minor subdivision ticks
                s.DrawLine(dstX + 4f * rs, cy, dstX + squareSize - 4f * rs, cy, faintAxis, 0.9f * rs);
                s.DrawLine(cx, dstY + 4f * rs, cx, dstY + squareSize - 4f * rs, faintAxis, 0.9f * rs);

                float subStep = div * 0.2f;
                float tickHalf = 2.2f * rs;
                if (subStep >= 4f)
                {
                    Color tickCol = Color.FromArgb(32, accR, accG, accB);
                    for (int t = -19; t <= 19; t++)
                    {
                        if (t % 5 == 0) continue;
                        float tx = cx + (t * subStep);
                        float ty = cy + (t * subStep);
                        s.DrawLine(tx, cy - tickHalf, tx, cy + tickHalf, tickCol, 0.75f * rs);
                        s.DrawLine(cx - tickHalf, ty, cx + tickHalf, ty, tickCol, 0.75f * rs);
                    }
                }
            }

            // Clean thin CRT bezel outline
            s.DrawRoundedRect(dstX, dstY, squareSize, squareSize, 6f * rs, Color.FromArgb(46, accR, accG, accB), 1.0f * rs);
        }

        private static unsafe void SplatBurnIn(int* pBurn, int size, int maxCoord, float px, float py, int energy)
        {
            if (energy <= 0 || !(px >= 1f && py >= 1f && px < maxCoord && py < maxCoord)) return;
            int idx = ((int)py * size) + (int)px;
            int v = pBurn[idx] + energy;
            // Cap burn-in softly so ghost trails never saturate into white over the live beam
            pBurn[idx] = v < 460 ? v : 460;
        }

        private static unsafe void SplatCoreBilinear(int* pCore, int size, int maxCoord, float px, float py, int energy)
        {
            if (!(px >= 1f && py >= 1f && px < maxCoord && py < maxCoord)) return;

            int ix = (int)px;
            int iy = (int)py;
            float fx = px - ix;
            float fy = py - iy;
            float invFx = 1f - fx;
            float invFy = 1f - fy;

            int w00 = (int)(energy * invFx * invFy);
            int w10 = (int)(energy * fx * invFy);
            int w01 = (int)(energy * invFx * fy);
            int w11 = (int)(energy * fx * fy);

            int idx = (iy * size) + ix;
            int v00 = pCore[idx] + w00; pCore[idx] = v00 < 65535 ? v00 : 65535;
            int v10 = pCore[idx + 1] + w10; pCore[idx + 1] = v10 < 65535 ? v10 : 65535;
            int idx2 = idx + size;
            int v01 = pCore[idx2] + w01; pCore[idx2] = v01 < 65535 ? v01 : 65535;
            int v11 = pCore[idx2 + 1] + w11; pCore[idx2 + 1] = v11 < 65535 ? v11 : 65535;
        }

        private static unsafe void SplatBloom(int* pBloom, int bloomSize, int bloomMax, float bx, float by, int energy)
        {
            if (!(bx >= 0f && by >= 0f && bx <= bloomMax && by <= bloomMax)) return;
            int ix = (int)bx;
            int iy = (int)by;
            int idx = (iy * bloomSize) + ix;
            int v = pBloom[idx] + energy;
            pBloom[idx] = v < 65535 ? v : 65535;
        }

        private static unsafe void BlurBloomSeparable(int* pBloom, int* pTemp, int size)
        {
            int last = size - 1;

            // Horizontal [1 2 1] / 4 pass
            for (int y = 0; y < size; y++)
            {
                int row = y * size;
                pTemp[row] = ((pBloom[row] << 1) + pBloom[row + 1]) >> 2;
                for (int x = 1; x < last; x++)
                {
                    int idx = row + x;
                    pTemp[idx] = (pBloom[idx - 1] + (pBloom[idx] << 1) + pBloom[idx + 1]) >> 2;
                }
                pTemp[row + last] = (pBloom[row + last - 1] + (pBloom[row + last] << 1)) >> 2;
            }

            // Vertical [1 2 1] / 4 pass
            for (int x = 0; x < size; x++)
            {
                pBloom[x] = ((pTemp[x] << 1) + pTemp[size + x]) >> 2;
            }
            for (int y = 1; y < last; y++)
            {
                int row = y * size;
                int prev = row - size;
                int next = row + size;
                for (int x = 0; x < size; x++)
                {
                    pBloom[row + x] = (pTemp[prev + x] + (pTemp[row + x] << 1) + pTemp[next + x]) >> 2;
                }
            }
            int lastRow = last * size;
            int prevLastRow = lastRow - size;
            for (int x = 0; x < size; x++)
            {
                pBloom[lastRow + x] = (pTemp[prevLastRow + x] + (pTemp[lastRow + x] << 1)) >> 2;
            }
        }
    }
}

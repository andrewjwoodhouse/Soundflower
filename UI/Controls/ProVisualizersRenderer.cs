using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Soundflower.Audio;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// Dedicated zero-allocation renderer for the three Pro Large Visualizers:
    /// 1. Thermal Spectrogram (scrolling studio time-frequency sonogram heatmap)
    /// 2. RTA 1/3-Octave Mastering Analyzer (31-band ISO 20Hz-20kHz studio RTA with calibration grid & peak envelope)
    /// 3. 3D Audio Terrain (solid occluded flying topographic mountain heightmap with lighting, contours & atmospheric fog)
    /// </summary>
    internal sealed class ProVisualizersRenderer
    {
        // ==================== 1. THERMAL SPECTROGRAM STATE ====================
        private const int SpecW = 320;
        private const int SpecH = 160;
        private readonly byte[] _specIntensity = new byte[SpecW * SpecH]; // Circular column buffer: [col * SpecH + row]
        private readonly uint[] _specPixels = new uint[SpecW * SpecH];
        private readonly uint[] _specLut = new uint[256];
        private int _specHeadCol;
        private float _specScrollAccum;
        private int _cachedSpecPaletteKey = -1;

        // ==================== 2. RTA 1/3-OCTAVE ANALYZER STATE ====================
        private const int RtaBands = 31;
        private readonly float[] _rtaMono = new float[RtaBands];
        private readonly float[] _rtaLeft = new float[RtaBands];
        private readonly float[] _rtaRight = new float[RtaBands];
        private readonly float[] _rtaPeaks = new float[RtaBands];
        private readonly float[] _rtaPeakHold = new float[RtaBands];
        private readonly PointF[] _rtaPolyA = new PointF[RtaBands];
        private readonly PointF[] _rtaPolyB = new PointF[RtaBands];
        private readonly PointF[] _rtaPeakPoly = new PointF[RtaBands];

        private static readonly (int BandIdx, string Label)[] RtaAxisLabels =
        [
            (0, "20"), (3, "40"), (6, "80"), (9, "160"), (12, "315"),
            (15, "630"), (18, "1.25k"), (21, "2.5k"), (24, "5k"), (27, "10k"), (30, "20k")
        ];

        private int _rtaGridW;
        private int _rtaGridH;
        private bool _rtaGridEnabled;
        private uint[] _rtaGridPixels = [];
        private int _rtaGridVersion;

        // ==================== 3. 3D AUDIO TERRAIN STATE ====================
        private const int TerrainRows = 64;
        private const int TerrainCols = 64;
        private const int TerrainBufW = 360;
        private const int TerrainBufH = 200;
        private readonly float[,] _terrainH = new float[TerrainRows, TerrainCols];
        private readonly uint[] _terrainPixels = new uint[TerrainBufW * TerrainBufH];
        private readonly float[,] _tScreenX = new float[TerrainRows, TerrainCols];
        private readonly float[,] _tScreenY = new float[TerrainRows, TerrainCols];
        private int _terrainHead;
        private float _terrainScrollAccum;

        public ProVisualizersRenderer()
        {
            RebuildSpectrogramLut(0, LargeVisualizerColorTheme.StyleNative);
        }

        public void ReleaseBuffers()
        {
            _rtaGridPixels = [];
            _rtaGridW = 0;
            _rtaGridH = 0;
        }

        public void Update(
            float dt,
            float time,
            float[] spec,
            float[] specLeft,
            float[] specRight,
            float bass,
            float mid,
            float beat,
            LargeVisualizerStyle activeStyle,
            LargeVisualizerOptions options)
        {
            float speedMul = options.SpeedMultiplier;

            if (activeStyle == LargeVisualizerStyle.ThermalSpectrogram)
            {
                _specScrollAccum += dt * speedMul * 72f;
                int colsToPush = Math.Min(5, (int)_specScrollAccum);
                _specScrollAccum -= (int)_specScrollAccum;
                bool highContrast = options.CustomToggleB;

                for (int step = 0; step < colsToPush; step++)
                {
                    PushSpectrogramColumn(spec, time, highContrast);
                }
            }
            else if (activeStyle == LargeVisualizerStyle.RtaMasteringAnalyzer)
            {
                bool pinkTilt = options.CustomToggleB;
                float attack = MathF.Min(1f, dt * 30f * speedMul);
                float release = MathF.Min(1f, dt * 9.5f * speedMul);

                for (int i = 0; i < RtaBands; i++)
                {
                    float frac = i / (float)(RtaBands - 1);
                    float srcPos = frac * (VisualizerFrame.SpectrumBands - 1);
                    int b0 = (int)srcPos;
                    int b1 = Math.Min(VisualizerFrame.SpectrumBands - 1, b0 + 1);
                    float bf = srcPos - b0;

                    float mVal = spec[b0] + ((spec[b1] - spec[b0]) * bf);
                    float lVal = specLeft[b0] + ((specLeft[b1] - specLeft[b0]) * bf);
                    float rVal = specRight[b0] + ((specRight[b1] - specRight[b0]) * bf);

                    // +3 dB/octave pink-noise mastering tilt boosts upper octaves so balanced music reads flat
                    if (pinkTilt)
                    {
                        float tiltGain = 0.80f + (frac * 0.56f);
                        mVal = Math.Clamp(mVal * tiltGain, 0f, 1.05f);
                        lVal = Math.Clamp(lVal * tiltGain, 0f, 1.05f);
                        rVal = Math.Clamp(rVal * tiltGain, 0f, 1.05f);
                    }

                    _rtaMono[i] = mVal > _rtaMono[i] ? _rtaMono[i] + ((mVal - _rtaMono[i]) * attack) : _rtaMono[i] + ((mVal - _rtaMono[i]) * release);
                    _rtaLeft[i] = lVal > _rtaLeft[i] ? _rtaLeft[i] + ((lVal - _rtaLeft[i]) * attack) : _rtaLeft[i] + ((lVal - _rtaLeft[i]) * release);
                    _rtaRight[i] = rVal > _rtaRight[i] ? _rtaRight[i] + ((rVal - _rtaRight[i]) * attack) : _rtaRight[i] + ((rVal - _rtaRight[i]) * release);

                    if (_rtaMono[i] >= _rtaPeaks[i])
                    {
                        _rtaPeaks[i] = _rtaMono[i];
                        _rtaPeakHold[i] = 1.15f;
                    }
                    else if (_rtaPeakHold[i] > 0f)
                    {
                        _rtaPeakHold[i] -= dt;
                    }
                    else
                    {
                        _rtaPeaks[i] = MathF.Max(_rtaMono[i], _rtaPeaks[i] - (dt * 0.32f * speedMul));
                    }
                }
            }
            else if (activeStyle == LargeVisualizerStyle.AudioTerrain3D)
            {
                _terrainScrollAccum += dt * (24f + (bass * 12f) + (beat * 10f)) * speedMul;
                int rowsToPush = Math.Min(4, (int)_terrainScrollAccum);
                _terrainScrollAccum -= (int)_terrainScrollAccum;

                for (int step = 0; step < rowsToPush; step++)
                {
                    PushTerrainRow(spec, specLeft, specRight, time, bass, mid, beat, options.MirrorSymmetryEnabled);
                }
            }
        }

        // ==================== 1. THERMAL SPECTROGRAM (SONOGRAM) ====================
        private void PushSpectrogramColumn(float[] spec, float time, bool highContrast)
        {
            _specHeadCol = (_specHeadCol + 1) % SpecW;
            int colBase = _specHeadCol * SpecH;
            int bands = spec.Length;

            for (int y = 0; y < SpecH; y++)
            {
                // y = 0 is top (20 kHz), y = SpecH - 1 is bottom (20 Hz)
                float freqNorm = 1f - (y / (float)(SpecH - 1));
                float bandF = MathF.Pow(freqNorm, 0.92f) * (bands - 1);
                int b0 = Math.Clamp((int)bandF, 0, bands - 1);
                int b1 = Math.Min(bands - 1, b0 + 1);
                float bf = bandF - b0;

                // Smooth Hermite interpolation between adjacent FFT bands + delicate harmonic texture
                float smoothF = bf * bf * (3f - (2f * bf));
                float v = spec[b0] + ((spec[b1] - spec[b0]) * smoothF);
                float fineHarmonic = 0.92f + (0.08f * MathF.Sin((y * 0.85f) + (time * 9f)));
                v *= fineHarmonic;

                if (highContrast)
                {
                    v = MathF.Pow(Math.Clamp((v - 0.05f) / 0.95f, 0f, 1f), 1.32f);
                }
                else
                {
                    v = MathF.Pow(Math.Clamp(v, 0f, 1f), 0.92f);
                }

                _specIntensity[colBase + y] = (byte)Math.Clamp((int)(v * 255f), 0, 255);
            }
        }

        public void RenderThermalSpectrogram(IVisualizerSurface s, float w, float h, float rs, LargeVisualizerOptions options)
        {
            int paletteMode = options.CustomMode; // 0 = Inferno, 1 = Viridis, 2 = Classic Thermal
            int paletteKey = (paletteMode << 8) | (int)options.ColorTheme;
            if (_cachedSpecPaletteKey != paletteKey)
            {
                _cachedSpecPaletteKey = paletteKey;
                RebuildSpectrogramLut(paletteMode, options.ColorTheme);
            }

            uint[] pixels = _specPixels;
            byte[] intensity = _specIntensity;
            uint[] lut = _specLut;
            int head = _specHeadCol;

            // Unroll ring-column buffer left (oldest) -> right (newest)
            for (int x = 0; x < SpecW; x++)
            {
                int srcCol = (head + 1 + x) % SpecW;
                int srcBase = srcCol * SpecH;
                for (int y = 0; y < SpecH; y++)
                {
                    pixels[(y * SpecW) + x] = lut[intensity[srcBase + y]];
                }
            }

            s.DrawBgraBuffer(pixels, SpecW, SpecH, 0, 0, w, h);

            // Optional studio logarithmic frequency reference gridlines (100 Hz, 500 Hz, 1 kHz, 5 kHz, 10 kHz)
            if (options.CustomToggleA)
            {
                ReadOnlySpan<float> gridFracs = [0.22f, 0.42f, 0.60f, 0.78f, 0.90f];
                Color gridCol = Color.FromArgb(62, 225, 236, 250);
                for (int i = 0; i < gridFracs.Length; i++)
                {
                    float gy = h * (1f - gridFracs[i]);
                    s.DrawLine(0, gy, w, gy, gridCol, 0.85f * rs);
                }
                // Vertical time ticks across scrolling history
                const int vTicks = 8;
                Color vCol = Color.FromArgb(32, 210, 224, 240);
                for (int i = 1; i < vTicks; i++)
                {
                    float gx = (w * i) / vTicks;
                    s.DrawLine(gx, 0, gx, h, vCol, 0.8f * rs);
                }
            }

            // Crisp glowing right-edge live cursor seam
            s.DrawLine(w - (1.5f * rs), 0, w - (1.5f * rs), h, Color.FromArgb(140, 255, 245, 210), 1.4f * rs);
        }

        private void RebuildSpectrogramLut(int mode, LargeVisualizerColorTheme theme)
        {
            for (int i = 0; i < 256; i++)
            {
                float t = i / 255f;
                float r, g, b;

                if (theme != LargeVisualizerColorTheme.StyleNative)
                {
                    EvaluateThemeRamp(t, theme, out r, out g, out b);
                }
                else if (mode == 1) // Viridis (obsidian -> deep indigo -> teal -> emerald -> bright yellow)
                {
                    if (t < 0.25f)
                    {
                        float f = t / 0.25f;
                        r = 4 + (f * 54); g = 4 + (f * 20); b = 12 + (f * 96);
                    }
                    else if (t < 0.55f)
                    {
                        float f = (t - 0.25f) / 0.30f;
                        r = 58 - (f * 26); g = 24 + (f * 124); b = 108 + (f * 32);
                    }
                    else if (t < 0.82f)
                    {
                        float f = (t - 0.55f) / 0.27f;
                        r = 32 + (f * 110); g = 148 + (f * 68); b = 140 - (f * 76);
                    }
                    else
                    {
                        float f = (t - 0.82f) / 0.18f;
                        r = 142 + (f * 113); g = 216 + (f * 36); b = 64 - (f * 26);
                    }
                }
                else if (mode == 2) // Classic Thermal (midnight -> royal blue -> cyan -> yellow -> crimson-white)
                {
                    if (t < 0.22f)
                    {
                        float f = t / 0.22f;
                        r = 2 + (f * 16); g = 4 + (f * 32); b = 14 + (f * 166);
                    }
                    else if (t < 0.48f)
                    {
                        float f = (t - 0.22f) / 0.26f;
                        r = 18 + (f * 10); g = 36 + (f * 192); b = 180 + (f * 65);
                    }
                    else if (t < 0.75f)
                    {
                        float f = (t - 0.48f) / 0.27f;
                        r = 28 + (f * 224); g = 228 + (f * 14); b = 245 - (f * 205);
                    }
                    else
                    {
                        float f = (t - 0.75f) / 0.25f;
                        r = 252; g = 242 - (f * 182); b = 40 + (f * 140 * f);
                    }
                }
                else // 0 = Inferno (obsidian -> deep violet -> fiery magenta -> molten orange -> cream-white)
                {
                    if (t < 0.25f)
                    {
                        float f = t / 0.25f;
                        r = 3 + (f * 62); g = 2 + (f * 10); b = 6 + (f * 106);
                    }
                    else if (t < 0.55f)
                    {
                        float f = (t - 0.25f) / 0.30f;
                        r = 65 + (f * 138); g = 12 + (f * 46); b = 112 - (f * 24);
                    }
                    else if (t < 0.82f)
                    {
                        float f = (t - 0.55f) / 0.27f;
                        r = 203 + (f * 52); g = 58 + (f * 124); b = 88 - (f * 64);
                    }
                    else
                    {
                        float f = (t - 0.82f) / 0.18f;
                        r = 255; g = 182 + (f * 72); b = 24 + (f * 186);
                    }
                }

                uint ur = (uint)Math.Clamp((int)r, 0, 255);
                uint ug = (uint)Math.Clamp((int)g, 0, 255);
                uint ub = (uint)Math.Clamp((int)b, 0, 255);
                _specLut[i] = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
            }
        }

        // ==================== 2. RTA 1/3-OCTAVE MASTERING ANALYZER ====================
        public void RenderRtaAnalyzer(IVisualizerSurface s, float w, float h, float rs, LargeVisualizerOptions options)
        {
            if (w < 40f || h < 40f) return;

            int gridW = Math.Clamp((int)MathF.Ceiling(w), 160, 1280);
            int gridH = Math.Clamp((int)MathF.Ceiling(h), 100, 720);
            bool showGrid = options.CustomToggleA;
            if (_rtaGridW != gridW || _rtaGridH != gridH || _rtaGridEnabled != showGrid)
            {
                RebuildRtaGrid(gridW, gridH, showGrid);
            }

            // 1. Blit cached studio mastering calibration grid & axis labels (zero CPU->GPU re-upload after first frame!)
            s.DrawBgraBuffer(_rtaGridPixels, _rtaGridW, _rtaGridH, 0, 0, w, h, _rtaGridVersion);

            GetRtaPlotArea(w, h, showGrid, out float plotX, out float plotY, out float plotW, out float plotH);
            float bottomY = plotY + plotH;
            int displayMode = options.CustomMode; // 0 = Precision Bars, 1 = Filled Curve, 2 = Stereo L/R Overlay
            bool showPeaks = options.PeakHoldEnabled;
            float glowMul = options.HighGlowEnabled ? 1.25f : 1.0f;

            float stepX = plotW / RtaBands;

            if (displayMode == 0) // Precision 31-Band Studio Bars
            {
                float gap = MathF.Max(1.4f * rs, stepX * 0.20f);
                float barW = MathF.Max(2.5f, stepX - gap);

                for (int i = 0; i < RtaBands; i++)
                {
                    float v = Math.Clamp(_rtaMono[i], 0f, 1f);
                    float x = plotX + (i * stepX) + (gap * 0.5f);
                    float barH = MathF.Max(1.5f, v * plotH);
                    float y = bottomY - barH;

                    Color topCol = v > 0.85f
                        ? Color.FromArgb(245, 245, 72, 76)
                        : v > 0.62f
                            ? Color.FromArgb(240, 248, 186, 54)
                            : Color.FromArgb(235, 52, 218, 178);
                    Color botCol = Color.FromArgb(205, 18, 86, 108);

                    s.FillLinearGradientRect(x, y, barW, barH, topCol, botCol, horizontal: false);
                    s.FillRect(x, y, barW, MathF.Min(barH, 2.2f * rs), Color.FromArgb(245, 225, 255, 248));

                    if (showPeaks)
                    {
                        float pv = Math.Clamp(_rtaPeaks[i], 0f, 1f);
                        float py = bottomY - (pv * plotH);
                        Color pCol = pv > 0.85f ? Color.FromArgb(245, 255, 92, 96) : Color.FromArgb(235, 255, 232, 146);
                        s.FillRect(x, py - (1.8f * rs), barW, 2.0f * rs, pCol);
                        _rtaPeakPoly[i] = new PointF(x + (barW * 0.5f), py);
                    }
                }

                if (showPeaks)
                {
                    s.DrawPolyline(_rtaPeakPoly, RtaBands, Color.FromArgb(115, 255, 228, 138), 1.15f * rs, closed: false, roundCap: true);
                }
            }
            else if (displayMode == 1) // Mastering Filled Spectral Curve (FabFilter Pro-Q style)
            {
                for (int i = 0; i < RtaBands; i++)
                {
                    float x = plotX + ((i + 0.5f) * stepX);
                    float v = Math.Clamp(_rtaMono[i], 0f, 1f);
                    float y = bottomY - (v * plotH);
                    _rtaPolyA[i] = new PointF(x, y);
                    _rtaPeakPoly[i] = new PointF(x, bottomY - (Math.Clamp(_rtaPeaks[i], 0f, 1f) * plotH));

                    // Translucent vertical spectral fill under the curve
                    float colH = bottomY - y;
                    if (colH > 1f)
                    {
                        s.FillLinearGradientRect(
                            x - (stepX * 0.52f), y, stepX * 1.04f, colH,
                            Color.FromArgb(Math.Clamp((int)(105 * glowMul), 60, 170), 54, 212, 228),
                            Color.FromArgb(16, 18, 62, 112));
                    }
                }

                // Glowing curve ridge + crisp core
                s.DrawPolyline(_rtaPolyA, RtaBands, Color.FromArgb(Math.Clamp((int)(95 * glowMul), 50, 180), 64, 228, 245), 4.6f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_rtaPolyA, RtaBands, Color.FromArgb(248, 210, 252, 255), 1.85f * rs, closed: false, roundCap: true);

                if (showPeaks)
                {
                    s.DrawPolyline(_rtaPeakPoly, RtaBands, Color.FromArgb(185, 255, 206, 86), 1.35f * rs, closed: false, roundCap: true);
                }
            }
            else // 2 = Stereo L/R Overlay (Left = Cyan, Right = Warm Amber)
            {
                for (int i = 0; i < RtaBands; i++)
                {
                    float x = plotX + ((i + 0.5f) * stepX);
                    float vl = Math.Clamp(_rtaLeft[i], 0f, 1f);
                    float vr = Math.Clamp(_rtaRight[i], 0f, 1f);
                    float yl = bottomY - (vl * plotH);
                    float yr = bottomY - (vr * plotH);
                    _rtaPolyA[i] = new PointF(x, yl);
                    _rtaPolyB[i] = new PointF(x, yr);
                    _rtaPeakPoly[i] = new PointF(x, bottomY - (Math.Clamp(_rtaPeaks[i], 0f, 1f) * plotH));

                    if (bottomY - yl > 1f)
                    {
                        s.FillRect(x - (stepX * 0.45f), yl, stepX * 0.45f, bottomY - yl, Color.FromArgb(72, 46, 212, 242));
                    }
                    if (bottomY - yr > 1f)
                    {
                        s.FillRect(x, yr, stepX * 0.45f, bottomY - yr, Color.FromArgb(72, 250, 168, 52));
                    }
                }

                s.DrawPolyline(_rtaPolyA, RtaBands, Color.FromArgb(235, 76, 232, 255), 1.75f * rs, closed: false, roundCap: true);
                s.DrawPolyline(_rtaPolyB, RtaBands, Color.FromArgb(235, 255, 182, 68), 1.75f * rs, closed: false, roundCap: true);

                if (showPeaks)
                {
                    s.DrawPolyline(_rtaPeakPoly, RtaBands, Color.FromArgb(145, 240, 245, 255), 1.15f * rs, closed: false, roundCap: true);
                }
            }

            // Crisp plot frame border
            s.DrawRoundedRect(plotX, plotY, plotW, plotH, 2f, Color.FromArgb(95, 78, 96, 122), 1.0f * rs);
        }

        private static void GetRtaPlotArea(float w, float h, bool showGrid, out float x, out float y, out float pw, out float ph)
        {
            if (showGrid && w >= 220f && h >= 130f)
            {
                x = MathF.Max(34f, w * 0.065f);
                y = MathF.Max(10f, h * 0.055f);
                pw = MathF.Max(40f, w - x - MathF.Max(12f, w * 0.028f));
                ph = MathF.Max(40f, h - y - MathF.Max(22f, h * 0.115f));
            }
            else
            {
                x = w * 0.03f;
                y = h * 0.05f;
                pw = w * 0.94f;
                ph = h * 0.90f;
            }
        }

        private void RebuildRtaGrid(int w, int h, bool showGrid)
        {
            _rtaGridW = w;
            _rtaGridH = h;
            _rtaGridEnabled = showGrid;
            if (_rtaGridPixels.Length != w * h)
            {
                _rtaGridPixels = new uint[w * h];
            }

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(10, 13, 19), Color.FromArgb(6, 8, 12), LinearGradientMode.Vertical))
                {
                    g.FillRectangle(bg, 0, 0, w, h);
                }

                if (showGrid)
                {
                    GetRtaPlotArea(w, h, true, out float px, out float py, out float pw, out float ph);
                    using var gridPen = new Pen(Color.FromArgb(46, 108, 134, 168), 1f);
                    using var zeroPen = new Pen(Color.FromArgb(88, 224, 82, 86), 1f);
                    using var font = new Font("Segoe UI", Math.Clamp(h * 0.038f, 8.5f, 12.5f), FontStyle.Regular, GraphicsUnit.Pixel);
                    using var textBrush = new SolidBrush(Color.FromArgb(156, 174, 198));
                    using var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                    using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near };

                    // Horizontal dB lines: 0, -10, -20, -30, -40, -50, -60 dB
                    for (int dbStep = 0; dbStep <= 6; dbStep++)
                    {
                        float frac = dbStep / 6f;
                        float gy = py + (frac * ph);
                        g.DrawLine(dbStep == 0 ? zeroPen : gridPen, px, gy, px + pw, gy);
                        if (px >= 28f)
                        {
                            string lbl = dbStep == 0 ? "0" : $"-{dbStep * 10}";
                            g.DrawString(lbl, font, textBrush, new PointF(px - 5f, gy), sfRight);
                        }
                    }

                    // Vertical ISO octave gridlines & frequency axis labels
                    float stepX = pw / RtaBands;
                    foreach (var (bandIdx, label) in RtaAxisLabels)
                    {
                        float gx = px + ((bandIdx + 0.5f) * stepX);
                        g.DrawLine(gridPen, gx, py, gx, py + ph);
                        if (h - (py + ph) >= 16f)
                        {
                            g.DrawString(label, font, textBrush, new PointF(gx, py + ph + 4f), sfCenter);
                        }
                    }
                }
            }

            CopyBitmapToUInt32(bmp, _rtaGridPixels, w, h);
            _rtaGridVersion++;
        }

        // ==================== 3. 3D AUDIO TERRAIN (SOLID OCCLUDED TOPOGRAPHIC MOUNTAINS) ====================
        private void PushTerrainRow(float[] spec, float[] specLeft, float[] specRight, float time, float bass, float mid, float beat, bool symmetric)
        {
            _terrainHead = (_terrainHead - 1 + TerrainRows) % TerrainRows;
            int bands = spec.Length;

            for (int c = 0; c < TerrainCols; c++)
            {
                float u = c / (float)(TerrainCols - 1);
                float xn = (u * 2f) - 1f;
                float absX = MathF.Abs(xn);

                // Dramatic mountain valley corridor in center or sculpted ridge flanks
                float bandF = MathF.Pow(absX, 0.90f) * (bands - 1);
                int b0 = Math.Clamp((int)bandF, 0, bands - 1);
                int b1 = Math.Min(bands - 1, b0 + 1);
                float bf = bandF - b0;

                float sVal;
                if (symmetric)
                {
                    sVal = spec[b0] + ((spec[b1] - spec[b0]) * bf);
                }
                else
                {
                    float[] src = xn < 0f ? specLeft : specRight;
                    sVal = ((src[b0] + ((src[b1] - src[b0]) * bf)) * 0.72f) + ((spec[b0] + ((spec[b1] - spec[b0]) * bf)) * 0.28f);
                }

                // Organic multi-peak mountain ridgeline modulation
                float ridge = (0.55f + (0.45f * MathF.Sin((xn * 6.5f) + (time * 0.9f))))
                            * (0.65f + (0.35f * MathF.Cos((xn * 15.0f) - (time * 1.4f))));
                float flankingMass = 0.35f + (0.75f * MathF.Pow(absX, 0.75f));
                float centerPeaks = MathF.Exp(-(xn * xn) * 5.0f) * (0.35f + (bass * 0.75f) + (beat * 0.45f));

                float hVal = (sVal * 0.85f * ridge * flankingMass) + (sVal * centerPeaks) + (mid * 0.14f * ridge);
                _terrainH[_terrainHead, c] = Math.Clamp(hVal, 0f, 1.35f);
            }
        }

        public void RenderAudioTerrain3D(IVisualizerSurface s, float w, float h, float rs, float time, float energy, LargeVisualizerOptions options)
        {
            uint[] pixels = _terrainPixels;
            int biome = options.CustomMode; // 0 = Alpine Synth, 1 = Volcanic Magma, 2 = Emerald Topo
            bool showContours = options.CustomToggleA;
            bool showAtmosphere = options.CustomToggleB;
            float glowMul = options.HighGlowEnabled ? 1.22f : 1.0f;

            // 1. Atmospheric twilight sky backdrop
            int horizonPx = (int)(TerrainBufH * 0.34f);
            GetTerrainSkyColors(biome, options.ColorTheme, showAtmosphere, energy, out float skyTopR, out float skyTopG, out float skyTopB, out float fogR, out float fogG, out float fogB);

            for (int y = 0; y < TerrainBufH; y++)
            {
                uint skyCol;
                if (y < horizonPx)
                {
                    float t = y / (float)Math.Max(1, horizonPx);
                    float t2 = t * t;
                    uint ur = (uint)Math.Clamp((int)(skyTopR + ((fogR - skyTopR) * t2)), 0, 255);
                    uint ug = (uint)Math.Clamp((int)(skyTopG + ((fogG - skyTopG) * t2)), 0, 255);
                    uint ub = (uint)Math.Clamp((int)(skyTopB + ((fogB - skyTopB) * t2)), 0, 255);
                    skyCol = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
                }
                else
                {
                    // Deep valley shadow below the horizon so terrain edges blend cleanly
                    float gT = Math.Clamp((y - horizonPx) / (float)Math.Max(1, TerrainBufH - horizonPx), 0f, 1f);
                    float darkMul = MathF.Max(0.18f, 1f - (gT * 1.45f));
                    uint ur = (uint)Math.Clamp((int)(fogR * darkMul * 0.45f), 0, 255);
                    uint ug = (uint)Math.Clamp((int)(fogG * darkMul * 0.45f), 0, 255);
                    uint ub = (uint)Math.Clamp((int)(fogB * darkMul * 0.50f), 0, 255);
                    skyCol = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
                }
                Array.Fill(pixels, skyCol, y * TerrainBufW, TerrainBufW);
            }

            // 2. Project 3D terrain vertices smoothly back-to-front (r = 0 far horizon -> TerrainRows-1 near bottom)
            const float zFar = 5.4f;
            const float zNear = 0.52f;
            const float camY = 1.28f;
            const float halfWorldW = 4.2f;
            float focalX = TerrainBufW * 0.56f;
            float focalY = TerrainBufH * 0.78f;
            float cx = TerrainBufW * 0.5f;
            float horizonY = TerrainBufH * 0.24f;
            float subRow = _terrainScrollAccum;

            for (int r = 0; r < TerrainRows; r++)
            {
                float progress = (r + subRow) / (float)TerrainRows;
                float wz = zFar + ((zNear - zFar) * progress);
                float invZ = 1f / wz;
                float pxScale = focalX * invZ;
                float pyScale = focalY * invZ;
                int histIdx = (_terrainHead + r) % TerrainRows;

                for (int c = 0; c < TerrainCols; c++)
                {
                    float xn = ((c / (float)(TerrainCols - 1)) * 2f) - 1f;
                    float wx = xn * halfWorldW;
                    float wy = _terrainH[histIdx, c] * 1.18f;
                    _tScreenX[r, c] = cx + (wx * pxScale);
                    _tScreenY[r, c] = horizonY + ((camY - wy) * pyScale);
                }
            }

            // 3. Painter's-algorithm back-to-front solid shaded mountain quad strips (true 3D occlusion!)
            for (int r = 0; r < TerrainRows - 1; r++)
            {
                float progress = (r + subRow) / (float)TerrainRows;
                float fogAmount = showAtmosphere ? MathF.Pow(1f - progress, 1.85f) * 0.88f : MathF.Pow(1f - progress, 2.4f) * 0.35f;
                int histA = (_terrainHead + r) % TerrainRows;
                int histB = (_terrainHead + r + 1) % TerrainRows;

                for (int c = 0; c < TerrainCols - 1; c++)
                {
                    float x00 = _tScreenX[r, c],     y00 = _tScreenY[r, c];
                    float x10 = _tScreenX[r, c + 1], y10 = _tScreenY[r, c + 1];
                    float x01 = _tScreenX[r + 1, c], y01 = _tScreenY[r + 1, c];
                    float x11 = _tScreenX[r + 1, c + 1], y11 = _tScreenY[r + 1, c + 1];

                    if ((x10 < 0 && x11 < 0) || (x00 >= TerrainBufW && x01 >= TerrainBufW)) continue;
                    if (y00 >= TerrainBufH && y10 >= TerrainBufH && y01 >= TerrainBufH && y11 >= TerrainBufH) continue;

                    float h00 = _terrainH[histA, c];
                    float h10 = _terrainH[histA, c + 1];
                    float h01 = _terrainH[histB, c];
                    float h11 = _terrainH[histB, c + 1];
                    float avgH = (h00 + h10 + h01 + h11) * 0.25f;

                    // Directional slope lighting (sunlight from upper-left creates crisp 3D mountain facets!)
                    float slopeX = (h00 + h01) - (h10 + h11);
                    float slopeZ = (h00 + h10) - (h01 + h11);
                    float light = Math.Clamp(0.55f + (slopeX * 1.15f) + (slopeZ * 0.65f), 0.16f, 1.25f);

                    EvaluateTerrainBiome(avgH, biome, options.ColorTheme, out float br, out float bg, out float bb);
                    br *= light; bg *= light; bb *= light;

                    // Blend atmospheric distance fog smoothly into the twilight horizon
                    br = br + ((fogR - br) * fogAmount);
                    bg = bg + ((fogG - bg) * fogAmount);
                    bb = bb + ((fogB - bb) * fogAmount);

                    uint fillCol = PackBgra(br, bg, bb);

                    // Fill quad as 2 triangles directly into the BGRA framebuffer (closer rows cleanly overwrite farther peaks!)
                    FillFlatTriangle(pixels, x00, y00, x10, y10, x11, y11, fillCol);
                    FillFlatTriangle(pixels, x00, y00, x11, y11, x01, y01, fillCol);

                    // Seal the frontmost row down to the bottom edge so foreground peaks never reveal background underneath
                    if (r == TerrainRows - 2 && (y01 < TerrainBufH || y11 < TerrainBufH))
                    {
                        uint skirtCol = PackBgra(br * 0.55f, bg * 0.55f, bb * 0.58f);
                        FillFlatTriangle(pixels, x01, y01, x11, y11, x11, TerrainBufH, skirtCol);
                        FillFlatTriangle(pixels, x01, y01, x11, TerrainBufH, x01, TerrainBufH, skirtCol);
                    }

                    // Crisp glowing topographic contour edge along the ridge
                    if (showContours)
                    {
                        float contourBright = (0.35f + (avgH * 0.95f)) * glowMul * (1f - (fogAmount * 0.82f));
                        EvaluateTerrainContour(avgH, biome, options.ColorTheme, out float cr, out float cg, out float cb);
                        uint lineCol = PackBgra(cr * contourBright + fogR * fogAmount * 0.5f, cg * contourBright + fogG * fogAmount * 0.5f, cb * contourBright + fogB * fogAmount * 0.5f);
                        DrawBgraLine(pixels, x00, y00, x10, y10, lineCol);
                        if ((c & 1) == 0)
                        {
                            DrawBgraLine(pixels, x00, y00, x01, y01, lineCol);
                        }
                    }
                }
            }

            // Blit smooth GPU-upscaled 3D mountain terrain
            s.DrawBgraBuffer(pixels, TerrainBufW, TerrainBufH, 0, 0, w, h);

            if (showAtmosphere)
            {
                // Soft horizon glow bloom right behind the mountain skyline
                float glowY = h * 0.34f;
                s.FillRadialGlow(
                    w * 0.5f, glowY, w * 0.55f, h * 0.18f,
                    Color.FromArgb(Math.Clamp((int)((65 + (energy * 65)) * glowMul), 45, 165), (int)Math.Clamp(fogR * 1.45f, 0, 255), (int)Math.Clamp(fogG * 1.45f, 0, 255), (int)Math.Clamp(fogB * 1.45f, 0, 255)),
                    Color.FromArgb(0, (int)fogR, (int)fogG, (int)fogB));
            }
        }

        private static void GetTerrainSkyColors(
            int biome,
            LargeVisualizerColorTheme theme,
            bool atmosphere,
            float energy,
            out float topR, out float topG, out float topB,
            out float fogR, out float fogG, out float fogB)
        {
            float boost = atmosphere ? (0.85f + (energy * 0.35f)) : 0.35f;
            if (theme != LargeVisualizerColorTheme.StyleNative)
            {
                EvaluateThemeRamp(0.45f, theme, out float tr, out float tg, out float tb);
                topR = tr * 0.06f; topG = tg * 0.06f; topB = tb * 0.08f;
                fogR = tr * 0.36f * boost; fogG = tg * 0.36f * boost; fogB = tb * 0.38f * boost;
                return;
            }

            if (biome == 1) // Volcanic Magma
            {
                topR = 14f; topG = 5f; topB = 6f;
                fogR = 108f * boost; fogG = 32f * boost; fogB = 18f * boost;
            }
            else if (biome == 2) // Emerald Topo
            {
                topR = 4f; topG = 12f; topB = 10f;
                fogR = 24f * boost; fogG = 86f * boost; fogB = 68f * boost;
            }
            else // 0 = Alpine Synth
            {
                topR = 8f; topG = 8f; topB = 22f;
                fogR = 38f * boost; fogG = 62f * boost; fogB = 124f * boost;
            }
        }

        private static void EvaluateTerrainBiome(float h, int biome, LargeVisualizerColorTheme theme, out float r, out float g, out float b)
        {
            float t = Math.Clamp(h * 0.85f, 0f, 1f);
            if (theme != LargeVisualizerColorTheme.StyleNative)
            {
                EvaluateThemeRamp(0.15f + (t * 0.75f), theme, out r, out g, out b);
                r *= 0.65f; g *= 0.65f; b *= 0.65f;
                return;
            }

            if (biome == 1) // Volcanic Magma
            {
                r = 22f + (t * 175f);
                g = 10f + (t * t * 115f);
                b = 12f + (t * t * 28f);
            }
            else if (biome == 2) // Emerald Topo
            {
                r = 10f + (t * t * 92f);
                g = 24f + (t * 145f);
                b = 20f + (t * 68f);
            }
            else // 0 = Alpine Synth
            {
                r = 14f + (t * t * 155f);
                g = 18f + (t * 148f);
                b = 46f + (t * 165f);
            }
        }

        private static void EvaluateTerrainContour(float h, int biome, LargeVisualizerColorTheme theme, out float r, out float g, out float b)
        {
            float t = Math.Clamp(h * 0.90f, 0f, 1f);
            if (theme != LargeVisualizerColorTheme.StyleNative)
            {
                EvaluateThemeRamp(0.45f + (t * 0.55f), theme, out r, out g, out b);
                return;
            }

            if (biome == 1)
            {
                r = 255f; g = 88f + (t * 145f); b = 34f + (t * 85f);
            }
            else if (biome == 2)
            {
                r = 68f + (t * 140f); g = 235f + (t * 20f); b = 128f + (t * 70f);
            }
            else
            {
                r = 64f + (t * 185f); g = 188f + (t * 67f); b = 255f;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EvaluateThemeRamp(float t, LargeVisualizerColorTheme theme, out float r, out float g, out float b)
        {
            switch (theme)
            {
                case LargeVisualizerColorTheme.NeonCyber:
                    r = 255f * MathF.Pow(t, 0.85f);
                    g = 48f + (t * 192f);
                    b = 190f + (t * 65f);
                    break;
                case LargeVisualizerColorTheme.SunsetEmber:
                    r = 255f * MathF.Pow(t, 0.65f);
                    g = 215f * MathF.Pow(t, 1.25f);
                    b = 95f * MathF.Pow(t, 2.0f);
                    break;
                case LargeVisualizerColorTheme.ArcticIce:
                    r = 195f * MathF.Pow(t, 1.6f);
                    g = 245f * MathF.Pow(t, 0.9f);
                    b = 255f * MathF.Pow(t, 0.55f);
                    break;
                case LargeVisualizerColorTheme.EmeraldMatrix:
                    r = 165f * MathF.Pow(t, 1.8f);
                    g = 255f * MathF.Pow(t, 0.65f);
                    b = 175f * MathF.Pow(t, 1.3f);
                    break;
                default: // MonochromeStudio
                    float v = 248f * MathF.Pow(t, 0.82f);
                    r = v; g = v; b = MathF.Min(255f, v * 1.04f);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint PackBgra(float r, float g, float b)
        {
            uint ur = (uint)(r > 255f ? 255 : (r < 0f ? 0 : (int)r));
            uint ug = (uint)(g > 255f ? 255 : (g < 0f ? 0 : (int)g));
            uint ub = (uint)(b > 255f ? 255 : (b < 0f ? 0 : (int)b));
            return 0xFF000000u | (ur << 16) | (ug << 8) | ub;
        }

        private static void FillFlatTriangle(uint[] pixels, float x0, float y0, float x1, float y1, float x2, float y2, uint col)
        {
            int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
            int maxX = Math.Min(TerrainBufW - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
            int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
            int maxY = Math.Min(TerrainBufH - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
            if (minX > maxX || minY > maxY) return;

            float area = ((x1 - x0) * (y2 - y0)) - ((y1 - y0) * (x2 - x0));
            if (MathF.Abs(area) < 0.05f) return;
            if (area < 0f)
            {
                (x1, x2) = (x2, x1);
                (y1, y2) = (y2, y1);
            }

            float sx = minX + 0.5f;
            float sy = minY + 0.5f;
            float w0Row = ((sy - y1) * (x2 - x1)) - ((sx - x1) * (y2 - y1));
            float w1Row = ((sy - y2) * (x0 - x2)) - ((sx - x2) * (y0 - y2));
            float w2Row = ((sy - y0) * (x1 - x0)) - ((sx - x0) * (y1 - y0));

            float dw0dx = y1 - y2, dw0dy = x2 - x1;
            float dw1dx = y2 - y0, dw1dy = x0 - x2;
            float dw2dx = y0 - y1, dw2dy = x1 - x0;

            for (int py = minY; py <= maxY; py++)
            {
                float w0 = w0Row, w1 = w1Row, w2 = w2Row;
                int row = py * TerrainBufW;
                for (int px = minX; px <= maxX; px++)
                {
                    if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                    {
                        pixels[row + px] = col;
                    }
                    w0 += dw0dx; w1 += dw1dx; w2 += dw2dx;
                }
                w0Row += dw0dy; w1Row += dw1dy; w2Row += dw2dy;
            }
        }

        private static void DrawBgraLine(uint[] pixels, float x0, float y0, float x1, float y1, uint col)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            int steps = (int)MathF.Ceiling(MathF.Max(MathF.Abs(dx), MathF.Abs(dy)));
            if (steps <= 0) return;
            if (steps > 480) steps = 480;
            float ix = dx / steps;
            float iy = dy / steps;
            float px = x0, py = y0;
            for (int i = 0; i <= steps; i++)
            {
                int ix0 = (int)px;
                int iy0 = (int)py;
                if ((uint)ix0 < TerrainBufW && (uint)iy0 < TerrainBufH)
                {
                    pixels[(iy0 * TerrainBufW) + ix0] = col;
                }
                px += ix;
                py += iy;
            }
        }

        private static unsafe void CopyBitmapToUInt32(Bitmap bmp, uint[] dst, int w, int h)
        {
            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == w * 4)
                {
                    new ReadOnlySpan<uint>((void*)data.Scan0, w * h).CopyTo(dst);
                }
                else
                {
                    byte* srcBase = (byte*)data.Scan0;
                    for (int y = 0; y < h; y++)
                    {
                        new ReadOnlySpan<uint>(srcBase + (y * data.Stride), w).CopyTo(dst.AsSpan(y * w, w));
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }
}

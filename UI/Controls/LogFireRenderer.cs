using System.Runtime.CompilerServices;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// Realistic multi-layered crackling wood-burning log fire renderer.
    /// Renders a glowing coal bed, depth-interleaved charred timber logs with longitudinal bark grain
    /// and incandescent ember fissures, multi-octave curl-warped buoyant blackbody flames that dance
    /// with the audio, and crisp native-resolution swirling ember sparks. Zero per-frame heap allocations.
    /// </summary>
    internal sealed class LogFireRenderer
    {
        private const int BufW = 224;
        private const int BufH = 140;
        private const int TotalPixels = BufW * BufH;
        private const int SparkCount = 110;

        // Pre-allocated pixel buffer & 256-entry physical blackbody/theme color LUT
        private readonly uint[] _pixels = new uint[TotalPixels];
        private readonly uint[] _paletteLut = new uint[256];
        private LargeVisualizerColorTheme _cachedPaletteTheme = (LargeVisualizerColorTheme)(-1);

        // Precomputed 1D spatial tables (eliminates per-pixel transcendental math in hot render loop)
        private readonly float[] _colPlume = new float[BufW];
        private readonly float[] _colCenterGap = new float[BufW];
        private readonly float[] _colHearthX = new float[BufW];
        private readonly float[] _rowHearthY = new float[BufH];

        // Precomputed multi-depth fireplace geometry (charred bark, glowing cracks, coal bed)
        private readonly byte[] _backLogMask = new byte[TotalPixels];
        private readonly float[] _backLogBark = new float[TotalPixels];
        private readonly float[] _backLogCrack = new float[TotalPixels];

        private readonly byte[] _frontLogMask = new byte[TotalPixels];
        private readonly float[] _frontLogBark = new float[TotalPixels];
        private readonly float[] _frontLogCrack = new float[TotalPixels];

        private readonly byte[] _coalMask = new byte[TotalPixels];
        private readonly float[] _coalGlow = new float[TotalPixels];

        // Native-resolution swirling crackling spark particles
        private readonly float[] _sparkX = new float[SparkCount];
        private readonly float[] _sparkY = new float[SparkCount];
        private readonly float[] _sparkVx = new float[SparkCount];
        private readonly float[] _sparkVy = new float[SparkCount];
        private readonly float[] _sparkLife = new float[SparkCount];
        private readonly float[] _sparkMaxLife = new float[SparkCount];
        private readonly float[] _sparkSize = new float[SparkCount];
        private readonly float[] _sparkPhase = new float[SparkCount];
        private readonly Random _rng = new(90210);

        // Precomputed 2D smooth value-noise hash table
        private static readonly float[] NoiseGrid;
        private const int NoiseMask = 255;

        static LogFireRenderer()
        {
            var r = new Random(1337);
            NoiseGrid = new float[256 * 256];
            for (int i = 0; i < NoiseGrid.Length; i++)
            {
                NoiseGrid[i] = (float)r.NextDouble();
            }
        }

        public LogFireRenderer()
        {
            BuildSpatialTables();
            BuildFireplaceGeometry();
            InitializeSparks();
            RebuildPalette(LargeVisualizerColorTheme.StyleNative);
        }

        public void Update(float dt, float bass, float mid, float energy, float beat, LargeVisualizerOptions options)
        {
            float speedMul = options.Speed switch
            {
                LargeVisualizerSpeed.Slow => 0.62f,
                LargeVisualizerSpeed.Fast => 1.48f,
                _ => 1.0f
            };
            float intensityMul = options.CustomMode switch { 0 => 0.68f, 2 => 1.38f, _ => 1.0f };
            float riseBoost = (1.0f + (bass * 0.90f) + (beat * 0.80f)) * speedMul * intensityMul;

            for (int i = 0; i < SparkCount; i++)
            {
                _sparkLife[i] -= dt * (0.48f + (0.32f * speedMul));
                float swirl = MathF.Sin((_sparkY[i] * 16f) + _sparkPhase[i] + (_sparkLife[i] * 6f)) * 0.16f;
                _sparkX[i] += (_sparkVx[i] + swirl) * dt * speedMul;
                _sparkY[i] -= _sparkVy[i] * dt * riseBoost;

                if (_sparkLife[i] <= 0f || _sparkY[i] < -0.05f || _sparkX[i] < -0.05f || _sparkX[i] > 1.05f)
                {
                    RespawnSpark(i, beat > 0.25f);
                }
            }
        }

        public void Render(
            IVisualizerSurface s,
            float w,
            float h,
            float rs,
            float time,
            float[] spec,
            float bass,
            float mid,
            float treble,
            float energy,
            float beat,
            LargeVisualizerOptions options)
        {
            if (_cachedPaletteTheme != options.ColorTheme)
            {
                RebuildPalette(options.ColorTheme);
            }

            float intensityMul = options.CustomMode switch { 0 => 0.68f, 2 => 1.32f, _ => 1.0f };
            bool showEmbers = options.CustomToggleA;
            bool showHearthGlow = options.CustomToggleB;
            float glowMul = options.HighGlowEnabled ? 1.18f : 1.0f;

            // Cozy natural campfire when quiet; lively roaring flames leaping & dancing when music plays
            float liveAudio = Math.Clamp((bass * 0.62f) + (mid * 0.34f) + (energy * 0.38f) + (beat * 0.32f), 0f, 1.30f);
            float firePower = (0.76f + (liveAudio * 0.44f)) * intensityMul;
            float hearthFlicker = (0.85f + (0.15f * MathF.Sin(time * 9.7f) * MathF.Cos(time * 5.3f))) * (0.76f + (liveAudio * 0.42f));
            float coalPulse = (0.76f + (0.20f * MathF.Sin(time * 3.6f)) + (bass * 0.38f) + (beat * 0.22f)) * glowMul;

            // Pre-sample per-column audio fuel modulation across the 224 columns
            Span<float> colFuelPower = stackalloc float[BufW];
            int bands = spec.Length;
            for (int x = 0; x < BufW; x++)
            {
                float u = x / (float)(BufW - 1);
                float centerDist = MathF.Abs((u - 0.5f) * 2f);
                float bf = Math.Clamp(centerDist * 0.90f, 0f, 1f) * (bands - 1);
                int b0 = (int)bf;
                int b1 = Math.Min(bands - 1, b0 + 1);
                float localSpec = spec[b0] + ((spec[b1] - spec[b0]) * (bf - b0));
                float audioCol = (localSpec * 0.48f) + (bass * 0.24f * (1f - centerDist)) + (treble * 0.14f * centerDist);
                colFuelPower[x] = 1f / MathF.Max(0.36f, firePower * (0.84f + audioCol));
            }

            // Precompute hearth ambient color once per frame
            SampleLut(_paletteLut, 0.30f, out float hearthR, out float hearthG, out float hearthB);
            hearthR *= hearthFlicker * glowMul * 0.38f;
            hearthG *= hearthFlicker * glowMul * 0.22f;
            hearthB *= hearthFlicker * glowMul * 0.13f;

            float t1 = time * 2.85f;
            float t2 = time * 4.95f;
            float t3 = time * 7.80f;
            float drift = MathF.Sin(time * 1.55f) * 0.042f;
            float coalWavePhase = time * 3.1f;

            uint[] pixels = _pixels;
            uint[] lut = _paletteLut;
            float[] colPlume = _colPlume;
            float[] colCenterGap = _colCenterGap;
            float[] colHearthX = _colHearthX;
            float[] rowHearthY = _rowHearthY;
            byte[] backMask = _backLogMask;
            float[] backBark = _backLogBark;
            float[] backCrack = _backLogCrack;
            byte[] frontMask = _frontLogMask;
            float[] frontBark = _frontLogBark;
            float[] frontCrack = _frontLogCrack;
            byte[] coalMask = _coalMask;
            float[] coalGlow = _coalGlow;

            for (int y = 0; y < BufH; y++)
            {
                float yn = y / (float)(BufH - 1);
                float fromBottom = 1f - yn;
                int rowOffset = y * BufW;

                // Row-level flame shaping (zero MathF.Pow inside inner x loop!)
                float heightWarp = (fromBottom * fromBottom) * 1.15f;
                float halfSpan = 0.43f - (fromBottom * 0.25f);
                float invHalfSpan = 1f / MathF.Max(0.13f, halfSpan);
                float baseCool = MathF.Max(0f, (0.91f - yn) * 1.16f);
                float midCoolBase = MathF.Max(0f, (0.86f - yn) * 1.48f);
                float lickCoolBase = MathF.Max(0f, (0.92f - yn) * 2.10f);
                float hyFactor = showHearthGlow ? rowHearthY[y] : 0f;
                float sy = yn * 5.2f;
                float rowDrift = drift * fromBottom;

                for (int x = 0; x < BufW; x++)
                {
                    int idx = rowOffset + x;
                    float xn = x / (float)(BufW - 1);
                    float dx = (xn - 0.5f) - rowDrift;

                    // 1. Dark smoky fireplace backdrop + warm flickering hearth illumination
                    float rAcc = 5f, gAcc = 2.5f, bAcc = 2.5f;
                    if (hyFactor > 0.001f)
                    {
                        float hGlow = colHearthX[x] * hyFactor;
                        rAcc += hearthR * hGlow;
                        gAcc += hearthG * hGlow;
                        bAcc += hearthB * hGlow;
                    }

                    // 2. Buoyant multi-octave turbulent flame field (sharp curling tongues with filmic exposure!)
                    float radialNorm = MathF.Abs(dx) * invHalfSpan;
                    float backFlame = 0f;
                    float midFlame = 0f;
                    float frontLick = 0f;

                    if (radialNorm < 1.25f)
                    {
                        float horizProfile = MathF.Max(0f, 1f - (radialNorm * radialNorm * 0.92f));
                        float logFuel = (horizProfile * 0.52f) + (colPlume[x] * 0.54f);
                        if (logFuel > 1.25f) logFuel = 1.25f;

                        // Higher-frequency curl-warped upward-advected 3-octave FBM creates crisp, licking real flame tendrils
                        float sx = xn * 9.2f;
                        float warp = (SampleNoise(sx * 0.62f, (sy * 0.68f) + (t1 * 0.72f)) - 0.5f) * heightWarp * 2.35f;
                        float wx = sx + warp;

                        float n1 = SampleNoise(wx, sy + t1);
                        float n2 = SampleNoise((wx * 2.10f) + 17.3f, (sy * 2.25f) + t2);
                        float n3 = SampleNoise((wx * 4.35f) + 41.7f, (sy * 4.55f) + t3);
                        float turb = (n1 * 0.50f) + (n2 * 0.33f) + (n3 * 0.17f);
                        // Sharpen tongue edges so tendrils separate & curl crisply instead of looking like soft fog
                        float sharpTurb = turb * turb * 1.48f;

                        float invPow = colFuelPower[x];

                        // Back roaring crimson-to-gold flames behind the stacked firewood
                        float rawBack = ((sharpTurb * 0.92f) + 0.14f) * logFuel - (baseCool * invPow * 0.88f);
                        if (rawBack > 0f)
                        {
                            // Smooth filmic tone compression prevents solid white blowout on loud beats!
                            float tBack = rawBack * 1.32f;
                            backFlame = tBack / (0.62f + tBack);
                        }

                        // Mid incandescent orange-to-yellow heart bursting smoothly out of the center log V-cavity
                        if (midCoolBase < 1.35f)
                        {
                            float nMid = (n2 * 0.60f) + (n3 * 0.40f);
                            float sharpMid = nMid * nMid * 1.55f;
                            float rawMid = ((sharpMid * 0.95f) + 0.18f) * (0.36f + (colCenterGap[x] * 0.78f)) * horizProfile - (midCoolBase * invPow * 0.92f);
                            if (rawMid > 0f)
                            {
                                float tMid = rawMid * 1.35f;
                                midFlame = tMid / (0.58f + tMid);
                            }
                        }

                        // Delicate curling foreground flame licks rising right in front of the lower charred logs
                        if (yn > 0.38f && yn < 0.95f)
                        {
                            float nLick = SampleNoise((wx * 2.5f) + 73.1f, (sy * 2.8f) + (t2 * 1.15f));
                            float sharpLick = nLick * nLick * 1.65f;
                            float rawLick = (sharpLick * horizProfile * (0.48f + (colCenterGap[x] * 0.42f))) - (lickCoolBase * invPow * 0.95f) - 0.18f;
                            if (rawLick > 0f)
                            {
                                float tLick = rawLick * 1.45f;
                                frontLick = tLick / (0.65f + tLick);
                            }
                        }
                    }

                    // 3. Composite Back Flames
                    if (backFlame > 0.015f)
                    {
                        float heat = Math.Clamp(backFlame * 0.92f * glowMul, 0f, 0.96f);
                        SampleLut(lut, heat, out float fr, out float fg, out float fb);
                        float alpha = Math.Clamp(backFlame * 1.35f, 0f, 0.95f);
                        rAcc = (rAcc * (1f - (alpha * 0.65f))) + (fr * alpha);
                        gAcc = (gAcc * (1f - (alpha * 0.65f))) + (fg * alpha);
                        bAcc = (bAcc * (1f - (alpha * 0.65f))) + (fb * alpha);
                    }

                    // 4. Composite Back Charred Firewood Logs
                    byte bMask = backMask[idx];
                    if (bMask > 0)
                    {
                        float cov = bMask * (1f / 255f);
                        float bark = backBark[idx];
                        float crack = backCrack[idx] * coalPulse;
                        float lr = 14f + (bark * 32f * hearthFlicker);
                        float lg = 8f + (bark * 14f * hearthFlicker);
                        float lb = 6f + (bark * 5f * hearthFlicker);
                        if (crack > 0.02f)
                        {
                            SampleLut(lut, Math.Clamp(0.24f + (crack * 0.56f), 0f, 0.88f), out float cr, out float cg, out float cb);
                            lr += cr * crack * 0.95f;
                            lg += cg * crack * 0.95f;
                            lb += cb * crack * 0.95f;
                        }
                        rAcc = (rAcc * (1f - cov)) + (lr * cov);
                        gAcc = (gAcc * (1f - cov)) + (lg * cov);
                        bAcc = (bAcc * (1f - cov)) + (lb * cov);
                    }

                    // 5. Composite Mid Flame Heart (luminous golden-yellow to cream-white hot core above the crossed logs)
                    if (midFlame > 0.015f)
                    {
                        float heat = Math.Clamp((0.22f + (midFlame * 0.96f)) * glowMul, 0f, 1.0f);
                        SampleLut(lut, heat, out float fr, out float fg, out float fb);
                        float alpha = Math.Clamp(midFlame * 1.24f, 0f, 0.96f);
                        rAcc = (rAcc * (1f - (alpha * 0.72f))) + (fr * alpha);
                        gAcc = (gAcc * (1f - (alpha * 0.72f))) + (fg * alpha);
                        bAcc = (bAcc * (1f - (alpha * 0.72f))) + (fb * alpha);
                    }

                    // 6. Composite Mounded Glowing Coal & Ash Hearth Bed
                    byte cMask = coalMask[idx];
                    if (cMask > 0)
                    {
                        float cov = cMask * (1f / 255f);
                        float pocket = coalGlow[idx];
                        float localPulse = coalPulse * (0.78f + (0.22f * MathF.Sin((xn * 15f) + (yn * 20f) + coalWavePhase)));
                        float cHeat = Math.Clamp(pocket * localPulse * 0.88f, 0f, 0.92f);
                        SampleLut(lut, cHeat, out float cr, out float cg, out float cb);
                        float ash = (1f - pocket) * 16f;
                        float lr = ash + (cr * (0.32f + (pocket * 0.82f)));
                        float lg = (ash * 0.70f) + (cg * (0.32f + (pocket * 0.82f)));
                        float lb = (ash * 0.60f) + (cb * (0.32f + (pocket * 0.82f)));
                        rAcc = (rAcc * (1f - cov)) + (lr * cov);
                        gAcc = (gAcc * (1f - cov)) + (lg * cov);
                        bAcc = (bAcc * (1f - cov)) + (lb * cov);
                    }

                    // 7. Composite Front Charred Firewood Logs (deep dark wood silhouettes + glowing underside embers!)
                    byte fMask = frontMask[idx];
                    if (fMask > 0)
                    {
                        float cov = fMask * (1f / 255f);
                        float bark = frontBark[idx];
                        float crack = frontCrack[idx] * coalPulse;
                        float lr = 12f + (bark * 44f * hearthFlicker);
                        float lg = 7f + (bark * 20f * hearthFlicker);
                        float lb = 5f + (bark * 7f * hearthFlicker);
                        if (crack > 0.02f)
                        {
                            SampleLut(lut, Math.Clamp(0.22f + (crack * 0.60f), 0f, 0.92f), out float cr, out float cg, out float cb);
                            lr += cr * crack * 1.05f;
                            lg += cg * crack * 1.05f;
                            lb += cb * crack * 1.05f;
                        }
                        rAcc = (rAcc * (1f - cov)) + (lr * cov);
                        gAcc = (gAcc * (1f - cov)) + (lg * cov);
                        bAcc = (bAcc * (1f - cov)) + (lb * cov);
                    }

                    // 8. Composite Delicate Foreground Curling Flame Licks in front of the logs
                    if (frontLick > 0.015f)
                    {
                        float heat = Math.Clamp((0.18f + (frontLick * 0.80f)) * glowMul, 0f, 0.98f);
                        SampleLut(lut, heat, out float fr, out float fg, out float fb);
                        float alpha = Math.Clamp(frontLick * 1.05f, 0f, 0.86f);
                        rAcc = (rAcc * (1f - (alpha * 0.60f))) + (fr * alpha * 0.95f);
                        gAcc = (gAcc * (1f - (alpha * 0.60f))) + (fg * alpha * 0.95f);
                        bAcc = (bAcc * (1f - (alpha * 0.60f))) + (fb * alpha * 0.95f);
                    }

                    uint ur = (uint)(rAcc > 255f ? 255 : (rAcc < 0f ? 0 : (int)rAcc));
                    uint ug = (uint)(gAcc > 255f ? 255 : (gAcc < 0f ? 0 : (int)gAcc));
                    uint ub = (uint)(bAcc > 255f ? 255 : (bAcc < 0f ? 0 : (int)bAcc));
                    pixels[idx] = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
                }
            }

            // Blit smooth GPU-interpolated log fire onto the full visualizer viewport
            s.DrawBgraBuffer(pixels, BufW, BufH, 0, 0, w, h);

            // 9. Native-resolution crisp pinpoint glowing sparks & fine ember streaks rising from the logs
            if (showEmbers)
            {
                for (int i = 0; i < SparkCount; i++)
                {
                    float lifeFrac = Math.Clamp(_sparkLife[i] / MathF.Max(0.1f, _sparkMaxLife[i]), 0f, 1f);
                    if (lifeFrac <= 0.04f) continue;

                    float px = _sparkX[i] * w;
                    float py = _sparkY[i] * h;
                    float twinkle = 0.58f + (0.42f * MathF.Sin((time * 18f) + _sparkPhase[i]));
                    // Always keep sparks hot & luminous so they never appear dark against bright flames
                    float heat = Math.Clamp(0.62f + (lifeFrac * 0.38f), 0.55f, 1.0f);

                    SampleLut(lut, heat, out float sr, out float sg, out float sb);
                    int alpha = Math.Clamp((int)(lifeFrac * twinkle * 235f * glowMul), 20, 250);
                    float r = _sparkSize[i] * (0.55f + (lifeFrac * 0.45f)) * rs;

                    float trailX = px - (_sparkVx[i] * w * 0.016f);
                    float trailY = py + (_sparkVy[i] * h * 0.025f);
                    s.DrawLine(
                        trailX, trailY, px, py,
                        Color.FromArgb((int)(alpha * 0.55f), (int)sr, (int)(sg * 0.85f), (int)(sb * 0.55f)),
                        MathF.Max(0.75f, r * 0.95f),
                        roundCap: false);
                    s.FillEllipse(px, py, r, r, Color.FromArgb(alpha, (int)sr, (int)sg, (int)sb));
                }
            }
        }

        private void BuildSpatialTables()
        {
            for (int x = 0; x < BufW; x++)
            {
                float xn = x / (float)(BufW - 1);
                float pL = MathF.Exp(-MathF.Pow((xn - 0.35f) / 0.14f, 2f));
                float pC = MathF.Exp(-MathF.Pow((xn - 0.50f) / 0.18f, 2f)) * 1.18f;
                float pR = MathF.Exp(-MathF.Pow((xn - 0.65f) / 0.14f, 2f));
                _colPlume[x] = pL + pC + pR;
                _colCenterGap[x] = MathF.Exp(-MathF.Pow((xn - 0.50f) / 0.21f, 2f));

                float hdx = (xn - 0.5f) * 1.35f;
                _colHearthX[x] = MathF.Exp(-(hdx * hdx) * 2.35f);
            }

            for (int y = 0; y < BufH; y++)
            {
                float yn = y / (float)(BufH - 1);
                float hdy = (yn - 0.84f) * 1.25f;
                _rowHearthY[y] = MathF.Exp(-(hdy * hdy) * 2.35f);
            }
        }

        private void BuildFireplaceGeometry()
        {
            // Mounded glowing coal & ash bed across the bottom hearth
            for (int y = 0; y < BufH; y++)
            {
                float yn = y / (float)(BufH - 1);
                int row = y * BufW;
                for (int x = 0; x < BufW; x++)
                {
                    float xn = x / (float)(BufW - 1);
                    int idx = row + x;

                    float moundH = 0.825f + (0.115f * MathF.Pow((xn - 0.5f) * 2f, 2f))
                                 + ((SampleNoise(xn * 10f + 3f, yn * 6f) - 0.5f) * 0.040f);
                    if (yn > moundH)
                    {
                        float cov = Math.Clamp((yn - moundH) / 0.028f, 0f, 1f);
                        float edgeFade = Math.Clamp(1f - MathF.Pow(MathF.Abs((xn - 0.5f) * 2f), 2.4f), 0f, 1f);
                        _coalMask[idx] = (byte)(cov * edgeFade * 255f);

                        // Irregular glowing red-orange coal pockets separated by dark charred ash chunks
                        float chunks = SampleNoise(xn * 18f + 7f, yn * 16f + 11f);
                        float fine = SampleNoise(xn * 36f + 2f, yn * 32f + 5f);
                        float centerHot = MathF.Exp(-MathF.Pow((xn - 0.5f) / 0.35f, 2f));
                        float molten = MathF.Pow(Math.Clamp((chunks * 0.68f + fine * 0.32f) * (0.48f + centerHot * 0.72f), 0f, 1f), 1.30f);
                        _coalGlow[idx] = molten;
                    }
                }
            }

            // Back crossed firewood logs (behind the central roaring flame heart)
            StampLog(_backLogMask, _backLogBark, _backLogCrack,
                x0: 0.25f, y0: 0.88f, x1: 0.64f, y1: 0.69f, radius: 0.044f, seed: 11.3f, undersideHeat: 0.72f);
            StampLog(_backLogMask, _backLogBark, _backLogCrack,
                x0: 0.76f, y0: 0.87f, x1: 0.40f, y1: 0.67f, radius: 0.042f, seed: 29.7f, undersideHeat: 0.76f);

            // Front prominent split timber logs resting across the glowing coal bed
            StampLog(_frontLogMask, _frontLogBark, _frontLogCrack,
                x0: 0.16f, y0: 0.93f, x1: 0.56f, y1: 0.77f, radius: 0.054f, seed: 47.1f, undersideHeat: 0.84f);
            StampLog(_frontLogMask, _frontLogBark, _frontLogCrack,
                x0: 0.84f, y0: 0.94f, x1: 0.44f, y1: 0.78f, radius: 0.052f, seed: 63.5f, undersideHeat: 0.86f);
            // Foreground hearth log angled naturally over the glowing ember bed
            StampLog(_frontLogMask, _frontLogBark, _frontLogCrack,
                x0: 0.27f, y0: 0.97f, x1: 0.73f, y1: 0.90f, radius: 0.038f, seed: 85.9f, undersideHeat: 0.82f);
        }

        private static void StampLog(
            byte[] mask,
            float[] bark,
            float[] crack,
            float x0,
            float y0,
            float x1,
            float y1,
            float radius,
            float seed,
            float undersideHeat)
        {
            float dx = x1 - x0;
            float dy = y1 - y0;
            float lenSq = (dx * dx) + (dy * dy);
            float len = MathF.Sqrt(lenSq);
            float nx = -dy / len;
            float ny = dx / len;
            if (ny > 0f) { nx = -nx; ny = -ny; }

            const float aspect = BufW / (float)BufH;

            for (int y = 0; y < BufH; y++)
            {
                float py = y / (float)(BufH - 1);
                int row = y * BufW;
                for (int x = 0; x < BufW; x++)
                {
                    float px = x / (float)(BufW - 1);
                    float vx = px - x0;
                    float vy = py - y0;
                    float proj = ((vx * dx) + (vy * dy)) / lenSq;
                    if (proj < -0.04f || proj > 1.04f) continue;

                    float clampedT = Math.Clamp(proj, 0f, 1f);
                    float cx = x0 + (dx * clampedT);
                    float cy = y0 + (dy * clampedT);
                    float rx = (px - cx) * aspect;
                    float ry = py - cy;
                    float dist = MathF.Sqrt((rx * rx) + (ry * ry));

                    // Organic rough timber silhouette & slightly tapered cut ends
                    float barkBump = (SampleNoise((clampedT * 11f) + seed, (dist * 30f) + seed) - 0.5f) * 0.010f;
                    float endTaper = 1f - (MathF.Pow(MathF.Max(0f, MathF.Abs((proj - 0.5f) * 2f) - 0.84f) / 0.20f, 2f) * 0.22f);
                    float localR = (radius * endTaper) + barkBump;

                    if (dist > localR + 0.009f) continue;

                    float cov = Math.Clamp(((localR + 0.006f) - dist) / 0.012f, 0f, 1f);
                    int idx = row + x;
                    byte newMask = (byte)(cov * 255f);
                    if (newMask < mask[idx]) continue;
                    mask[idx] = newMask;

                    // Longitudinal wood-grain striations stretched along the timber axis (natural bark & cracks, no dots!)
                    float upDot = (((px - cx) * nx) + ((py - cy) * ny)) / MathF.Max(0.005f, localR);
                    float longGrain = SampleNoise((clampedT * 7.5f) + seed, ((upDot + 1f) * 18f) + seed);
                    float crackBand = SampleNoise((clampedT * 5.2f) + seed * 1.9f, ((upDot + 1f) * 11f) + seed);

                    // Top fire-lit bark rim & longitudinal wood ridges
                    float topRim = MathF.Pow(Math.Clamp((upDot + 0.30f) / 1.30f, 0f, 1f), 1.65f);
                    bark[idx] = Math.Clamp((topRim * 0.85f) + (longGrain * 0.32f), 0f, 1f);

                    // Glowing charred wood seams strongest along the hot underside & central burning zone
                    float centerBurn = MathF.Exp(-MathF.Pow((px - 0.5f) / 0.29f, 2f));
                    float underside = MathF.Pow(Math.Clamp((-upDot + 0.24f) / 1.20f, 0f, 1f), 1.75f);
                    float longSeam = MathF.Pow(Math.Clamp(1f - MathF.Abs((crackBand - 0.5f) * 4.2f), 0f, 1f), 2.5f);
                    float hotEdge = MathF.Pow(Math.Clamp((dist / MathF.Max(0.005f, localR)) - 0.72f, 0f, 0.28f) / 0.28f, 1.8f);
                    crack[idx] = Math.Clamp(((underside * 0.78f) + (longSeam * 0.45f) + (hotEdge * 0.32f)) * centerBurn * undersideHeat, 0f, 1f);
                }
            }
        }

        private void InitializeSparks()
        {
            for (int i = 0; i < SparkCount; i++)
            {
                RespawnSpark(i, burst: false);
                _sparkY[i] = 0.08f + ((float)_rng.NextDouble() * 0.78f);
                _sparkLife[i] = _sparkMaxLife[i] * (float)_rng.NextDouble();
            }
        }

        private void RespawnSpark(int i, bool burst)
        {
            _sparkX[i] = 0.24f + ((float)_rng.NextDouble() * 0.52f);
            _sparkY[i] = 0.72f + ((float)_rng.NextDouble() * 0.19f);
            _sparkVx[i] = ((float)_rng.NextDouble() - 0.5f) * (burst ? 0.18f : 0.10f);
            _sparkVy[i] = 0.17f + ((float)_rng.NextDouble() * (burst ? 0.44f : 0.28f));
            _sparkMaxLife[i] = 0.70f + ((float)_rng.NextDouble() * 1.40f);
            _sparkLife[i] = _sparkMaxLife[i];
            _sparkSize[i] = 0.65f + ((float)_rng.NextDouble() * 0.95f);
            _sparkPhase[i] = (float)(_rng.NextDouble() * Math.PI * 2.0);
        }

        private void RebuildPalette(LargeVisualizerColorTheme theme)
        {
            _cachedPaletteTheme = theme;
            for (int i = 0; i < 256; i++)
            {
                float t = i / 255f;
                float r, g, b;

                if (theme == LargeVisualizerColorTheme.StyleNative || theme == LargeVisualizerColorTheme.SunsetEmber)
                {
                    // Rich photographic blackbody wood-fire ramp:
                    // Deep smoky crimson -> fiery tangerine -> vivid golden-amber -> warm cream-white ONLY at the hottest core
                    if (t < 0.26f)
                    {
                        float f = t / 0.26f;
                        r = f * 172f;
                        g = f * f * 18f;
                        b = f * f * 3f;
                    }
                    else if (t < 0.62f)
                    {
                        float f = (t - 0.26f) / 0.36f;
                        r = 172f + (f * 83f);
                        g = 18f + (f * 116f);
                        b = 3f + (f * 14f);
                    }
                    else if (t < 0.88f)
                    {
                        float f = (t - 0.62f) / 0.26f;
                        r = 255f;
                        g = 134f + (f * 96f);
                        b = 17f + (f * 78f);
                    }
                    else
                    {
                        float f = (t - 0.88f) / 0.12f;
                        r = 255f;
                        g = 230f + (f * 24f);
                        b = 95f + (f * 135f);
                    }
                }
                else if (theme == LargeVisualizerColorTheme.ArcticIce)
                {
                    r = MathF.Pow(t, 2.2f) * 230f;
                    g = MathF.Pow(t, 1.15f) * 245f;
                    b = MathF.Pow(t, 0.55f) * 255f;
                }
                else if (theme == LargeVisualizerColorTheme.EmeraldMatrix)
                {
                    r = MathF.Pow(t, 2.1f) * 225f;
                    g = MathF.Pow(t, 0.62f) * 255f;
                    b = MathF.Pow(t, 1.6f) * 185f;
                }
                else if (theme == LargeVisualizerColorTheme.NeonCyber)
                {
                    r = MathF.Pow(t, 0.72f) * 255f;
                    g = MathF.Pow(t, 1.45f) * 220f;
                    b = MathF.Pow(t, 0.60f) * 255f;
                }
                else // MonochromeStudio
                {
                    float v = MathF.Pow(t, 0.82f) * 255f;
                    r = v; g = v * 0.98f; b = MathF.Min(255f, v * 1.03f);
                }

                uint ur = (uint)Math.Clamp((int)r, 0, 255);
                uint ug = (uint)Math.Clamp((int)g, 0, 255);
                uint ub = (uint)Math.Clamp((int)b, 0, 255);
                _paletteLut[i] = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void SampleLut(uint[] lut, float t, out float r, out float g, out float b)
        {
            uint c = lut[Math.Clamp((int)(t * 255f), 0, 255)];
            r = (c >> 16) & 0xFFu;
            g = (c >> 8) & 0xFFu;
            b = c & 0xFFu;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SampleNoise(float x, float y)
        {
            int xi = (int)MathF.Floor(x);
            int yi = (int)MathF.Floor(y);
            float xf = x - xi;
            float yf = y - yi;

            float u = xf * xf * (3f - (2f * xf));
            float v = yf * yf * (3f - (2f * yf));

            int x0 = xi & NoiseMask;
            int y0 = yi & NoiseMask;
            int x1 = (x0 + 1) & NoiseMask;
            int y1 = (y0 + 1) & NoiseMask;

            float[] g = NoiseGrid;
            int r0 = y0 << 8;
            int r1 = y1 << 8;

            float a = g[r0 + x0];
            float b = g[r0 + x1];
            float c = g[r1 + x0];
            float d = g[r1 + x1];

            float top = a + ((b - a) * u);
            float bot = c + ((d - c) * u);
            return top + ((bot - top) * v);
        }
    }
}

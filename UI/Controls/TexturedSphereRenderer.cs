using System.Runtime.CompilerServices;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// High-resolution 3D geodesic wireframe-over-black-core coral sphere renderer.
    /// Uses a precomputed 5-level subdivided icosphere (10,242 vertices, 20,480 uniform triangles),
    /// 3D improved Perlin noise + audio-reactive radial lobe displacement, and a single-pass
    /// Z-buffered barycentric anti-aliased wireframe rasterizer blitted via Direct2D GPU bitmap.
    /// Zero per-frame heap allocations.
    /// </summary>
    internal sealed class TexturedSphereRenderer
    {
        private const int Subdivisions = 5;

        // Shared immutable geodesic unit-sphere geometry (computed once per process)
        private static readonly float[] BaseX;
        private static readonly float[] BaseY;
        private static readonly float[] BaseZ;
        private static readonly float[] BaseBandPos;
        private static readonly int[] TriA;
        private static readonly int[] TriB;
        private static readonly int[] TriC;
        private static readonly byte[] Perm;

        static TexturedSphereRenderer()
        {
            BuildIcosphere(Subdivisions, out BaseX, out BaseY, out BaseZ, out TriA, out TriB, out TriC);

            BaseBandPos = new float[BaseX.Length];
            for (int i = 0; i < BaseX.Length; i++)
            {
                // Smoothly distribute frequency bands across latitudes & longitudes so beats ripple organically
                float lat = (BaseY[i] + 1f) * 0.5f;
                float lon = (MathF.Atan2(BaseZ[i], BaseX[i]) + MathF.PI) / (2f * MathF.PI);
                BaseBandPos[i] = Math.Clamp((lat * 0.65f) + (MathF.Abs((lon * 2f) - 1f) * 0.35f), 0f, 1f);
            }

            // Classic deterministic 256-entry Perlin permutation table doubled to 512
            byte[] p =
            [
                151,160,137,91,90,15,131,13,201,95,96,53,194,233,7,225,140,36,103,30,69,142,8,99,37,240,21,10,23,
                190,6,148,247,120,234,75,0,26,197,62,94,252,219,203,117,35,11,32,57,177,33,88,237,149,56,87,174,20,
                125,136,171,168,68,175,74,165,71,134,139,48,27,166,77,146,158,231,83,111,229,122,60,211,133,230,220,
                105,92,41,55,46,245,40,244,102,143,54,65,25,63,161,1,216,80,73,209,76,132,187,208,89,18,169,200,196,
                135,130,116,188,159,86,164,100,109,198,173,186,3,64,52,217,226,250,124,123,5,202,38,147,118,126,255,
                82,85,212,207,206,59,227,47,16,58,17,182,189,28,42,223,183,170,213,119,248,152,2,44,154,163,70,221,
                153,101,155,167,43,172,9,129,22,39,253,19,98,108,110,79,113,224,232,178,185,112,104,218,246,97,228,
                251,34,242,193,238,210,144,12,191,179,162,241,81,51,145,235,249,14,239,107,49,192,214,31,181,199,106,
                157,184,84,204,176,115,121,50,45,127,4,150,254,138,236,205,93,222,114,67,29,24,72,243,141,128,195,78,
                66,215,61,156,180
            ];
            Perm = new byte[512];
            for (int i = 0; i < 512; i++) Perm[i] = p[i & 255];
        }

        // Per-instance pre-allocated vertex scratch buffers
        private readonly float[] _sx = new float[BaseX.Length];
        private readonly float[] _sy = new float[BaseX.Length];
        private readonly float[] _sz = new float[BaseX.Length];
        private readonly float[] _vr = new float[BaseX.Length];
        private readonly float[] _vg = new float[BaseX.Length];
        private readonly float[] _vb = new float[BaseX.Length];

        // Dynamic square framebuffer & Z-buffer (reallocated only on size change)
        private int _bufSize;
        private uint[] _pixels = [];
        private float[] _zBuf = [];

        public void ReleaseBuffers()
        {
            _pixels = [];
            _zBuf = [];
            _bufSize = 0;
        }

        public void Render(
            IVisualizerSurface surface,
            float width,
            float height,
            float time,
            float[] spec,
            float bass,
            float mid,
            float energy,
            float beat,
            LargeVisualizerOptions options)
        {
            float minDim = MathF.Min(width, height);
            int targetSize = Math.Clamp((int)MathF.Ceiling(minDim), 180, 448);
            // Round to multiple of 16 for clean cache alignment and fewer resize reallocations
            targetSize = (targetSize + 15) & ~15;
            EnsureBuffers(targetSize);

            int size = _bufSize;
            uint[] pixels = _pixels;
            float[] zBuf = _zBuf;

            // Pitch-black background & far-plane Z clear
            Array.Fill(pixels, 0xFF000000u);
            Array.Fill(zBuf, -1e9f);

            float spikeMul = options.CustomMode switch { 0 => 0.60f, 2 => 1.38f, _ => 1.0f };
            bool glowingTips = options.CustomToggleA;
            bool highGlow = options.HighGlowEnabled;
            LargeVisualizerColorTheme theme = options.ColorTheme;

            // Gentle 3D tumble rotation
            float rotY = time * 0.34f;
            float rotX = (MathF.Sin(time * 0.23f) * 0.36f) + 0.14f;
            float cosY = MathF.Cos(rotY), sinY = MathF.Sin(rotY);
            float cosX = MathF.Cos(rotX), sinX = MathF.Sin(rotX);

            // Organic noise drift coordinates
            float driftX = MathF.Sin(time * 0.21f) * 0.55f + (time * 0.19f);
            float driftY = MathF.Cos(time * 0.17f) * 0.55f - (time * 0.14f);
            float driftZ = time * 0.24f;

            float audioPulse = Math.Clamp((energy * 0.72f) + (bass * 0.55f) + (beat * 0.22f), 0f, 1.45f);
            float coreRadius = size * 0.275f;
            float maxSpikeExtent = size * (0.185f + (audioPulse * 0.068f)) * spikeMul;
            float half = size * 0.5f;
            float camDist = size * 2.45f;
            float projScale = size * 2.34f;
            int bands = spec.Length;

            float[] bx = BaseX, by = BaseY, bz = BaseZ, bandPos = BaseBandPos;
            float[] sx = _sx, sy = _sy, sz = _sz, vr = _vr, vg = _vg, vb = _vb;
            float invNormSpan = 1f / (coreRadius + (maxSpikeExtent * 0.82f));
            float glowMul = highGlow ? 1.20f : 1.0f;
            float bassMidBoost = 0.84f + (bass * 0.24f) + (mid * 0.14f);
            int bandsM1 = bands - 1;

            // 1. Displace, rotate, project, and shade geodesic vertices (skip expensive noise/shading on hidden deep-backside vertices)
            for (int i = 0; i < bx.Length; i++)
            {
                float nx = bx[i];
                float ny = by[i];
                float nz = bz[i];

                // Pre-rotate unit normal into view space to cull deep back-facing vertices hidden behind the opaque sphere core
                float urx = (nx * cosY) + (nz * sinY);
                float urz1 = (-nx * sinY) + (nz * cosY);
                float ury = (ny * cosX) - (urz1 * sinX);
                float urz = (ny * sinX) + (urz1 * cosX);

                if (urz < -0.52f)
                {
                    float bInvZ = projScale / (camDist - (urz * coreRadius));
                    sx[i] = half + (urx * coreRadius * bInvZ);
                    sy[i] = half + (ury * coreRadius * bInvZ);
                    sz[i] = urz * coreRadius;
                    vr[i] = 0f; vg[i] = 0f; vb[i] = 0f;
                    continue;
                }

                // Smooth 3D Perlin noise at coral-finger frequency for lush rounded-tip anemone spikes & meandering ridges
                const float freq1 = 4.35f;
                float combined = Noise3D((nx * freq1) + driftX, (ny * freq1) + driftY, (nz * freq1) + driftZ);

                // Carve broad pitch-black crevices between distinct sculptural lobes (fast algebraic x^1.25 via FSQRT)
                float rawLobe = MathF.Max(0f, ((combined * 0.5f) + 0.5f) - 0.43f) * (1f / 0.57f);
                float lobe = rawLobe > 0f ? (rawLobe * MathF.Sqrt(MathF.Sqrt(rawLobe))) : 0f;

                // Smooth audio frequency reactivity per lobe
                int band = Math.Clamp((int)(bandPos[i] * bandsM1), 0, bandsM1);
                float localSpec = spec[band];
                float heightNorm = Math.Clamp(lobe * (bassMidBoost + (localSpec * 0.52f)), 0f, 1.32f);

                float rad = coreRadius + (heightNorm * maxSpikeExtent);
                float rx = urx * rad;
                float ry = ury * rad;
                float rz = urz * rad;

                // Perspective projection
                float invZ = projScale / (camDist - rz);
                sx[i] = half + (rx * invZ);
                sy[i] = half + (ry * invZ);
                sz[i] = rz;

                // Spatial vertical rainbow gradient in view space:
                // Top = fiery orange-red -> Upper = golden yellow -> Mid = vibrant lime-green -> Lower = aqua -> Bottom = royal blue
                float vGrad = Math.Clamp((ry * invNormSpan) * 0.58f + 0.5f, 0f, 1f);
                float hueJitter = (rx * invNormSpan) * 0.055f;
                float gradPos = Math.Clamp(vGrad + hueJitter, 0f, 1f);

                EvaluatePalette(gradPos, theme, out float pr, out float pg, out float pb);

                // Deep pitch-black crevices at base radius -> bright luminous color climbing up each coral finger
                float aoLin = Math.Clamp((heightNorm - 0.04f) * (1f / 0.52f), 0f, 1f);
                float ao = aoLin * (0.85f + (0.15f * aoLin));
                float depthCue = Math.Clamp((rz * invNormSpan) * 0.22f + 0.94f, 0.72f, 1.16f);
                float tipRaw = glowingTips ? Math.Clamp(heightNorm - 0.36f, 0f, 0.9f) : 0f;
                float tipBoost = tipRaw > 0f ? (1f + (tipRaw * MathF.Sqrt(MathF.Sqrt(tipRaw)) * 0.38f)) : 1f;

                float shade = ao * depthCue * tipBoost * glowMul;
                vr[i] = MathF.Min(255f, pr * shade);
                vg[i] = MathF.Min(255f, pg * shade);
                vb[i] = MathF.Min(255f, pb * shade);
            }

            // 2. Single-pass Z-buffered barycentric wireframe-over-black-core triangle rasterization
            int[] ta = TriA, tb = TriB, tc = TriC;
            float wireHalfWidth = Math.Clamp(size / 840f, 0.54f, 0.74f);
            float wireFadeWidth = wireHalfWidth + 0.52f;
            float invFadeSpan = 1f / (wireFadeWidth - wireHalfWidth);

            for (int t = 0; t < ta.Length; t++)
            {
                int i0 = ta[t], i1 = tb[t], i2 = tc[t];

                float x0 = sx[i0], y0 = sy[i0];
                float x1 = sx[i1], y1 = sy[i1];
                float x2 = sx[i2], y2 = sy[i2];

                // Screen-space signed double area (back-face culling: skip triangles facing away from camera)
                float area = ((x1 - x0) * (y2 - y0)) - ((y1 - y0) * (x2 - x0));
                if (area <= 0.04f) continue;

                int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, MathF.Min(x1, x2))));
                int maxX = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(x0, MathF.Max(x1, x2))));
                int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, MathF.Min(y1, y2))));
                int maxY = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(y0, MathF.Max(y1, y2))));
                if (minX > maxX || minY > maxY) continue;

                float z0 = sz[i0], z1 = sz[i1], z2 = sz[i2];
                float r0 = vr[i0], g0 = vg[i0], b0 = vb[i0];
                float r1 = vr[i1], g1 = vg[i1], b1 = vb[i1];
                float r2 = vr[i2], g2 = vg[i2], b2 = vb[i2];

                bool isPitchBlack = (r0 + r1 + r2 + g0 + g1 + g2 + b0 + b1 + b2) < 3f;

                float invArea = 1f / area;
                float startPx = minX + 0.5f;
                float startPy = minY + 0.5f;
                float w0Row = ((startPy - y1) * (x2 - x1)) - ((startPx - x1) * (y2 - y1));
                float w1Row = ((startPy - y2) * (x0 - x2)) - ((startPx - x2) * (y0 - y2));
                float w2Row = ((startPy - y0) * (x1 - x0)) - ((startPx - x0) * (y1 - y0));

                float dw0dx = y1 - y2, dw0dy = x2 - x1;
                float dw1dx = y2 - y0, dw1dy = x0 - x2;
                float dw2dx = y0 - y1, dw2dy = x1 - x0;

                if (isPitchBlack)
                {
                    // Fast path for pitch-black valley occlusion triangles: depth-test & write solid black directly
                    for (int py = minY; py <= maxY; py++)
                    {
                        float w0 = w0Row, w1 = w1Row, w2 = w2Row;
                        int rowIdx = py * size;
                        for (int px = minX; px <= maxX; px++)
                        {
                            if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                            {
                                float bc0 = w0 * invArea;
                                float bc1 = w1 * invArea;
                                float z = (bc0 * z0) + (bc1 * z1) + ((1f - bc0 - bc1) * z2);
                                int idx = rowIdx + px;
                                if (z > zBuf[idx])
                                {
                                    zBuf[idx] = z;
                                    pixels[idx] = 0xFF000000u;
                                }
                            }
                            w0 += dw0dx; w1 += dw1dx; w2 += dw2dx;
                        }
                        w0Row += dw0dy; w1Row += dw1dy; w2Row += dw2dy;
                    }
                    continue;
                }

                // Inverse edge lengths convert edge function directly to exact screen-pixel perpendicular distance
                float invE0 = 1f / MathF.Max(0.001f, MathF.Sqrt((dw0dx * dw0dx) + (dw0dy * dw0dy)));
                float invE1 = 1f / MathF.Max(0.001f, MathF.Sqrt((dw1dx * dw1dx) + (dw1dy * dw1dy)));
                float invE2 = 1f / MathF.Max(0.001f, MathF.Sqrt((dw2dx * dw2dx) + (dw2dy * dw2dy)));

                // Subtle luminous fill near the bright tips so tips look rich & sculptural while mid-slopes show crisp open mesh net
                float avgLum = (r0 + r1 + r2 + g0 + g1 + g2 + b0 + b1 + b2) * (1f / 9f);
                float tipFill = Math.Clamp((avgLum - 115f) / 170f, 0f, 0.36f);

                for (int py = minY; py <= maxY; py++)
                {
                    float w0 = w0Row;
                    float w1 = w1Row;
                    float w2 = w2Row;
                    int rowIdx = py * size;

                    for (int px = minX; px <= maxX; px++)
                    {
                        if (w0 >= 0f && w1 >= 0f && w2 >= 0f)
                        {
                            float bc0 = w0 * invArea;
                            float bc1 = w1 * invArea;
                            float bc2 = 1f - bc0 - bc1;

                            float z = (bc0 * z0) + (bc1 * z1) + (bc2 * z2);
                            int idx = rowIdx + px;
                            if (z > zBuf[idx])
                            {
                                zBuf[idx] = z;

                                float d0 = w0 * invE0;
                                float d1 = w1 * invE1;
                                float d2 = w2 * invE2;
                                float minDist = d0 < d1 ? (d0 < d2 ? d0 : d2) : (d1 < d2 ? d1 : d2);

                                float cov;
                                if (minDist <= wireHalfWidth)
                                {
                                    cov = 1f;
                                }
                                else if (minDist < wireFadeWidth)
                                {
                                    cov = tipFill + ((1f - tipFill) * (1f - ((minDist - wireHalfWidth) * invFadeSpan)));
                                }
                                else
                                {
                                    cov = tipFill;
                                }

                                if (cov > 0.01f)
                                {
                                    int ir = (int)(((bc0 * r0) + (bc1 * r1) + (bc2 * r2)) * cov);
                                    int ig = (int)(((bc0 * g0) + (bc1 * g1) + (bc2 * g2)) * cov);
                                    int ib = (int)(((bc0 * b0) + (bc1 * b1) + (bc2 * b2)) * cov);
                                    uint ur = (uint)(ir > 255 ? 255 : (ir < 0 ? 0 : ir));
                                    uint ug = (uint)(ig > 255 ? 255 : (ig < 0 ? 0 : ig));
                                    uint ub = (uint)(ib > 255 ? 255 : (ib < 0 ? 0 : ib));
                                    pixels[idx] = 0xFF000000u | (ur << 16) | (ug << 8) | ub;
                                }
                                else
                                {
                                    pixels[idx] = 0xFF000000u;
                                }
                            }
                        }

                        w0 += dw0dx;
                        w1 += dw1dx;
                        w2 += dw2dx;
                    }

                    w0Row += dw0dy;
                    w1Row += dw1dy;
                    w2Row += dw2dy;
                }
            }

            // Blit centered square sphere onto GPU Direct2D surface (or GDI+ fallback)
            float dstSide = minDim * 0.98f;
            float dstX = (width - dstSide) * 0.5f;
            float dstY = (height - dstSide) * 0.5f;
            surface.DrawBgraBuffer(pixels, size, size, dstX, dstY, dstSide, dstSide);
        }

        private void EnsureBuffers(int size)
        {
            if (_bufSize == size && _pixels.Length == size * size) return;
            _bufSize = size;
            int total = size * size;
            _pixels = new uint[total];
            _zBuf = new float[total];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EvaluatePalette(float t, LargeVisualizerColorTheme theme, out float r, out float g, out float b)
        {
            if (theme == LargeVisualizerColorTheme.StyleNative)
            {
                // Matches vizz.fm Textured Sphere rainbow gradient:
                // 0.00 Top: Fiery Orange-Red -> 0.24 Upper: Golden Yellow -> 0.52 Mid: Vivid Lime Green -> 0.76 Lower: Aqua Cyan -> 1.00 Bottom: Electric Royal Blue
                if (t < 0.24f)
                {
                    float f = t / 0.24f;
                    r = 255f;
                    g = 92f + (f * 148f);
                    b = 34f + (f * 18f);
                }
                else if (t < 0.52f)
                {
                    float f = (t - 0.24f) / 0.28f;
                    r = 255f - (f * 165f);
                    g = 240f + (f * 8f);
                    b = 52f + (f * 20f);
                }
                else if (t < 0.76f)
                {
                    float f = (t - 0.52f) / 0.24f;
                    r = 90f - (f * 36f);
                    g = 248f - (f * 28f);
                    b = 72f + (f * 168f);
                }
                else
                {
                    float f = (t - 0.76f) / 0.24f;
                    r = 54f - (f * 14f);
                    g = 220f - (f * 138f);
                    b = 240f + (f * 15f);
                }
                return;
            }

            switch (theme)
            {
                case LargeVisualizerColorTheme.NeonCyber:
                    r = 255f - (t * 215f);
                    g = 52f + (t * 190f);
                    b = 188f + (t * 67f);
                    break;
                case LargeVisualizerColorTheme.SunsetEmber:
                    r = 255f;
                    g = 212f - (t * 158f);
                    b = 62f + (t * 40f);
                    break;
                case LargeVisualizerColorTheme.ArcticIce:
                    r = 165f - (t * 125f);
                    g = 246f - (t * 102f);
                    b = 255f;
                    break;
                case LargeVisualizerColorTheme.EmeraldMatrix:
                    r = 148f - (t * 126f);
                    g = 255f - (t * 62f);
                    b = 168f - (t * 72f);
                    break;
                default: // MonochromeStudio
                    float v = 245f - (t * 85f);
                    r = v; g = v * 0.99f; b = MathF.Min(255f, v * 1.04f);
                    break;
            }
        }

        // Improved 3D Perlin Gradient Noise (Ken Perlin, C2-continuous quintic fade, zero allocations)
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Noise3D(float x, float y, float z)
        {
            int xi = (int)MathF.Floor(x);
            int yi = (int)MathF.Floor(y);
            int zi = (int)MathF.Floor(z);

            float xf = x - xi;
            float yf = y - yi;
            float zf = z - zi;

            int X = xi & 255;
            int Y = yi & 255;
            int Z = zi & 255;

            float u = xf * xf * xf * (xf * (xf * 6f - 15f) + 10f);
            float v = yf * yf * yf * (yf * (yf * 6f - 15f) + 10f);
            float w = zf * zf * zf * (zf * (zf * 6f - 15f) + 10f);

            byte[] p = Perm;
            int A = p[X] + Y;
            int AA = p[A] + Z;
            int AB = p[A + 1] + Z;
            int B = p[X + 1] + Y;
            int BA = p[B] + Z;
            int BB = p[B + 1] + Z;

            float g000 = Grad(p[AA], xf, yf, zf);
            float g100 = Grad(p[BA], xf - 1f, yf, zf);
            float g010 = Grad(p[AB], xf, yf - 1f, zf);
            float g110 = Grad(p[BB], xf - 1f, yf - 1f, zf);
            float g001 = Grad(p[AA + 1], xf, yf, zf - 1f);
            float g101 = Grad(p[BA + 1], xf - 1f, yf, zf - 1f);
            float g011 = Grad(p[AB + 1], xf, yf - 1f, zf - 1f);
            float g111 = Grad(p[BB + 1], xf - 1f, yf - 1f, zf - 1f);

            float x00 = g000 + u * (g100 - g000);
            float x10 = g010 + u * (g110 - g010);
            float x01 = g001 + u * (g101 - g001);
            float x11 = g011 + u * (g111 - g011);

            float y0 = x00 + v * (x10 - x00);
            float y1 = x01 + v * (x11 - x01);
            return y0 + w * (y1 - y0);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Grad(int hash, float x, float y, float z)
        {
            int h = hash & 15;
            float u = h < 8 ? x : y;
            float v = h < 4 ? y : (h == 12 || h == 14 ? x : z);
            return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
        }

        private static void BuildIcosphere(
            int subdivisions,
            out float[] vx,
            out float[] vy,
            out float[] vz,
            out int[] ta,
            out int[] tb,
            out int[] tc)
        {
            float phi = (1f + MathF.Sqrt(5f)) * 0.5f;
            var verts = new List<(float X, float Y, float Z)>(10242);

            void AddVert(float x, float y, float z)
            {
                float inv = 1f / MathF.Sqrt((x * x) + (y * y) + (z * z));
                verts.Add((x * inv, y * inv, z * inv));
            }

            AddVert(-1f,  phi, 0f); AddVert( 1f,  phi, 0f); AddVert(-1f, -phi, 0f); AddVert( 1f, -phi, 0f);
            AddVert( 0f, -1f,  phi); AddVert( 0f,  1f,  phi); AddVert( 0f, -1f, -phi); AddVert( 0f,  1f, -phi);
            AddVert( phi, 0f, -1f); AddVert( phi, 0f,  1f); AddVert(-phi, 0f, -1f); AddVert(-phi, 0f,  1f);

            var tris = new List<(int A, int B, int C)>(20480)
            {
                (0, 11, 5), (0, 5, 1), (0, 1, 7), (0, 7, 10), (0, 10, 11),
                (1, 5, 9), (5, 11, 4), (11, 10, 2), (10, 7, 6), (7, 1, 8),
                (3, 9, 4), (3, 4, 2), (3, 2, 6), (3, 6, 8), (3, 8, 9),
                (4, 9, 5), (2, 4, 11), (6, 2, 10), (8, 6, 7), (9, 8, 1)
            };

            var midpointCache = new Dictionary<long, int>(32768);
            int GetMidpoint(int i1, int i2)
            {
                long key = i1 < i2 ? ((long)i1 << 32) | (uint)i2 : ((long)i2 << 32) | (uint)i1;
                if (midpointCache.TryGetValue(key, out int existing)) return existing;

                var v1 = verts[i1];
                var v2 = verts[i2];
                float mx = (v1.X + v2.X) * 0.5f;
                float my = (v1.Y + v2.Y) * 0.5f;
                float mz = (v1.Z + v2.Z) * 0.5f;
                float inv = 1f / MathF.Sqrt((mx * mx) + (my * my) + (mz * mz));
                int idx = verts.Count;
                verts.Add((mx * inv, my * inv, mz * inv));
                midpointCache[key] = idx;
                return idx;
            }

            for (int s = 0; s < subdivisions; s++)
            {
                midpointCache.Clear();
                var next = new List<(int A, int B, int C)>(tris.Count * 4);
                for (int i = 0; i < tris.Count; i++)
                {
                    var (a, b, c) = tris[i];
                    int ab = GetMidpoint(a, b);
                    int bc = GetMidpoint(b, c);
                    int ca = GetMidpoint(c, a);
                    next.Add((a, ab, ca));
                    next.Add((b, bc, ab));
                    next.Add((c, ca, bc));
                    next.Add((ab, bc, ca));
                }
                tris = next;
            }

            vx = new float[verts.Count];
            vy = new float[verts.Count];
            vz = new float[verts.Count];
            for (int i = 0; i < verts.Count; i++)
            {
                vx[i] = verts[i].X;
                vy[i] = verts[i].Y;
                vz[i] = verts[i].Z;
            }

            // Ensure consistent outward winding in screen space (X right, Y down, +Z toward viewer => positive 2D cross product for front faces)
            ta = new int[tris.Count];
            tb = new int[tris.Count];
            tc = new int[tris.Count];
            for (int i = 0; i < tris.Count; i++)
            {
                var (a, b, c) = tris[i];
                float e1x = vx[b] - vx[a], e1y = vy[b] - vy[a], e1z = vz[b] - vz[a];
                float e2x = vx[c] - vx[a], e2y = vy[c] - vy[a], e2z = vz[c] - vz[a];
                // Outward normal in right-handed (X right, Y down, Z toward viewer):
                // When projecting (x, y) directly, front-facing (facing +Z) has e1x*e2y - e1y*e2x > 0 if cross(e1, e2) aligns with +normal
                float cx = (e1y * e2z) - (e1z * e2y);
                float cy = (e1z * e2x) - (e1x * e2z);
                float cz = (e1x * e2y) - (e1y * e2x);
                float dot = (cx * vx[a]) + (cy * vy[a]) + (cz * vz[a]);

                if (dot >= 0f)
                {
                    ta[i] = a; tb[i] = b; tc[i] = c;
                }
                else
                {
                    ta[i] = a; tb[i] = c; tc[i] = b;
                }
            }
        }
    }
}

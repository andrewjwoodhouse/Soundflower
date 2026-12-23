using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Soundflower.UI.DirectX;

namespace Soundflower.UI.Controls
{
    /// <summary>
    /// High-precision studio broadcast dual VU meter renderer (Analog ivory/cream & Modern dark OLED).
    /// Pre-renders the 3D mitered beveled bezel, recessed inner glass shadow, authentic non-linear
    /// 20..0..+3 dB scale, 0..100% modulation dots, polarity marks, and channel labels into a cached
    /// BGRA faceplate (rebuilt only on resize/theme change), then overlays real-time GPU anti-aliased
    /// tapered needles, drop shadows, crimson peak-hold needles, glowing clip LEDs, and crisp live
    /// digital current/max dB readouts with zero per-frame heap allocations.
    /// </summary>
    internal sealed class StudioVuMeterRenderer
    {
        private const float StartAngleDeg = -132f;
        private const float ZeroAngleDeg = -69.5f;
        private const float EndAngleDeg = -48f;

        // Authentic VU scale anchor points: (normalized needle position 0..1, dB value, label, isRed)
        private static readonly (float Pos, float Db, string Label, bool IsRed)[] DbScaleTicks =
        [
            (0.000f, -20f, "20", false),
            (0.137f, -10f, "10", false),
            (0.268f,  -7f,  "7", false),
            (0.381f,  -5f,  "5", false),
            (0.512f,  -3f,  "3", false),
            (0.607f,  -2f,  "2", false),
            (0.679f,  -1f,  "1", false),
            (0.744f,   0f,  "0", false),
            (0.833f,   1f,  "1", true),
            (0.917f,   2f,  "2", true),
            (1.000f,   3f,  "3", true)
        ];

        // Sub-ticks between major dB labels for studio precision
        private static readonly float[] SubTickPositions = [0.325f, 0.448f, 0.560f];

        // Inner modulation percentage scale (0..100% spans from -20 dB to 0 dB)
        private static readonly (float FracOfZero, string Label)[] PercentTicks =
        [
            (0.00f, "0"),
            (0.20f, "20"),
            (0.40f, "40"),
            (0.60f, "60"),
            (0.80f, "80"),
            (1.00f, "100")
        ];

        // Cached static faceplate BGRA buffer & geometry metrics (rebuilt only on size/style change)
        private int _bufW;
        private int _bufH;
        private bool _cachedModern;
        private bool _cachedGlow;
        private LargeVisualizerColorTheme _cachedTheme = (LargeVisualizerColorTheme)(-1);
        private uint[] _staticBg = [];
        private int _staticBgVersion;

        // Cached layout geometry in buffer coordinates
        private RectangleF _leftFace;
        private RectangleF _rightFace;
        private float _pivOffsetY;
        private float _scaleR;
        private float _ledOffsetX;
        private float _ledOffsetY;
        private float _ledR;

        public void ReleaseBuffers()
        {
            _staticBg = [];
            _bufW = 0;
            _bufH = 0;
        }

        public void Render(
            IVisualizerSurface s,
            float w,
            float h,
            float rs,
            float leftPos,
            float rightPos,
            float leftPeakPos,
            float rightPeakPos,
            bool leftClipLit,
            bool rightClipLit,
            bool modernDark,
            LargeVisualizerOptions options)
        {
            if (w < 32f || h < 24f) return;

            int targetW = Math.Clamp((int)MathF.Ceiling(w), 120, 1280);
            int targetH = Math.Clamp((int)MathF.Ceiling(h), 80, 760);
            // Preserve exact viewport aspect ratio in the cached faceplate
            if (w / h > targetW / (float)targetH)
            {
                targetH = Math.Max(80, (int)MathF.Round(targetW / (w / h)));
            }
            else
            {
                targetW = Math.Max(120, (int)MathF.Round(targetH * (w / h)));
            }

            bool dialGlow = options.CustomToggleA;
            if (_bufW != targetW || _bufH != targetH || _cachedModern != modernDark || _cachedGlow != dialGlow || _cachedTheme != options.ColorTheme)
            {
                RebuildStaticFaceplate(targetW, targetH, modernDark, dialGlow, options.ColorTheme);
            }

            // 1. Blit cached photorealistic static studio console & dual VU faces (zero CPU->GPU re-upload after first frame!)
            s.DrawBgraBuffer(_staticBg, _bufW, _bufH, 0, 0, w, h, _staticBgVersion);

            float sx = w / _bufW;
            float sy = h / _bufH;
            bool showPeak = options.PeakHoldEnabled;

            // 2. Render dynamic elements (Clip LEDs, Peak-Hold red needles, tapered black/silver needles + soft shadows)
            DrawDynamicMeter(s, _leftFace, sx, sy, rs, leftPos, leftPeakPos, showPeak, leftClipLit, modernDark);
            DrawDynamicMeter(s, _rightFace, sx, sy, rs, rightPos, rightPeakPos, showPeak, rightClipLit, modernDark);
        }

        private void DrawDynamicMeter(
            IVisualizerSurface s,
            RectangleF faceBuf,
            float sx,
            float sy,
            float rs,
            float needlePos,
            float peakPos,
            bool showPeak,
            bool clipLit,
            bool modernDark)
        {
            float fx = faceBuf.X * sx;
            float fy = faceBuf.Y * sy;
            float fw = faceBuf.Width * sx;
            float fh = faceBuf.Height * sy;
            float scale = (sx + sy) * 0.5f;

            // Glowing Clip LED when lit (soft radial glass bloom over the baked 3D ruby dome)
            if (clipLit)
            {
                float ledX = fx + (_ledOffsetX * sx);
                float ledY = fy + (_ledOffsetY * sy);
                float ledR = _ledR * scale;
                s.FillRadialGlow(ledX, ledY, ledR * 2.6f, ledR * 2.6f, Color.FromArgb(170, 255, 42, 48), Color.FromArgb(0, 255, 20, 25));
                s.FillEllipse(ledX, ledY, ledR * 1.02f, ledR * 1.02f, Color.FromArgb(255, 255, 68, 72));
                s.FillEllipse(ledX - ledR * 0.24f, ledY - ledR * 0.24f, ledR * 0.34f, ledR * 0.32f, Color.FromArgb(225, 255, 215, 215));
            }

            float pivX = fx + (fw * 0.5f);
            float pivY = fy + (_pivOffsetY * sy);
            float radScale = _scaleR * scale;
            float bottomClipY = fy + fh - (0.8f * rs);

            // 1. Optional thin crimson Peak-Hold ghost needle (clipped cleanly at bottom inner glass edge)
            if (showPeak && peakPos > 0.015f)
            {
                float pDeg = StartAngleDeg + ((EndAngleDeg - StartAngleDeg) * Math.Clamp(peakPos, 0f, 1f));
                float pRad = pDeg * (MathF.PI / 180f);
                float cosP = MathF.Cos(pRad);
                float sinP = MathF.Sin(pRad);

                // Intersect ray from pivot with bottom edge of dial window (bottomClipY)
                float baseDist = MathF.Max(0f, (bottomClipY - pivY) / MathF.Min(-0.05f, sinP));
                float tipDist = radScale * 1.135f;

                float px0 = pivX + (cosP * baseDist);
                float py0 = pivY + (sinP * baseDist);
                float px1 = pivX + (cosP * tipDist);
                float py1 = pivY + (sinP * tipDist);

                float peakW = MathF.Max(1.1f * rs, radScale * 0.008f);
                if (modernDark)
                {
                    s.DrawLine(px0, py0, px1, py1, Color.FromArgb(95, 245, 58, 66), peakW * 2.4f, roundCap: true);
                    s.DrawLine(px0, py0, px1, py1, Color.FromArgb(220, 248, 78, 84), peakW, roundCap: true);
                }
                else
                {
                    s.DrawLine(px0 + (1.4f * rs), py0 + (1.4f * rs), px1 + (1.4f * rs), py1 + (1.4f * rs), Color.FromArgb(42, 40, 20, 20), peakW * 1.3f, roundCap: true);
                    s.DrawLine(px0, py0, px1, py1, Color.FromArgb(228, 198, 28, 34), peakW, roundCap: true);
                }
            }

            // 2. Primary Tapered Needle with realistic soft drop shadow (emerges straight from behind the recessed bottom bezel!)
            float nDeg = StartAngleDeg + ((EndAngleDeg - StartAngleDeg) * Math.Clamp(needlePos, 0f, 1f));
            float nRad = nDeg * (MathF.PI / 180f);
            float cosN = MathF.Cos(nRad);
            float sinN = MathF.Sin(nRad);

            float nBaseDist = MathF.Max(0f, (bottomClipY - pivY) / MathF.Min(-0.05f, sinN));
            float nTipDist = radScale * 1.16f;
            float nSpan = nTipDist - nBaseDist;

            float x0 = pivX + (cosN * nBaseDist);
            float y0 = pivY + (sinN * nBaseDist);
            float x1 = pivX + (cosN * nTipDist);
            float y1 = pivY + (sinN * nTipDist);

            float baseW = MathF.Max(2.0f * rs, radScale * 0.0155f);
            float tipW = MathF.Max(1.0f * rs, radScale * 0.0080f);

            if (modernDark)
            {
                // Luminous silver-white studio needle with smooth 4-segment taper & soft cool-cyan glow
                s.DrawLine(x0, y0, x1, y1, Color.FromArgb(62, 76, 212, 218), baseW * 2.1f, roundCap: true);
                for (int seg = 0; seg < 4; seg++)
                {
                    float dA = nBaseDist + (nSpan * (seg * 0.25f));
                    float dB = nBaseDist + (nSpan * ((seg + 1) * 0.25f));
                    float segW = baseW + ((tipW - baseW) * (seg / 3f));
                    s.DrawLine(
                        pivX + (cosN * dA), pivY + (sinN * dA),
                        pivX + (cosN * dB), pivY + (sinN * dB),
                        Color.FromArgb(250, 236, 244, 252), segW, roundCap: true);
                }
            }
            else
            {
                // Soft realistic drop shadow cast onto the ivory dial card behind the tapered matte-black needle
                float shX = MathF.Max(2.2f * rs, radScale * 0.017f);
                float shY = MathF.Max(1.2f * rs, radScale * 0.009f);
                s.DrawLine(x0 + shX, y0 + shY, x1 + shX, y1 + shY, Color.FromArgb(48, 24, 24, 26), baseW * 1.3f, roundCap: true);
                // Smooth 4-segment tapered matte-black broadcast needle
                for (int seg = 0; seg < 4; seg++)
                {
                    float dA = nBaseDist + (nSpan * (seg * 0.25f));
                    float dB = nBaseDist + (nSpan * ((seg + 1) * 0.25f));
                    float segW = baseW + ((tipW - baseW) * (seg / 3f));
                    s.DrawLine(
                        pivX + (cosN * dA), pivY + (sinN * dA),
                        pivX + (cosN * dB), pivY + (sinN * dB),
                        Color.FromArgb(250, 24, 25, 28), segW, roundCap: true);
                }
            }
        }

        private void RebuildStaticFaceplate(int w, int h, bool modernDark, bool dialGlow, LargeVisualizerColorTheme theme)
        {
            _bufW = w;
            _bufH = h;
            _cachedModern = modernDark;
            _cachedGlow = dialGlow;
            _cachedTheme = theme;

            if (_staticBg.Length != w * h)
            {
                _staticBg = new uint[w * h];
            }

            // Generous full-bleed studio layout: crisp L/R headers + maximum-size dual VU meters filling available space
            bool showHeaders = h >= 140;
            float headerSpace = showHeaders ? MathF.Max(22f, h * 0.085f) : MathF.Max(6f, h * 0.04f);
            float footerSpace = MathF.Max(10f, h * 0.055f);
            float padX = MathF.Max(10f, w * 0.032f);
            float gap = MathF.Max(12f, w * 0.036f);

            float availW = MathF.Max(60f, (w - (padX * 2f) - gap) * 0.5f);
            float availH = MathF.Max(48f, h - headerSpace - footerSpace);

            // Allow flexible studio rectangular proportions (1.35:1 to 1.85:1) so meters fill nearly the entire window cleanly
            const float minAspect = 1.35f;
            const float maxAspect = 1.85f;
            float housingW = availW;
            float housingH = availH;
            if (housingW / housingH < minAspect)
            {
                housingH = housingW / minAspect;
            }
            else if (housingW / housingH > maxAspect)
            {
                housingW = housingH * maxAspect;
            }

            float totalW = (housingW * 2f) + gap;
            float startX = (w - totalW) * 0.5f;
            float totalBlockH = headerSpace + housingH + footerSpace;
            float startY = ((h - totalBlockH) * 0.5f) + headerSpace;

            float bezel = MathF.Max(4f, MathF.Min(housingW, housingH) * 0.046f);
            _leftFace = new RectangleF(startX + bezel, startY + bezel, housingW - (bezel * 2f), housingH - (bezel * 2f));
            _rightFace = new RectangleF(startX + housingW + gap + bezel, startY + bezel, housingW - (bezel * 2f), housingH - (bezel * 2f));

            // Pivot hidden cleanly below bottom edge of the dial glass (true hardware galvanometer geometry!)
            _pivOffsetY = _leftFace.Height * 1.18f;
            _scaleR = MathF.Min(_leftFace.Width * 0.495f, _leftFace.Height * 0.84f);
            _ledOffsetX = _leftFace.Width - MathF.Max(11f, _leftFace.Height * 0.092f);
            _ledOffsetY = MathF.Max(11f, _leftFace.Height * 0.092f);
            _ledR = MathF.Max(3.6f, _leftFace.Height * 0.035f);

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                // Dark matte studio console backdrop
                Color consoleBg = modernDark ? Color.FromArgb(255, 10, 11, 14) : Color.FromArgb(255, 20, 21, 24);
                g.Clear(consoleBg);

                // Channel L / R headers above each meter
                if (showHeaders)
                {
                    float headerFontPx = Math.Clamp(housingH * 0.095f, 11f, 26f);
                    using var hdrFont = new Font("Segoe UI Semibold", headerFontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var hdrBrush = new SolidBrush(Color.FromArgb(215, 218, 224));
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far };
                    float lblY = startY - MathF.Max(5f, housingH * 0.040f);
                    g.DrawString("L", hdrFont, hdrBrush, new PointF(startX + (housingW * 0.5f), lblY), sf);
                    g.DrawString("R", hdrFont, hdrBrush, new PointF(startX + housingW + gap + (housingW * 0.5f), lblY), sf);
                }

                // Draw both static meter bezels & dial scales
                DrawStaticSingleMeter(g, new RectangleF(startX, startY, housingW, housingH), _leftFace, bezel, modernDark, dialGlow);
                DrawStaticSingleMeter(g, new RectangleF(startX + housingW + gap, startY, housingW, housingH), _rightFace, bezel, modernDark, dialGlow);
            }

            // Copy finished static studio faceplate into cached uint[] BGRA buffer
            CopyBitmapToUInt32(bmp, _staticBg, w, h);
            _staticBgVersion++;
        }

        private void DrawStaticSingleMeter(Graphics g, RectangleF housing, RectangleF face, float bezel, bool modernDark, bool dialGlow)
        {
            // 1. 45-degree mitered 3D beveled recessed console frame (matches broadcast hardware bezel!)
            PointF oTL = new(housing.Left, housing.Top);
            PointF oTR = new(housing.Right, housing.Top);
            PointF oBR = new(housing.Right, housing.Bottom);
            PointF oBL = new(housing.Left, housing.Bottom);

            PointF iTL = new(face.Left, face.Top);
            PointF iTR = new(face.Right, face.Top);
            PointF iBR = new(face.Right, face.Bottom);
            PointF iBL = new(face.Left, face.Bottom);

            Color topBev = modernDark ? Color.FromArgb(20, 22, 28) : Color.FromArgb(28, 30, 34);
            Color sideBev = modernDark ? Color.FromArgb(30, 34, 42) : Color.FromArgb(46, 48, 54);
            Color botBev = modernDark ? Color.FromArgb(44, 50, 62) : Color.FromArgb(66, 69, 76);

            using (var bTop = new SolidBrush(topBev)) g.FillPolygon(bTop, [oTL, oTR, iTR, iTL]);
            using (var bLeft = new SolidBrush(sideBev)) g.FillPolygon(bLeft, [oTL, iTL, iBL, oBL]);
            using (var bRight = new SolidBrush(sideBev)) g.FillPolygon(bRight, [oTR, oBR, iBR, iTR]);
            using (var bBot = new SolidBrush(botBev)) g.FillPolygon(bBot, [oBL, iBL, iBR, oBR]);

            // 2. Luminous dial face clipped strictly inside the inner glass cutout
            GraphicsState savedState = g.Save();
            g.SetClip(face);

            if (modernDark)
            {
                using var baseBrush = new LinearGradientBrush(face, Color.FromArgb(14, 17, 24), Color.FromArgb(7, 9, 13), LinearGradientMode.Vertical);
                g.FillRectangle(baseBrush, face);
                if (dialGlow)
                {
                    using var gp = new GraphicsPath();
                    gp.AddEllipse(face.X - face.Width * 0.1f, face.Y - face.Height * 0.1f, face.Width * 1.2f, face.Height * 1.2f);
                    using var pgb = new PathGradientBrush(gp)
                    {
                        CenterPoint = new PointF(face.X + face.Width * 0.5f, face.Y + face.Height * 0.45f),
                        CenterColor = Color.FromArgb(46, 62, 186, 198),
                        SurroundColors = [Color.FromArgb(0, 8, 10, 14)]
                    };
                    g.FillRectangle(pgb, face);
                }
            }
            else
            {
                // Classic studio SSL silver-ivory dial card (subtly warmer cream when Backlight Glow is on)
                Color centerCard = dialGlow ? Color.FromArgb(236, 232, 218) : Color.FromArgb(218, 220, 218);
                Color edgeCard = dialGlow ? Color.FromArgb(190, 184, 168) : Color.FromArgb(174, 176, 175);
                using var baseBrush = new SolidBrush(edgeCard);
                g.FillRectangle(baseBrush, face);

                using var gp = new GraphicsPath();
                gp.AddEllipse(face.X - face.Width * 0.18f, face.Y - face.Height * 0.20f, face.Width * 1.36f, face.Height * 1.40f);
                using var pgb = new PathGradientBrush(gp)
                {
                    CenterPoint = new PointF(face.X + face.Width * 0.5f, face.Y + face.Height * 0.52f),
                    CenterColor = centerCard,
                    SurroundColors = [edgeCard]
                };
                g.FillRectangle(pgb, face);
            }

            // 3. Soft realistic recessed glass inner drop shadow around all 4 interior edges
            float topSh = MathF.Max(8f, face.Height * 0.12f);
            float sideSh = MathF.Max(7f, face.Width * 0.065f);
            float botSh = MathF.Max(5f, face.Height * 0.07f);
            int maxShA = modernDark ? 150 : 128;

            using (var shTop = new LinearGradientBrush(new RectangleF(face.X, face.Y, face.Width, topSh), Color.FromArgb(maxShA, 0, 0, 0), Color.FromArgb(0, 0, 0, 0), LinearGradientMode.Vertical) { WrapMode = WrapMode.TileFlipXY })
                g.FillRectangle(shTop, face.X, face.Y, face.Width, topSh);
            using (var shLeft = new LinearGradientBrush(new RectangleF(face.X, face.Y, sideSh, face.Height), Color.FromArgb((int)(maxShA * 0.85f), 0, 0, 0), Color.FromArgb(0, 0, 0, 0), LinearGradientMode.Horizontal) { WrapMode = WrapMode.TileFlipXY })
                g.FillRectangle(shLeft, face.X, face.Y, sideSh, face.Height);
            using (var shRight = new LinearGradientBrush(new RectangleF(face.Right - sideSh, face.Y, sideSh, face.Height), Color.FromArgb(0, 0, 0, 0), Color.FromArgb((int)(maxShA * 0.85f), 0, 0, 0), LinearGradientMode.Horizontal) { WrapMode = WrapMode.TileFlipXY })
                g.FillRectangle(shRight, face.Right - sideSh, face.Y, sideSh, face.Height);
            using (var shBot = new LinearGradientBrush(new RectangleF(face.X, face.Bottom - botSh, face.Width, botSh), Color.FromArgb(0, 0, 0, 0), Color.FromArgb((int)(maxShA * 0.65f), 0, 0, 0), LinearGradientMode.Vertical) { WrapMode = WrapMode.TileFlipXY })
                g.FillRectangle(shBot, face.X, face.Bottom - botSh, face.Width, botSh);

            // 4. Authentic Broadcast VU Scale Geometry (zero brand text, zero "VU" text)
            float pivX = face.X + (face.Width * 0.5f);
            float pivY = face.Y + _pivOffsetY;
            float rArc = _scaleR;

            Color inkCol = modernDark ? Color.FromArgb(215, 198, 224, 232) : Color.FromArgb(238, 30, 32, 36);
            Color arcCol = modernDark ? Color.FromArgb(230, 82, 212, 210) : Color.FromArgb(238, 32, 34, 38);
            Color redCol = modernDark ? Color.FromArgb(245, 226, 48, 56) : Color.FromArgb(242, 178, 30, 36);

            // Thick curved crimson overload wedge band from 0 dB to +3 dB (positioned just below the main arc like SSL!)
            float bandThick = MathF.Max(4.5f, rArc * 0.068f);
            float rRedMid = rArc - (bandThick * 0.48f);
            using (var redBandPen = new Pen(redCol, bandThick) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
            {
                g.DrawArc(redBandPen, pivX - rRedMid, pivY - rRedMid, rRedMid * 2f, rRedMid * 2f, ZeroAngleDeg, EndAngleDeg - ZeroAngleDeg);
            }

            // Crisp thin main scale arc from -20 dB to 0 dB
            float arcW = MathF.Max(1.1f, rArc * 0.0085f);
            using (var arcPen = new Pen(arcCol, arcW))
            {
                g.DrawArc(arcPen, pivX - rArc, pivY - rArc, rArc * 2f, rArc * 2f, StartAngleDeg, ZeroAngleDeg - StartAngleDeg);
            }

            // Major dB ticks + crisp authentic numerals (20, 10, 7, 5, 3, 2, 1, 0, 1, 2, 3)
            float dbFontPx = Math.Clamp(face.Height * 0.088f, 7.5f, 22f);
            float pctFontPx = Math.Clamp(face.Height * 0.062f, 6.0f, 15f);
            using var dbFont = new Font("Segoe UI", dbFontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            using var pctFont = new Font("Segoe UI", pctFontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            using var inkBrush = new SolidBrush(inkCol);
            using var redBrush = new SolidBrush(redCol);
            using var tickPenInk = new Pen(inkCol, MathF.Max(1.1f, rArc * 0.009f));
            using var tickPenRed = new Pen(redCol, MathF.Max(1.1f, rArc * 0.009f));
            using var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            float majorTickOut = rArc * 0.135f;
            float subTickOut = rArc * 0.078f;
            float labelRadius = rArc * 1.245f;

            foreach (var tick in DbScaleTicks)
            {
                float deg = StartAngleDeg + ((EndAngleDeg - StartAngleDeg) * tick.Pos);
                float rad = deg * (MathF.PI / 180f);
                float cos = MathF.Cos(rad);
                float sin = MathF.Sin(rad);

                float rStart = tick.IsRed ? (rArc - bandThick * 0.2f) : rArc;
                float rEnd = rArc + majorTickOut;
                g.DrawLine(tick.IsRed ? tickPenRed : tickPenInk,
                    pivX + (cos * rStart), pivY + (sin * rStart),
                    pivX + (cos * rEnd), pivY + (sin * rEnd));

                // Draw upright crisp numeral positioned cleanly beyond the radial tick
                float lx = pivX + (cos * labelRadius);
                float ly = pivY + (sin * labelRadius);
                g.DrawString(tick.Label, dbFont, tick.IsRed ? redBrush : inkBrush, new PointF(lx, ly), sfCenter);
            }

            // Intermediate precision half-ticks (between 7-5, 5-3, 3-2)
            foreach (float subPos in SubTickPositions)
            {
                float deg = StartAngleDeg + ((EndAngleDeg - StartAngleDeg) * subPos);
                float rad = deg * (MathF.PI / 180f);
                g.DrawLine(tickPenInk,
                    pivX + (MathF.Cos(rad) * rArc), pivY + (MathF.Sin(rad) * rArc),
                    pivX + (MathF.Cos(rad) * (rArc + subTickOut)), pivY + (MathF.Sin(rad) * (rArc + subTickOut)));
            }

            // Inner Percentage scale (0, 20, 40, 60, 80, 100) + precision intermediate modulation dots (10, 30, 50, 70, 90)
            float pctTickIn = rArc * 0.036f;
            float pctLabelR = rArc * 0.875f;
            float dotR = MathF.Max(1.0f, rArc * 0.008f);
            for (int step = 0; step <= 10; step++)
            {
                float frac = step / 10f;
                float deg = StartAngleDeg + ((ZeroAngleDeg - StartAngleDeg) * frac);
                float rad = deg * (MathF.PI / 180f);
                float cos = MathF.Cos(rad);
                float sin = MathF.Sin(rad);

                if (step % 2 == 0)
                {
                    // Short downward percentage tick + small numeral
                    g.DrawLine(tickPenInk,
                        pivX + (cos * rArc), pivY + (sin * rArc),
                        pivX + (cos * (rArc - pctTickIn)), pivY + (sin * (rArc - pctTickIn)));

                    string lbl = PercentTicks[step / 2].Label;
                    g.DrawString(lbl, pctFont, inkBrush, new PointF(pivX + (cos * pctLabelR), pivY + (sin * pctLabelR)), sfCenter);
                }
                else
                {
                    // Precision dot midway between percentage ticks (exact SSL look)
                    float dr = rArc * 0.945f;
                    g.FillEllipse(inkBrush, (pivX + cos * dr) - dotR, (pivY + sin * dr) - dotR, dotR * 2f, dotR * 2f);
                }
            }

            // Bold minus (−) on left and crimson plus (+) on right below the arc endpoints
            float polY = face.Y + (face.Height * 0.72f);
            float polBar = MathF.Max(6f, face.Width * 0.055f);
            float polStroke = MathF.Max(1.8f, face.Height * 0.015f);
            float minusX = face.X + (face.Width * 0.115f);
            float plusX = face.Right - (face.Width * 0.115f);

            using (var minusPen = new Pen(inkCol, polStroke))
            {
                g.DrawLine(minusPen, minusX - polBar * 0.5f, polY, minusX + polBar * 0.5f, polY);
            }
            using (var plusPen = new Pen(redCol, polStroke))
            {
                g.DrawLine(plusPen, plusX - polBar * 0.5f, polY, plusX + polBar * 0.5f, polY);
                g.DrawLine(plusPen, plusX, polY - polBar * 0.5f, plusX, polY + polBar * 0.5f);
            }

            // 5. Realistic unlit 3D glossy dark-ruby Peak Clip LED dome in upper-right corner
            float lxLed = face.X + _ledOffsetX;
            float lyLed = face.Y + _ledOffsetY;
            float lr = _ledR;
            using (var rimBrush = new SolidBrush(Color.FromArgb(220, 16, 16, 20)))
                g.FillEllipse(rimBrush, lxLed - lr * 1.18f, lyLed - lr * 1.18f, lr * 2.36f, lr * 2.36f);
            using (var domeBrush = new SolidBrush(Color.FromArgb(255, 52, 14, 18)))
                g.FillEllipse(domeBrush, lxLed - lr, lyLed - lr, lr * 2f, lr * 2f);
            using (var specBrush = new SolidBrush(Color.FromArgb(145, 165, 76, 84)))
                g.FillEllipse(specBrush, lxLed - lr * 0.45f, lyLed - lr * 0.50f, lr * 0.58f, lr * 0.52f);

            g.Restore(savedState);

            // Crisp hairline inner & outer bezel edges
            using var innerBorderPen = new Pen(Color.FromArgb(190, 12, 13, 16), 1.0f);
            g.DrawRectangle(innerBorderPen, face.X, face.Y, face.Width, face.Height);
            using var outerBorderPen = new Pen(Color.FromArgb(140, 8, 9, 12), 1.0f);
            g.DrawRectangle(outerBorderPen, housing.X, housing.Y, housing.Width, housing.Height);
        }

        private static unsafe void CopyBitmapToUInt32(Bitmap bmp, uint[] dst, int w, int h)
        {
            var lockRect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(lockRect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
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


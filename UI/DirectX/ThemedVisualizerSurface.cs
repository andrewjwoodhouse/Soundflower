namespace Soundflower.UI.DirectX
{
    /// <summary>
    /// Zero-allocation IVisualizerSurface decorator that applies user-selected Color Themes
    /// and High Glow Intensity cleanly across all artistic Large Visualizations without altering UI overlays.
    /// </summary>
    internal sealed class ThemedVisualizerSurface : IVisualizerSurface
    {
        private IVisualizerSurface _inner = null!;
        private LargeVisualizerColorTheme _theme;
        private bool _highGlow;

        public void Configure(IVisualizerSurface inner, LargeVisualizerColorTheme theme, bool highGlow)
        {
            _inner = inner;
            _theme = theme;
            _highGlow = highGlow;
        }

        public void Clear(byte r, byte g, byte b, byte a = 255)
        {
            if (_theme == LargeVisualizerColorTheme.StyleNative)
            {
                _inner.Clear(r, g, b, a);
                return;
            }

            Color c = MapColor(Color.FromArgb(a, r, g, b), boostGlow: false);
            _inner.Clear(c.R, c.G, c.B, c.A);
        }

        public void SetAntialias(bool enabled) => _inner.SetAntialias(enabled);

        public void FillRect(float x, float y, float w, float h, Color color)
            => _inner.FillRect(x, y, w, h, MapColor(color, boostGlow: true));

        public void FillRoundedRect(float x, float y, float w, float h, float radius, Color color)
            => _inner.FillRoundedRect(x, y, w, h, radius, MapColor(color, boostGlow: true));

        public void DrawRoundedRect(float x, float y, float w, float h, float radius, Color color, float strokeWidth)
            => _inner.DrawRoundedRect(x, y, w, h, radius, MapColor(color, boostGlow: true), strokeWidth);

        public void FillLinearGradientRect(float x, float y, float w, float h, Color topOrLeft, Color bottomOrRight, bool horizontal = false)
            => _inner.FillLinearGradientRect(x, y, w, h, MapColor(topOrLeft, boostGlow: false), MapColor(bottomOrRight, boostGlow: false), horizontal);

        public void FillRadialGlow(float cx, float cy, float rx, float ry, Color centerColor, Color edgeColor)
        {
            float scale = _highGlow ? 1.24f : 1f;
            _inner.FillRadialGlow(cx, cy, rx * scale, ry * scale, MapColor(centerColor, boostGlow: true), MapColor(edgeColor, boostGlow: false));
        }

        public void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth, bool roundCap = false)
        {
            float sw = (_highGlow && color.A < 140) ? strokeWidth * 1.25f : strokeWidth;
            _inner.DrawLine(x0, y0, x1, y1, MapColor(color, boostGlow: true), sw, roundCap);
        }

        public void DrawPolyline(PointF[] points, int count, Color color, float strokeWidth, bool closed = false, bool roundCap = false)
        {
            float sw = (_highGlow && color.A < 140) ? strokeWidth * 1.25f : strokeWidth;
            _inner.DrawPolyline(points, count, MapColor(color, boostGlow: true), sw, closed, roundCap);
        }

        public void DrawEllipse(float cx, float cy, float rx, float ry, Color color, float strokeWidth)
        {
            float sw = (_highGlow && color.A < 140) ? strokeWidth * 1.25f : strokeWidth;
            _inner.DrawEllipse(cx, cy, rx, ry, MapColor(color, boostGlow: true), sw);
        }

        public void FillEllipse(float cx, float cy, float rx, float ry, Color color)
            => _inner.FillEllipse(cx, cy, rx, ry, MapColor(color, boostGlow: true));

        public void DrawCenteredOverlayText(string text, float centerX, float centerY, float maxW, float maxH, Color textColor, Color bgColor, Color borderColor, float dpiScale)
            => _inner.DrawCenteredOverlayText(text, centerX, centerY, maxW, maxH, textColor, bgColor, borderColor, dpiScale);

        public void DrawCaptionText(string text, float x, float bottomY, Color textColor, Color bgColor, float dpiScale)
            => _inner.DrawCaptionText(text, x, bottomY, textColor, bgColor, dpiScale);

        public void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH, int bufferVersion = -1)
            => _inner.DrawBgraBuffer(bgraPixels, bufWidth, bufHeight, dstX, dstY, dstW, dstH, bufferVersion);

        private Color MapColor(Color c, bool boostGlow)
        {
            int a = c.A;
            if (boostGlow && _highGlow && a > 10 && a < 215)
            {
                a = Math.Min(255, (int)(a * 1.38f));
            }

            if (_theme == LargeVisualizerColorTheme.StyleNative)
            {
                return a == c.A ? c : Color.FromArgb(a, c.R, c.G, c.B);
            }

            float rf = c.R / 255f;
            float gf = c.G / 255f;
            float bf = c.B / 255f;
            float luma = (0.299f * rf) + (0.587f * gf) + (0.114f * bf);
            float maxC = MathF.Max(rf, MathF.Max(gf, bf));
            float minC = MathF.Min(rf, MathF.Min(gf, bf));
            float sat = maxC > 0.001f ? (maxC - minC) / maxC : 0f;

            // Preserve internal color variation across bands/layers via smooth warm-cool balance
            float mix = Math.Clamp(0.5f + ((rf - bf) * 0.62f) + ((gf - 0.5f) * 0.25f), 0f, 1f);

            // Pick curated primary & secondary theme endpoints
            float p1r, p1g, p1b, p2r, p2g, p2b;
            switch (_theme)
            {
                case LargeVisualizerColorTheme.NeonCyber:
                    p1r = 28f;  p1g = 232f; p1b = 255f; // Electric Cyan
                    p2r = 255f; p2g = 48f;  p2b = 188f; // Hot Magenta
                    break;
                case LargeVisualizerColorTheme.SunsetEmber:
                    p1r = 236f; p1g = 46f;  p1b = 72f;  // Molten Crimson
                    p2r = 255f; p2g = 188f; p2b = 46f;  // Golden Amber
                    break;
                case LargeVisualizerColorTheme.ArcticIce:
                    p1r = 52f;  p1g = 148f; p1b = 252f; // Glacier Blue
                    p2r = 148f; p2g = 244f; p2b = 255f; // Frost Cyan
                    break;
                case LargeVisualizerColorTheme.EmeraldMatrix:
                    p1r = 22f;  p1g = 196f; p1b = 104f; // Deep Emerald
                    p2r = 104f; p2g = 255f; p2b = 158f; // Phosphor Mint
                    break;
                default: // MonochromeStudio
                    p1r = 165f; p1g = 176f; p1b = 194f; // Brushed Silver
                    p2r = 236f; p2g = 242f; p2b = 252f; // Studio White
                    break;
            }

            float tr = p1r + ((p2r - p1r) * mix);
            float tg = p1g + ((p2g - p1g) * mix);
            float tb = p1b + ((p2b - p1b) * mix);

            // Scale by perceived luminance while lifting bright near-white highlights cleanly (fast Pow(x, 0.92) approx)
            float clampedLuma = Math.Clamp(luma * 1.18f, 0f, 1f);
            float brightness = (clampedLuma * 0.84f) + (MathF.Sqrt(clampedLuma) * 0.16f);
            float highlight = MathF.Max(0f, (luma - 0.72f) / 0.28f) * (1f - (sat * 0.45f));

            int outR = Math.Clamp((int)((tr * brightness) + ((255f - tr * brightness) * highlight * 0.72f)), 0, 255);
            int outG = Math.Clamp((int)((tg * brightness) + ((255f - tg * brightness) * highlight * 0.72f)), 0, 255);
            int outB = Math.Clamp((int)((tb * brightness) + ((255f - tb * brightness) * highlight * 0.72f)), 0, 255);
            return Color.FromArgb(a, outR, outG, outB);
        }
    }
}


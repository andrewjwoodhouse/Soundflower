using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Soundflower.UI
{
    internal static class Theme
    {
        // Refined dark studio palette (subtle & unobtrusive for always-on desktop use)
        public static readonly Color WindowBg = Color.FromArgb(21, 23, 28);
        public static readonly Color HeaderBg = Color.FromArgb(25, 28, 35);
        public static readonly Color RecessedBg = Color.FromArgb(13, 15, 19);
        public static readonly Color SurfaceBg = Color.FromArgb(29, 32, 40);
        public static readonly Color SurfaceHoverBg = Color.FromArgb(39, 44, 56);
        public static readonly Color SurfacePressedBg = Color.FromArgb(48, 54, 68);
        public static readonly Color BorderSubtle = Color.FromArgb(42, 47, 59);
        public static readonly Color Divider = Color.FromArgb(36, 41, 52);

        public static readonly Color TextPrimary = Color.FromArgb(230, 235, 244);
        public static readonly Color TextSecondary = Color.FromArgb(138, 148, 166);
        public static readonly Color TextMuted = Color.FromArgb(92, 102, 118);

        public static readonly Color AccentTeal = Color.FromArgb(72, 186, 180);
        public static readonly Color AccentBlue = Color.FromArgb(88, 166, 230);
        public static readonly Color AccentMutedTrack = Color.FromArgb(74, 82, 96);

        public static readonly Color MuteBg = Color.FromArgb(62, 28, 32);
        public static readonly Color MuteHoverBg = Color.FromArgb(82, 34, 39);
        public static readonly Color MuteBorder = Color.FromArgb(168, 68, 72);
        public static readonly Color MuteAccent = Color.FromArgb(228, 96, 98);

        // Graphic Equalizer LED tiers
        public static readonly Color EqUnlit = Color.FromArgb(23, 27, 35);
        public static readonly Color EqLow = Color.FromArgb(52, 180, 168);
        public static readonly Color EqMid = Color.FromArgb(86, 168, 232);
        public static readonly Color EqHigh = Color.FromArgb(228, 164, 74);
        public static readonly Color EqPeakCap = Color.FromArgb(220, 232, 248);

        // Classic Mixing Desk Console LED tiers
        public static readonly Color DeskUnlit = Color.FromArgb(22, 26, 33);
        public static readonly Color DeskGreen = Color.FromArgb(56, 186, 108);
        public static readonly Color DeskAmber = Color.FromArgb(228, 182, 56);
        public static readonly Color DeskRed = Color.FromArgb(224, 76, 76);

        // DWM native interop for Windows 11 rounded corners & subtle border
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static void ApplyModernWindowChrome(IntPtr hwnd)
        {
            try
            {
                int darkMode = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                int cornerPref = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

                // COLORREF is 0x00BBGGRR
                int borderColor = BorderSubtle.R | (BorderSubtle.G << 8) | (BorderSubtle.B << 16);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
            }
            catch
            {
                // Safely ignore on older Windows versions
            }
        }

        public static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
            if (d <= 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }

            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawSpeakerIcon(Graphics g, RectangleF rect, Color color, float volume, bool muted)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float s = Math.Min(rect.Width, rect.Height);

            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, Math.Max(1.5f, s * 0.085f))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };

            // Speaker body + cone positioned slightly left of center to balance sound waves
            float x0 = cx - s * 0.36f;
            float coneBackX = cx - s * 0.16f;
            float coneFrontX = cx + s * 0.04f;
            float bodyHalfH = s * 0.15f;
            float coneHalfH = s * 0.32f;

            PointF[] cone =
            [
                new PointF(x0, cy - bodyHalfH),
                new PointF(coneBackX, cy - bodyHalfH),
                new PointF(coneFrontX, cy - coneHalfH),
                new PointF(coneFrontX, cy + coneHalfH),
                new PointF(coneBackX, cy + bodyHalfH),
                new PointF(x0, cy + bodyHalfH)
            ];
            g.FillPolygon(brush, cone);

            if (muted)
            {
                // Subtle diagonal X next to cone
                using var mutePen = new Pen(MuteAccent, Math.Max(1.6f, s * 0.09f))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                float mx0 = cx + s * 0.16f;
                float mx1 = cx + s * 0.38f;
                float my0 = cy - s * 0.12f;
                float my1 = cy + s * 0.12f;
                g.DrawLine(mutePen, mx0, my0, mx1, my1);
                g.DrawLine(mutePen, mx1, my0, mx0, my1);
            }
            else
            {
                // Dynamic sound wave arcs reflecting current volume level
                if (volume > 0.01f)
                {
                    float r1 = s * 0.16f;
                    g.DrawArc(pen, coneFrontX - r1 * 0.35f, cy - r1, r1 * 2f, r1 * 2f, -48, 96);
                }

                if (volume > 0.45f)
                {
                    float r2 = s * 0.30f;
                    g.DrawArc(pen, coneFrontX - r2 * 0.42f, cy - r2, r2 * 2f, r2 * 2f, -48, 96);
                }
            }
        }

        public static void DrawMicrophoneIcon(Graphics g, RectangleF rect, Color color, bool muted)
        {
            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float s = Math.Min(rect.Width, rect.Height);
            float stroke = Math.Max(1.5f, s * 0.085f);

            using var brush = new SolidBrush(color);
            using var pen = new Pen(color, stroke)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            // Condenser capsule
            float capW = s * 0.28f;
            float capH = s * 0.46f;
            var capRect = new RectangleF(cx - capW * 0.5f, cy - s * 0.38f, capW, capH);
            using (var capPath = CreateRoundedRect(capRect, capW * 0.5f))
            {
                g.FillPath(brush, capPath);
            }

            // Cradle U-arc
            float arcW = s * 0.50f;
            float arcH = s * 0.44f;
            var arcRect = new RectangleF(cx - arcW * 0.5f, cy - s * 0.22f, arcW, arcH);
            g.DrawArc(pen, arcRect, 12, 156);

            // Stem + base
            float stemTop = arcRect.Bottom;
            float stemBottom = cy + s * 0.38f;
            g.DrawLine(pen, cx, stemTop, cx, stemBottom);
            g.DrawLine(pen, cx - s * 0.17f, stemBottom, cx + s * 0.17f, stemBottom);

            if (muted)
            {
                using var bgSlashPen = new Pen(SurfaceBg, stroke * 2.0f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                using var slashPen = new Pen(MuteAccent, stroke * 1.05f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };

                float d = s * 0.34f;
                g.DrawLine(bgSlashPen, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(slashPen, cx - d, cy - d, cx + d, cy + d);
            }
        }

        private static Bitmap? _cachedBrandIconPng;

        public static Bitmap? GetBrandIconPng()
        {
            if (_cachedBrandIconPng != null) return _cachedBrandIconPng;
            try
            {
                using Stream? stream = typeof(Theme).Assembly.GetManifestResourceStream("Soundflower.Assets.SoundflowerIcon.png");
                if (stream != null)
                {
                    using var temp = new Bitmap(stream);
                    _cachedBrandIconPng = new Bitmap(temp);
                }
            }
            catch
            {
                // Fallback to procedural icon if resource unavailable
            }
            return _cachedBrandIconPng;
        }

        public static Icon CreateAppIcon()
        {
            try
            {
                using Stream? stream = typeof(Theme).Assembly.GetManifestResourceStream("Soundflower.Assets.Soundflower.ico");
                if (stream != null)
                {
                    return new Icon(stream);
                }
            }
            catch
            {
                // Fallback to tray icon if resource load fails
            }
            return CreateTrayIcon(outputMuted: false);
        }

        public static Icon CreateTrayIcon(bool outputMuted)
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                Bitmap? brand = GetBrandIconPng();
                if (brand != null)
                {
                    g.DrawImage(brand, 0, 0, 32, 32);

                    if (outputMuted)
                    {
                        // Crisp red mute indicator badge in the lower-right corner
                        using var ringBrush = new SolidBrush(Color.FromArgb(245, 16, 18, 24));
                        using var badgeBrush = new SolidBrush(MuteAccent);
                        using var xPen = new Pen(Color.White, 1.9f)
                        {
                            StartCap = LineCap.Round,
                            EndCap = LineCap.Round
                        };
                        g.FillEllipse(ringBrush, 16.5f, 16.5f, 15.0f, 15.0f);
                        g.FillEllipse(badgeBrush, 18.0f, 18.0f, 12.0f, 12.0f);
                        g.DrawLine(xPen, 21.4f, 21.4f, 26.6f, 26.6f);
                        g.DrawLine(xPen, 26.6f, 21.4f, 21.4f, 26.6f);
                    }
                }
                else
                {
                    using var bgBrush = new SolidBrush(Color.FromArgb(26, 30, 38));
                    using var borderPen = new Pen(outputMuted ? MuteAccent : AccentTeal, 1.8f);
                    g.FillEllipse(bgBrush, 1.5f, 1.5f, 29f, 29f);
                    g.DrawEllipse(borderPen, 1.5f, 1.5f, 29f, 29f);

                    DrawSpeakerIcon(
                        g,
                        new RectangleF(6f, 6f, 20f, 20f),
                        outputMuted ? TextSecondary : TextPrimary,
                        volume: 0.75f,
                        muted: outputMuted);
                }
            }

            IntPtr hIcon = bmp.GetHicon();
            try
            {
                using var tempIcon = Icon.FromHandle(hIcon);
                return (Icon)tempIcon.Clone();
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }
    }
}


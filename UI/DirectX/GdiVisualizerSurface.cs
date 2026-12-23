using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Soundflower.UI.DirectX
{
    /// <summary>
    /// Lightweight GDI+ implementation of IVisualizerSurface used only for offscreen Print/Bitmap capture
    /// or as an automatic fallback if DirectX cannot initialize on a system.
    /// </summary>
    internal sealed class GdiVisualizerSurface : IVisualizerSurface
    {
        private readonly Graphics _g;
        private readonly Font _overlayFont;
        private readonly Font _captionFont;

        public GdiVisualizerSurface(Graphics graphics, Font overlayFont, Font captionFont)
        {
            _g = graphics;
            _overlayFont = overlayFont;
            _captionFont = captionFont;
            _g.SmoothingMode = SmoothingMode.AntiAlias;
            _g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        }

        public void Clear(byte r, byte g, byte b, byte a = 255)
        {
            _g.Clear(Color.FromArgb(a, r, g, b));
        }

        public void SetAntialias(bool enabled)
        {
            _g.SmoothingMode = enabled ? SmoothingMode.AntiAlias : SmoothingMode.None;
        }

        public void FillRect(float x, float y, float w, float h, Color color)
        {
            using var brush = new SolidBrush(color);
            _g.FillRectangle(brush, x, y, w, h);
        }

        public void FillRoundedRect(float x, float y, float w, float h, float radius, Color color)
        {
            using var path = Theme.CreateRoundedRect(new RectangleF(x, y, w, h), radius);
            using var brush = new SolidBrush(color);
            _g.FillPath(brush, path);
        }

        public void DrawRoundedRect(float x, float y, float w, float h, float radius, Color color, float strokeWidth)
        {
            using var path = Theme.CreateRoundedRect(new RectangleF(x, y, w, h), radius);
            using var pen = new Pen(color, strokeWidth);
            _g.DrawPath(pen, path);
        }

        public void FillLinearGradientRect(float x, float y, float w, float h, Color topOrLeft, Color bottomOrRight, bool horizontal = false)
        {
            if (w <= 0.5f || h <= 0.5f) return;
            using var grad = new LinearGradientBrush(
                new PointF(x, y),
                horizontal ? new PointF(x + w, y) : new PointF(x, y + h),
                topOrLeft,
                bottomOrRight);
            _g.FillRectangle(grad, x, y, w, h);
        }

        public void FillRadialGlow(float cx, float cy, float rx, float ry, Color centerColor, Color edgeColor)
        {
            if (rx <= 0.5f || ry <= 0.5f) return;
            using var path = new GraphicsPath();
            path.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
            using var pgb = new PathGradientBrush(path)
            {
                CenterColor = centerColor,
                SurroundColors = [edgeColor]
            };
            _g.FillPath(pgb, path);
        }

        public void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth, bool roundCap = false)
        {
            using var pen = new Pen(color, strokeWidth);
            if (roundCap)
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
            }
            _g.DrawLine(pen, x0, y0, x1, y1);
        }

        public void DrawPolyline(PointF[] points, int count, Color color, float strokeWidth, bool closed = false, bool roundCap = false)
        {
            if (count < 2) return;
            using var pen = new Pen(color, strokeWidth);
            if (roundCap)
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
            }

            if (count == points.Length)
            {
                if (closed)
                    _g.DrawPolygon(pen, points);
                else
                    _g.DrawLines(pen, points);
            }
            else
            {
                for (int i = 0; i < count - 1; i++)
                    _g.DrawLine(pen, points[i], points[i + 1]);
                if (closed)
                    _g.DrawLine(pen, points[count - 1], points[0]);
            }
        }

        public void DrawEllipse(float cx, float cy, float rx, float ry, Color color, float strokeWidth)
        {
            using var pen = new Pen(color, strokeWidth);
            _g.DrawEllipse(pen, cx - rx, cy - ry, rx * 2f, ry * 2f);
        }

        public void FillEllipse(float cx, float cy, float rx, float ry, Color color)
        {
            using var brush = new SolidBrush(color);
            _g.FillEllipse(brush, cx - rx, cy - ry, rx * 2f, ry * 2f);
        }

        public void DrawCenteredOverlayText(string text, float centerX, float centerY, float maxW, float maxH, Color textColor, Color bgColor, Color borderColor, float dpiScale)
        {
            SizeF sz = _g.MeasureString(text, _overlayFont);
            float pillW = Math.Min(maxW - 16f, sz.Width + 18f * dpiScale);
            float pillH = Math.Max(22f * dpiScale, sz.Height + 6f * dpiScale);
            var rect = new RectangleF(centerX - pillW * 0.5f, centerY - pillH * 0.5f, pillW, pillH);

            FillRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, pillH * 0.45f, bgColor);
            DrawRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, pillH * 0.45f, borderColor, 1.1f);

            using var textBrush = new SolidBrush(textColor);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            _g.DrawString(text, _overlayFont, textBrush, rect, sf);
        }

        public void DrawCaptionText(string text, float x, float bottomY, Color textColor, Color bgColor, float dpiScale)
        {
            SizeF sz = _g.MeasureString(text, _captionFont);
            var rect = new RectangleF(x, bottomY - sz.Height - 4f, sz.Width + 10f, sz.Height + 4f);
            FillRoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 5f * dpiScale, bgColor);

            using var textBrush = new SolidBrush(textColor);
            _g.DrawString(text, _captionFont, textBrush, rect.X + 5f, rect.Y + 2f);
        }

        public void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH, int bufferVersion = -1)
        {
            if (bufWidth <= 0 || bufHeight <= 0 || bgraPixels.Length < bufWidth * bufHeight) return;

            GCHandle handle = GCHandle.Alloc(bgraPixels, GCHandleType.Pinned);
            try
            {
                using var bmp = new Bitmap(bufWidth, bufHeight, bufWidth * 4, PixelFormat.Format32bppRgb, handle.AddrOfPinnedObject());
                var prevMode = _g.InterpolationMode;
                _g.InterpolationMode = InterpolationMode.Bilinear;
                _g.DrawImage(bmp, dstX, dstY, dstW, dstH);
                _g.InterpolationMode = prevMode;
            }
            finally
            {
                handle.Free();
            }
        }
    }
}


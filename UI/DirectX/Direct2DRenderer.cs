using System.Runtime.InteropServices;

namespace Soundflower.UI.DirectX
{
    internal interface IVisualizerSurface
    {
        void Clear(byte r, byte g, byte b, byte a = 255);
        void SetAntialias(bool enabled);
        void FillRect(float x, float y, float w, float h, Color color);
        void FillRoundedRect(float x, float y, float w, float h, float radius, Color color);
        void DrawRoundedRect(float x, float y, float w, float h, float radius, Color color, float strokeWidth);
        void FillLinearGradientRect(float x, float y, float w, float h, Color topOrLeft, Color bottomOrRight, bool horizontal = false);
        void FillRadialGlow(float cx, float cy, float rx, float ry, Color centerColor, Color edgeColor);
        void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth, bool roundCap = false);
        void DrawPolyline(PointF[] points, int count, Color color, float strokeWidth, bool closed = false, bool roundCap = false);
        void DrawEllipse(float cx, float cy, float rx, float ry, Color color, float strokeWidth);
        void FillEllipse(float cx, float cy, float rx, float ry, Color color);
        void DrawCenteredOverlayText(string text, float centerX, float centerY, float maxW, float maxH, Color textColor, Color bgColor, Color borderColor, float dpiScale);
        void DrawCaptionText(string text, float x, float bottomY, Color textColor, Color bgColor, float dpiScale);
        void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH);
    }

    internal enum DirectXBackendMode
    {
        None,
        DirectXHardwareGpu,
        DirectXSoftwareWarp
    }

    /// <summary>
    /// Native DirectX (Direct2D 1.0 + DirectWrite) hardware/WARP renderer using direct COM vtable
    /// function pointers for zero-allocation, ultra-low-latency 60+ FPS visualization rendering.
    /// </summary>
    internal sealed unsafe class Direct2DRenderer : IVisualizerSurface, IDisposable
    {
        private const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);
        private const uint D2D1_FACTORY_TYPE_SINGLE_THREADED = 0;
        private const uint D2D1_RENDER_TARGET_TYPE_DEFAULT = 0;
        private const uint D2D1_RENDER_TARGET_TYPE_SOFTWARE = 1;
        private const uint D2D1_RENDER_TARGET_TYPE_HARDWARE = 2;
        private const uint D2D1_PRESENT_OPTIONS_IMMEDIATELY = 2;
        private const uint D2D1_WINDOW_STATE_OCCLUDED = 1;
        private const uint D2D1_ANTIALIAS_MODE_PER_PRIMITIVE = 0;
        private const uint D2D1_ANTIALIAS_MODE_ALIASED = 1;
        private const uint D2D1_CAP_STYLE_ROUND = 2;
        private const uint D2D1_LINE_JOIN_ROUND = 2;
        private const uint D2D1_GAMMA_2_2 = 0;
        private const uint D2D1_EXTEND_MODE_CLAMP = 0;
        private const uint DXGI_FORMAT_B8G8R8A8_UNORM = 87;
        private const uint D2D1_ALPHA_MODE_IGNORE = 3;
        private const uint D2D1_BITMAP_INTERPOLATION_MODE_LINEAR = 1;
        private const uint DWRITE_FACTORY_TYPE_SHARED = 0;
        private const uint DWRITE_FONT_WEIGHT_NORMAL = 400;
        private const uint DWRITE_FONT_WEIGHT_SEMIBOLD = 600;
        private const uint DWRITE_TEXT_ALIGNMENT_LEADING = 0;
        private const uint DWRITE_TEXT_ALIGNMENT_CENTER = 2;
        private const uint DWRITE_PARAGRAPH_ALIGNMENT_CENTER = 2;

        private static readonly Guid IID_ID2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");
        private static readonly Guid IID_IDWriteFactory = new("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");

        [DllImport("d2d1.dll")]
        private static extern int D2D1CreateFactory(
            uint factoryType,
            ref Guid riid,
            IntPtr pFactoryOptions,
            out IntPtr ppIFactory);

        [DllImport("dwrite.dll")]
        private static extern int DWriteCreateFactory(
            uint factoryType,
            ref Guid iid,
            out IntPtr factory);

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1ColorF
        {
            public float R, G, B, A;
            public D2D1ColorF(float r, float g, float b, float a) { R = r; G = g; B = b; A = a; }
            public static D2D1ColorF FromColor(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1Point2F { public float X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1RectF { public float Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1RoundedRect { public D2D1RectF Rect; public float RadiusX, RadiusY; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1Ellipse { public D2D1Point2F Point; public float RadiusX, RadiusY; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1SizeU { public uint Width, Height; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1PixelFormat { public uint Format; public uint AlphaMode; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1BitmapProperties
        {
            public D2D1PixelFormat PixelFormat;
            public float DpiX;
            public float DpiY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1RenderTargetProperties
        {
            public uint Type;
            public D2D1PixelFormat PixelFormat;
            public float DpiX;
            public float DpiY;
            public uint Usage;
            public uint MinLevel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1HwndRenderTargetProperties
        {
            public IntPtr Hwnd;
            public D2D1SizeU PixelSize;
            public uint PresentOptions;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1StrokeStyleProperties
        {
            public uint StartCap;
            public uint EndCap;
            public uint DashCap;
            public uint LineJoin;
            public float MiterLimit;
            public uint DashStyle;
            public float DashOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1GradientStop { public float Position; public D2D1ColorF Color; }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1LinearGradientBrushProperties
        {
            public D2D1Point2F StartPoint;
            public D2D1Point2F EndPoint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D2D1RadialGradientBrushProperties
        {
            public D2D1Point2F Center;
            public D2D1Point2F GradientOriginOffset;
            public float RadiusX;
            public float RadiusY;
        }

        private IntPtr _d2dFactory;
        private IntPtr _dwriteFactory;
        private IntPtr _renderTarget;
        private IntPtr _solidBrush;
        private IntPtr _dynamicBitmap;
        private uint _dynamicBitmapW;
        private uint _dynamicBitmapH;
        private IntPtr _roundStrokeStyle;
        private IntPtr _overlayTextFormat;
        private IntPtr _captionTextFormat;

        private IntPtr _hwnd;
        private uint _width;
        private uint _height;
        private bool _preferGpu = true;
        private float _textDpiScale = 1f;
        private long _nextCreateRetryTick;
        private bool _disposed;

        public DirectXBackendMode BackendMode { get; private set; } = DirectXBackendMode.None;

        public string BackendDisplayName => BackendMode switch
        {
            DirectXBackendMode.DirectXHardwareGpu => "DirectX (GPU)",
            DirectXBackendMode.DirectXSoftwareWarp => "DirectX (Software)",
            _ => "GDI+ Fallback"
        };

        public bool IsReady => _renderTarget != IntPtr.Zero && _solidBrush != IntPtr.Zero;

        public Direct2DRenderer()
        {
            try
            {
                Guid d2dGuid = IID_ID2D1Factory;
                if (D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, ref d2dGuid, IntPtr.Zero, out _d2dFactory) == 0 && _d2dFactory != IntPtr.Zero)
                {
                    CreateRoundStrokeStyle();
                }

                Guid dwGuid = IID_IDWriteFactory;
                if (DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, ref dwGuid, out _dwriteFactory) == 0 && _dwriteFactory != IntPtr.Zero)
                {
                    RecreateTextFormats(1f);
                }
            }
            catch
            {
                ReleaseAll();
            }
        }

        public bool EnsureTarget(IntPtr hwnd, int width, int height, bool preferGpu, float dpiScale)
        {
            if (_disposed || _d2dFactory == IntPtr.Zero || hwnd == IntPtr.Zero || width <= 0 || height <= 0)
            {
                return false;
            }

            if (MathF.Abs(_textDpiScale - dpiScale) > 0.05f && _dwriteFactory != IntPtr.Zero)
            {
                RecreateTextFormats(dpiScale);
            }

            uint w = (uint)width;
            uint h = (uint)height;

            if (_renderTarget != IntPtr.Zero && _hwnd == hwnd && _preferGpu == preferGpu)
            {
                if (_width != w || _height != h)
                {
                    var sz = new D2D1SizeU { Width = w, Height = h };
                    var resizeFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1SizeU*, int>)GetVTableSlot(_renderTarget, 58);
                    int hr = resizeFn(_renderTarget, &sz);
                    if (hr == 0)
                    {
                        _width = w;
                        _height = h;
                    }
                    else
                    {
                        ReleaseDeviceResources();
                    }
                }

                if (_renderTarget != IntPtr.Zero)
                {
                    return true;
                }
            }

            ReleaseDeviceResources();

            // Back off briefly if target creation failed while display/GPU was sleeping
            if (Environment.TickCount64 < _nextCreateRetryTick)
            {
                return false;
            }

            _hwnd = hwnd;
            _preferGpu = preferGpu;
            _width = w;
            _height = h;

            // Try GPU Hardware DirectX when GPU acceleration is requested; fall back gracefully to Software WARP
            if (preferGpu)
            {
                if (TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_HARDWARE))
                {
                    BackendMode = DirectXBackendMode.DirectXHardwareGpu;
                    _nextCreateRetryTick = 0;
                    return true;
                }
            }

            if (TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_SOFTWARE))
            {
                BackendMode = DirectXBackendMode.DirectXSoftwareWarp;
                _nextCreateRetryTick = 0;
                return true;
            }

            if (preferGpu && TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_DEFAULT))
            {
                BackendMode = DirectXBackendMode.DirectXSoftwareWarp;
                _nextCreateRetryTick = 0;
                return true;
            }

            BackendMode = DirectXBackendMode.None;
            _nextCreateRetryTick = Environment.TickCount64 + 350;
            return false;
        }

        public bool IsWindowOccluded()
        {
            if (_renderTarget == IntPtr.Zero) return false;
            var checkFn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVTableSlot(_renderTarget, 57);
            return (checkFn(_renderTarget) & D2D1_WINDOW_STATE_OCCLUDED) != 0;
        }

        private bool TryCreateTarget(IntPtr hwnd, uint w, uint h, uint rtType)
        {
            var rtProps = new D2D1RenderTargetProperties
            {
                Type = rtType,
                PixelFormat = new D2D1PixelFormat { Format = 0, AlphaMode = 0 },
                DpiX = 96f,
                DpiY = 96f,
                Usage = 0,
                MinLevel = 0
            };

            var hwndProps = new D2D1HwndRenderTargetProperties
            {
                Hwnd = hwnd,
                PixelSize = new D2D1SizeU { Width = w, Height = h },
                PresentOptions = D2D1_PRESENT_OPTIONS_IMMEDIATELY
            };

            var createRtFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RenderTargetProperties*, D2D1HwndRenderTargetProperties*, IntPtr*, int>)
                GetVTableSlot(_d2dFactory, 14);

            IntPtr rt = IntPtr.Zero;
            int hr = createRtFn(_d2dFactory, &rtProps, &hwndProps, &rt);
            if (hr != 0 || rt == IntPtr.Zero)
            {
                return false;
            }

            // Force 1:1 physical pixel coordinate space matching WinForms control Width/Height
            var setDpiFn = (delegate* unmanaged[Stdcall]<IntPtr, float, float, void>)GetVTableSlot(rt, 51);
            setDpiFn(rt, 96f, 96f);

            // Create single reusable GPU solid brush (slot 8 on ID2D1RenderTarget)
            var white = new D2D1ColorF(1f, 1f, 1f, 1f);
            var createBrushFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, IntPtr, IntPtr*, int>)GetVTableSlot(rt, 8);
            IntPtr brush = IntPtr.Zero;
            if (createBrushFn(rt, &white, IntPtr.Zero, &brush) != 0 || brush == IntPtr.Zero)
            {
                ComRelease(rt);
                return false;
            }

            _renderTarget = rt;
            _solidBrush = brush;
            return true;
        }

        private void CreateRoundStrokeStyle()
        {
            var props = new D2D1StrokeStyleProperties
            {
                StartCap = D2D1_CAP_STYLE_ROUND,
                EndCap = D2D1_CAP_STYLE_ROUND,
                DashCap = D2D1_CAP_STYLE_ROUND,
                LineJoin = D2D1_LINE_JOIN_ROUND,
                MiterLimit = 10f,
                DashStyle = 0,
                DashOffset = 0f
            };

            var createStrokeFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1StrokeStyleProperties*, float*, uint, IntPtr*, int>)
                GetVTableSlot(_d2dFactory, 11);

            IntPtr style = IntPtr.Zero;
            if (createStrokeFn(_d2dFactory, &props, null, 0, &style) == 0)
            {
                _roundStrokeStyle = style;
            }
        }

        private void RecreateTextFormats(float dpiScale)
        {
            _textDpiScale = dpiScale;
            ComRelease(ref _overlayTextFormat);
            ComRelease(ref _captionTextFormat);

            _overlayTextFormat = CreateTextFormat("Segoe UI", DWRITE_FONT_WEIGHT_SEMIBOLD, 11.2f * dpiScale, DWRITE_TEXT_ALIGNMENT_CENTER);
            _captionTextFormat = CreateTextFormat("Segoe UI", DWRITE_FONT_WEIGHT_NORMAL, 10.0f * dpiScale, DWRITE_TEXT_ALIGNMENT_LEADING);
        }

        private IntPtr CreateTextFormat(string fontFamily, uint weight, float fontSizePx, uint textAlign)
        {
            if (_dwriteFactory == IntPtr.Zero) return IntPtr.Zero;

            var createFmtFn = (delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, uint, uint, uint, float, char*, IntPtr*, int>)
                GetVTableSlot(_dwriteFactory, 15);

            IntPtr fmt = IntPtr.Zero;
            fixed (char* pFamily = fontFamily)
            fixed (char* pLocale = "en-us")
            {
                if (createFmtFn(_dwriteFactory, pFamily, IntPtr.Zero, weight, 0, 5, fontSizePx, pLocale, &fmt) != 0 || fmt == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
            }

            var setAlignFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)GetVTableSlot(fmt, 3);
            var setParaFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)GetVTableSlot(fmt, 4);
            setAlignFn(fmt, textAlign);
            setParaFn(fmt, DWRITE_PARAGRAPH_ALIGNMENT_CENTER);
            return fmt;
        }

        public bool BeginDraw()
        {
            if (!IsReady) return false;
            var beginFn = (delegate* unmanaged[Stdcall]<IntPtr, void>)GetVTableSlot(_renderTarget, 48);
            beginFn(_renderTarget);
            return true;
        }

        public bool EndDraw()
        {
            if (!IsReady) return false;
            ulong tag1 = 0, tag2 = 0;
            var endFn = (delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)GetVTableSlot(_renderTarget, 49);
            int hr = endFn(_renderTarget, &tag1, &tag2);
            if (hr == D2DERR_RECREATE_TARGET)
            {
                ReleaseDeviceResources();
                return false;
            }
            return hr == 0;
        }

        private void SetSolidColor(Color color)
        {
            var c = D2D1ColorF.FromColor(color);
            var setColorFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void>)GetVTableSlot(_solidBrush, 8);
            setColorFn(_solidBrush, &c);
        }

        public void Clear(byte r, byte g, byte b, byte a = 255)
        {
            var c = new D2D1ColorF(r / 255f, g / 255f, b / 255f, a / 255f);
            var clearFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void>)GetVTableSlot(_renderTarget, 47);
            clearFn(_renderTarget, &c);
        }

        public void SetAntialias(bool enabled)
        {
            var setAaFn = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)GetVTableSlot(_renderTarget, 32);
            setAaFn(_renderTarget, enabled ? D2D1_ANTIALIAS_MODE_PER_PRIMITIVE : D2D1_ANTIALIAS_MODE_ALIASED);
        }

        public void FillRect(float x, float y, float w, float h, Color color)
        {
            SetSolidColor(color);
            var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RectF*, IntPtr, void>)GetVTableSlot(_renderTarget, 17);
            fn(_renderTarget, &rect, _solidBrush);
        }

        public void FillRoundedRect(float x, float y, float w, float h, float radius, Color color)
        {
            SetSolidColor(color);
            var rr = new D2D1RoundedRect
            {
                Rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h },
                RadiusX = radius,
                RadiusY = radius
            };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, void>)GetVTableSlot(_renderTarget, 19);
            fn(_renderTarget, &rr, _solidBrush);
        }

        public void DrawRoundedRect(float x, float y, float w, float h, float radius, Color color, float strokeWidth)
        {
            SetSolidColor(color);
            var rr = new D2D1RoundedRect
            {
                Rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h },
                RadiusX = radius,
                RadiusY = radius
            };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, float, IntPtr, void>)GetVTableSlot(_renderTarget, 18);
            fn(_renderTarget, &rr, _solidBrush, strokeWidth, IntPtr.Zero);
        }

        public void FillLinearGradientRect(float x, float y, float w, float h, Color topOrLeft, Color bottomOrRight, bool horizontal = false)
        {
            if (w <= 0.1f || h <= 0.1f) return;

            D2D1GradientStop* stops = stackalloc D2D1GradientStop[2];
            stops[0] = new D2D1GradientStop { Position = 0f, Color = D2D1ColorF.FromColor(topOrLeft) };
            stops[1] = new D2D1GradientStop { Position = 1f, Color = D2D1ColorF.FromColor(bottomOrRight) };

            var createStopsFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1GradientStop*, uint, uint, uint, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 9);

            IntPtr stopCol = IntPtr.Zero;
            if (createStopsFn(_renderTarget, stops, 2, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP, &stopCol) != 0 || stopCol == IntPtr.Zero)
            {
                FillRect(x, y, w, h, topOrLeft);
                return;
            }

            var props = new D2D1LinearGradientBrushProperties
            {
                StartPoint = new D2D1Point2F { X = x, Y = y },
                EndPoint = horizontal
                    ? new D2D1Point2F { X = x + w, Y = y }
                    : new D2D1Point2F { X = x, Y = y + h }
            };

            var createGradFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1LinearGradientBrushProperties*, IntPtr, IntPtr, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 10);

            IntPtr gradBrush = IntPtr.Zero;
            try
            {
                if (createGradFn(_renderTarget, &props, IntPtr.Zero, stopCol, &gradBrush) == 0 && gradBrush != IntPtr.Zero)
                {
                    var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };
                    var fillFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RectF*, IntPtr, void>)GetVTableSlot(_renderTarget, 17);
                    fillFn(_renderTarget, &rect, gradBrush);
                }
            }
            finally
            {
                ComRelease(gradBrush);
                ComRelease(stopCol);
            }
        }

        public void FillRadialGlow(float cx, float cy, float rx, float ry, Color centerColor, Color edgeColor)
        {
            if (rx <= 0.1f || ry <= 0.1f) return;

            D2D1GradientStop* stops = stackalloc D2D1GradientStop[2];
            stops[0] = new D2D1GradientStop { Position = 0f, Color = D2D1ColorF.FromColor(centerColor) };
            stops[1] = new D2D1GradientStop { Position = 1f, Color = D2D1ColorF.FromColor(edgeColor) };

            var createStopsFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1GradientStop*, uint, uint, uint, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 9);

            IntPtr stopCol = IntPtr.Zero;
            if (createStopsFn(_renderTarget, stops, 2, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP, &stopCol) != 0 || stopCol == IntPtr.Zero)
            {
                return;
            }

            var props = new D2D1RadialGradientBrushProperties
            {
                Center = new D2D1Point2F { X = cx, Y = cy },
                GradientOriginOffset = new D2D1Point2F { X = 0f, Y = 0f },
                RadiusX = rx,
                RadiusY = ry
            };

            var createRadFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RadialGradientBrushProperties*, IntPtr, IntPtr, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 11);

            IntPtr radBrush = IntPtr.Zero;
            try
            {
                if (createRadFn(_renderTarget, &props, IntPtr.Zero, stopCol, &radBrush) == 0 && radBrush != IntPtr.Zero)
                {
                    var ellipse = new D2D1Ellipse { Point = new D2D1Point2F { X = cx, Y = cy }, RadiusX = rx, RadiusY = ry };
                    var fillFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, void>)GetVTableSlot(_renderTarget, 21);
                    fillFn(_renderTarget, &ellipse, radBrush);
                }
            }
            finally
            {
                ComRelease(radBrush);
                ComRelease(stopCol);
            }
        }

        public void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth, bool roundCap = false)
        {
            SetSolidColor(color);
            var p0 = new D2D1Point2F { X = x0, Y = y0 };
            var p1 = new D2D1Point2F { X = x1, Y = y1 };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, D2D1Point2F, IntPtr, float, IntPtr, void>)GetVTableSlot(_renderTarget, 15);
            fn(_renderTarget, p0, p1, _solidBrush, strokeWidth, roundCap ? _roundStrokeStyle : IntPtr.Zero);
        }

        public void DrawPolyline(PointF[] points, int count, Color color, float strokeWidth, bool closed = false, bool roundCap = false)
        {
            if (count < 2) return;
            SetSolidColor(color);
            IntPtr style = roundCap ? _roundStrokeStyle : IntPtr.Zero;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, D2D1Point2F, IntPtr, float, IntPtr, void>)GetVTableSlot(_renderTarget, 15);

            for (int i = 0; i < count - 1; i++)
            {
                var p0 = new D2D1Point2F { X = points[i].X, Y = points[i].Y };
                var p1 = new D2D1Point2F { X = points[i + 1].X, Y = points[i + 1].Y };
                fn(_renderTarget, p0, p1, _solidBrush, strokeWidth, style);
            }

            if (closed)
            {
                var pLast = new D2D1Point2F { X = points[count - 1].X, Y = points[count - 1].Y };
                var pFirst = new D2D1Point2F { X = points[0].X, Y = points[0].Y };
                fn(_renderTarget, pLast, pFirst, _solidBrush, strokeWidth, style);
            }
        }

        public void DrawEllipse(float cx, float cy, float rx, float ry, Color color, float strokeWidth)
        {
            SetSolidColor(color);
            var ellipse = new D2D1Ellipse { Point = new D2D1Point2F { X = cx, Y = cy }, RadiusX = rx, RadiusY = ry };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, float, IntPtr, void>)GetVTableSlot(_renderTarget, 20);
            fn(_renderTarget, &ellipse, _solidBrush, strokeWidth, IntPtr.Zero);
        }

        public void FillEllipse(float cx, float cy, float rx, float ry, Color color)
        {
            SetSolidColor(color);
            var ellipse = new D2D1Ellipse { Point = new D2D1Point2F { X = cx, Y = cy }, RadiusX = rx, RadiusY = ry };
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, void>)GetVTableSlot(_renderTarget, 21);
            fn(_renderTarget, &ellipse, _solidBrush);
        }

        public void DrawCenteredOverlayText(string text, float centerX, float centerY, float maxW, float maxH, Color textColor, Color bgColor, Color borderColor, float dpiScale)
        {
            if (_overlayTextFormat == IntPtr.Zero || string.IsNullOrEmpty(text)) return;

            float estW = Math.Clamp((text.Length * 6.8f + 22f) * dpiScale, 90f * dpiScale, maxW - 16f);
            float pillH = 24f * dpiScale;
            float x = centerX - (estW * 0.5f);
            float y = centerY - (pillH * 0.5f);

            FillRoundedRect(x, y, estW, pillH, pillH * 0.45f, bgColor);
            DrawRoundedRect(x, y, estW, pillH, pillH * 0.45f, borderColor, 1.1f);
            DrawTextNative(text, _overlayTextFormat, x, y, estW, pillH, textColor);
        }

        public void DrawCaptionText(string text, float x, float bottomY, Color textColor, Color bgColor, float dpiScale)
        {
            if (_captionTextFormat == IntPtr.Zero || string.IsNullOrEmpty(text)) return;

            float estW = (text.Length * 5.65f + 16f) * dpiScale;
            float pillH = 19f * dpiScale;
            float y = bottomY - pillH;

            FillRoundedRect(x, y, estW, pillH, 5f * dpiScale, bgColor);
            DrawTextNative(text, _captionTextFormat, x + (7f * dpiScale), y, estW - (10f * dpiScale), pillH, textColor);
        }

        public void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH)
        {
            if (!IsReady || bufWidth <= 0 || bufHeight <= 0 || bgraPixels.Length < bufWidth * bufHeight)
            {
                return;
            }

            uint bw = (uint)bufWidth;
            uint bh = (uint)bufHeight;
            uint pitch = bw * 4u;

            fixed (uint* pPixels = bgraPixels)
            {
                if (_dynamicBitmap == IntPtr.Zero || _dynamicBitmapW != bw || _dynamicBitmapH != bh)
                {
                    ComRelease(ref _dynamicBitmap);
                    _dynamicBitmapW = 0;
                    _dynamicBitmapH = 0;

                    var sz = new D2D1SizeU { Width = bw, Height = bh };
                    var props = new D2D1BitmapProperties
                    {
                        PixelFormat = new D2D1PixelFormat { Format = DXGI_FORMAT_B8G8R8A8_UNORM, AlphaMode = D2D1_ALPHA_MODE_IGNORE },
                        DpiX = 96f,
                        DpiY = 96f
                    };

                    var createBmpFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1SizeU, IntPtr, uint, D2D1BitmapProperties*, IntPtr*, int>)
                        GetVTableSlot(_renderTarget, 4);
                    IntPtr bmp = IntPtr.Zero;
                    if (createBmpFn(_renderTarget, sz, (IntPtr)pPixels, pitch, &props, &bmp) != 0 || bmp == IntPtr.Zero)
                    {
                        return;
                    }

                    _dynamicBitmap = bmp;
                    _dynamicBitmapW = bw;
                    _dynamicBitmapH = bh;
                }
                else
                {
                    var copyFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, int>)
                        GetVTableSlot(_dynamicBitmap, 10);
                    if (copyFn(_dynamicBitmap, IntPtr.Zero, pPixels, pitch) != 0)
                    {
                        return;
                    }
                }
            }

            var dstRect = new D2D1RectF { Left = dstX, Top = dstY, Right = dstX + dstW, Bottom = dstY + dstH };
            var drawBmpFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1RectF*, float, uint, D2D1RectF*, void>)
                GetVTableSlot(_renderTarget, 26);
            drawBmpFn(_renderTarget, _dynamicBitmap, &dstRect, 1.0f, D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, null);
        }

        private void DrawTextNative(string text, IntPtr format, float x, float y, float w, float h, Color color)
        {
            SetSolidColor(color);
            var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };
            var drawTextFn = (delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, D2D1RectF*, IntPtr, uint, uint, void>)
                GetVTableSlot(_renderTarget, 27);

            fixed (char* pText = text)
            {
                drawTextFn(_renderTarget, pText, (uint)text.Length, format, &rect, _solidBrush, 0, 0);
            }
        }

        private static IntPtr GetVTableSlot(IntPtr comPtr, int slotIndex)
        {
            IntPtr vtable = *(IntPtr*)comPtr;
            return ((IntPtr*)vtable)[slotIndex];
        }

        private static void ComRelease(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return;
            var releaseFn = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVTableSlot(ptr, 2);
            releaseFn(ptr);
        }

        private static void ComRelease(ref IntPtr ptr)
        {
            if (ptr != IntPtr.Zero)
            {
                ComRelease(ptr);
                ptr = IntPtr.Zero;
            }
        }

        public void ReleaseDeviceResources()
        {
            ComRelease(ref _dynamicBitmap);
            _dynamicBitmapW = 0;
            _dynamicBitmapH = 0;
            ComRelease(ref _solidBrush);
            ComRelease(ref _renderTarget);
        }

        private void ReleaseAll()
        {
            ReleaseDeviceResources();
            ComRelease(ref _roundStrokeStyle);
            ComRelease(ref _overlayTextFormat);
            ComRelease(ref _captionTextFormat);
            ComRelease(ref _dwriteFactory);
            ComRelease(ref _d2dFactory);
            BackendMode = DirectXBackendMode.None;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAll();
        }
    }
}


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
        void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH, int bufferVersion = -1);
    }

    internal enum DirectXBackendMode
    {
        None,
        DirectXHardwareGpu,
        DirectXSoftwareWarp
    }

    /// <summary>
    /// Native DirectX (Direct2D 1.0 + DirectWrite) hardware/WARP renderer using direct COM vtable
    /// function pointers, cached solid/gradient GPU brushes, and high-DPI WARP scaling for
    /// zero-allocation, ultra-low-latency 60+ FPS visualization rendering on x64 and ARM64.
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

        // Cap internal software WARP back-buffer pixels on 200%+ High-DPI displays (e.g. 2880x1920 OLED)
        // so WARP rasterizes smoothly while DWM hardware-upscales to full native display size for free.
        private const double MaxWarpBackBufferPixels = 1_382_400.0; // ~1440x960
        // On ARM64 GPUs (e.g. Qualcomm Adreno over D3D11On12), cap ultra-high-DPI Full Screen (>2.46M px, e.g. 2880x1920)
        // to ~1920x1280 for 2.25x lower fillrate/tile pressure while keeping docked & windowed modes 100% native 1:1.
        private const double MaxArm64GpuBackBufferPixels = 2_457_600.0; // ~1920x1280
        private static readonly bool IsArm64Process = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

        private const int LinearBrushCacheSize = 16;
        private const int RadialBrushCacheSize = 8;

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
            public static D2D1ColorF FromColor(Color c) => new(c.R * (1f / 255f), c.G * (1f / 255f), c.B * (1f / 255f), c.A * (1f / 255f));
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

        private struct CachedGradientBrush
        {
            public int Color0Argb;
            public int Color1Argb;
            public IntPtr Brush;
            public bool InUse;
        }

        private IntPtr _d2dFactory;
        private IntPtr _dwriteFactory;
        private IntPtr _renderTarget;
        private IntPtr _solidBrush;
        private IntPtr _dynamicBitmap;
        private uint _dynamicBitmapW;
        private uint _dynamicBitmapH;
        private object? _dynamicBitmapSource;
        private int _dynamicBitmapVersion = -1;
        private IntPtr _roundStrokeStyle;
        private IntPtr _overlayTextFormat;
        private IntPtr _captionTextFormat;

        // Reusable GPU gradient brush caches (eliminates per-frame GPU brush allocations on Adreno/D3D11On12 & WARP)
        private readonly CachedGradientBrush[] _linearCache = new CachedGradientBrush[LinearBrushCacheSize];
        private int _linearCacheEvict;
        private readonly CachedGradientBrush[] _radialCache = new CachedGradientBrush[RadialBrushCacheSize];
        private int _radialCacheEvict;

        // Cached hot COM vtable function pointers (bound once per device/target creation)
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void> _fnSetColor;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void> _fnClear;
        private delegate* unmanaged[Stdcall]<IntPtr, uint, void> _fnSetAntialias;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, D2D1Point2F, IntPtr, float, IntPtr, void> _fnDrawLine;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1RectF*, IntPtr, void> _fnFillRect;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, float, IntPtr, void> _fnDrawRoundedRect;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, void> _fnFillRoundedRect;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, float, IntPtr, void> _fnDrawEllipse;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, void> _fnFillEllipse;
        private delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1RectF*, float, uint, D2D1RectF*, void> _fnDrawBitmap;
        private delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, D2D1RectF*, IntPtr, uint, uint, void> _fnDrawText;
        private delegate* unmanaged[Stdcall]<IntPtr, void> _fnBeginDraw;
        private delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int> _fnEndDraw;
        private delegate* unmanaged[Stdcall]<IntPtr, uint> _fnCheckWindowState;
        private delegate* unmanaged[Stdcall]<IntPtr, D2D1SizeU*, int> _fnResize;
        private delegate* unmanaged[Stdcall]<IntPtr, float, float, void> _fnSetDpi;
        private delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, int> _fnCopyFromMemory;

        private IntPtr _hwnd;
        private uint _width;
        private uint _height;
        private uint _pixelWidth;
        private uint _pixelHeight;
        private bool _preferGpu = true;
        private bool _hasSolidColor;
        private int _lastSolidColorArgb;
        private bool _lastAntialias = true;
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

        private static (uint PixelW, uint PixelH) ComputeBackBufferSize(uint logicalW, uint logicalH, bool isSoftwareWarp)
        {
            double maxPixels = isSoftwareWarp
                ? MaxWarpBackBufferPixels
                : (IsArm64Process ? MaxArm64GpuBackBufferPixels : double.MaxValue);

            double totalPixels = (double)logicalW * logicalH;
            if (totalPixels <= maxPixels)
            {
                return (logicalW, logicalH);
            }

            double scale = Math.Sqrt(maxPixels / totalPixels);
            uint pw = (uint)Math.Max(64, Math.Round(logicalW * scale));
            uint ph = (uint)Math.Max(64, Math.Round(logicalH * scale));
            return (pw, ph);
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
                    bool isWarp = BackendMode == DirectXBackendMode.DirectXSoftwareWarp;
                    (uint pw, uint ph) = ComputeBackBufferSize(w, h, isWarp);
                    var sz = new D2D1SizeU { Width = pw, Height = ph };
                    int hr = _fnResize(_renderTarget, &sz);
                    if (hr == 0)
                    {
                        _width = w;
                        _height = h;
                        _pixelWidth = pw;
                        _pixelHeight = ph;
                        _fnSetDpi(_renderTarget, 96f * (pw / (float)w), 96f * (ph / (float)h));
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
                if (TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_HARDWARE, isWarp: false))
                {
                    BackendMode = DirectXBackendMode.DirectXHardwareGpu;
                    _nextCreateRetryTick = 0;
                    return true;
                }
            }

            if (TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_SOFTWARE, isWarp: true))
            {
                BackendMode = DirectXBackendMode.DirectXSoftwareWarp;
                _nextCreateRetryTick = 0;
                return true;
            }

            if (preferGpu && TryCreateTarget(hwnd, w, h, D2D1_RENDER_TARGET_TYPE_DEFAULT, isWarp: true))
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
            return (_fnCheckWindowState(_renderTarget) & D2D1_WINDOW_STATE_OCCLUDED) != 0;
        }

        private bool TryCreateTarget(IntPtr hwnd, uint w, uint h, uint rtType, bool isWarp)
        {
            (uint pw, uint ph) = ComputeBackBufferSize(w, h, isWarp);

            var rtProps = new D2D1RenderTargetProperties
            {
                Type = rtType,
                PixelFormat = new D2D1PixelFormat { Format = DXGI_FORMAT_B8G8R8A8_UNORM, AlphaMode = D2D1_ALPHA_MODE_IGNORE },
                DpiX = 96f,
                DpiY = 96f,
                Usage = 0,
                MinLevel = 0
            };

            var hwndProps = new D2D1HwndRenderTargetProperties
            {
                Hwnd = hwnd,
                PixelSize = new D2D1SizeU { Width = pw, Height = ph },
                PresentOptions = D2D1_PRESENT_OPTIONS_IMMEDIATELY
            };

            var createRtFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RenderTargetProperties*, D2D1HwndRenderTargetProperties*, IntPtr*, int>)
                GetVTableSlot(_d2dFactory, 14);

            IntPtr rt = IntPtr.Zero;
            int hr = createRtFn(_d2dFactory, &rtProps, &hwndProps, &rt);
            if (hr != 0 || rt == IntPtr.Zero)
            {
                // Fallback to default DXGI format/alpha if a specific driver rejects IGNORE
                rtProps.PixelFormat = new D2D1PixelFormat { Format = 0, AlphaMode = 0 };
                hr = createRtFn(_d2dFactory, &rtProps, &hwndProps, &rt);
                if (hr != 0 || rt == IntPtr.Zero)
                {
                    return false;
                }
            }

            // Map logical 0..w, 0..h control coordinates cleanly onto the (pw, ph) swapchain surface
            var setDpiFn = (delegate* unmanaged[Stdcall]<IntPtr, float, float, void>)GetVTableSlot(rt, 51);
            setDpiFn(rt, 96f * (pw / (float)w), 96f * (ph / (float)h));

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
            _pixelWidth = pw;
            _pixelHeight = ph;
            _hasSolidColor = false;
            _lastAntialias = true;

            BindRenderTargetVTable(rt, brush);
            return true;
        }

        private void BindRenderTargetVTable(IntPtr rt, IntPtr brush)
        {
            _fnSetColor = (delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void>)GetVTableSlot(brush, 8);
            _fnDrawLine = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, D2D1Point2F, IntPtr, float, IntPtr, void>)GetVTableSlot(rt, 15);
            _fnFillRect = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RectF*, IntPtr, void>)GetVTableSlot(rt, 17);
            _fnDrawRoundedRect = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, float, IntPtr, void>)GetVTableSlot(rt, 18);
            _fnFillRoundedRect = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RoundedRect*, IntPtr, void>)GetVTableSlot(rt, 19);
            _fnDrawEllipse = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, float, IntPtr, void>)GetVTableSlot(rt, 20);
            _fnFillEllipse = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Ellipse*, IntPtr, void>)GetVTableSlot(rt, 21);
            _fnDrawBitmap = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, D2D1RectF*, float, uint, D2D1RectF*, void>)GetVTableSlot(rt, 26);
            _fnDrawText = (delegate* unmanaged[Stdcall]<IntPtr, char*, uint, IntPtr, D2D1RectF*, IntPtr, uint, uint, void>)GetVTableSlot(rt, 27);
            _fnSetAntialias = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)GetVTableSlot(rt, 32);
            _fnClear = (delegate* unmanaged[Stdcall]<IntPtr, D2D1ColorF*, void>)GetVTableSlot(rt, 47);
            _fnBeginDraw = (delegate* unmanaged[Stdcall]<IntPtr, void>)GetVTableSlot(rt, 48);
            _fnEndDraw = (delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)GetVTableSlot(rt, 49);
            _fnSetDpi = (delegate* unmanaged[Stdcall]<IntPtr, float, float, void>)GetVTableSlot(rt, 51);
            _fnCheckWindowState = (delegate* unmanaged[Stdcall]<IntPtr, uint>)GetVTableSlot(rt, 57);
            _fnResize = (delegate* unmanaged[Stdcall]<IntPtr, D2D1SizeU*, int>)GetVTableSlot(rt, 58);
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
            _fnBeginDraw(_renderTarget);
            return true;
        }

        public bool EndDraw()
        {
            if (!IsReady) return false;
            ulong tag1 = 0, tag2 = 0;
            int hr = _fnEndDraw(_renderTarget, &tag1, &tag2);
            if (hr == D2DERR_RECREATE_TARGET)
            {
                ReleaseDeviceResources();
                return false;
            }
            return hr == 0;
        }

        private void SetSolidColor(Color color)
        {
            int argb = color.ToArgb();
            if (_hasSolidColor && _lastSolidColorArgb == argb) return;
            _hasSolidColor = true;
            _lastSolidColorArgb = argb;
            var c = D2D1ColorF.FromColor(color);
            _fnSetColor(_solidBrush, &c);
        }

        public void Clear(byte r, byte g, byte b, byte a = 255)
        {
            var c = new D2D1ColorF(r * (1f / 255f), g * (1f / 255f), b * (1f / 255f), a * (1f / 255f));
            _fnClear(_renderTarget, &c);
        }

        public void SetAntialias(bool enabled)
        {
            if (_lastAntialias == enabled) return;
            _lastAntialias = enabled;
            _fnSetAntialias(_renderTarget, enabled ? D2D1_ANTIALIAS_MODE_PER_PRIMITIVE : D2D1_ANTIALIAS_MODE_ALIASED);
        }

        public void FillRect(float x, float y, float w, float h, Color color)
        {
            SetSolidColor(color);
            var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };
            _fnFillRect(_renderTarget, &rect, _solidBrush);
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
            _fnFillRoundedRect(_renderTarget, &rr, _solidBrush);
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
            _fnDrawRoundedRect(_renderTarget, &rr, _solidBrush, strokeWidth, IntPtr.Zero);
        }

        private IntPtr GetOrCreateLinearGradientBrush(Color topOrLeft, Color bottomOrRight, D2D1Point2F startPt, D2D1Point2F endPt)
        {
            int c0 = topOrLeft.ToArgb();
            int c1 = bottomOrRight.ToArgb();

            for (int i = 0; i < LinearBrushCacheSize; i++)
            {
                ref CachedGradientBrush entry = ref _linearCache[i];
                if (entry.InUse && entry.Color0Argb == c0 && entry.Color1Argb == c1)
                {
                    var setStartFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, void>)GetVTableSlot(entry.Brush, 8);
                    var setEndFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, void>)GetVTableSlot(entry.Brush, 9);
                    setStartFn(entry.Brush, startPt);
                    setEndFn(entry.Brush, endPt);
                    return entry.Brush;
                }
            }

            D2D1GradientStop* stops = stackalloc D2D1GradientStop[2];
            stops[0] = new D2D1GradientStop { Position = 0f, Color = D2D1ColorF.FromColor(topOrLeft) };
            stops[1] = new D2D1GradientStop { Position = 1f, Color = D2D1ColorF.FromColor(bottomOrRight) };

            var createStopsFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1GradientStop*, uint, uint, uint, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 9);

            IntPtr stopCol = IntPtr.Zero;
            if (createStopsFn(_renderTarget, stops, 2, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP, &stopCol) != 0 || stopCol == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            IntPtr gradBrush = IntPtr.Zero;
            try
            {
                var props = new D2D1LinearGradientBrushProperties
                {
                    StartPoint = startPt,
                    EndPoint = endPt
                };

                var createGradFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1LinearGradientBrushProperties*, IntPtr, IntPtr, IntPtr*, int>)
                    GetVTableSlot(_renderTarget, 10);

                if (createGradFn(_renderTarget, &props, IntPtr.Zero, stopCol, &gradBrush) != 0 || gradBrush == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
            }
            finally
            {
                ComRelease(stopCol);
            }

            int slot = -1;
            for (int i = 0; i < LinearBrushCacheSize; i++)
            {
                if (!_linearCache[i].InUse) { slot = i; break; }
            }
            if (slot < 0)
            {
                slot = _linearCacheEvict;
                _linearCacheEvict = (_linearCacheEvict + 1) % LinearBrushCacheSize;
                ComRelease(ref _linearCache[slot].Brush);
            }

            _linearCache[slot] = new CachedGradientBrush
            {
                Color0Argb = c0,
                Color1Argb = c1,
                Brush = gradBrush,
                InUse = true
            };
            return gradBrush;
        }

        public void FillLinearGradientRect(float x, float y, float w, float h, Color topOrLeft, Color bottomOrRight, bool horizontal = false)
        {
            if (w <= 0.1f || h <= 0.1f) return;

            var startPt = new D2D1Point2F { X = x, Y = y };
            var endPt = horizontal
                ? new D2D1Point2F { X = x + w, Y = y }
                : new D2D1Point2F { X = x, Y = y + h };

            IntPtr gradBrush = GetOrCreateLinearGradientBrush(topOrLeft, bottomOrRight, startPt, endPt);
            if (gradBrush == IntPtr.Zero)
            {
                FillRect(x, y, w, h, topOrLeft);
                return;
            }

            var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };
            _fnFillRect(_renderTarget, &rect, gradBrush);
        }

        private IntPtr GetOrCreateRadialGradientBrush(Color centerColor, Color edgeColor, D2D1Point2F center, float rx, float ry)
        {
            // Quantize animated alpha gently (step 4) so pulsing glows reuse cached GPU brushes instead of reallocating every frame
            int qAlpha = centerColor.A & ~3;
            int c0 = (qAlpha << 24) | (centerColor.R << 16) | (centerColor.G << 8) | centerColor.B;
            int c1 = edgeColor.ToArgb();

            for (int i = 0; i < RadialBrushCacheSize; i++)
            {
                ref CachedGradientBrush entry = ref _radialCache[i];
                if (entry.InUse && entry.Color0Argb == c0 && entry.Color1Argb == c1)
                {
                    var setCenterFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1Point2F, void>)GetVTableSlot(entry.Brush, 8);
                    var setRxFn = (delegate* unmanaged[Stdcall]<IntPtr, float, void>)GetVTableSlot(entry.Brush, 10);
                    var setRyFn = (delegate* unmanaged[Stdcall]<IntPtr, float, void>)GetVTableSlot(entry.Brush, 11);
                    setCenterFn(entry.Brush, center);
                    setRxFn(entry.Brush, rx);
                    setRyFn(entry.Brush, ry);
                    return entry.Brush;
                }
            }

            D2D1GradientStop* stops = stackalloc D2D1GradientStop[2];
            stops[0] = new D2D1GradientStop
            {
                Position = 0f,
                Color = new D2D1ColorF(centerColor.R * (1f / 255f), centerColor.G * (1f / 255f), centerColor.B * (1f / 255f), qAlpha * (1f / 255f))
            };
            stops[1] = new D2D1GradientStop { Position = 1f, Color = D2D1ColorF.FromColor(edgeColor) };

            var createStopsFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1GradientStop*, uint, uint, uint, IntPtr*, int>)
                GetVTableSlot(_renderTarget, 9);

            IntPtr stopCol = IntPtr.Zero;
            if (createStopsFn(_renderTarget, stops, 2, D2D1_GAMMA_2_2, D2D1_EXTEND_MODE_CLAMP, &stopCol) != 0 || stopCol == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            IntPtr radBrush = IntPtr.Zero;
            try
            {
                var props = new D2D1RadialGradientBrushProperties
                {
                    Center = center,
                    GradientOriginOffset = new D2D1Point2F { X = 0f, Y = 0f },
                    RadiusX = rx,
                    RadiusY = ry
                };

                var createRadFn = (delegate* unmanaged[Stdcall]<IntPtr, D2D1RadialGradientBrushProperties*, IntPtr, IntPtr, IntPtr*, int>)
                    GetVTableSlot(_renderTarget, 11);

                if (createRadFn(_renderTarget, &props, IntPtr.Zero, stopCol, &radBrush) != 0 || radBrush == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
            }
            finally
            {
                ComRelease(stopCol);
            }

            int slot = -1;
            for (int i = 0; i < RadialBrushCacheSize; i++)
            {
                if (!_radialCache[i].InUse) { slot = i; break; }
            }
            if (slot < 0)
            {
                slot = _radialCacheEvict;
                _radialCacheEvict = (_radialCacheEvict + 1) % RadialBrushCacheSize;
                ComRelease(ref _radialCache[slot].Brush);
            }

            _radialCache[slot] = new CachedGradientBrush
            {
                Color0Argb = c0,
                Color1Argb = c1,
                Brush = radBrush,
                InUse = true
            };
            return radBrush;
        }

        public void FillRadialGlow(float cx, float cy, float rx, float ry, Color centerColor, Color edgeColor)
        {
            if (rx <= 0.1f || ry <= 0.1f) return;

            var center = new D2D1Point2F { X = cx, Y = cy };
            IntPtr radBrush = GetOrCreateRadialGradientBrush(centerColor, edgeColor, center, rx, ry);
            if (radBrush == IntPtr.Zero) return;

            var ellipse = new D2D1Ellipse { Point = center, RadiusX = rx, RadiusY = ry };
            _fnFillEllipse(_renderTarget, &ellipse, radBrush);
        }

        public void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth, bool roundCap = false)
        {
            SetSolidColor(color);
            var p0 = new D2D1Point2F { X = x0, Y = y0 };
            var p1 = new D2D1Point2F { X = x1, Y = y1 };
            // Avoid expensive round-cap path tessellation on thin hairlines where flat caps are visually identical
            IntPtr style = (roundCap && strokeWidth >= 2.1f) ? _roundStrokeStyle : IntPtr.Zero;
            _fnDrawLine(_renderTarget, p0, p1, _solidBrush, strokeWidth, style);
        }

        public void DrawPolyline(PointF[] points, int count, Color color, float strokeWidth, bool closed = false, bool roundCap = false)
        {
            if (count < 2) return;
            SetSolidColor(color);
            // Only apply round endcaps on sparse, thick polylines; dense curves meet seamlessly and run 5-10x faster via Direct2D's fast line shader
            IntPtr style = (roundCap && count < 14 && strokeWidth >= 2.6f) ? _roundStrokeStyle : IntPtr.Zero;
            var fn = _fnDrawLine;
            IntPtr rt = _renderTarget;
            IntPtr brush = _solidBrush;

            var prev = new D2D1Point2F { X = points[0].X, Y = points[0].Y };
            for (int i = 1; i < count; i++)
            {
                var cur = new D2D1Point2F { X = points[i].X, Y = points[i].Y };
                fn(rt, prev, cur, brush, strokeWidth, style);
                prev = cur;
            }

            if (closed)
            {
                var first = new D2D1Point2F { X = points[0].X, Y = points[0].Y };
                fn(rt, prev, first, brush, strokeWidth, style);
            }
        }

        public void DrawEllipse(float cx, float cy, float rx, float ry, Color color, float strokeWidth)
        {
            SetSolidColor(color);
            var ellipse = new D2D1Ellipse { Point = new D2D1Point2F { X = cx, Y = cy }, RadiusX = rx, RadiusY = ry };
            _fnDrawEllipse(_renderTarget, &ellipse, _solidBrush, strokeWidth, IntPtr.Zero);
        }

        public void FillEllipse(float cx, float cy, float rx, float ry, Color color)
        {
            SetSolidColor(color);
            var ellipse = new D2D1Ellipse { Point = new D2D1Point2F { X = cx, Y = cy }, RadiusX = rx, RadiusY = ry };
            _fnFillEllipse(_renderTarget, &ellipse, _solidBrush);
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

        public void DrawBgraBuffer(uint[] bgraPixels, int bufWidth, int bufHeight, float dstX, float dstY, float dstW, float dstH, int bufferVersion = -1)
        {
            if (!IsReady || bufWidth <= 0 || bufHeight <= 0 || bgraPixels.Length < bufWidth * bufHeight)
            {
                return;
            }

            uint bw = (uint)bufWidth;
            uint bh = (uint)bufHeight;

            // Fast zero-upload path for static cached faceplates & calibration grids already resident in GPU VRAM
            bool alreadyResident = bufferVersion >= 0 &&
                _dynamicBitmap != IntPtr.Zero &&
                _dynamicBitmapW == bw &&
                _dynamicBitmapH == bh &&
                _dynamicBitmapVersion == bufferVersion &&
                ReferenceEquals(_dynamicBitmapSource, bgraPixels);

            if (!alreadyResident)
            {
                uint pitch = bw * 4u;
                fixed (uint* pPixels = bgraPixels)
                {
                    if (_dynamicBitmap == IntPtr.Zero || _dynamicBitmapW != bw || _dynamicBitmapH != bh)
                    {
                        ComRelease(ref _dynamicBitmap);
                        _fnCopyFromMemory = null;
                        _dynamicBitmapW = 0;
                        _dynamicBitmapH = 0;
                        _dynamicBitmapSource = null;
                        _dynamicBitmapVersion = -1;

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
                        _fnCopyFromMemory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, uint, int>)GetVTableSlot(bmp, 10);
                        _dynamicBitmapW = bw;
                        _dynamicBitmapH = bh;
                    }
                    else
                    {
                        if (_fnCopyFromMemory(_dynamicBitmap, IntPtr.Zero, pPixels, pitch) != 0)
                        {
                            return;
                        }
                    }
                }

                _dynamicBitmapSource = bufferVersion >= 0 ? bgraPixels : null;
                _dynamicBitmapVersion = bufferVersion;
            }

            var dstRect = new D2D1RectF { Left = dstX, Top = dstY, Right = dstX + dstW, Bottom = dstY + dstH };
            _fnDrawBitmap(_renderTarget, _dynamicBitmap, &dstRect, 1.0f, D2D1_BITMAP_INTERPOLATION_MODE_LINEAR, null);
        }

        private void DrawTextNative(string text, IntPtr format, float x, float y, float w, float h, Color color)
        {
            SetSolidColor(color);
            var rect = new D2D1RectF { Left = x, Top = y, Right = x + w, Bottom = y + h };

            fixed (char* pText = text)
            {
                _fnDrawText(_renderTarget, pText, (uint)text.Length, format, &rect, _solidBrush, 0, 0);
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

        private void ReleaseGradientCaches()
        {
            for (int i = 0; i < LinearBrushCacheSize; i++)
            {
                if (_linearCache[i].InUse)
                {
                    ComRelease(ref _linearCache[i].Brush);
                    _linearCache[i].InUse = false;
                }
            }
            _linearCacheEvict = 0;

            for (int i = 0; i < RadialBrushCacheSize; i++)
            {
                if (_radialCache[i].InUse)
                {
                    ComRelease(ref _radialCache[i].Brush);
                    _radialCache[i].InUse = false;
                }
            }
            _radialCacheEvict = 0;
        }

        public void ReleaseDeviceResources()
        {
            ReleaseGradientCaches();
            ComRelease(ref _dynamicBitmap);
            _fnCopyFromMemory = null;
            _dynamicBitmapW = 0;
            _dynamicBitmapH = 0;
            _dynamicBitmapSource = null;
            _dynamicBitmapVersion = -1;
            ComRelease(ref _solidBrush);
            ComRelease(ref _renderTarget);
            _hasSolidColor = false;
            _lastAntialias = true;
            _pixelWidth = 0;
            _pixelHeight = 0;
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

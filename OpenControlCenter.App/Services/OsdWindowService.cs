using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenControlCenter.App.Helpers;
using OpenControlCenter.Utility;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Windows.Foundation;
using Windows.UI;

namespace OpenControlCenter.App.Services;

public sealed class OsdService : IDisposable
{
    private const int LogicalSize = 184;
    private const int DisplayDurationMs = 1500;
    private const int FadeInMs = 120;
    private const int FadeOutMs = 320;
    private const int AnimationStepMs = 8;
    private const int SmCyScreen = 1;
    private const string WindowClassName = "CustomClevoControllerOsdWnd";

    private enum AnimPhase { Hidden, FadingIn, Visible, FadingOut }

    private const uint WsPopup = 0x80000000;
    private const uint WsExTopMost = 0x00000008;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoActivate = 0x08000000;
    private const int SwShowNoActivate = 4;
    private const int SwHide = 0;
    private const uint UlwAlpha = 0x00000002;
    private const int SpiGetWorkArea = 0x0030;
    private static readonly nint HwndTopMost = new(-1);
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const uint WmAppWake = 0x8000;
    private const uint PmRemove = 0x0001;
    private const uint QsAllEvents = 0x04FF;

    private delegate nint WndProcDelegate(nint hWnd, uint msg, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassExW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinMsg
    {
        public nint hwnd;
        public uint message;
        public nuint wParam;
        public nint lParam;
        public uint time;
        public WinPoint pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinSize
    {
        public int Cx;
        public int Cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern ushort RegisterClassExW(ref WndClassExW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        nint hwnd, nint hdcDst, ref WinPoint pptDst, ref WinSize psize,
        nint hdcSrc, ref WinPoint pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);

    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindowAlpha(
        nint hwnd, nint hdcDst, nint pptDst, nint psize,
        nint hdcSrc, nint pptSrc, uint crKey, ref BlendFunction pblend, uint dwFlags);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetDC(nint hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ReleaseDC(nint hWnd, nint hDC);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetDpiForWindow(nint hWnd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out WinRect pvParam, uint fWinIni);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out WinMsg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref WinMsg lpMsg);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DispatchMessageW(ref WinMsg lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint MsgWaitForMultipleObjects(uint nCount, nint pHandles, bool bWaitAll, uint dwMilliseconds, uint dwWakeMask);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateCompatibleDC(nint hdc);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint hdc);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SelectObject(nint hdc, nint h);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint ho);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreateDIBSection(
        nint hdc, ref BitmapInfoHeader pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint timeEndPeriod(uint uPeriod);

    private readonly Lock _requestLock = new();
    private readonly Dictionary<string, CanvasBitmap> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly WndProcDelegate _wndProc;
    private readonly Thread _osdThread;

    private string? _pendingImage;
    private string? _pendingText;
    private int _pendingSeq;
    private int _handledSeq;
    private volatile bool _disposed;

    private nint _hwnd;
    private nint _memDc;
    private nint _hBitmap;
    private nint _oldBitmap;
    private nint _dibBits;
    private int _dibPixelSize;
    private string? _renderedKey;
    private byte[]? _renderedPixels;
    private float _renderedScale;

    private AnimPhase _phase = AnimPhase.Hidden;
    private long _phaseStartTicks;
    private double _fadeFromOpacity;
    private double _currentOpacity;
    private bool _highResTimerActive;

    public OsdService(DispatcherQueue _)
    {
        _wndProc = DefWindowProcW;
        _osdThread = new Thread(OsdThreadMain)
        {
            IsBackground = true,
            Name = "OsdWindowThread",
            Priority = ThreadPriority.AboveNormal
        };
        _osdThread.SetApartmentState(ApartmentState.STA);
        _osdThread.Start();
    }

    public void Show(string imageName, string text)
    {
        if (_disposed)
        {
            return;
        }

        lock (_requestLock)
        {
            _pendingImage = imageName;
            _pendingText = text;
            _pendingSeq++;
        }

        nint hwnd = Volatile.Read(ref _hwnd);
        if (hwnd != 0)
        {
            PostMessageW(hwnd, WmAppWake, 0, 0);
        }
    }

    private void OsdThreadMain()
    {
        try
        {
            EnsureWindow();
            if (Volatile.Read(ref _hwnd) == 0)
            {
                return;
            }

            while (!_disposed)
            {
                DrainThreadMessages();

                string? img = null;
                string? txt = null;
                bool hasRequest = false;
                lock (_requestLock)
                {
                    if (_pendingSeq != _handledSeq)
                    {
                        _handledSeq = _pendingSeq;
                        img = _pendingImage;
                        txt = _pendingText;
                        hasRequest = true;
                    }
                }

                if (hasRequest && img is not null)
                {
                    RenderAndPresent(img, txt ?? string.Empty);
                }

                uint waitMs = StepStateMachine();
                if (_disposed)
                {
                    break;
                }

                MsgWaitForMultipleObjects(0, nint.Zero, false, waitMs, QsAllEvents);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log("OsdService.OsdThreadMain", ex);
        }
        finally
        {
            SetHighResTimer(false);
            CleanupGdiResources();
        }
    }

    private static void DrainThreadMessages()
    {
        while (PeekMessageW(out WinMsg msg, 0, 0, 0, PmRemove))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    private void RenderAndPresent(string imageName, string text)
    {
        if (_hwnd == 0 || _disposed)
        {
            return;
        }

        try
        {
            uint dpi = GetDpiForWindow(_hwnd);
            float scale = dpi > 0 ? dpi / 96f : 1f;
            int pixelSize = Math.Max(LogicalSize, (int)Math.Round(LogicalSize * scale));
            string cacheKey = $"{imageName}|{text}|{pixelSize}";

            if (!string.Equals(cacheKey, _renderedKey, StringComparison.Ordinal) || _renderedPixels is null)
            {
                CanvasDevice device = CanvasDevice.GetSharedDevice();
                CanvasBitmap? bitmap = GetOrLoadIcon(device, imageName);

                using var target = new CanvasRenderTarget(device, LogicalSize, LogicalSize, 96f * scale);
                using (CanvasDrawingSession ds = target.CreateDrawingSession())
                {
                    ds.Clear(Color.FromArgb(0, 0, 0, 0));

                    // Classic flat square #CC000000 background matching WPF OsdWindow.
                    ds.FillRectangle(0f, 0f, LogicalSize, LogicalSize, Color.FromArgb(0xCC, 0, 0, 0));

                    if (bitmap is not null)
                    {
                        Size bmpSize = bitmap.Size;
                        double scaleRatio = Math.Min(77.0 / Math.Max(1.0, bmpSize.Height), 184.0 / Math.Max(1.0, bmpSize.Width));
                        double drawW = bmpSize.Width * scaleRatio;
                        double drawH = bmpSize.Height * scaleRatio;
                        var dest = new Rect((LogicalSize - drawW) * 0.5, 24.0 + (77.0 - drawH) * 0.5, drawW, drawH);
                        ds.DrawImage(bitmap, dest);
                    }

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        using var format = new CanvasTextFormat
                        {
                            FontFamily = "Segoe UI",
                            FontSize = 14f,
                            FontWeight = new Windows.UI.Text.FontWeight(400),
                            HorizontalAlignment = CanvasHorizontalAlignment.Center,
                            VerticalAlignment = CanvasVerticalAlignment.Center,
                            WordWrapping = CanvasWordWrapping.Wrap
                        };
                        var textRect = new Rect(4.0, 101.0, LogicalSize - 8.0, 83.0);
                        ds.DrawText(text, textRect, Colors.White, format);
                    }
                }

                _renderedPixels = target.GetPixelBytes();
                _renderedKey = cacheKey;
                _renderedScale = scale;
            }

            if (_phase == AnimPhase.Hidden)
            {
                _currentOpacity = 0.0;
            }

            byte startAlpha = (byte)Math.Clamp(Math.Round(_currentOpacity * 255.0), 0, 255);
            BlitToLayeredWindow(_renderedPixels, pixelSize, _renderedScale, startAlpha);

            if (_currentOpacity >= 0.999)
            {
                _currentOpacity = 1.0;
                _phase = AnimPhase.Visible;
                _phaseStartTicks = Stopwatch.GetTimestamp();
                SetHighResTimer(false);
            }
            else
            {
                _phase = AnimPhase.FadingIn;
                _fadeFromOpacity = _currentOpacity;
                _phaseStartTicks = Stopwatch.GetTimestamp();
                SetHighResTimer(true);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log("OsdService.RenderAndPresent", ex);
        }
    }

    private uint StepStateMachine()
    {
        if (_hwnd == 0 || _disposed || _phase == AnimPhase.Hidden)
        {
            SetHighResTimer(false);
            return uint.MaxValue;
        }

        double elapsedMs = (Stopwatch.GetTimestamp() - _phaseStartTicks) * 1000.0 / Stopwatch.Frequency;

        switch (_phase)
        {
            case AnimPhase.FadingIn:
            {
                double t = Math.Clamp(elapsedMs / FadeInMs, 0.0, 1.0);
                double easeOut = 1.0 - ((1.0 - t) * (1.0 - t));
                _currentOpacity = _fadeFromOpacity + ((1.0 - _fadeFromOpacity) * easeOut);
                ApplyWindowAlpha(_currentOpacity);

                if (t >= 1.0)
                {
                    _currentOpacity = 1.0;
                    _phase = AnimPhase.Visible;
                    _phaseStartTicks = Stopwatch.GetTimestamp();
                    SetHighResTimer(false);
                    return (uint)DisplayDurationMs;
                }

                return AnimationStepMs;
            }

            case AnimPhase.Visible:
            {
                double remaining = DisplayDurationMs - elapsedMs;
                if (remaining <= 0.5)
                {
                    _phase = AnimPhase.FadingOut;
                    _fadeFromOpacity = _currentOpacity;
                    _phaseStartTicks = Stopwatch.GetTimestamp();
                    SetHighResTimer(true);
                    return AnimationStepMs;
                }

                return (uint)Math.Max(1, Math.Ceiling(remaining));
            }

            case AnimPhase.FadingOut:
            {
                double t = Math.Clamp(elapsedMs / FadeOutMs, 0.0, 1.0);
                // Smoothstep avoids an abrupt cliff at the end of FadeOut.
                double smooth = t * t * (3.0 - (2.0 * t));
                _currentOpacity = _fadeFromOpacity * (1.0 - smooth);
                ApplyWindowAlpha(_currentOpacity);

                if (t >= 1.0)
                {
                    HideWindow();
                    SetHighResTimer(false);
                    return uint.MaxValue;
                }

                return AnimationStepMs;
            }

            default:
                SetHighResTimer(false);
                return uint.MaxValue;
        }
    }

    private CanvasBitmap? GetOrLoadIcon(CanvasDevice device, string imageName)
    {
        if (string.IsNullOrWhiteSpace(imageName))
        {
            return null;
        }

        if (_iconCache.TryGetValue(imageName, out CanvasBitmap? cached))
        {
            return cached;
        }

        using Stream? stream = EmbeddedAssets.OpenOsdStream(imageName);
        if (stream is null)
        {
            return null;
        }

        using var ras = stream.AsRandomAccessStream();
        CanvasBitmap loaded = CanvasBitmap.LoadAsync(device, ras).AsTask().GetAwaiter().GetResult();
        _iconCache[imageName] = loaded;
        return loaded;
    }

    private void EnsureWindow()
    {
        if (Volatile.Read(ref _hwnd) != 0)
        {
            return;
        }

        nint hInst = GetModuleHandleW(null);
        var wc = new WndClassExW
        {
            cbSize = (uint)Marshal.SizeOf<WndClassExW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInst,
            lpszClassName = WindowClassName
        };
        RegisterClassExW(ref wc);

        nint hwnd = CreateWindowExW(
            WsExLayered | WsExTransparent | WsExTopMost | WsExToolWindow | WsExNoActivate,
            WindowClassName,
            string.Empty,
            WsPopup,
            0, 0, LogicalSize, LogicalSize,
            0, 0, hInst, 0);
        NativeMethods.DisableWindowRoundedCorners(hwnd);
        Volatile.Write(ref _hwnd, hwnd);
    }

    private bool EnsureDibBuffer(int pixelSize)
    {
        if (_memDc != 0 && _hBitmap != 0 && _dibBits != 0 && _dibPixelSize == pixelSize)
        {
            return true;
        }

        DisposeDibOnly();

        nint screenDc = GetDC(0);
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == 0)
            {
                return false;
            }

            var bmi = new BitmapInfoHeader
            {
                biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                biWidth = pixelSize,
                biHeight = -pixelSize,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };

            _hBitmap = CreateDIBSection(screenDc, ref bmi, 0, out _dibBits, 0, 0);
            if (_hBitmap == 0 || _dibBits == 0)
            {
                DisposeDibOnly();
                return false;
            }

            _oldBitmap = SelectObject(_memDc, _hBitmap);
            _dibPixelSize = pixelSize;
            return true;
        }
        finally
        {
            ReleaseDC(0, screenDc);
        }
    }

    private void BlitToLayeredWindow(byte[] bgraPixels, int pixelSize, float scale, byte masterAlpha)
    {
        if (!EnsureDibBuffer(pixelSize))
        {
            return;
        }

        Marshal.Copy(bgraPixels, 0, _dibBits, Math.Min(bgraPixels.Length, pixelSize * pixelSize * 4));

        nint screenDc = GetDC(0);
        try
        {
            SystemParametersInfoW(SpiGetWorkArea, 0, out WinRect work, 0);
            int screenHeight = GetSystemMetrics(SmCyScreen);
            int x = work.Left + ((work.Right - work.Left - pixelSize) / 2);
            int y = work.Bottom >= screenHeight - (int)Math.Round(2 * scale)
                ? screenHeight - pixelSize - (int)Math.Round(54 * scale)
                : work.Bottom - pixelSize - (int)Math.Round(8 * scale);

            var dstPt = new WinPoint { X = x, Y = y };
            var dstSize = new WinSize { Cx = pixelSize, Cy = pixelSize };
            var srcPt = new WinPoint { X = 0, Y = 0 };
            var blend = new BlendFunction
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = masterAlpha,
                AlphaFormat = 1
            };

            UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref dstSize, _memDc, ref srcPt, 0, ref blend, UlwAlpha);
            bool wasHidden = _phase == AnimPhase.Hidden;
            SetWindowPos(_hwnd, HwndTopMost, x, y, pixelSize, pixelSize, SwpNoActivate | SwpShowWindow);
            if (wasHidden)
            {
                ShowWindow(_hwnd, SwShowNoActivate);
            }
        }
        finally
        {
            ReleaseDC(0, screenDc);
        }
    }

    private void ApplyWindowAlpha(double opacity)
    {
        if (_hwnd == 0)
        {
            return;
        }

        var blend = new BlendFunction
        {
            BlendOp = 0,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0, 255),
            AlphaFormat = 1
        };
        UpdateLayeredWindowAlpha(_hwnd, 0, 0, 0, 0, 0, 0, ref blend, UlwAlpha);
    }

    private void HideWindow()
    {
        _phase = AnimPhase.Hidden;
        _currentOpacity = 0.0;
        if (_hwnd != 0)
        {
            ShowWindow(_hwnd, SwHide);
        }
    }

    private void SetHighResTimer(bool enable)
    {
        if (enable == _highResTimerActive)
        {
            return;
        }

        _highResTimerActive = enable;
        if (enable)
        {
            timeBeginPeriod(1);
        }
        else
        {
            timeEndPeriod(1);
        }
    }

    private void DisposeDibOnly()
    {
        if (_memDc != 0 && _oldBitmap != 0)
        {
            SelectObject(_memDc, _oldBitmap);
            _oldBitmap = 0;
        }
        if (_hBitmap != 0)
        {
            DeleteObject(_hBitmap);
            _hBitmap = 0;
        }
        if (_memDc != 0)
        {
            DeleteDC(_memDc);
            _memDc = 0;
        }
        _dibBits = 0;
        _dibPixelSize = 0;
    }

    private void CleanupGdiResources()
    {
        DisposeDibOnly();

        foreach (CanvasBitmap bmp in _iconCache.Values)
        {
            bmp.Dispose();
        }
        _iconCache.Clear();

        nint hwnd = Interlocked.Exchange(ref _hwnd, 0);
        if (hwnd != 0)
        {
            DestroyWindow(hwnd);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        nint hwnd = Volatile.Read(ref _hwnd);
        if (hwnd != 0)
        {
            PostMessageW(hwnd, WmAppWake, 0, 0);
        }
        if (_osdThread.IsAlive)
        {
            _osdThread.Join(1000);
        }
    }
}

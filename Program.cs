using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ColorClampProbe;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        NativeApp.Run();
    }
}

internal static class NativeApp
{
    private static readonly WndProcDelegate WndProcInstance = WindowProc;
    private static AppState? _state;
    private const uint ProfilePollTimerId = 1;
    private const uint ProfilePollIntervalMs = 500;
    private static readonly EndpointSpec[] EndpointSpecs =
    {
        new(new RgbColor(0, 255, 0), ShapeKind.RoundRect),
        new(new RgbColor(0, 255, 255), ShapeKind.Circle),
        new(new RgbColor(255, 255, 0), ShapeKind.RoundRect),
    };

    public static void Run()
    {
        TryEnablePerMonitorDpiAwareness();

        var hInstance = GetModuleHandle(null);
        if (hInstance == IntPtr.Zero)
        {
            ThrowLastWin32Error("GetModuleHandle failed");
        }

        var className = "ColorClampProbeWindowClass";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = CS_HREDRAW | CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcInstance),
            hInstance = hInstance,
            hCursor = LoadCursor(IntPtr.Zero, IDC_ARROW),
            hbrBackground = GetSysColorBrush(COLOR_WINDOW),
            lpszClassName = className,
        };

        if (RegisterClassEx(ref wc) == 0)
        {
            ThrowLastWin32Error("RegisterClassEx failed");
        }

        _state = new AppState();

        try
        {
            var initialScale = GetInitialWindowScale();
            var hwnd = CreateWindowEx(
                0,
                className,
                "ColorClampProbe",
                WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                ScaleValue(1400, initialScale),
                ScaleValue(960, initialScale),
                IntPtr.Zero,
                IntPtr.Zero,
                hInstance,
                IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
            {
                ThrowLastWin32Error("CreateWindowEx failed");
            }

            _state.Hwnd = hwnd;
            _state.RefreshMonitorProfile();
            SetTimer(hwnd, ProfilePollTimerId, ProfilePollIntervalMs, IntPtr.Zero);
            ShowWindow(hwnd, SW_SHOW);
            UpdateWindow(hwnd);

            int messageResult;
            while ((messageResult = GetMessage(out var msg, IntPtr.Zero, 0, 0)) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            if (messageResult == -1)
            {
                ThrowLastWin32Error("GetMessage failed");
            }
        }
        finally
        {
            _state = null;
        }
    }

    private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var state = _state;
        if (state is null)
        {
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        switch (msg)
        {
            case WM_CREATE:
                return IntPtr.Zero;

            case WM_KEYDOWN:
                HandleKey(hwnd, state, (uint)wParam.ToInt64());
                return IntPtr.Zero;

            case WM_TIMER:
                if ((uint)wParam.ToInt64() == ProfilePollTimerId && state.Hwnd != IntPtr.Zero)
                {
                    if (state.RefreshMonitorProfile())
                    {
                        InvalidateRect(hwnd, IntPtr.Zero, false);
                    }
                }
                return IntPtr.Zero;

            case WM_MOVE:
            case WM_DISPLAYCHANGE:
                if (state.Hwnd != IntPtr.Zero)
                {
                    state.RefreshMonitorProfile();
                }
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WM_DPICHANGED:
                if (state.Hwnd != IntPtr.Zero)
                {
                    state.RefreshMonitorProfile();
                }
                if (lParam != IntPtr.Zero)
                {
                    var suggested = Marshal.PtrToStructure<RECT>(lParam);
                    SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        suggested.left,
                        suggested.top,
                        suggested.right - suggested.left,
                        suggested.bottom - suggested.top,
                        SWP_NOZORDER | SWP_NOACTIVATE);
                }
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WM_SIZE:
                if (state.Hwnd != IntPtr.Zero)
                {
                    state.RefreshMonitorProfileIfMonitorChanged();
                }
                InvalidateRect(hwnd, IntPtr.Zero, false);
                return IntPtr.Zero;

            case WM_PAINT:
                Paint(hwnd, state);
                return IntPtr.Zero;

            case WM_DESTROY:
                KillTimer(hwnd, ProfilePollTimerId);
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static void HandleKey(IntPtr hwnd, AppState state, uint key)
    {
        switch (key)
        {
            case VK_1:
            case VK_NUMPAD1:
                state.Mode = ViewMode.WideGamut;
                InvalidateRect(hwnd, IntPtr.Zero, false);
                break;
            case VK_2:
            case VK_NUMPAD2:
                state.Mode = ViewMode.SrgbReference;
                InvalidateRect(hwnd, IntPtr.Zero, false);
                break;
            case VK_SPACE:
                state.Mode = state.Mode == ViewMode.WideGamut ? ViewMode.SrgbReference : ViewMode.WideGamut;
                InvalidateRect(hwnd, IntPtr.Zero, false);
                break;
            case VK_F:
            case VK_F11:
                ToggleFullscreen(hwnd, state);
                break;
            case VK_ESCAPE:
                if (state.IsFullscreen)
                {
                    ToggleFullscreen(hwnd, state);
                }
                break;
        }
    }

    private static void ToggleFullscreen(IntPtr hwnd, AppState state)
    {
        if (!state.IsFullscreen)
        {
            state.PreviousStyle = GetWindowLongPtr(hwnd, GWL_STYLE);
            state.PreviousPlacement.length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>();
            if (!GetWindowPlacement(hwnd, ref state.PreviousPlacement))
            {
                ThrowLastWin32Error("GetWindowPlacement failed");
            }

            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
            {
                throw new InvalidOperationException("MonitorFromWindow failed.");
            }

            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref info))
            {
                ThrowLastWin32Error("GetMonitorInfo failed");
            }

            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(state.PreviousStyle.ToInt64() & ~WS_OVERLAPPEDWINDOW));
            if (!SetWindowPos(
                hwnd,
                HWND_TOP,
                info.rcMonitor.left,
                info.rcMonitor.top,
                info.rcMonitor.right - info.rcMonitor.left,
                info.rcMonitor.bottom - info.rcMonitor.top,
                SWP_FRAMECHANGED))
            {
                ThrowLastWin32Error("SetWindowPos failed while entering fullscreen");
            }

            state.IsFullscreen = true;
        }
        else
        {
            SetWindowLongPtr(hwnd, GWL_STYLE, state.PreviousStyle);
            if (!SetWindowPlacement(hwnd, ref state.PreviousPlacement))
            {
                ThrowLastWin32Error("SetWindowPlacement failed");
            }

            if (!SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER))
            {
                ThrowLastWin32Error("SetWindowPos failed while leaving fullscreen");
            }

            state.IsFullscreen = false;
        }

        InvalidateRect(hwnd, IntPtr.Zero, false);
    }

    private static void Paint(IntPtr hwnd, AppState state)
    {
        BeginPaint(hwnd, out var ps);
        try
        {
            var hdc = ps.hdc;
            var rect = GetClientRectOrThrow(hwnd);

            using var background = new BrushScope(CreateSolidBrush(ToColorRef(Color.FromArgb(12, 18, 22))));
            FillRect(hdc, ref rect, background.Handle);

            DrawHeader(hdc, rect, state);
            DrawDiagnostics(hdc, rect, state);
            DrawPanels(hdc, rect, state);
        }
        finally
        {
            EndPaint(hwnd, ref ps);
        }
    }

    private static void DrawHeader(IntPtr hdc, RECT clientRect, AppState state)
    {
        var scale = GetLayoutScale(clientRect);
        var headerMargin = ScaleValue(20, scale);
        var headerTop = headerMargin;
        var headerHeight = ScaleValue(228, scale);
        var headerRight = Math.Max(clientRect.left + ScaleValue(120, scale), clientRect.right - headerMargin);
        var headerRect = new RECT
        {
            left = headerMargin,
            top = headerTop,
            right = headerRight,
            bottom = headerTop + headerHeight
        };

        using var panelBrush = new BrushScope(CreateSolidBrush(ToColorRef(Color.FromArgb(17, 27, 33))));
        RoundRectFill(hdc, headerRect, ScaleValue(24, scale), panelBrush.Handle);

        var badgeRect = new RECT
        {
            left = headerRect.left + ScaleValue(22, scale),
            top = headerRect.top + ScaleValue(20, scale),
            right = headerRect.left + ScaleValue(158, scale),
            bottom = headerRect.top + ScaleValue(50, scale)
        };
        using var badgeBrush = new BrushScope(CreateSolidBrush(ToColorRef(Color.FromArgb(196, 160, 103))));
        RoundRectFill(hdc, badgeRect, ScaleValue(14, scale), badgeBrush.Handle);

        var badgeText = state.Mode == ViewMode.WideGamut ? "Wide View" : "sRGB Ref";
        var title = state.Mode == ViewMode.WideGamut
            ? "Display-P3 缩限观察"
            : "sRGB 参考观察";
        var hint = "1/2/Space 切图   F/F11 全屏   自动刷新 0.5s";
        var description = "宽色域图按 Display-P3 -> 当前显示配置 -> 设备RGB 转换；切到显示器 sRGB 模式后，应更接近参考图。";
        var source = "源: " + state.CurrentSourceProfilePath;
        var profile = "显示配置: " + state.CurrentDisplayProfileDescription;
        var status = "状态: " + state.CurrentPipelineStatus;

        var textLeft = ScaleValue(36, scale);
        var textRight = Math.Max(clientRect.left + ScaleValue(120, scale), clientRect.right - ScaleValue(40, scale));
        DrawTextLine(hdc, badgeText, ScaleValue(14, scale), new RECT { left = badgeRect.left + ScaleValue(12, scale), top = badgeRect.top + ScaleValue(4, scale), right = badgeRect.right - ScaleValue(10, scale), bottom = badgeRect.bottom - ScaleValue(4, scale) }, Color.FromArgb(16, 20, 23), true);
        DrawTextLine(hdc, title, ScaleValue(34, scale), new RECT { left = textLeft, top = ScaleValue(60, scale), right = textRight, bottom = ScaleValue(94, scale) }, Color.FromArgb(237, 245, 243), true);
        DrawTextLine(hdc, description, ScaleValue(18, scale), new RECT { left = textLeft, top = ScaleValue(108, scale), right = textRight, bottom = ScaleValue(132, scale) }, Color.FromArgb(156, 181, 179), false);
        DrawTextLine(hdc, hint, ScaleValue(17, scale), new RECT { left = textLeft, top = ScaleValue(144, scale), right = textRight, bottom = ScaleValue(164, scale) }, Color.FromArgb(255, 215, 102), false);
        DrawTextLine(hdc, source, ScaleValue(17, scale), new RECT { left = textLeft, top = ScaleValue(174, scale), right = textRight, bottom = ScaleValue(194, scale) }, Color.FromArgb(140, 230, 223), false);
        DrawTextLine(hdc, profile, ScaleValue(17, scale), new RECT { left = textLeft, top = ScaleValue(200, scale), right = textRight, bottom = ScaleValue(220, scale) }, Color.FromArgb(140, 230, 223), false);
        DrawTextLine(hdc, status, ScaleValue(17, scale), new RECT { left = textLeft, top = ScaleValue(226, scale), right = textRight, bottom = ScaleValue(246, scale) }, Color.FromArgb(255, 193, 125), false);
    }

    private static void DrawDiagnostics(IntPtr hdc, RECT clientRect, AppState state)
    {
        var scale = GetLayoutScale(clientRect);
        var outerMargin = ScaleValue(40, scale);
        var top = GetDiagnosticsTop(clientRect, scale);
        var cardGap = ScaleValue(18, scale);
        var minCardWidth = ScaleValue(220, scale);
        var cardHeight = ScaleValue(136, scale);
        var titles = new[] { "源", "链路", "状态" };
        var bodies = new[]
        {
            $"{state.CurrentSourceLabel}\n{state.CurrentSourceProfilePath}",
            $"{state.CurrentDisplayModeLabel}\n设备: {state.CurrentMonitorDeviceName}\n显示设置: {state.CurrentWindowsDefaultDisplayProfilePath}\nWCS设备名: {state.CurrentWcsDeviceProfilePath}\nDC: {state.CurrentDeviceContextProfilePath}",
            $"{state.CurrentIntentLabel}\n{state.CurrentPipelineStatus}",
        };
        var bodyColors = new[]
        {
            Color.FromArgb(140, 230, 223),
            Color.FromArgb(140, 230, 223),
            Color.FromArgb(255, 193, 125),
        };

        var availableWidth = Math.Max(1, clientRect.right - clientRect.left - outerMargin * 2);
        var maxColumns = Math.Min(titles.Length, Math.Max(1, (availableWidth + cardGap) / (minCardWidth + cardGap)));
        var columns = Math.Clamp(maxColumns, 1, titles.Length);
        var rows = (int)Math.Ceiling(titles.Length / (double)columns);
        var totalHorizontalGap = cardGap * (columns - 1);
        var cardWidth = Math.Max(1, (availableWidth - totalHorizontalGap) / columns);

        using var cardBrush = new BrushScope(CreateSolidBrush(ToColorRef(Color.FromArgb(16, 26, 31))));
        for (var i = 0; i < titles.Length; i++)
        {
            var row = i / columns;
            var column = i % columns;
            var left = outerMargin + column * (cardWidth + cardGap);
            var cardTop = top + row * (cardHeight + cardGap);
            var rect = new RECT
            {
                left = left,
                top = cardTop,
                right = left + cardWidth,
                bottom = cardTop + cardHeight
            };

            RoundRectFill(hdc, rect, ScaleValue(20, scale), cardBrush.Handle);
            DrawTextBlock(hdc, titles[i], ScaleValue(18, scale), new RECT { left = rect.left + ScaleValue(18, scale), top = rect.top + ScaleValue(14, scale), right = rect.right - ScaleValue(18, scale), bottom = rect.top + ScaleValue(36, scale) }, Color.FromArgb(237, 245, 243), true);
            DrawTextBlock(hdc, bodies[i], ScaleValue(16, scale), new RECT { left = rect.left + ScaleValue(18, scale), top = rect.top + ScaleValue(42, scale), right = rect.right - ScaleValue(18, scale), bottom = rect.bottom - ScaleValue(14, scale) }, bodyColors[i], false);
        }
    }

    private static void DrawPanels(IntPtr hdc, RECT clientRect, AppState state)
    {
        var panels = state.Mode == ViewMode.WideGamut ? state.Wide : state.Reference;
        var scale = GetLayoutScale(clientRect);
        var outerMargin = ScaleValue(40, scale);
        var panelGap = ScaleValue(28, scale);
        var top = GetPanelsTop(clientRect, panels.Length, scale);
        var bottomMargin = ScaleValue(40, scale);
        var minPanelWidth = ScaleValue(120, scale);

        var availableWidth = Math.Max(1, clientRect.right - clientRect.left - outerMargin * 2);
        var availableHeight = Math.Max(1, clientRect.bottom - top - bottomMargin);
        var maxColumns = Math.Min(panels.Length, Math.Max(1, (availableWidth + panelGap) / (minPanelWidth + panelGap)));
        var columns = Math.Clamp(maxColumns, 1, panels.Length);
        var rows = (int)Math.Ceiling(panels.Length / (double)columns);
        var totalHorizontalGap = panelGap * (columns - 1);
        var totalVerticalGap = panelGap * (rows - 1);
        var panelWidth = Math.Max(1, (availableWidth - totalHorizontalGap) / columns);
        var panelHeight = Math.Max(1, Math.Min(panelWidth, (availableHeight - totalVerticalGap) / rows));

        for (var i = 0; i < panels.Length; i++)
        {
            var panel = panels[i];
            var row = i / columns;
            var column = i % columns;
            var panelRect = new RECT
            {
                left = outerMargin + column * (panelWidth + panelGap),
                top = top + row * (panelHeight + panelGap),
                right = outerMargin + column * (panelWidth + panelGap) + panelWidth,
                bottom = top + row * (panelHeight + panelGap) + panelHeight
            };

            DrawPanel(hdc, panelRect, panel);
        }
    }

    private static void DrawPanel(IntPtr hdc, RECT rect, PanelSpec panel)
    {
        var scale = GetLayoutScale(rect);
        using var bgBrush = new BrushScope(CreateSolidBrush(panel.BackgroundColorRef));
        var width = Math.Max(1, rect.right - rect.left);
        var height = Math.Max(1, rect.bottom - rect.top);
        RoundRectFill(hdc, rect, Math.Min(ScaleValue(48, scale), Math.Min(width, height) / 6), bgBrush.Handle);

        var insetX = Math.Max(1, width / 4);
        var insetY = Math.Max(1, height / 4);
        var shapeRect = new RECT
        {
            left = rect.left + insetX,
            top = rect.top + insetY,
            right = rect.right - insetX,
            bottom = rect.bottom - insetY
        };

        using var fgBrush = new BrushScope(CreateSolidBrush(panel.ForegroundColorRef));
        if (panel.Shape == ShapeKind.Circle)
        {
            using var oldBrush = new SelectObjectScope(hdc, fgBrush.Handle);
            using var oldPen = new SelectObjectScope(hdc, GetStockObject(NULL_PEN));
            Ellipse(hdc, shapeRect.left, shapeRect.top, shapeRect.right, shapeRect.bottom);
        }
        else
        {
            RoundRectFill(hdc, shapeRect, Math.Min(ScaleValue(36, scale), Math.Min(shapeRect.right - shapeRect.left, shapeRect.bottom - shapeRect.top) / 5), fgBrush.Handle);
        }
    }

    private static void DrawTextLine(IntPtr hdc, string text, int height, RECT rect, Color color, bool bold)
    {
        using var font = new FontScope(CreateFont(
            -height,
            0,
            0,
            0,
            bold ? FW_BOLD : FW_NORMAL,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            OUT_OUTLINE_PRECIS,
            CLIP_DEFAULT_PRECIS,
            CLEARTYPE_QUALITY,
            DEFAULT_PITCH | FF_DONTCARE,
            "Segoe UI Variable Display"));
        using var oldFont = new SelectObjectScope(hdc, font.Handle);

        SetBkMode(hdc, TRANSPARENT);
        SetTextColor(hdc, ToColorRef(color));
        DrawText(hdc, text, text.Length, ref rect, DT_LEFT | DT_SINGLELINE | DT_VCENTER | DT_END_ELLIPSIS);
    }

    private static void DrawTextBlock(IntPtr hdc, string text, int height, RECT rect, Color color, bool bold)
    {
        using var font = new FontScope(CreateFont(
            -height,
            0,
            0,
            0,
            bold ? FW_BOLD : FW_NORMAL,
            0,
            0,
            0,
            DEFAULT_CHARSET,
            OUT_OUTLINE_PRECIS,
            CLIP_DEFAULT_PRECIS,
            CLEARTYPE_QUALITY,
            DEFAULT_PITCH | FF_DONTCARE,
            "Segoe UI Variable Text"));
        using var oldFont = new SelectObjectScope(hdc, font.Handle);

        SetBkMode(hdc, TRANSPARENT);
        SetTextColor(hdc, ToColorRef(color));
        DrawText(hdc, text, text.Length, ref rect, DT_LEFT | DT_TOP | DT_WORDBREAK | DT_END_ELLIPSIS);
    }

    private static void RoundRectFill(IntPtr hdc, RECT rect, int radius, IntPtr brush)
    {
        using var oldBrush = new SelectObjectScope(hdc, brush);
        using var oldPen = new SelectObjectScope(hdc, GetStockObject(NULL_PEN));
        var width = Math.Max(1, rect.right - rect.left);
        var height = Math.Max(1, rect.bottom - rect.top);
        var clampedRadius = Math.Clamp(radius, 1, Math.Min(width, height) / 2);
        RoundRect(hdc, rect.left, rect.top, rect.right, rect.bottom, clampedRadius, clampedRadius);
    }

    private static uint ToColorRef(Color color) => (uint)(color.R | (color.G << 8) | (color.B << 16));

    private static float GetLayoutScale(RECT rect)
    {
        var width = Math.Max(1, rect.right - rect.left);
        var height = Math.Max(1, rect.bottom - rect.top);
        return Math.Clamp(MathF.Min(width / 1400f, height / 960f), 0.65f, 3.0f);
    }

    private static int ScaleValue(int baseValue, float scale) => Math.Max(1, (int)MathF.Round(baseValue * scale));

    private static int GetDiagnosticsTop(RECT clientRect, float scale)
    {
        var headerTop = ScaleValue(20, scale);
        var headerHeight = ScaleValue(194, scale);
        return headerTop + headerHeight + ScaleValue(20, scale);
    }

    private static int GetDiagnosticsBottom(RECT clientRect, int cardCount, float scale)
    {
        var outerMargin = ScaleValue(40, scale);
        var top = GetDiagnosticsTop(clientRect, scale);
        var gap = ScaleValue(18, scale);
        var minCardWidth = ScaleValue(220, scale);
        var cardHeight = ScaleValue(136, scale);
        var availableWidth = Math.Max(1, clientRect.right - clientRect.left - outerMargin * 2);
        var columns = Math.Clamp(Math.Min(cardCount, Math.Max(1, (availableWidth + gap) / (minCardWidth + gap))), 1, cardCount);
        var rows = (int)Math.Ceiling(cardCount / (double)columns);
        return top + rows * cardHeight + (rows - 1) * gap;
    }

    private static int GetPanelsTop(RECT clientRect, int cardCount, float scale)
    {
        return GetDiagnosticsBottom(clientRect, cardCount, scale) + ScaleValue(42, scale);
    }

    private static float GetInitialWindowScale()
    {
        var dpi = GetDpiForSystemSafe();
        return Math.Max(1f, dpi / 96f);
    }

    private static uint GetDpiForSystemSafe()
    {
        try
        {
            return GetDpiForSystem();
        }
        catch
        {
            return 96;
        }
    }

    private static void TryEnablePerMonitorDpiAwareness()
    {
        try
        {
            _ = SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
        }
    }

    private static RECT GetClientRectOrThrow(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var rect))
        {
            ThrowLastWin32Error("GetClientRect failed");
        }

        return rect;
    }

    private static void ThrowLastWin32Error(string message)
    {
        throw new Win32Exception(Marshal.GetLastWin32Error(), message);
    }

    private sealed class AppState
    {
        public IntPtr Hwnd;
        public IntPtr CurrentMonitor;
        public ViewMode Mode = ViewMode.WideGamut;
        public bool IsFullscreen;
        public IntPtr PreviousStyle;
        public WINDOWPLACEMENT PreviousPlacement = new() { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        public string CurrentDisplayProfileDescription = "读取中";
        public string CurrentDisplayProfilePath = string.Empty;
        public string CurrentWindowsDefaultDisplayProfilePath = "读取中";
        public string CurrentWcsDeviceProfilePath = "读取中";
        public string CurrentDeviceContextProfilePath = "读取中";
        public string CurrentResolvedDisplayProfilePath = "读取中";
        public string CurrentDisplayModeLabel = "等待初始化";
        public string CurrentMonitorDeviceName = "未知";
        public string CurrentSourceProfilePath = "读取中";
        public string CurrentSourceLabel = "Display-P3";
        public string CurrentPipelineStatus = "等待初始化";
        public string CurrentIntentLabel = "Intent: Relative Colorimetric";
        public PanelSpec[] Wide = CreateUnavailablePanels();
        public PanelSpec[] Reference = CreateUnavailablePanels();

        public bool RefreshMonitorProfile()
        {
            var before = GetRefreshFingerprint();
            IntPtr hdc = IntPtr.Zero;

            try
            {
                if (Hwnd == IntPtr.Zero)
                {
                    CurrentDisplayProfileDescription = "窗口未初始化";
                    CurrentDisplayProfilePath = string.Empty;
                    CurrentWindowsDefaultDisplayProfilePath = "未解析";
                    CurrentWcsDeviceProfilePath = "未解析";
                    CurrentDeviceContextProfilePath = "未解析";
                    CurrentResolvedDisplayProfilePath = "未解析";
                    CurrentDisplayModeLabel = "显示器 ICC 未初始化";
                    CurrentMonitorDeviceName = "未知";
                    CurrentSourceProfilePath = "未选择";
                    CurrentPipelineStatus = "窗口尚未创建，无法建立严格色彩链路";
                    SetUnavailablePanels();
                    return before != GetRefreshFingerprint();
                }

                CurrentMonitor = MonitorFromWindow(Hwnd, MONITOR_DEFAULTTONEAREST);
                CurrentMonitorDeviceName = TryGetMonitorDeviceName(CurrentMonitor) ?? "未知";
                hdc = GetDC(Hwnd);
                if (hdc == IntPtr.Zero)
                {
                    CurrentDisplayProfileDescription = "无法获取窗口 DC";
                    CurrentDisplayProfilePath = string.Empty;
                    CurrentWindowsDefaultDisplayProfilePath = TryGetDisplaySettingsDefaultProfile(CurrentMonitorDeviceName) ?? "未解析";
                    CurrentWcsDeviceProfilePath = TryGetWindowsDefaultDisplayProfile(CurrentMonitorDeviceName) ?? "未解析";
                    CurrentDeviceContextProfilePath = "无法获取窗口 DC";
                    CurrentResolvedDisplayProfilePath = "未解析";
                    CurrentDisplayModeLabel = "无法读取显示设备上下文";
                    CurrentPipelineStatus = "无法读取显示设备上下文";
                    SetUnavailablePanels();
                    return before != GetRefreshFingerprint();
                }

                CurrentWindowsDefaultDisplayProfilePath = TryGetDisplaySettingsDefaultProfile(CurrentMonitorDeviceName) ?? "未解析";
                CurrentWcsDeviceProfilePath = TryGetWindowsDefaultDisplayProfile(CurrentMonitorDeviceName) ?? "未解析";
                CurrentDeviceContextProfilePath = TryGetDeviceContextProfilePath(hdc) ?? "未解析";
                CurrentDisplayProfilePath = NormalizeDisplayProfileCandidate(CurrentWindowsDefaultDisplayProfilePath) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(CurrentDisplayProfilePath))
                {
                    CurrentDisplayProfilePath = NormalizeDisplayProfileCandidate(CurrentWcsDeviceProfilePath) ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(CurrentDisplayProfilePath))
                {
                    CurrentDisplayProfilePath = NormalizeDisplayProfileCandidate(CurrentDeviceContextProfilePath) ?? string.Empty;
                }

                if (!string.IsNullOrWhiteSpace(CurrentDisplayProfilePath))
                {
                    CurrentDisplayProfileDescription = CurrentDisplayProfilePath;
                    CurrentDisplayModeLabel = CurrentWindowsDefaultDisplayProfilePath != "未解析"
                        ? "显示设置默认 profile 已加载"
                        : CurrentWcsDeviceProfilePath != "未解析"
                        ? "WCS 设备默认 profile 已加载"
                        : "窗口 DC profile 已加载";
                }
                else
                {
                    CurrentDisplayProfileDescription = "Windows 未暴露显示 profile，按标准 sRGB 解释";
                    CurrentDisplayModeLabel = "未拿到显示设置默认 profile，已回退到标准 sRGB";
                }

                RebuildPanels();
            }
            catch
            {
                CurrentDisplayProfileDescription = "读取显示器 ICC 时出错";
                CurrentDisplayProfilePath = string.Empty;
                CurrentWindowsDefaultDisplayProfilePath = "未解析";
                CurrentWcsDeviceProfilePath = "未解析";
                CurrentDeviceContextProfilePath = "未解析";
                CurrentResolvedDisplayProfilePath = "未解析";
                CurrentDisplayModeLabel = "显示器 ICC 初始化失败";
                CurrentPipelineStatus = "严格色彩链路初始化失败";
                SetUnavailablePanels();
            }
            finally
            {
                if (hdc != IntPtr.Zero)
                {
                    ReleaseDC(Hwnd, hdc);
                }
            }

            return before != GetRefreshFingerprint();
        }

        public void RefreshMonitorProfileIfMonitorChanged()
        {
            if (Hwnd == IntPtr.Zero)
            {
                return;
            }

            var monitor = MonitorFromWindow(Hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero && monitor != CurrentMonitor)
            {
                RefreshMonitorProfile();
            }
        }

        private void RebuildPanels()
        {
            try
            {
                var srgbProfilePath = ResolveStandardSrgbProfilePath();
                if (srgbProfilePath is null)
                {
                    CurrentSourceLabel = "Display-P3";
                    CurrentSourceProfilePath = "未找到";
                    CurrentResolvedDisplayProfilePath = "未解析";
                    CurrentPipelineStatus = "未找到标准 sRGB ICC，无法建立严格变换";
                    SetUnavailablePanels();
                    return;
                }

                var sourceProfilePath = ResolveSourceProfilePath();
                if (sourceProfilePath is null)
                {
                    CurrentSourceLabel = "Display-P3";
                    CurrentSourceProfilePath = "未找到 Display-P3 ICC";
                    CurrentResolvedDisplayProfilePath = string.IsNullOrWhiteSpace(CurrentDisplayProfilePath) ? srgbProfilePath : CurrentDisplayProfilePath;
                    CurrentPipelineStatus = "严格版已启用，但当前机器上没有 Display-P3 ICC；请将 DisplayP3.icc/icm 放到程序目录或系统 color 目录";
                    SetUnavailablePanels();
                    return;
                }

                var displayProfilePath = string.IsNullOrWhiteSpace(CurrentDisplayProfilePath)
                    ? srgbProfilePath
                    : CurrentDisplayProfilePath;
                CurrentResolvedDisplayProfilePath = displayProfilePath;

                using var sourceProfile = OpenProfile(sourceProfilePath);
                using var srgbProfile = OpenProfile(srgbProfilePath);
                using var displayProfile = OpenProfile(displayProfilePath);
                using var sourceToDisplay = CreateTransform(sourceProfile.Handle, displayProfile.Handle);
                using var srgbToDisplay = CreateTransform(srgbProfile.Handle, displayProfile.Handle);

                var endpointColors = new RgbColor[EndpointSpecs.Length];
                for (var i = 0; i < EndpointSpecs.Length; i++)
                {
                    endpointColors[i] = EndpointSpecs[i].Color;
                }

                var wideBackgrounds = TranslateColors(sourceToDisplay.Handle, endpointColors);
                var srgbColors = TranslateColors(srgbToDisplay.Handle, endpointColors);

                var wide = new PanelSpec[EndpointSpecs.Length];
                var reference = new PanelSpec[EndpointSpecs.Length];

                for (var i = 0; i < EndpointSpecs.Length; i++)
                {
                    var shape = EndpointSpecs[i].Shape;
                    wide[i] = new(ToColorRef(wideBackgrounds[i].ToColor()), ToColorRef(srgbColors[i].ToColor()), shape);
                    reference[i] = new(ToColorRef(srgbColors[i].ToColor()), ToColorRef(srgbColors[i].ToColor()), shape);
                }

                Wide = wide;
                Reference = reference;
                CurrentSourceLabel = "Display-P3";
                CurrentSourceProfilePath = sourceProfilePath;
                CurrentPipelineStatus = "严格变换已生效：Display-P3 -> 当前显示器 ICC -> 设备RGB";
            }
            catch (Exception ex)
            {
                CurrentSourceLabel = "Display-P3";
                CurrentPipelineStatus = $"严格色彩变换失败：{ex.Message}";
                SetUnavailablePanels();
            }
        }

        private void SetUnavailablePanels()
        {
            Wide = CreateUnavailablePanels();
            Reference = CreateUnavailablePanels();
        }

        private string GetRefreshFingerprint()
        {
            return string.Join(
                "|",
                CurrentDisplayProfilePath,
                CurrentWindowsDefaultDisplayProfilePath,
                CurrentWcsDeviceProfilePath,
                CurrentDeviceContextProfilePath,
                CurrentResolvedDisplayProfilePath,
                CurrentDisplayModeLabel,
                CurrentMonitorDeviceName,
                CurrentSourceProfilePath,
                CurrentPipelineStatus);
        }
    }

    private readonly record struct PanelSpec(uint BackgroundColorRef, uint ForegroundColorRef, ShapeKind Shape);
    private readonly record struct EndpointSpec(RgbColor Color, ShapeKind Shape);
    private readonly record struct RgbColor(byte R, byte G, byte B)
    {
        public Color ToColor() => Color.FromArgb(R, G, B);
    }

    private enum ViewMode
    {
        WideGamut,
        SrgbReference
    }

    private enum ShapeKind
    {
        RoundRect,
        Circle
    }

    private sealed class BrushScope : IDisposable
    {
        public IntPtr Handle { get; }

        public BrushScope(IntPtr handle) => Handle = handle;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DeleteObject(Handle);
            }
        }
    }

    private sealed class FontScope : IDisposable
    {
        public IntPtr Handle { get; }

        public FontScope(IntPtr handle) => Handle = handle;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                DeleteObject(Handle);
            }
        }
    }

    private sealed class SelectObjectScope : IDisposable
    {
        private readonly IntPtr _hdc;
        private readonly IntPtr _oldObject;

        public SelectObjectScope(IntPtr hdc, IntPtr obj)
        {
            _hdc = hdc;
            _oldObject = SelectObject(hdc, obj);
        }

        public void Dispose()
        {
            if (_oldObject != IntPtr.Zero)
            {
                SelectObject(_hdc, _oldObject);
            }
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    private sealed class ColorProfileScope : IDisposable
    {
        public IntPtr Handle { get; }

        public ColorProfileScope(IntPtr handle) => Handle = handle;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero && !CloseColorProfile(Handle))
            {
                ThrowLastWin32Error("CloseColorProfile failed");
            }
        }
    }

    private sealed class ColorTransformScope : IDisposable
    {
        public IntPtr Handle { get; }

        public ColorTransformScope(IntPtr handle) => Handle = handle;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero && !DeleteColorTransform(Handle))
            {
                ThrowLastWin32Error("DeleteColorTransform failed");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fErase;
        public RECT rcPaint;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fRestore;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public uint length;
        public uint flags;
        public uint showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEXW
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROFILE
    {
        public uint dwType;
        public IntPtr pProfileData;
        public uint cbDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        [MarshalAs(UnmanagedType.Bool)]
        public bool targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)]
        public string viewGdiDeviceName;
    }

    private const uint CS_HREDRAW = 0x0002;
    private const uint CS_VREDRAW = 0x0001;
    private const int CW_USEDEFAULT = unchecked((int)0x80000000);
    private const int SW_SHOW = 5;
    private const uint WS_VISIBLE = 0x10000000;
    private const int COLOR_WINDOW = 5;
    private const int TRANSPARENT = 1;
    private const int FW_NORMAL = 400;
    private const int FW_BOLD = 700;
    private const byte DEFAULT_CHARSET = 1;
    private const uint OUT_OUTLINE_PRECIS = 8;
    private const uint CLIP_DEFAULT_PRECIS = 0;
    private const uint CLEARTYPE_QUALITY = 5;
    private const uint DEFAULT_PITCH = 0;
    private const uint FF_DONTCARE = 0;
    private const uint DT_LEFT = 0x0000;
    private const uint DT_TOP = 0x0000;
    private const uint DT_SINGLELINE = 0x0020;
    private const uint DT_VCENTER = 0x0004;
    private const uint DT_WORDBREAK = 0x0010;
    private const uint DT_END_ELLIPSIS = 0x00008000;
    private const int GWL_STYLE = -16;
    private const int WM_CREATE = 0x0001;
    private const int WM_DESTROY = 0x0002;
    private const int WM_MOVE = 0x0003;
    private const int WM_SIZE = 0x0005;
    private const int WM_PAINT = 0x000F;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_TIMER = 0x0113;
    private const int WM_DPICHANGED = 0x02E0;
    private const int VK_SPACE = 0x20;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_1 = 0x31;
    private const int VK_2 = 0x32;
    private const int VK_F = 0x46;
    private const int VK_F11 = 0x7A;
    private const int VK_NUMPAD1 = 0x61;
    private const int VK_NUMPAD2 = 0x62;
    private const int NULL_PEN = 8;
    private const int IDC_ARROW = 32512;
    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const uint PROFILE_FILENAME = 1;
    private const uint PROFILE_READ = 1;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint OPEN_EXISTING = 3;
    private const int CCHDEVICENAME = 32;
    private const uint INDEX_DONT_CARE = 0;
    private const uint INTENT_RELATIVE_COLORIMETRIC = 1;
    private const uint LCS_sRGB = 0x73524742;
    private const uint BM_BGRTRIPLETS = 0x0004;
    private const uint WCS_PROFILE_MANAGEMENT_SCOPE_SYSTEM_WIDE = 0;
    private const uint WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER = 1;
    private const uint CPT_ICC = 0;
    private const uint CPST_RGB_WORKING_SPACE = 5;
    private const uint QDC_ONLY_ACTIVE_PATHS = 0x00000002;
    private const uint DISPLAYCONFIG_PATH_ACTIVE = 0x00000001;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const int S_OK = 0;
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool UpdateWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetTimer(IntPtr hWnd, uint nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(IntPtr hWnd, uint uIDEvent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, [In] ref PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DrawText(IntPtr hdc, string lpchText, int cchText, ref RECT lprc, uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, [In] ref RECT lprc, IntPtr hbr);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSysColorBrush(int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
    {
        if (IntPtr.Size == 8)
            return GetWindowLongPtr64(hWnd, nIndex);
        return new IntPtr(GetWindowLong32(hWnd, nIndex));
    }

    private static void SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hWnd, nIndex, value);
        else
            SetWindowLong32(hWnd, nIndex, value.ToInt32());
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPlacement(IntPtr hWnd, [In] ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        IntPtr pathInfoArray,
        ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint colorRef);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern bool Ellipse(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int i);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFont(
        int nHeight,
        int nWidth,
        int nEscapement,
        int nOrientation,
        int fnWeight,
        uint fdwItalic,
        uint fdwUnderline,
        uint fdwStrikeOut,
        uint fdwCharSet,
        uint fdwOutputPrecision,
        uint fdwClipPrecision,
        uint fdwQuality,
        uint fdwPitchAndFamily,
        string lpszFace);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetICMProfile(IntPtr hdc, ref uint size, StringBuilder? filename);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenColorProfileW(ref PROFILE pProfile, uint dwDesiredAccess, uint dwShareMode, uint dwCreationMode);

    [DllImport("mscms.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseColorProfile(IntPtr hProfile);

    [DllImport("mscms.dll", SetLastError = true)]
    private static extern IntPtr CreateMultiProfileTransform(
        [In] IntPtr[] pahProfiles,
        uint nProfiles,
        [In] uint[] padwIntent,
        uint nIntents,
        uint dwFlags,
        uint indexPreferredCMM);

    [DllImport("mscms.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteColorTransform(IntPtr hxform);

    [DllImport("mscms.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateBitmapBits(
        IntPtr hColorTransform,
        byte[] pSrcBits,
        uint bmInput,
        uint dwWidth,
        uint dwHeight,
        uint dwInputStride,
        [Out] byte[] pDestBits,
        uint bmOutput,
        uint dwOutputStride,
        IntPtr pfnCallBack,
        IntPtr ulCallbackData);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetStandardColorSpaceProfileW(IntPtr pMachineName, uint dwSCS, StringBuilder? pBuffer, ref uint pcbSize);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsGetDefaultColorProfileSize(
        uint scope,
        string? pDeviceName,
        uint cptColorProfileType,
        uint cpstColorProfileSubType,
        uint dwProfileID,
        ref uint pcbProfileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WcsGetDefaultColorProfile(
        uint scope,
        string? pDeviceName,
        uint cptColorProfileType,
        uint cpstColorProfileSubType,
        uint dwProfileID,
        uint cbProfileName,
        StringBuilder pProfileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    private static extern int ColorProfileGetDisplayDefault(
        uint scope,
        LUID targetAdapterID,
        uint sourceID,
        uint profileType,
        uint profileSubType,
        out IntPtr profileName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static PanelSpec[] CreateUnavailablePanels()
    {
        return
        [
            new(ToColorRef(Color.FromArgb(62, 68, 74)), ToColorRef(Color.FromArgb(62, 68, 74)), ShapeKind.RoundRect),
            new(ToColorRef(Color.FromArgb(78, 84, 90)), ToColorRef(Color.FromArgb(78, 84, 90)), ShapeKind.Circle),
            new(ToColorRef(Color.FromArgb(94, 100, 106)), ToColorRef(Color.FromArgb(94, 100, 106)), ShapeKind.RoundRect),
        ];
    }

    private static string? ResolveStandardSrgbProfilePath()
    {
        uint size = 0;
        GetStandardColorSpaceProfileW(IntPtr.Zero, LCS_sRGB, null, ref size);
        if (size == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)size);
        if (!GetStandardColorSpaceProfileW(IntPtr.Zero, LCS_sRGB, buffer, ref size))
        {
            return null;
        }

        return buffer.ToString();
    }

    private static string? TryGetMonitorDeviceName(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero)
        {
            return null;
        }

        var info = new MONITORINFOEXW { cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(info.szDevice) ? null : info.szDevice;
    }

    private static string? TryGetWindowsDefaultDisplayProfile(string? monitorDeviceName)
    {
        if (string.IsNullOrWhiteSpace(monitorDeviceName))
        {
            return null;
        }

        var currentUser = TryGetWcsDefaultProfile(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, monitorDeviceName);
        if (!string.IsNullOrWhiteSpace(currentUser))
        {
            return NormalizeDisplayProfileCandidate(currentUser);
        }

        var systemWide = TryGetWcsDefaultProfile(WCS_PROFILE_MANAGEMENT_SCOPE_SYSTEM_WIDE, monitorDeviceName);
        return NormalizeDisplayProfileCandidate(systemWide);
    }

    private static string? TryGetDisplaySettingsDefaultProfile(string? monitorDeviceName)
    {
        if (string.IsNullOrWhiteSpace(monitorDeviceName))
        {
            return null;
        }

        if (!TryGetDisplayConfigSourceMapping(monitorDeviceName, out var adapterId, out var sourceId))
        {
            return null;
        }

        var currentUser = TryColorProfileGetDisplayDefault(WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER, adapterId, sourceId);
        if (!string.IsNullOrWhiteSpace(currentUser))
        {
            return NormalizeDisplayProfileCandidate(currentUser);
        }

        var systemWide = TryColorProfileGetDisplayDefault(WCS_PROFILE_MANAGEMENT_SCOPE_SYSTEM_WIDE, adapterId, sourceId);
        return NormalizeDisplayProfileCandidate(systemWide);
    }

    private static bool TryGetDisplayConfigSourceMapping(string monitorDeviceName, out LUID adapterId, out uint sourceId)
    {
        adapterId = default;
        sourceId = 0;

        var result = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount);
        if (result != 0 || pathCount == 0)
        {
            return false;
        }

        var pathSize = Marshal.SizeOf<DISPLAYCONFIG_PATH_INFO>();
        var pathBuffer = Marshal.AllocHGlobal(checked((int)(pathCount * (uint)pathSize)));
        var modeBuffer = Marshal.AllocHGlobal(checked((int)Math.Max(1, modeCount) * 256));
        try
        {
            result = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, pathBuffer, ref modeCount, modeBuffer, IntPtr.Zero);
            if (result != 0)
            {
                return false;
            }

            for (var i = 0; i < pathCount; i++)
            {
                var pathPtr = IntPtr.Add(pathBuffer, i * pathSize);
                var path = Marshal.PtrToStructure<DISPLAYCONFIG_PATH_INFO>(pathPtr);
                if ((path.flags & DISPLAYCONFIG_PATH_ACTIVE) == 0)
                {
                    continue;
                }

                var sourceName = TryGetDisplayConfigSourceName(path.sourceInfo.adapterId, path.sourceInfo.id);
                if (!string.Equals(sourceName, monitorDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                adapterId = path.targetInfo.adapterId;
                sourceId = path.sourceInfo.id;
                return true;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pathBuffer);
            Marshal.FreeHGlobal(modeBuffer);
        }

        return false;
    }

    private static string? TryGetDisplayConfigSourceName(LUID adapterId, uint sourceId)
    {
        var request = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                adapterId = adapterId,
                id = sourceId,
            },
            viewGdiDeviceName = string.Empty,
        };

        var result = DisplayConfigGetDeviceInfo(ref request);
        if (result != 0)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(request.viewGdiDeviceName) ? null : request.viewGdiDeviceName;
    }

    private static string? TryColorProfileGetDisplayDefault(uint scope, LUID adapterId, uint sourceId)
    {
        var hr = ColorProfileGetDisplayDefault(scope, adapterId, sourceId, CPT_ICC, CPST_RGB_WORKING_SPACE, out var profileName);
        if (hr != S_OK || profileName == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(profileName);
        }
        finally
        {
            _ = LocalFree(profileName);
        }
    }

    private static string? TryGetWcsDefaultProfile(uint scope, string monitorDeviceName)
    {
        uint size = 0;
        if (!WcsGetDefaultColorProfileSize(scope, monitorDeviceName, CPT_ICC, CPST_RGB_WORKING_SPACE, 0, ref size) || size == 0)
        {
            return null;
        }

        var buffer = new StringBuilder((int)Math.Max(1, size / sizeof(char)));
        if (!WcsGetDefaultColorProfile(scope, monitorDeviceName, CPT_ICC, CPST_RGB_WORKING_SPACE, 0, size, buffer))
        {
            return null;
        }

        return buffer.ToString();
    }

    private static string? TryGetDeviceContextProfilePath(IntPtr hdc)
    {
        uint size = 0;
        GetICMProfile(hdc, ref size, null);
        if (size == 0)
        {
            return null;
        }

        var builder = new StringBuilder((int)size);
        if (!GetICMProfile(hdc, ref size, builder))
        {
            return null;
        }

        return NormalizeDisplayProfileCandidate(builder.ToString());
    }

    private static string? NormalizeDisplayProfileCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || candidate == "未解析")
        {
            return null;
        }

        if (Path.IsPathRooted(candidate))
        {
            return candidate;
        }

        var colorDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "drivers", "color");
        var combined = Path.Combine(colorDir, candidate);
        return File.Exists(combined) ? combined : candidate;
    }

    private static string? ResolveSourceProfilePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var colorDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "spool", "drivers", "color");
        var candidates = new[]
        {
            "DisplayP3.icc",
            "DisplayP3.icm",
            "Display P3.icc",
            "Display P3.icm",
            "DCI-P3.icc",
            "DCI-P3.icm",
        };

        foreach (var name in candidates)
        {
            var appLocal = Path.Combine(baseDir, name);
            if (File.Exists(appLocal))
            {
                return appLocal;
            }

            var systemWide = Path.Combine(colorDir, name);
            if (File.Exists(systemWide))
            {
                return systemWide;
            }
        }

        return null;
    }

    private static ColorProfileScope OpenProfile(string path)
    {
        var profileText = Marshal.StringToHGlobalUni(path);
        try
        {
            var profile = new PROFILE
            {
                dwType = PROFILE_FILENAME,
                pProfileData = profileText,
                cbDataSize = checked((uint)((path.Length + 1) * sizeof(char))),
            };

            var handle = OpenColorProfileW(ref profile, PROFILE_READ, FILE_SHARE_READ, OPEN_EXISTING);
            if (handle == IntPtr.Zero)
            {
                ThrowLastWin32Error($"OpenColorProfileW failed for {path}");
            }

            return new ColorProfileScope(handle);
        }
        finally
        {
            Marshal.FreeHGlobal(profileText);
        }
    }

    private static ColorTransformScope CreateTransform(IntPtr sourceProfile, IntPtr destinationProfile)
    {
        var profiles = new[] { sourceProfile, destinationProfile };
        var intents = new[] { INTENT_RELATIVE_COLORIMETRIC };
        var handle = CreateMultiProfileTransform(profiles, (uint)profiles.Length, intents, (uint)intents.Length, 0, INDEX_DONT_CARE);
        if (handle == IntPtr.Zero)
        {
            ThrowLastWin32Error("CreateMultiProfileTransform failed");
        }

        return new ColorTransformScope(handle);
    }

    private static RgbColor[] TranslateColors(IntPtr transform, RgbColor[] input)
    {
        var src = new byte[input.Length * 3];
        for (var i = 0; i < input.Length; i++)
        {
            var offset = i * 3;
            src[offset] = input[i].B;
            src[offset + 1] = input[i].G;
            src[offset + 2] = input[i].R;
        }

        var dest = new byte[src.Length];
        if (!TranslateBitmapBits(
            transform,
            src,
            BM_BGRTRIPLETS,
            (uint)input.Length,
            1,
            (uint)src.Length,
            dest,
            BM_BGRTRIPLETS,
            (uint)dest.Length,
            IntPtr.Zero,
            IntPtr.Zero))
        {
            ThrowLastWin32Error("TranslateBitmapBits failed");
        }

        var output = new RgbColor[input.Length];
        for (var i = 0; i < output.Length; i++)
        {
            var offset = i * 3;
            output[i] = new RgbColor(dest[offset + 2], dest[offset + 1], dest[offset]);
        }

        return output;
    }
}

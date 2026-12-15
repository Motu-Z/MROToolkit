using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;
using MROToolkit;
using Screen = System.Windows.Forms.Screen;

namespace MROToolkit.Desktop.Services;

/// <summary>按当前工作区限制窗口尺寸，避免高 DPI/小屏下底部按钮不可达。</summary>
internal static class WindowWorkAreaPolicy
{
    private const string OverlayDisplayKey = "overlay_wpf_display";
    private const string OverlayOffsetXKey = "overlay_wpf_display_x";
    private const string OverlayOffsetYKey = "overlay_wpf_display_y";

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    private enum TaskbarEdge : uint { Left, Top, Right, Bottom }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        internal uint Size;
        internal nint Window;
        internal uint CallbackMessage;
        internal TaskbarEdge Edge;
        internal NativeRect Bounds;
        internal nint Parameter;
    }

    [DllImport("shell32.dll")]
    private static extern nuint SHAppBarMessage(uint message, ref AppBarData data);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    internal static void PositionCompactAtTaskbar(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var bounds)) return;

        const uint getTaskbarPosition = 5;
        var taskbar = new AppBarData { Size = (uint)Marshal.SizeOf<AppBarData>() };
        bool hasTaskbar = SHAppBarMessage(getTaskbarPosition, ref taskbar) != 0
            && taskbar.Edge <= TaskbarEdge.Bottom;
        Screen current = Screen.FromHandle(hwnd);
        Screen target = hasTaskbar
            ? Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(
                taskbar.Bounds.Left, taskbar.Bounds.Top, taskbar.Bounds.Right, taskbar.Bounds.Bottom))
            : Screen.PrimaryScreen ?? current;
        var area = target.WorkingArea;
        if (!hasTaskbar)
        {
            taskbar.Edge = TaskbarEdge.Bottom;
        }
        else
        {
            // Auto-hidden taskbars may be absent from the reported work area.
            var bar = taskbar.Bounds;
            var inset = taskbar.Edge switch
            {
                TaskbarEdge.Left => System.Drawing.Rectangle.FromLTRB(Math.Max(area.Left, bar.Right), area.Top, area.Right, area.Bottom),
                TaskbarEdge.Top => System.Drawing.Rectangle.FromLTRB(area.Left, Math.Max(area.Top, bar.Bottom), area.Right, area.Bottom),
                TaskbarEdge.Right => System.Drawing.Rectangle.FromLTRB(area.Left, area.Top, Math.Min(area.Right, bar.Left), area.Bottom),
                _ => System.Drawing.Rectangle.FromLTRB(area.Left, area.Top, area.Right, Math.Min(area.Bottom, bar.Top))
            };
            if (inset.Width > 0 && inset.Height > 0) area = inset;
        }

        const uint noSizeNoZOrderNoActivate = 0x0001 | 0x0004 | 0x0010;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint dpi = GetDpiForWindow(hwnd);
            int margin = dpi == 0 ? 16 : (int)Math.Round(16 * dpi / 96.0);
            var position = CompactPosition(area, taskbar.Edge, bounds.Right - bounds.Left,
                bounds.Bottom - bounds.Top, margin);
            if (position.X == bounds.Left && position.Y == bounds.Top) break;
            if (!SetWindowPos(hwnd, 0, position.X, position.Y, 0, 0, noSizeNoZOrderNoActivate)) break;

            // Moving between monitors can resize the window during WM_DPICHANGED.
            if (!GetWindowRect(hwnd, out bounds)) break;
        }
    }

    private static (int X, int Y) CompactPosition(System.Drawing.Rectangle area, TaskbarEdge edge,
        int width, int height, int margin)
    {
        int maxX = Math.Max(area.Left, area.Right - width);
        int maxY = Math.Max(area.Top, area.Bottom - height);
        int x = edge == TaskbarEdge.Left ? area.Left + margin : maxX - margin;
        int y = edge == TaskbarEdge.Top ? area.Top + margin : maxY - margin;
        return (Math.Clamp(x, area.Left, maxX), Math.Clamp(y, area.Top, maxY));
    }

    internal static bool IsOverlayPositionVisible(Window window, double left, double top)
    {
        if (left == int.MinValue || top == int.MinValue) return false;
        var transform = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        Point origin = transform.Transform(new Point(left, top));
        return Screen.AllScreens.Any(screen => screen.WorkingArea.Contains((int)origin.X, (int)origin.Y));
    }

    internal static void ClearOverlayPlacement()
    {
        AppConfig.Remove(OverlayDisplayKey);
        AppConfig.Remove(OverlayOffsetXKey);
        AppConfig.Remove(OverlayOffsetYKey);
        AppConfig.Remove("overlay_wpf_left");
        AppConfig.Remove("overlay_wpf_top");
        AppConfig.Flush();
    }

    internal static void ClampOverlayAfterLayout(Window window)
    {
        window.Dispatcher.InvokeAsync(() =>
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
            var area = Screen.FromHandle(hwnd).WorkingArea;
            int x = Math.Clamp(rect.Left, area.Left, Math.Max(area.Left, area.Right - (rect.Right - rect.Left)));
            int y = Math.Clamp(rect.Top, area.Top, Math.Max(area.Top, area.Bottom - (rect.Bottom - rect.Top)));
            if (x != rect.Left || y != rect.Top)
                SetWindowPos(hwnd, 0, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal static void SaveOverlayPlacement(Window window)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return;
        var screen = Screen.FromHandle(hwnd);
        var area = screen.WorkingArea;
        AppConfig.Set(OverlayDisplayKey, screen.DeviceName);
        AppConfig.Set(OverlayOffsetXKey, rect.Left - area.Left);
        AppConfig.Set(OverlayOffsetYKey, rect.Top - area.Top);
    }

    internal static bool RestoreOverlayPlacement(Window window)
    {
        string? display = AppConfig.GetString(OverlayDisplayKey);
        if (string.IsNullOrEmpty(display)) return false;
        Screen? screen = Screen.AllScreens.FirstOrDefault(item => item.DeviceName == display);
        if (screen == null) return false;
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var rect)) return false;

        var area = screen.WorkingArea;
        int x = area.Left + Math.Clamp(AppConfig.Get(OverlayOffsetXKey, 24), 0, Math.Max(0, area.Width - (rect.Right - rect.Left)));
        int y = area.Top + Math.Clamp(AppConfig.Get(OverlayOffsetYKey, 24), 0, Math.Max(0, area.Height - (rect.Bottom - rect.Top)));
        const uint noSizeNoZOrderNoActivate = 0x0001 | 0x0004 | 0x0010;
        if (!SetWindowPos(hwnd, 0, x, y, 0, 0, noSizeNoZOrderNoActivate)) return false;
        ClampOverlayAfterLayout(window);
        return true;
    }

    internal static void ClampOnLoaded(Window window, double minWidth = 360, double minHeight = 320)
    {
        if (window.IsLoaded)
        {
            Clamp(window, minWidth, minHeight);
            return;
        }
        window.Loaded += (_, _) => Clamp(window, minWidth, minHeight);
    }

    internal static void Clamp(Window window, double minWidth = 360, double minHeight = 320)
    {
        try
        {
            Rect work = SystemParameters.WorkArea;
            double maxWidth = Math.Max(minWidth, work.Width - 32);
            double maxHeight = Math.Max(minHeight, work.Height - 32);
            window.MaxWidth = maxWidth;
            window.MaxHeight = maxHeight;
            if (window.Width > maxWidth) window.Width = maxWidth;
            if (window.Height > maxHeight) window.Height = maxHeight;
            if (window.MinWidth > maxWidth) window.MinWidth = maxWidth;
            if (window.MinHeight > maxHeight) window.MinHeight = maxHeight;
        }
        catch
        {
        }
    }
}

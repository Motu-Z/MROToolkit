using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MROToolkit.Desktop.Services;

/// <summary>按 TopLapRGB 的 openInAppWindow 设置打开控制台：优先 Edge/Chrome 无地址栏窗口，失败回退默认浏览器。</summary>
internal static class TopLapRgbConsoleLauncher
{
    private const int WmClose = 0x0010;
    private const string ConsoleWindowTitle = "TopLapRGB";
    private const int WindowTrackTimeoutMs = 8000;
    private static readonly (string ExeName, string[] FallbackRelativePaths)[] AppWindowBrowsers =
    [
        ("msedge.exe", [@"Microsoft\Edge\Application\msedge.exe"]),
        ("chrome.exe", [@"Google\Chrome\Application\chrome.exe"]),
    ];
    private static readonly HashSet<string> BrowserProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "chromium",
        "qqbrowser", "360se", "360chrome", "sogouexplorer", "iexplore",
    };
    private static readonly object OwnedWindowsGate = new();
    private static readonly HashSet<IntPtr> OwnedWindows = new();

    internal static bool Open(string url, bool openInAppWindow, Action<string>? log = null)
    {
        if (openInAppWindow && TryOpenInAppWindow(url, log)) return true;
        return OpenDefaultBrowser(url, log);
    }

    internal static void CloseOwnedWindows()
    {
        IntPtr[] windows;
        lock (OwnedWindowsGate)
        {
            if (OwnedWindows.Count == 0) return;
            windows = new IntPtr[OwnedWindows.Count];
            OwnedWindows.CopyTo(windows);
            OwnedWindows.Clear();
        }
        foreach (IntPtr window in windows)
        {
            try
            {
                if (IsWindow(window) && IsConsoleWindow(window))
                    PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
            }
            catch
            {
            }
        }
    }

    private static bool TryOpenInAppWindow(string url, Action<string>? log)
    {
        foreach (var (exeName, relativePaths) in AppWindowBrowsers)
        {
            string? exePath = FindBrowserExecutable(exeName, relativePaths);
            if (string.IsNullOrEmpty(exePath)) continue;
            try
            {
                HashSet<IntPtr> existing = FindConsoleWindows();
                var psi = new ProcessStartInfo(exePath)
                {
                    UseShellExecute = false,
                };
                psi.ArgumentList.Add($"--app={url}");
                Process.Start(psi);
                _ = Task.Run(() => TrackOwnedConsoleWindow(existing));
                return true;
            }
            catch (Exception ex)
            {
                log?.Invoke($"独立窗口启动失败（{exeName}）：{ex.Message}，将尝试其他浏览器或回退默认浏览器");
            }
        }
        return false;
    }

    private static void TrackOwnedConsoleWindow(HashSet<IntPtr> existing)
    {
        long deadline = Environment.TickCount64 + WindowTrackTimeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            IntPtr found = FindNewConsoleWindow(existing);
            if (found != IntPtr.Zero)
            {
                lock (OwnedWindowsGate) OwnedWindows.Add(found);
                return;
            }
            Thread.Sleep(50);
        }
    }

    private static HashSet<IntPtr> FindConsoleWindows()
    {
        var windows = new HashSet<IntPtr>();
        try
        {
            EnumWindows((window, _) =>
            {
                if (IsConsoleWindow(window)) windows.Add(window);
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
        }
        return windows;
    }

    private static IntPtr FindNewConsoleWindow(HashSet<IntPtr> existing)
    {
        IntPtr found = IntPtr.Zero;
        try
        {
            EnumWindows((window, _) =>
            {
                if (existing.Contains(window) || !IsConsoleWindow(window)) return true;
                found = window;
                return false;
            }, IntPtr.Zero);
        }
        catch
        {
        }
        return found;
    }

    private static bool IsConsoleWindow(IntPtr window)
    {
        if (!IsWindowVisible(window)) return false;
        int length = GetWindowTextLengthW(window);
        if (length <= 0) return false;
        var title = new StringBuilder(length + 1);
        GetWindowTextW(window, title, title.Capacity);
        return IsConsoleTitle(title.ToString()) && IsBrowserWindow(window);
    }

    private static bool IsConsoleTitle(string title)
    {
        string clean = StripZeroWidth(title);
        return clean.Equals(ConsoleWindowTitle, StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith(ConsoleWindowTitle + " - ", StringComparison.OrdinalIgnoreCase)
            || clean.StartsWith(ConsoleWindowTitle + " \u2014 ", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripZeroWidth(string value)
    {
        if (value.IndexOf('\u200B') < 0 && value.IndexOf('\u200C') < 0
            && value.IndexOf('\u200D') < 0 && value.IndexOf('\uFEFF') < 0) return value;
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is not ('\u200B' or '\u200C' or '\u200D' or '\uFEFF')) builder.Append(c);
        }
        return builder.ToString();
    }

    private static bool IsBrowserWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint processId);
        if (processId == 0 || processId == (uint)Environment.ProcessId) return false;
        try
        {
            using Process process = Process.GetProcessById((int)processId);
            return BrowserProcessNames.Contains(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr window, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    private static bool OpenDefaultBrowser(string url, Action<string>? log)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"无法自动打开浏览器：{ex.Message}");
            return false;
        }
    }

    private static string? FindBrowserExecutable(string exeName, string[] relativePaths)
    {
        string registrySubKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var key = root.OpenSubKey(registrySubKey);
                string? value = key?.GetValue(null) as string;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    string candidate = value.Trim().Trim('"');
                    if (File.Exists(candidate)) return candidate;
                }
            }
            catch
            {
                // 注册表不可读时继续尝试常见安装路径
            }
        }

        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ];
        foreach (string baseDir in roots)
        {
            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            foreach (string rel in relativePaths)
            {
                string candidate = Path.Combine(baseDir, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}

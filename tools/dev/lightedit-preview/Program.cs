using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MROToolkit.Desktop;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [STAThread]
    private static void Main(string[] args)
    {
        CultureInfo zh = CultureInfo.GetCultureInfo("zh-CN");
        Thread.CurrentThread.CurrentUICulture = zh;
        Thread.CurrentThread.CurrentCulture = zh;
        CultureInfo.DefaultThreadCurrentUICulture = zh;
        string outDir = args.Length > 0 ? args[0] : Environment.CurrentDirectory;
        Directory.CreateDirectory(outDir);
        App app = new App();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            // 用 UI 探针合成能力位，让编辑器认为后端可用（不碰真实硬件）。
            Type probe = typeof(App).Assembly.GetType("MROToolkit.Desktop.Services.UiProbeRunnerService");
            probe?.GetMethod("TryApplyPreview", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                ?.Invoke(null, new object[] { new string[] { "--ui-probe", "all:settings" } });
            Console.WriteLine("probe applied=" + (probe != null));
        }
        catch (Exception ex)
        {
            Console.WriteLine("probe failed: " + ex.GetType().Name + ": " + ex.Message);
        }
        string which = args.Length > 1 ? args[1] : "all";
        if (which == "all" || which == "lightbar")
        {
            Shoot(outDir, "lightbar-editor", "HidLightbar/Ctrl", "灯条");
        }
        if (which == "all" || which == "logo")
        {
            Shoot(outDir, "logo-editor", "HidLightbar_Logo/Ctrl", "Logo 灯");
        }
        app.Shutdown();
    }

    private static void FixOpacity(DependencyObject node, int depth)
    {
        if (depth > 12)
        {
            return;
        }
        if (node is UIElement element && element.Opacity < 0.999)
        {
            Console.WriteLine("dim " + node.GetType().Name + " opacity=" + element.Opacity + " depth=" + depth);
            element.Opacity = 1.0;
        }
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            FixOpacity(System.Windows.Media.VisualTreeHelper.GetChild(node, i), depth + 1);
        }
    }

    private static void Pump(Dispatcher dispatcher, DispatcherPriority priority)
    {
        dispatcher.Invoke(priority, new Action(() => { }));
    }

    private static void Shoot(string dir, string file, string topic, string title)
    {
        (string Effect, string Name)[] effects =
        {
            ("0", "常亮"), ("1", "呼吸"), ("2", "流光"), ("3", "跑马"), ("4", "彩虹")
        };
        try
        {
            LightEditorWindow window = new LightEditorWindow(topic, title, effects, false, null);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = 80;
            window.Top = 80;
            window.ShowInTaskbar = false;
            window.Topmost = true;
            window.SizeToContent = SizeToContent.WidthAndHeight;
            window.Show();
            Pump(window.Dispatcher, DispatcherPriority.Loaded);
            Pump(window.Dispatcher, DispatcherPriority.ApplicationIdle);

            // 阻止编辑器在无硬件环境下把开关自动改回关闭，并停掉自动下发的定时器。
            Type type = typeof(LightEditorWindow);
            type.GetField("_suppressAutoApply", BindingFlags.Instance | BindingFlags.NonPublic)?.SetValue(window, true);
            if (type.GetField("_applyTimer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(window) is DispatcherTimer timer)
            {
                timer.Stop();
            }
            CheckBox power = window.FindName("PowerCheck") as CheckBox;

            FrameworkElement visual = window.Content as FrameworkElement;
            // 按窗口实际可用宽度重新排版：离屏渲染时首轮测量用的是无限宽，文本不会换行而会被裁掉。
            double available = visual.ActualWidth > 0 ? visual.ActualWidth : 604;
            visual.InvalidateMeasure();
            visual.Measure(new System.Windows.Size(available, double.PositiveInfinity));
            visual.Arrange(new Rect(0, 0, available, visual.DesiredSize.Height));
            visual.UpdateLayout();
            // 无硬件环境下窗口控件处于禁用态（半透明），预览时强制启用并按需求打开开关。
            Console.WriteLine("opacity window=" + window.Opacity + " visual=" + visual.Opacity);
            FixOpacity(visual, 0);
            window.IsEnabled = true;
            visual.IsEnabled = true;
            if (power != null)
            {
                power.IsEnabled = true;
                power.IsHitTestVisible = true;
                power.IsChecked = true;
                power.ApplyTemplate();
                power.InvalidateVisual();
                visual.UpdateLayout();
                Console.WriteLine("power=" + power.IsChecked + " enabled=" + power.IsEnabled + " visualOpacity=" + power.Opacity);
            }
            int width = (int)Math.Ceiling(visual.ActualWidth);
            int height = (int)Math.Ceiling(visual.ActualHeight);
            if (width <= 0 || height <= 0)
            {
                Console.WriteLine("bad content size " + file + " " + width + "x" + height);
                return;
            }
            System.Windows.Media.Imaging.RenderTargetBitmap bitmap =
                new(width * 2, height * 2, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(visual);
            System.Windows.Media.Imaging.PngBitmapEncoder encoder = new();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            string path = Path.Combine(dir, file + ".png");
            using (FileStream fs = File.Create(path))
            {
                encoder.Save(fs);
            }
            Console.WriteLine("saved " + path + " " + width + "x" + height);
            window.Close();
        }
        catch (Exception ex)
        {
            Console.WriteLine("failed " + file + ": " + ex.GetType().Name + ": " + ex.Message);
        }
    }
}

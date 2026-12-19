using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MROToolkit;
using MROToolkit.Display;
using MROToolkit.Desktop.Services;
using MROToolkit.Desktop.Resources;
using Microsoft.Win32;
namespace MROToolkit.Desktop;

public partial class MainWindow : Window
{
    private readonly OriginalStyleWindow? _owner;
    private BackendProbe? _probe;

    // 顶部状态条：值没变就不重设（心跳每 2 秒都会算一次文本/颜色）。
    private string _lastStatusText = string.Empty;
    private string _lastStatusColor = string.Empty;
    private string _lastStatusTip = string.Empty;
    private readonly DispatcherTimer _sensorTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _interactionTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    // 左下角操作提示：停留几秒后恢复版本号显示。
    private readonly DispatcherTimer _statusResetTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string _statusResetText = string.Empty;
    // 性能卡片独立节奏：不跟 2 s 的整页 tick；250 ms 问一次共享快照，只有"快照真的变了"才重画。
    private readonly DispatcherTimer _perfTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
    private SensorSnapshot _lastPerfSnapshot = SensorSnapshot.Empty;
    private long _perfLastPushTick;
    private bool _dark = true;
    private bool _navCollapsed;
    private readonly List<(RoundedBar Bar, TextBlock Value, string Unit)> _cpuMetrics = new();
    private readonly List<(RoundedBar Bar, TextBlock Value, string Unit)> _gpuMetrics = new();
    private RingGauge? _cpuFanRing;
    private RingGauge? _gpuFanRing;
    private TextBlock? _cpuDutyText;
    private TextBlock? _gpuDutyText;
    private TextBlock? _batteryInfoText;
    private TextBlock? _chargeLimitText;
    private TextBlock? _displayBrightnessText;
    private Slider? _displayBrightness;
    private bool _syncingDisplayBrightness;
    private bool _miniledRowAdded;
    private CheckBox? _miniledSwitch;
    private CheckBox? _overdriveSwitch;
    private StackPanel? _displayToggleRow;
    private TextBlock? _miniledLabel;
    private TextBlock? _overdriveLabel;
    private CheckBox? _autoRefresh;
    // 档位标签签名：导入/删除自定义 ICC 后档位数量可能不变、只是名字变了，
    // 只比数量会漏掉重建，所以连标签一起比。
    private string _calibrationOptionSignature = "";
    private bool _syncingCalibrationOptions;
    private readonly List<ToggleButton> _effectOptionButtons = new();
    private readonly Dictionary<string, Slider> _effectSliders = new();
    private Border? _liquidCard;
    private Button? _liquidStatusButton;
    private ComboBox? _liquidPumpCombo;
    private ComboBox? _liquidFanCombo;
    private WaterCoolerCurveCanvas? _liquidCurveCanvas;
    private Slider? _liquidPumpStartSlider;
    private Slider? _liquidPumpTurboSlider;
    private TextBlock? _liquidPumpStartValue;
    private TextBlock? _liquidPumpTurboValue;
    private Button? _liquidCurveApplyButton;
    private bool _liquidSyncing;
    private bool _liquidCurveSyncing;
    private bool _liquidCurveDirty;
    private bool _liquidCurveApplying;
    private Grid? _liquidLightRow;
    private ComboBox? _liquidLightCombo;
    private Button? _liquidLightColorButton;
    private TextBlock? _liquidLightStatus;
    private bool _liquidLightSyncing;
    private readonly Dictionary<string, TextBlock> _effectValues = new();
    private DispatcherTimer? _effectCommitTimer;
    private bool _syncingCalibrationUi;
    private bool? _screenBackendConnected;
    private string _currentEffectMode = "";
    private readonly List<(ToggleButton Button, Func<bool> Get, Action<bool> Set)> _screenFeatures = new();
    private Window? _inlineWindow;
    private bool _wideMaximized;
    private bool _syncingWideBackgroundToggle;
    private bool _switchingToMini;
    private string _activePage = "home";
    private readonly Dictionary<string, long> _pageLastAccess = new() { ["home"] = Environment.TickCount64 };
    private readonly DispatcherTimer _pageEvictionTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private bool _animatingWindow;
    private MROToolkit.Desktop.Pages.SwitchesPageView? _switchesView;
    private Rect _wideRestoreBounds;
    private CheckBox? _chargeLimitSwitch;
    private TextBox? _chargeLow;
    private TextBox? _chargeHigh;
    private TextBlock? _chargeStatus;
    private CheckBox? _chargeExperiment;
    private ChargeGatePinRow? _chargeGatePin;
    private Slider? _chargeSlider;
    private TextBlock? _chargeSliderText;
    private Grid? _chargeSliderRow;
    private readonly List<ToggleButton> _igpuSavingButtons = new();
    private TextBlock? _igpuSavingState;
    private bool _syncingChargeSlider;
    private readonly List<(ToggleButton Button, int Hz)> _displayRefreshButtons = new();
    private string _refreshRatesSignature = "";
    private readonly List<DisplayMode> _displayModes = new();
    private bool _syncingDisplayModes;
    private bool _applyingDisplayParameters;
    private string? _displayModeDevice;
    private int _displayModeRefresh;
    private readonly List<ToggleButton> _batteryModeButtons = new();
    private StackPanel? _batteryModePanel;
    private readonly List<(string Key, Button Button, TextBlock State, string Label)> _quickTileButtons = new();
    private readonly Dictionary<string, bool> _quickTilePending = new();
    private readonly Dictionary<string, long> _quickTilePendingTick = new();
    /// <summary>：每张灯光卡的 150 ms 合并计时器；重建卡片时统一 Stop（避免对已拆掉的卡补发旧值）。</summary>
    private readonly List<DispatcherTimer> _lightCardApplyTimers = new();
    private Window? _inlineLightEditorWindow;
    private readonly List<LightEditorWindow> _inlineLightEditors = new();
    private FrameworkElement? _keyboardCardEditableBody;
    private Button? _keyboardConsoleButton;
    private bool _keyboardSourceSwitching;

    internal MainWindow(OriginalStyleWindow? owner = null, BackendProbe? probe = null)
    {
        InitializeComponent();
        EcTakeoverInteraction.Attach(ControlPages);
        EcTakeoverInteraction.AttachBadge(this, EcReadOnlyBadge);
        UpdateNavItems();
        MROToolkit.Desktop.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        EnsureHomeView();
        _owner = owner;
        _probe = probe;
        MROToolkit.Update.UpdateChecker.UpdateAvailabilityChanged += OnUpdateAvailabilityChanged;
        Closed += (_, _) => MROToolkit.Update.UpdateChecker.UpdateAvailabilityChanged -= OnUpdateAvailabilityChanged;
        Loaded += (_, _) => SetUpdateBadge(MROToolkit.Update.UpdateChecker.HasAvailableUpdate);
        _dark = owner?.IsDark ?? (AppConfig.Get("ui_dark_theme", 1) != 0);
        SourceInitialized += (_, _) =>
        {
            ApplyRoundedWindowChrome(square: false);
            WindowBackdrop.Apply(this);
            ReloadWideBackground();
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(WideWndProc);
            }
        };
        RootContent.Opacity = 1;
        AppTheme.Apply(_dark);
        ApplyDarkTitleBar(_dark);
        ThemeButton.Content = _dark ? WpfStrings.ToggleLightTheme : WpfStrings.ToggleDarkTheme;
        ReloadWideBackground();
        BuildSensorBlocks();
        BuildQuickTiles();
        BuildHomeExtras();
        BuildLiquidCard();
        BuildIgpuSavingControls();
        if (_owner != null)
        {
            _owner.BackendReady += OnBackendReady;
            _owner.WideUiVisibilityChanged += ApplyWideUiVisibilityFromOwner;
        }
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        ApplyPage("home");
        _sensorTimer.Tick += (_, _) => RefreshSensors();
        _perfTimer.Tick += (_, _) => PumpPerfCard();
        IsVisibleChanged += (_, _) => UpdateSensorTimers();
        _interactionTimer.Tick += (_, _) =>
        {
            _interactionTimer.Stop();
            MROToolkit.Desktop.Services.WindowInteractionState.Clear();
            RefreshSensors();
        };
        LocationChanged += (_, _) => NoteWindowInteraction();
        SizeChanged += (_, _) => NoteWindowInteraction();
        PreviewMouseWheel += (_, _) => NoteWindowInteraction();
        StateChanged += (_, _) =>
        {
            OnWideStateChanged();
            UpdateSensorTimers();
            if (WindowState == WindowState.Minimized)
            {
                ReleaseWideMouseCapture();
            }
        };
        Deactivated += (_, _) => ReleaseWideMouseCapture();
        Closing += (_, e) =>
        {
            if (IsVisible && HasPendingInlineFanEdits)
            {
                e.Cancel = MessageBox.Show(this, WpfStrings.FanCurveWindow_xaml_MessageBoxShowthis, "MROToolkit",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes;
            }
        };
        Closed += (_, _) =>
        {
            _sensorTimer.Stop();
            _perfTimer.Stop();
            _pageEvictionTimer.Stop();
            _statusResetTimer.Stop();
            if (_owner != null) _owner.BackendReady -= OnBackendReady;
            ReleasePageView("fan");
            ReleasePageView("custom");
            ReleaseLightingEditors();
            if (_switchingToMini || _owner == null)
            {
                return;
            }
            try
            {
                AppConfig.Set("last_window_mode", "wide");
                AppConfig.Flush();
                _owner.Opacity = 0;
                _owner.ShowInTaskbar = false;
                _owner.Hide();
            }
            catch
            {
            }
        };
        ApplyHomeCapabilities();
        RefreshSensors(initial: true);
        UpdateWideBackendStatus();
        string release = MROToolkit.Desktop.Services.WpfBackend.ReleaseVersion;
        int betaMark = release.LastIndexOf('-');
        string displayVersion = betaMark >= 0 && betaMark + 1 < release.Length
            ? release.Substring(betaMark + 1)
            : release;
        StatusText.Text = "MROToolkit " + displayVersion;
        _statusResetText = StatusText.Text;
        _statusResetTimer.Tick += (_, _) =>
        {
            _statusResetTimer.Stop();
            StatusText.Text = _statusResetText;
        };
        System.ComponentModel.DependencyPropertyDescriptor? statusTextDescriptor =
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        statusTextDescriptor?.AddValueChanged(StatusText, (_, _) => ScheduleStatusReset());
        Loaded += (_, _) => ScheduleStatusReset();
    }

    private void ScheduleStatusReset()
    {
        if (!IsLoaded)
        {
            return;
        }
        _statusResetTimer.Stop();
        if (!string.Equals(StatusText.Text, _statusResetText, StringComparison.Ordinal))
        {
            _statusResetTimer.Start();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyDarkTitleBar(_dark);
    }

    private void OnUpdateAvailabilityChanged(bool available)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetUpdateBadge(available)));
            return;
        }
        SetUpdateBadge(available);
    }

    private void SetUpdateBadge(bool available)
    {
        if (NavUpdateDot != null) NavUpdateDot.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateWideBackendStatus()
    {
        if (WideBackendStatus == null)
        {
            return;
        }
        BackendProbe? probe = _probe ?? _owner?.CurrentBackend;
        bool gcu = probe?.IsGcuConnected == true;
        bool connected = probe?.Connected == true;
        bool reconnecting = probe?.IsReconnecting == true;
        bool nonGcu = probe?.IsNonGcuBackend == true;
        string text;
        string color;
        string tip;
        if (gcu)
        {
            text = WpfStrings.BackendGcuConnected;
            color = "#4ADE80";
            tip = WpfStrings.BackendGcuConnectedTip;
        }
        else if (reconnecting)
        {
            text = WpfStrings.BackendGcuConnecting;
            color = "#F59E0B";
            tip = WpfStrings.BackendGcuConnectingTip;
        }
        else if (WpfBackend.Ip3BackendStatus(probe) is { } ip3)
        {
            text = ip3.Ready ? WpfStrings.BackendNonGcuReady : WpfStrings.BackendNonGcuNotReady;
            color = ip3.Ready ? "#4ADE80" : "#F59E0B";
            tip = ip3.Tip;
        }
        else if (connected || nonGcu)
        {
            // EC/本地后端要靠 ACPIDriver 才能读写；驱动没装时不能显示「已就绪」。
            if (!MROToolkit.Desktop.Services.WpfBackend.AcpiDriverAvailable)
            {
                text = WpfStrings.BackendNonGcuNotReady;
                color = "#F59E0B";
                tip = WpfStrings.L("EC 通道不可用：ACPIDriver（UWACPIDriver）未安装或未加载；安装目录已带驱动，程序会尝试自动安装",
                    "EC channel unavailable: ACPIDriver missing; the app will retry installation");
            }
            else
            {
                text = WpfStrings.BackendNonGcuReady;
                color = "#4ADE80";
                tip = WpfStrings.L("本机后端已就绪（GCU 未连接）", "Local backend ready (GCU not connected)");
            }
        }
        else
        {
            text = WpfStrings.BackendGcuDisconnected;
            color = "#EF4444";
            tip = WpfStrings.BackendGcuDisconnectedTip;
        }
        // 心跳每次都调这里；值没变就不动 UI（避免每 2 秒新建画刷 + 触发布局）。
        if (string.Equals(_lastStatusText, text, StringComparison.Ordinal)
            && string.Equals(_lastStatusColor, color, StringComparison.Ordinal)
            && string.Equals(_lastStatusTip, tip, StringComparison.Ordinal))
        {
            return;
        }
        _lastStatusText = text;
        _lastStatusColor = color;
        _lastStatusTip = tip;
        WideBackendStatus.Text = text;
        WideBackendStatus.Foreground = StatusBrush(color);
        WideBackendStatus.ToolTip = tip;
    }

    private static readonly Dictionary<string, SolidColorBrush> StatusBrushes = new(StringComparer.OrdinalIgnoreCase);

    private static SolidColorBrush StatusBrush(string hex)
    {
        lock (StatusBrushes)
        {
            if (StatusBrushes.TryGetValue(hex, out SolidColorBrush? brush))
            {
                return brush;
            }
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            StatusBrushes[hex] = brush;
            return brush;
        }
    }

    private void NoteWindowInteraction()
    {
        MROToolkit.Desktop.Services.WindowInteractionState.Note();
        _interactionTimer.Stop();
        _interactionTimer.Start();
    }

    private bool SensorViewVisible => IsVisible && WindowState != WindowState.Minimized;

    private void UpdateSensorTimers()
    {
        if (SensorViewVisible && _owner != null)
        {
            _sensorTimer.Start();
            _perfTimer.Start();
        }
        else
        {
            _sensorTimer.Stop();
            _perfTimer.Stop();
        }
    }

    private void RefreshSensors(bool initial = false)
    {
        if (_owner == null || (!initial && !SensorViewVisible)
            || MROToolkit.Desktop.Services.WindowInteractionState.Active)
        {
            return;
        }
        using IDisposable trace = MROToolkit.Desktop.Services.UiTrace.Phase("wide-tick");
        // 宽屏也直接消费共享 ISensorService 快照（ 不再经 WideSensors 读静态字段）；
        //   未连接/异常 ⇒ Empty ⇒ 0，占位显示与原来的 ParseNumber("--") 一致
        SensorSnapshot snapshot;
        using (MROToolkit.Desktop.Services.UiTrace.Phase("wide-snapshot"))
        {
            snapshot = _owner.Services?.Sensors.Read() ?? SensorSnapshot.Empty;
        }

        RefreshPerfCard(snapshot);
        if (_activePage == "fan") _fanView?.UpdateSensors(snapshot);
        // 连接状态可能后变（GCU 服务重连/掉线）⇒ 每次传感器 tick 顺带校正一次屏幕页门控（有缓存，只在变化时改 UI）
        using (MROToolkit.Desktop.Services.UiTrace.Phase("wide-gating"))
        {
            UpdateScreenBackendGating();
        }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("wide-status"))
        {
            UpdateWideBackendStatus();
        }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("wide-home"))
        {
            RefreshHomeExtras();
        }
    }

    /// <summary>
    /// 性能卡片自己的节拍：快照没变就不重画（传感器泵 2.5 s 才换一次值，本地 CPU 温度 0.8 s），
    /// 另外每 3 s 兜一次，保证断开/重连这类"值没变但显示该变"的情况也能跟上。
    /// </summary>
    private void PumpPerfCard()
    {
        if (_owner == null || !SensorViewVisible)
        {
            return;
        }
        SensorSnapshot snapshot = _owner.Services?.Sensors.Read() ?? SensorSnapshot.Empty;
        if (snapshot.Equals(_lastPerfSnapshot) && Environment.TickCount64 - _perfLastPushTick < 3000)
        {
            return;
        }
        RefreshPerfCard(snapshot);
    }

    /// <summary>性能卡片（温度/占用/功耗/频率 + 风扇环 + 占空比）：只跟传感器快照，不跟着整页刷新跑。</summary>
    private void RefreshPerfCard(SensorSnapshot snapshot)
    {
        if (_owner == null || !IsVisible || WindowState == WindowState.Minimized)
        {
            return;
        }
        _lastPerfSnapshot = snapshot;
        _perfLastPushTick = Environment.TickCount64;
        double rpmMax = snapshot.FanRpmMaxForPercent;
        bool hasRpmDenominator = rpmMax > 1;
        double fanMax = hasRpmDenominator ? rpmMax : 5000;
        bool ip3Fan = _probe?.IsIp3Mold == true;
        // 后端不给"转速→百分比"的分母时（如 EC-only 机型）：环形按占空比填充，中心仍显示真实转速。
        // 环形跟随"占空比"（EC/后端给的百分比才是界面文字显示的那个值）；
        //  只有占空比未知时才退回"转速 / 转速上限"，否则会出现"文字 100% 但环形不满"。
        double? cpuFanFraction = ip3Fan ? null : WpfBackend.FanRingFractionFromDuty(snapshot.CpuFanDutyPercent);
        double? gpuFanFraction = ip3Fan ? null : WpfBackend.FanRingFractionFromDuty(snapshot.GpuFanDutyPercent);
        SetMetric(_cpuMetrics, 0, snapshot.CpuTempC, "℃");
        SetMetric(_cpuMetrics, 1, snapshot.CpuUsagePercent, "%");
        SetMetric(_cpuMetrics, 2, snapshot.CpuPowerWatts ?? double.NaN, "W");
        SetMetric(_cpuMetrics, 3, snapshot.CpuFrequencyMhz > 0 ? snapshot.CpuFrequencyMhz : double.NaN, "MHz");
        SetMetric(_gpuMetrics, 0, snapshot.GpuTempC, "℃");
        SetMetric(_gpuMetrics, 1, snapshot.GpuUsagePercent, "%");
        SetMetric(_gpuMetrics, 2, snapshot.GpuPowerWatts ?? double.NaN, "W");
        SetMetric(_gpuMetrics, 3, snapshot.GpuCoreFrequencyMhz, "MHz");
        SetMetric(_gpuMetrics, 4, snapshot.GpuMemoryClockMhz ?? 0, "MHz");
        _cpuFanRing?.SetValue(snapshot.CpuFanRpm, fanMax, "rpm", cpuFanFraction);
        _gpuFanRing?.SetValue(snapshot.GpuFanRpm, fanMax, "rpm", gpuFanFraction);
        bool dutyVisible = !ip3Fan && WpfBackend.FanDutyVisible();
        if (_cpuDutyText != null) _cpuDutyText.Text = dutyVisible ? (WpfStrings.MainWindow_xaml_Text_2 + snapshot.CpuFanDutyPercent + "%") : "";
        if (_gpuDutyText != null) _gpuDutyText.Text = dutyVisible ? (WpfStrings.MainWindow_xaml_Text_2 + snapshot.GpuFanDutyPercent + "%") : "";
    }

    private static void SetMetric(List<(RoundedBar Bar, TextBlock Value, string Unit)> metrics, int index, double value, string unit)
    {
        if (index < 0 || index >= metrics.Count) return;
        (RoundedBar bar, TextBlock text, string _) = metrics[index];
        bar.Animate = true;
        if (double.IsNaN(value))
        {
            bar.SetValue(0, bar.Maximum);
            text.Text = "--";
            return;
        }
        bar.SetValue(value, bar.Maximum);
        text.Text = unit switch
        {
            "W" => value.ToString("0.0") + " W",
            _ => Math.Round(value) + " " + unit
        };
    }

    private static double ParseNumber(string text)
    {
        System.Text.RegularExpressions.Match match =
            System.Text.RegularExpressions.Regex.Match(text, @"[-+]?\d+(?:\.\d+)?");
        return match.Success && double.TryParse(match.Value, out double value) ? value : 0;
    }

    private static string ResolveCpuModel()
    {
        try
        {
            string name = PawnIO.CpuInfo.Name?.Trim() ?? "";
            return name.Length == 0 ? "CPU" : name;
        }
        catch
        {
            return "CPU";
        }
    }

    private static string ResolveGpuModel()
    {
        try
        {
            MROToolkit.Gpu.DgpuIdentity identity = MROToolkit.Gpu.GpuGenerationProvider.Current();
            string name = identity.MarketingName?.Trim() ?? "";
            if (name.Length > 0)
            {
                return name;
            }
            // 核显/无独显机型：DgpuIdentity 没有 MarketingName，从显示适配器注册表补。
            IReadOnlyList<MROToolkit.Gpu.GpuAdapter> adapters = MROToolkit.Gpu.GpuAdapterReader.ReadFromRegistry(out _);
            bool Physical(MROToolkit.Gpu.GpuAdapter a)
                => !string.IsNullOrWhiteSpace(a.Name)
                    && !IsVirtualDisplayName(a.Name)
                    && !a.Name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase);
            MROToolkit.Gpu.GpuAdapter? adapter = adapters.FirstOrDefault(a => a.IsNvidia && Physical(a))
                ?? adapters.FirstOrDefault(a => Physical(a) && a.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                ?? adapters.FirstOrDefault(a => Physical(a) && a.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase))
                // 最后只接受有 PCI VendorId 的物理适配器，不把虚拟屏/串流屏当 GPU。
                ?? adapters.FirstOrDefault(a => Physical(a) && !string.IsNullOrWhiteSpace(a.VendorId));
            string adapterName = adapter?.Name?.Trim() ?? "";
            return adapterName.Length == 0 ? "GPU" : adapterName;
        }
        catch
        {
            return "GPU";
        }
    }

    private static bool IsVirtualDisplayName(string name)
    {
        string value = name.ToLowerInvariant();
        string[] markers =
        {
            "virtual", "usbmmidd", "indirect", "displaylink", "idd",
            "parsec", "sunshine", "spacedesk", "duet", "twomon",
            "air display", "remote", "rdp", "vmware", "virtualbox",
            "hyper-v", "citrix", "splashtop", "basic display"
        };
        foreach (string marker in markers)
        {
            if (value.Contains(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private void BuildSensorBlocks()
    {
        if (SensorBlocksGrid == null) return;
        SensorBlocksGrid.Children.Add(BuildCpuGpuCard("CPU", cpu: true));
        SensorBlocksGrid.Children.Add(BuildCpuGpuCard("GPU", cpu: false));
    }

    private Border BuildCpuGpuCard(string title, bool cpu)
    {
        string model = cpu ? ResolveCpuModel() : ResolveGpuModel();
        TextBlock titleText = new()
        {
            Text = title,
            Style = (Style)FindResource("CardTitle"),
            VerticalAlignment = VerticalAlignment.Center
        };
        TextBlock modelText = new()
        {
            Text = model,
            Style = (Style)FindResource("MutedText"),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = model
        };
        Grid header = new() { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(titleText, 0);
        Grid.SetColumn(modelText, 1);
        header.Children.Add(titleText);
        header.Children.Add(modelText);

        StackPanel left = new() { Width = 140, VerticalAlignment = VerticalAlignment.Center };
        RingGauge ring = new()
        {
            Width = 116,
            Height = 116,
            HorizontalAlignment = HorizontalAlignment.Center,
            // 传感器值是一次一次跳变的，环形跟着平滑走过去，不再硬切。
            Animate = true
        };
        TextBlock duty = new()
        {
            Text = WpfStrings.MainWindow_xaml_Text_3,
            Style = (Style)FindResource("MutedText"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        };
        left.Children.Add(ring);
        left.Children.Add(duty);
        if (cpu)
        {
            _cpuFanRing = ring;
            _cpuDutyText = duty;
            _cpuMetrics.Clear();
        }
        else
        {
            _gpuFanRing = ring;
            _gpuDutyText = duty;
            _gpuMetrics.Clear();
        }

        StackPanel metrics = new() { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        (string Label, double Maximum)[] rows = cpu
            ? new[] { (WpfStrings.SensorTemp, 100.0), (WpfStrings.SensorUsage, 100.0), (WpfStrings.SensorPower, 100.0), (WpfStrings.SensorFrequency, 6000.0) }
            : new[] { (WpfStrings.SensorTemp, 100.0), (WpfStrings.SensorUsage, 100.0), (WpfStrings.SensorPower, 200.0), (WpfStrings.SensorCoreFrequency, 3000.0), (WpfStrings.SensorVramFrequency, 12000.0) };
        List<(RoundedBar Bar, TextBlock Value, string Unit)> target = cpu ? _cpuMetrics : _gpuMetrics;
        foreach ((string label, double maximum) in rows)
        {
            StackPanel metric = new() { Margin = new Thickness(0, 0, 0, 8) };
            Grid rowHeader = new();
            rowHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock name = new() { Text = label, Style = (Style)FindResource("MutedText") };
            TextBlock value = new()
            {
                Text = "--",
                Style = (Style)FindResource("MutedText"),
                TextAlignment = TextAlignment.Right
            };
            Grid.SetColumn(name, 0);
            Grid.SetColumn(value, 1);
            rowHeader.Children.Add(name);
            rowHeader.Children.Add(value);
            RoundedBar bar = new()
            {
                Maximum = maximum,
                Height = 9,
                Margin = new Thickness(0, 5, 0, 0)
            };
            metric.Children.Add(rowHeader);
            metric.Children.Add(bar);
            metrics.Children.Add(metric);
            target.Add((bar, value, ""));
        }

        Grid body = new();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(left, 0);
        Grid.SetColumn(metrics, 1);
        body.Children.Add(left);
        body.Children.Add(metrics);

        Grid root = new();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        Grid.SetRow(body, 1);
        root.Children.Add(header);
        root.Children.Add(body);
        return new Border
        {
            Style = (Style)FindResource("Card"),
            Margin = new Thickness(5, 0, 5, 14),
            MinHeight = 260,
            Child = root
        };
    }

    private void NavToggle_Click(object sender, RoutedEventArgs e)
    {
        _navCollapsed = !_navCollapsed;
        NavColumn.Width = new GridLength(_navCollapsed ? 58 : 196);
        NavPanel.Padding = new Thickness(_navCollapsed ? 6 : 18);
        NavTitle.Visibility = _navCollapsed ? Visibility.Collapsed : Visibility.Visible;
        NavCollapseButton.Content = _navCollapsed ? "»" : "«";
        FontFamily glyphFont = new("Segoe MDL2 Assets");
        FontFamily textFont = (FontFamily)Application.Current.Resources["AppFontFamily"];
        UpdateNavItems();
        SetDockNavContent(NavDockOverlay, _navCollapsed, "\uE8A7", WpfStrings.MainWindow_Text_4, glyphFont, textFont);
        SetDockNavContent(NavDockSettings, _navCollapsed, "\uE713", WpfStrings.InlineOverlayTitle_Text, glyphFont, textFont);
        SetDockNavContent(NavDockSponsor, _navCollapsed, "\uEB51", WpfStrings.MainWindow_Text_3, glyphFont, textFont);
        SetDockNavContent(NavDockDiag, _navCollapsed, "\uE9D9", WpfStrings.MainWindow_Text_2, glyphFont, textFont);
        SetDockNavContent(NavDockExit, _navCollapsed, "\uE7E8", WpfStrings.MainWindow_Text, glyphFont, textFont);
    }

    private void UpdateNavItems()
    {
        FontFamily glyphFont = new("Segoe MDL2 Assets");
        FontFamily textFont = (FontFamily)Application.Current.Resources["AppFontFamily"];
        SetNavContent(NavHome, _navCollapsed, "\uE80F", WpfStrings.NavHome_Content, glyphFont, textFont);
        SetNavContent(NavScreen, _navCollapsed, "\uE7F4", WpfStrings.NavScreen_Content, glyphFont, textFont);
        SetNavContent(NavLighting, _navCollapsed, "\uE706", WpfStrings.TitleText_Text_2, glyphFont, textFont);
        SetNavContent(NavCustom, _navCollapsed, "\uE945", WpfStrings.WideCustomPerformance, glyphFont, textFont);
        Polyline fanCurveIcon = new()
        {
            Points = new PointCollection { new(2, 11), new(5, 11), new(8, 7), new(10.5, 8), new(14, 3) },
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 16,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        fanCurveIcon.SetBinding(Shape.StrokeProperty, new System.Windows.Data.Binding(nameof(Foreground)) { Source = NavFan });
        SetNavContent(NavFan, _navCollapsed, "", WpfStrings.WideFanCurve, glyphFont, textFont, fanCurveIcon);
        SetNavContent(NavSwitches, _navCollapsed, "\uE712", WpfStrings.NavMoreSwitches, glyphFont, textFont);
    }

    private static void SetDockNavContent(Button button, bool collapsed, string glyph, string text, FontFamily glyphFont, FontFamily textFont, FrameworkElement? customIcon = null)
    {
        if (collapsed)
        {
            button.Content = customIcon ?? new TextBlock
            {
                Text = glyph,
                FontFamily = glyphFont,
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            button.FontFamily = textFont;
            button.FontSize = 13;
            button.Padding = new Thickness(0);
            button.Height = 40;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            return;
        }
        StackPanel content = new() { Orientation = Orientation.Horizontal };
        FrameworkElement icon = customIcon ?? new TextBlock
        {
            Text = glyph,
            FontFamily = glyphFont,
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.Margin = new Thickness(0, 0, 10, 0);
        content.Children.Add(icon);
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = textFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        });
        button.Content = content;
        button.FontFamily = textFont;
        button.FontSize = 13;
        button.Padding = new Thickness(12, 10, 12, 10);
        button.Height = double.NaN;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
    }

    private static void SetNavContent(Button button, bool collapsed, string glyph, string text, FontFamily glyphFont, FontFamily textFont, FrameworkElement? icon = null)
    {
        SetDockNavContent(button, collapsed, glyph, text, glyphFont, textFont, icon);
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.ToolTip = collapsed ? text : null;
    }

    private void CompactButton_Click(object sender, RoutedEventArgs e)
    {
        if (_owner != null)
        {
            _switchingToMini = true;
            AppConfig.Set("last_window_mode", "mini");
            AppConfig.Flush();
            _owner.ShowCompactWindow();
            // 先隐藏，若 TTL 内切回宽屏可秒开；超时后再真正销毁渲染。
            Hide();
            _owner.ScheduleWideWindowRelease();
            return;
        }
        StatusText.Text = WpfStrings.MainWindow_xaml_Text_4;
    }

    private void ApplyRoundedWindowChrome(bool square = false)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == 0) return;
            int corner = square ? 1 : 2;
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int transitionsDisabled = 0;
            DwmSetWindowAttribute(hwnd, 3, ref transitionsDisabled, sizeof(int));
        }
        catch
        {
        }
    }

    internal const string DefaultWideBackgroundFileName = "mrotoolkit-wide-overlay.png";

    internal void ReloadWideBackground()
    {
        try
        {
            SyncWideBackgroundToggle();
            string path = AppConfig.GetString("wide_bg_image") ?? "";
            bool enabled = AppConfig.Get("wide_bg_enabled", 1) != 0;
            if (!enabled)
            {
                BackgroundImage.Visibility = Visibility.Collapsed;
                BackgroundScrim.Visibility = Visibility.Collapsed;
                ApplyWideBackgroundColors();
                // 背景关闭：恢复云母（默认开；用户显式选 solid 时 Apply 内部会尊重配置）。
                WindowBackdrop.Apply(this);
                return;
            }
            // 背景图优先：先撤掉本窗口的云母，再显示背景图和遮罩。
            WindowBackdrop.Disable(this);
            BackgroundImage.Source = OriginalStyleWindow.LoadBackgroundBitmap(path, DefaultWideBackgroundFileName);
            BackgroundImage.Opacity = Math.Clamp(AppConfig.Get("wide_bg_opacity", 78), 0, 100) / 100.0;
            OriginalStyleWindow.ApplyBackgroundBlur(BackgroundImage, "wide_bg_blur");
            BackgroundImage.Visibility = Visibility.Visible;
            ApplyWideBackgroundColors();
            ApplyWideBackgroundScrim();
            BackgroundScrim.Visibility = Visibility.Visible;
        }
        catch
        {
        }
    }

    internal static int WideBackgroundScrimPercent => Math.Clamp(AppConfig.Get("wide_bg_scrim", 35), 0, 100);

    internal void ApplyWideBackgroundScrim() => BackgroundScrim.Opacity = WideBackgroundScrimPercent / 100.0;

    private void ApplyWideBackgroundColors()
    {
        RootContent.Background = !_dark && BackgroundImage.Visibility == Visibility.Visible ? Brushes.White : null;
        BackgroundScrim.Fill = _dark ? Brushes.Black : Brushes.White;
    }

    private void SyncWideBackgroundToggle()
    {
        if (WideBackgroundToggle == null)
        {
            return;
        }
        _syncingWideBackgroundToggle = true;
        WideBackgroundToggle.IsChecked = AppConfig.Get("wide_bg_enabled", 1) != 0;
        _syncingWideBackgroundToggle = false;
    }

    private void WideBackgroundToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingWideBackgroundToggle || WideBackgroundToggle == null)
        {
            return;
        }
        AppConfig.Set("wide_bg_enabled", WideBackgroundToggle.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        ReloadWideBackground();
    }

    private bool _displayChangePending;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_owner == null || !IsLoaded || _displayChangePending)
            {
                return;
            }
            _displayChangePending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _displayChangePending = false;
                if (_owner == null || !IsLoaded)
                {
                    return;
                }
                MROToolkit.ScreenGateProbe.Invalidate();
                BuildHomeExtras();
                if (_activePage == "screen" && !_applyingDisplayParameters) BuildDisplayModeOptions();
            }), System.Windows.Threading.DispatcherPriority.Background);
        }));
    }

    private void OnBackendReady()    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _probe = _owner?.CurrentBackend;
            if (_lightingView != null) BuildLightingCards();
            if (_screenView != null) BuildScreenFeatures();
            UpdateScreenBackendGating();
            ApplyHomeCapabilities();
            // 宽屏若在“后端就绪前”打开，充电阈值卡片（含实验行）
            //   当时因能力位读不到而未建；后端就绪后补建一次（不支持机型 Visible=false，不会建）。
            //    只在“卡片还没建且现在支持”时补建，避免每次重连都重建整张电池卡。
            if (_owner != null
                && ((_chargeLimitText == null && _owner.WideChargeLimitVisible)
                    || (_chargeSlider == null && _owner.WideChargeExperimentSupported)
                    || (_autoRefresh == null && _owner.SupportsAutoRefresh)
                    || !_miniledRowAdded))
            {
                BuildHomeExtras();
            }
            UpdateWideBackendStatus();
            RefreshHomeExtras();
        }));
    }

    private async void WideMinimize_Click(object sender, RoutedEventArgs e)
    {
        if (_animatingWindow) return;
        _animatingWindow = true;
        ScaleTransform scale = RootContent.RenderTransform as ScaleTransform ?? new ScaleTransform(1, 1);
        RootContent.RenderTransformOrigin = new Point(0.5, 0.5);
        RootContent.RenderTransform = scale;
        CubicEase ease = new() { EasingMode = EasingMode.EaseIn };
        DoubleAnimation fade = new(0, 0.35, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        DoubleAnimation shrink = new(1, 0.94, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        RootContent.BeginAnimation(OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
        await Task.Delay(140);
        SystemCommands.MinimizeWindow(this);
        _animatingWindow = false;
    }

    private void WideMaximize_Click(object sender, RoutedEventArgs e) => ToggleWideMaximize();

    private void WideClose_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleWideMaximize()
    {
        if (_animatingWindow) return;
        if (!_wideMaximized)
        {
            _wideRestoreBounds = new Rect(Left, Top, ActualWidth, ActualHeight);
            _wideMaximized = true;
            ApplyWideMaximizedChrome(true);
            WindowState = WindowState.Maximized;
        }
        else
        {
            // 原生双击最大化时没有经过本方法；优先使用 WPF 记录的还原边界。
            Rect restore = RestoreBounds;
            if (restore.Width < MinWidth || restore.Height < MinHeight)
            {
                restore = _wideRestoreBounds;
            }
            WindowState = WindowState.Normal;
            if (restore.Width >= MinWidth && restore.Height >= MinHeight)
            {
                Left = restore.Left;
                Top = restore.Top;
                Width = restore.Width;
                Height = restore.Height;
            }
            _wideMaximized = false;
            ApplyWideMaximizedChrome(false);
        }
        if (WideMaxButton != null) WideMaxButton.Content = _wideMaximized ? "❐" : "□";
    }

    private void ApplyWideMaximizedChrome(bool maximized)
    {
        try
        {
            // 工作区策略会把 MaxWidth/MaxHeight 限制为工作区-32；最大化时必须放开，否则右侧/底部永远差 32px。
            if (maximized)
            {
                MaxWidth = double.PositiveInfinity;
                MaxHeight = double.PositiveInfinity;
            }
            else
            {
                Rect work = SystemParameters.WorkArea;
                MaxWidth = Math.Max(MinWidth, work.Width - 32);
                MaxHeight = Math.Max(MinHeight, work.Height - 32);
            }
            if (WideChrome != null)
            {
                WideChrome.CornerRadius = maximized ? new CornerRadius(0) : new CornerRadius(12);
                WideChrome.ResizeBorderThickness = maximized ? new Thickness(0) : new Thickness(6);
            }
            ApplyRoundedWindowChrome(square: maximized);
        }
        catch
        {
        }
    }

    private void AnimateWindowBounds(Rect target)
    {
        _animatingWindow = true;
        TimeSpan duration = TimeSpan.FromMilliseconds(200);
        CubicEase ease = new() { EasingMode = EasingMode.EaseOut };
        DoubleAnimation left = new(target.Left, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        DoubleAnimation top = new(target.Top, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        DoubleAnimation width = new(target.Width, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        DoubleAnimation height = new(target.Height, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        left.Completed += (_, _) =>
        {
            Left = target.Left;
            Top = target.Top;
            Width = target.Width;
            Height = target.Height;
            BeginAnimation(LeftProperty, null);
            BeginAnimation(TopProperty, null);
            BeginAnimation(WidthProperty, null);
            BeginAnimation(HeightProperty, null);
            _animatingWindow = false;
        };
        BeginAnimation(LeftProperty, left);
        BeginAnimation(TopProperty, top);
        BeginAnimation(WidthProperty, width);
        BeginAnimation(HeightProperty, height);
    }

    private static void ReleaseWideMouseCapture()
    {
        try
        {
            Mouse.Capture(null);
        }
        catch
        {
        }
    }

    private void OnWideStateChanged()
    {
        if (WindowState == WindowState.Maximized)
        {
            if (_wideRestoreBounds.Width < MinWidth || _wideRestoreBounds.Height < MinHeight)
            {
                _wideRestoreBounds = RestoreBounds;
            }
            _wideMaximized = true;
            ApplyWideMaximizedChrome(true);
            if (WideMaxButton != null) WideMaxButton.Content = "❐";
        }
        else if (WindowState == WindowState.Normal)
        {
            _wideMaximized = false;
            ApplyWideMaximizedChrome(false);
            if (WideMaxButton != null) WideMaxButton.Content = "□";
            RootContent.Opacity = 1;
            if (RootContent.RenderTransform is ScaleTransform scale)
            {
                scale.ScaleX = 1;
                scale.ScaleY = 1;
            }
        }
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _dark = !_dark;
        AppConfig.Set("ui_dark_theme", _dark ? 1 : 0);
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Flush();
        if (_owner != null)
        {
            _owner.ApplyThemeFromSettings(_dark);
        }
        else
        {
            ApplyThemeFromOwner(_dark);
        }
        StatusText.Text = "MROToolkit · " + (_dark ? WpfStrings.DarkTheme : WpfStrings.LightTheme) + WpfStrings.ThemeWord;
    }

    internal void ApplyThemeFromOwner(bool dark)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ApplyThemeFromOwner(dark)));
            return;
        }
        _dark = dark;
        AppTheme.Apply(_dark);
        ApplyDarkTitleBar(_dark);
        ThemeButton.Content = _dark ? WpfStrings.ToggleLightTheme : WpfStrings.ToggleDarkTheme;
        ApplyWideBackgroundColors();
    }

    private void AccentButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string text)
        {
            Color color = (Color)ColorConverter.ConvertFromString(text);
            Application.Current.Resources["AccentBrush"] = new SolidColorBrush(color);
            Application.Current.Resources["AccentColor"] = color;
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_5 + text;
        }
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string page)
        {
            if (page == "custom" && _activePage != "custom")
                OpenCustomPerformancePage();
            else
                ApplyPage(page);
        }
    }

    private void EnsureSwitchesView()
    {
        if (_switchesView != null)
        {
            return;
        }
        _switchesView = new MROToolkit.Desktop.Pages.SwitchesPageView();
        _switchesView.SwitchRequested += SetMoreSwitchAsync;
        _switchesView.SleepScopeChanged += SetMoreSwitchSleepScope;
        SwitchesHost.Content = _switchesView;
    }

    private void ApplyPage(string page)
    {
        _activePage = page;
        _pageLastAccess[page] = Environment.TickCount64;
        if (page == "home") EnsureHomeView();
        else if (page == "screen")
        {
            EnsureScreenView();
            BuildDisplayModeOptions();
        }
        else if (page == "lighting") EnsureLightingView();
        else if (page == "custom") EnsureCustomView();
        else if (page == "fan") EnsureFanView();
        else if (page == "switches")
        {
            EnsureSwitchesView();
            RefreshMoreSwitches();
        }
        // 切到屏幕页时立即按连接状态门控一次（页面按需创建时 BuildScreenControls 也会做）
        if (page == "screen") UpdateScreenBackendGating();
        if (page is "custom" or "fan") RefreshCustomModeEditor();
        if (page == "custom") RefreshCustomPageModeSelection();
        if (page == "fan") _fanView?.UpdateSensors(_owner?.Services?.Sensors.Read() ?? SensorSnapshot.Empty);
        HomeHost.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
        ScreenHost.Visibility = page == "screen" ? Visibility.Visible : Visibility.Collapsed;
        LightingHost.Visibility = page == "lighting" ? Visibility.Visible : Visibility.Collapsed;
        CustomHost.Visibility = page == "custom" ? Visibility.Visible : Visibility.Collapsed;
        FanHost.Visibility = page == "fan" ? Visibility.Visible : Visibility.Collapsed;
        SwitchesHost.Visibility = page == "switches" ? Visibility.Visible : Visibility.Collapsed;
        Button[] navs = { NavHome, NavScreen, NavLighting, NavCustom, NavFan, NavSwitches };
        foreach (Button nav in navs)
        {
            bool active = string.Equals(nav.Tag as string, page, StringComparison.Ordinal);
            nav.Background = active ? (Brush)FindResource("ControlBrush") : Brushes.Transparent;
            nav.Foreground = active ? (Brush)FindResource("TextBrush") : (Brush)FindResource("MutedBrush");
        }
        StatusText.Text = page switch
        {
            "home" => WpfStrings.NavHome_Content,
            "screen" => WpfStrings.NavScreen_Content,
            "lighting" => WpfStrings.TitleText_Text_2,
            "custom" => WpfStrings.WideCustomPerformance,
            "fan" => WpfStrings.WideFanCurve,
            "switches" => WpfStrings.NavSwitches_Content,
            _ => WpfStrings.PageStatusReady
        };
    }

    private void EnsureWideSilentTurboButton(bool visible)
    {
        if (visible && HomePerf静音狂暴 == null && HomePerf狂暴.Parent is Panel panel)
        {
            PerformanceModeButton button = new()
            {
                Icon = (Geometry)FindResource("PerformanceSnowflakeIcon"),
                Content = WpfStrings.SilentTurbo,
                Tag = "silentturbo",
                ModeAccentBrush = (Brush)FindResource("PerformanceSilentTurboBrush"),
                Style = (_homeView?.TryFindResource("HomePerfSegment") as Style) ?? (Style)FindResource("SegmentButton")
            };
            button.Click += Mode_Click;
            button.ChangeGpuOverclockAsync = ChangeWideGpuOverclockAsync;
            button.CustomConfigRequested += async (_, _) => await OpenSharedModePageAsync(1);
            int index = panel.Children.IndexOf(HomePerf狂暴);
            panel.Children.Insert(index < 0 ? panel.Children.Count : index, button);
            HomePerf静音狂暴 = button;
        }
        else if (!visible && HomePerf静音狂暴 != null)
        {
            if (HomePerf静音狂暴.Parent is Panel parent) parent.Children.Remove(HomePerf静音狂暴);
            HomePerf静音狂暴 = null;
        }
    }

    private void EnsureWideExtremeButton(bool visible)
    {
        if (visible && HomePerf极致 == null && HomePerf狂暴.Parent is Panel panel)
        {
            PerformanceModeButton button = new()
            {
                Icon = (Geometry)FindResource("PerformanceFlameIcon"),
                Content = WpfStrings.NucExtremeTurbo,
                Tag = "5",
                ModeAccentBrush = (Brush)FindResource("PerformanceExtremeBrush"),
                Style = (_homeView?.TryFindResource("HomePerfSegment") as Style) ?? (Style)FindResource("SegmentButton")
            };
            button.Click += Mode_Click;
            int index = panel.Children.IndexOf(HomePerf狂暴);
            panel.Children.Insert(index < 0 ? panel.Children.Count : index + 1, button);
            HomePerf极致 = button;
        }
        else if (!visible && HomePerf极致 != null)
        {
            if (HomePerf极致.Parent is Panel parent) parent.Children.Remove(HomePerf极致);
            HomePerf极致 = null;
        }
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button)
        {
            return;
        }
        List<ToggleButton> perfButtons = new() { HomePerf静音, HomePerf平衡, HomePerf狂暴, HomePerf自定义 };
        if (WpfBackend.Tongfang30Preview && button.Tag is string previewTag && int.TryParse(previewTag, out int previewMode))
        {
            _owner?.WideSetMode(previewMode);
            return;
        }
        if (HomePerf静音狂暴 != null) perfButtons.Add(HomePerf静音狂暴);
        if (HomePerf极致 != null) perfButtons.Add(HomePerf极致);
        foreach (ToggleButton perfButton in perfButtons)
        {
            perfButton.IsChecked = ReferenceEquals(perfButton, button);
        }
        if (HomePerf静音狂暴 != null && ReferenceEquals(button, HomePerf静音狂暴))
        {
            _owner?.WideSetSilentTurbo();
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_6 + button.Content;
            return;
        }
        if (HomePerf极致 != null && ReferenceEquals(button, HomePerf极致))
        {
            _owner?.WideSetMode(MROToolkit.Desktop.Services.WpfBackend.NucExtremeVisualMode);
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_6 + button.Content;
            return;
        }
        if (ReferenceEquals(button, HomePerf自定义))
        {
            _owner?.WideActivateCustomMode();
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_6 + button.Content;
            return;
        }
        if (ReferenceEquals(button, HomePerf狂暴) && _owner?.WideSilentTurboVisible == true)
        {
            _owner.WideSetMode(1, false);
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_6 + button.Content;
            return;
        }
        if (button.Tag is string text && int.TryParse(text, out int mode))
        {
            _owner?.WideSetMode(mode);
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_6 + button.Content;
        }
    }

    private void Gpu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string text && int.TryParse(text, out int mode))
        {
            // 和小窗走同一个 GpuMode_Click：能力判断、宝龙达/SMU/重启确认由同一后端路径处理。
            _owner?.WideSetGpuMode(mode);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string text && int.TryParse(text, out int hz))
        {
            foreach ((ToggleButton refreshButton, int refreshHz) in _displayRefreshButtons)
            {
                refreshButton.IsChecked = refreshHz == hz;
            }
            _owner?.WideSetRefresh(hz);
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_8 + hz + " Hz";
        }
    }

    private async void QuickTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string key)
        {
            bool ok = _owner != null && await _owner.DashboardCommands.ToggleQuickAsync(key);
            // 状态串走资源；key 的显示名也按当前语言取（英文模式不再拼中文 name）。
            string label = QuickSwitchService.Label(key);
            StatusText.Text = (ok ? WpfStrings.QuickTileToggled : WpfStrings.QuickTileToggleFailed) + label;
        }
    }

    private async Task<bool> SetMoreSwitchAsync(string key, bool on)
    {
        if (_owner == null) return false;
        bool ok;
        try
        {
            ok = await _owner.DashboardCommands.SetQuickAsync(key, on);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[quick-switch] " + key + ": " + ex.Message);
            ok = false;
        }
        StatusText.Text = (ok ? on ? WpfStrings.QuickSwitchedOnPrefix : WpfStrings.QuickSwitchedOffPrefix
            : WpfStrings.MoreSwitchToggleFailed) + QuickSwitchService.DisplayLabel(key);
        return ok;
    }

    private void SetMoreSwitchSleepScope(bool ac)
    {
        if (_owner == null) return;
        _owner.SetSleepScope(ac);
        RefreshMoreSwitches();
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_45 + (ac
            ? WpfStrings.L("插电时", "Plugged in") : WpfStrings.L("离电时", "On battery"));
    }

    private FrameworkElement CreateWideQuickIcon(string key, string glyph)
    {
        return MROToolkit.Desktop.Services.QuickIconFactory.Create(key, glyph);
    }

    private void BuildQuickTiles()
    {
        if (_owner == null || QuickTilesGrid == null)
        {
            return;
        }
        QuickTilesGrid.Children.Clear();
        _quickTileButtons.Clear();
        foreach ((string key, string label, string glyph, bool on) in _owner.WideQuickTiles())
        {
            // 迷你窗目录 label 是硬编码中文；按 key 取当前语言显示名（en-US 下为英文）。
            string displayLabel = QuickSwitchService.Label(key, label);
            FrameworkElement icon = CreateWideQuickIcon(key, glyph);
            TextBlock state = new()
            {
                Text = displayLabel + (on ? " · " + WpfStrings.StateOn : " · " + WpfStrings.StateOff),
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                // 英文标签更长（如 Turn off display · Off）⇒ 允许两行，避免底部磁贴被裁字。
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
                Style = (Style)FindResource("MutedText")
            };
            StackPanel content = new();
            content.Children.Add(icon);
            content.Children.Add(state);
            Button tile = new()
            {
                Style = (Style)FindResource("TileButton"),
                Tag = key,
                Content = content,
                Width = 72,
                Height = 52,
                Margin = new Thickness(3),
                Padding = new Thickness(4, 3, 4, 3),
                ToolTip = QuickSwitchService.Tooltip(key)
            };
            tile.Click += async (_, _) =>
            {
                if (_owner != null)
                {
                    bool previous = _owner.WideQuickTiles().FirstOrDefault(item => item.Key == key).On;
                    _quickTilePending[key] = !previous;
                    _quickTilePendingTick[key] = Environment.TickCount64;
                    RefreshQuickTiles();
                    bool ok = await _owner.WideToggleQuickAsync(key);
                    if (!ok)
                    {
                        _quickTilePending.Remove(key);
                    }
                    RefreshQuickTiles();
                    RefreshIgpuSaving();
                }
            };
            QuickTilesGrid.Children.Add(tile);
            _quickTileButtons.Add((key, tile, state, displayLabel));
        }
        StackPanel customContent = new();
        customContent.Children.Add(new TextBlock
        {
            Text = "\uE710",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        customContent.Children.Add(new TextBlock
        {
            Text = WpfStrings.MainWindow_xaml_Text_9,
            FontSize = 9,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0),
            Style = (Style)FindResource("MutedText")
        });
        Button customTile = new()
        {
            Style = (Style)FindResource("TileButton"),
            Content = customContent,
            Width = 72,
            Height = 52,
            Margin = new Thickness(3),
            Padding = new Thickness(4, 3, 4, 3)
        };
        customTile.Click += (_, _) =>
        {
            _owner?.WideEditQuickTiles();
            BuildQuickTiles();
        };
        QuickTilesGrid.Children.Add(customTile);
        QuickTilesGrid.Columns = Math.Max(1, QuickTilesGrid.Children.Count);
        RefreshQuickTiles();
    }

    private void RefreshMoreSwitches()
    {
        if (_activePage == "switches" && _switchesView != null && _owner != null)
        {
            try
            {
                _switchesView.UpdateGroups(_owner.WideMoreSwitches(), _owner.SleepScopeAc);
            }
            catch (Exception ex)
            {
                Logger.WriteLineIfChanged("wide-switches-error", "[quick-switch] " + ex.Message);
            }
        }
    }

    private void RefreshQuickTiles()
    {
        if (_owner == null)
        {
            return;
        }
        //  只取一次全量状态：这里每一项都要读系统/硬件通道，逐项取会变成 n×n 次
        //    （宽屏曾因此每 3 秒卡 ~0.8 秒）。
        (string Key, string Label, string Glyph, bool On)[] tiles;
        using (MROToolkit.Desktop.Services.UiTrace.Phase("quick-tiles-fetch"))
        {
            tiles = _owner.WideQuickTiles();
        }
        Dictionary<string, bool> states = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string _, string _, bool on) in tiles)
        {
            states[key] = on;
        }
        foreach ((string key, Button button, TextBlock state, string label) in _quickTileButtons)
        {
            bool on = states.TryGetValue(key, out bool tileOn) && tileOn;
            if (_quickTilePending.TryGetValue(key, out bool pending))
            {
                if (on == pending)
                {
                    _quickTilePending.Remove(key);
                    _quickTilePendingTick.Remove(key);
                }
                else if (Environment.TickCount64 - _quickTilePendingTick.GetValueOrDefault(key) < 6000)
                {
                    on = pending;
                }
                else
                {
                    _quickTilePending.Remove(key);
                    _quickTilePendingTick.Remove(key);
                }
            }
            state.Text = label + (on ? " · " + WpfStrings.StateOn : " · " + WpfStrings.StateOff);
            button.BorderBrush = on ? (Brush)FindResource("AccentBrush") : (Brush)FindResource("CardBorderBrush");
            button.BorderThickness = new Thickness(on ? 2 : 1);
            button.Background = on
                ? new SolidColorBrush(Color.FromArgb(0x26, 0x4A, 0x9E, 0xFF))
                : Brushes.Transparent;
        }
    }

    private TextBlock? _bluetoothBatteryText;

    internal void RefreshBluetoothBattery(string text)
    {
        if (_bluetoothBatteryText != null)
        {
            _bluetoothBatteryText.Text = text;
            _bluetoothBatteryText.ToolTip = text;
            _bluetoothBatteryText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _homeView?.SetBluetoothBattery(text);
    }

    private static bool ForceBatterySummaryPreview
    {
        get
        {
#if BATTERY_SUMMARY_PREVIEW
            return true;
#else
            return string.Equals(
                Environment.GetEnvironmentVariable("MROTOOLKIT_FORCE_BATTERY_SUMMARY"),
                "1",
                StringComparison.OrdinalIgnoreCase);
#endif
        }
    }

    private void BuildHomeExtras()
    {
        using var trace = MROToolkit.Desktop.Services.UiTrace.Phase("build-home-extras");
        if (_owner == null)
        {
            return;
        }
        (string info, int mode, string charge) = _owner.WideBattery();
        StackPanel battery = new();
        Grid batteryHeader = new();
        batteryHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        batteryHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        batteryHeader.Children.Add(new TextBlock { Text = WpfStrings.MainWindow_xaml_Text_10, Style = (Style)FindResource("CardTitle") });
        _batteryInfoText = new TextBlock
        {
            Text = info,
            Style = (Style)FindResource("MutedText"),
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = info
        };
        Grid.SetColumn(_batteryInfoText, 1);
        batteryHeader.Children.Add(_batteryInfoText);
        battery.Children.Add(batteryHeader);
        // 本方法可能在后端就绪后补建一次（见 OnBackendReady）⇒ 先清空档位按钮引用，
        //   避免旧的按钮对象留在列表里（RefreshHomeExtras 会按列表回填 IsChecked）。
        _batteryModeButtons.Clear();
        StackPanel modes = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        string[] labels = { WpfStrings.BatteryLong, WpfStrings.BatteryBalanced, WpfStrings.BatteryWorkstation };
        for (int i = 0; i < labels.Length; i++)
        {
            int target = i;
            ToggleButton button = new()
            {
                Content = labels[i],
                Style = (Style)FindResource("SegmentButton"),
                IsChecked = mode == i,
                Margin = new Thickness(0, 0, 6, 0)
            };
            button.Click += (_, _) =>
            {
                foreach (ToggleButton other in _batteryModeButtons)
                {
                    other.IsChecked = ReferenceEquals(other, button);
                }
                _owner?.WideSetBatteryMode(target);
                StatusText.Text = WpfStrings.MainWindow_xaml_Text_11 + labels[target];
            };
            modes.Children.Add(button);
            _batteryModeButtons.Add(button);
        }
        modes.Visibility = _owner.WideBatteryModeVisible ? Visibility.Visible : Visibility.Collapsed;
        _batteryModePanel = modes;
        battery.Children.Add(modes);
        if (_owner.WideChargeLimitVisible)
        {
            _chargeLimitText = new TextBlock { Text = charge, Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap };
            battery.Children.Add(_chargeLimitText);

            (bool limitEnabled, string lowText, string highText, string limitStatus, bool experiment) = _owner.WideChargeLimit();
            _chargeLimitSwitch = new CheckBox { Content = WpfStrings.MainWindow_xaml_Content, Style = (Style)FindResource("HeaderSwitch"), IsChecked = limitEnabled, Margin = new Thickness(0, 8, 8, 0) };
            _chargeLimitSwitch.Click += (_, _) => _owner.WideSetChargeLimitEnabled(_chargeLimitSwitch.IsChecked == true);
            _chargeLow = new TextBox { Text = lowText, Width = 46, Height = 26, Margin = new Thickness(0, 8, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
            _chargeHigh = new TextBox { Text = highText, Width = 46, Height = 26, Margin = new Thickness(0, 8, 6, 0), VerticalContentAlignment = VerticalAlignment.Center };
            Button applyLimit = new() { Content = WpfStrings.MainWindow_xaml_Content_2, Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 8, 0, 0) };
            applyLimit.Click += (_, _) => _owner.WideApplyChargeLimit(_chargeLow.Text, _chargeHigh.Text);
            StackPanel limitRow = new() { Orientation = Orientation.Horizontal };
            limitRow.Children.Add(_chargeLimitSwitch);
            limitRow.Children.Add(new TextBlock { Text = WpfStrings.MainWindow_xaml_Text_12, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 4, 0) });
            limitRow.Children.Add(_chargeLow);
            limitRow.Children.Add(new TextBlock { Text = WpfStrings.MainWindow_xaml_Text_13, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 4, 0) });
            limitRow.Children.Add(_chargeHigh);
            limitRow.Children.Add(applyLimit);
            battery.Children.Add(limitRow);
            _chargeStatus = new TextBlock { Text = limitStatus, Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap };
            battery.Children.Add(_chargeStatus);

            //  （ · 电池实验行能力位门控）：旧实现放在 `if (_owner.WideChargeLimitVisible)`
            //   之外 ⇒ 不支持的机型（非宝龙达白名单 / 10/16/20/30 系 / 无界非 8040 / Gen30）
            //   也会出现「可点但无下发」的控件 ⇒ 现在按能力位创建：不支持就一个控件都不建。
            bool experimentSupported = _owner.WideChargeExperimentSupported;
            if (experimentSupported)
            {
                WrapPanel extraLimitRow = new() { Orientation = Orientation.Horizontal };
                CheckBox experimentBox = new() { Content = WpfStrings.MainWindow_xaml_Content_3, Style = (Style)FindResource("HeaderSwitch"), IsChecked = experiment, Margin = new Thickness(0, 9, 16, 0) };
                experimentBox.Click += (_, _) =>
                {
                    _owner.WideSetChargeExperiment(experimentBox.IsChecked == true);
                    UpdateChargeSliderVisibility();
                };
                _chargeExperiment = experimentBox;
                extraLimitRow.Children.Add(experimentBox);
                (bool sliderOn, _) = _owner.WideBatteryLimitSlider();
                extraLimitRow.Children.Add(CreateChargeGatePinRow(sliderOn));
                battery.Children.Add(extraLimitRow);
            }

            // 「无极限充」滑块只在该能力支持时创建（旧 WinForms 不支持时 RowCount=3、不建滑块行）。
            if (experimentSupported)
            {
                (bool sliderOn, int sliderValue) = _owner.WideBatteryLimitSlider();
                _chargeSlider = new Slider
                {
                    Minimum = 40,
                    Maximum = 100,
                    Value = sliderValue,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    Style = (Style)FindResource("RoundSlider"),
                    Visibility = (sliderOn && WpfBackend.ChargeLimitSliderAllowed) ? Visibility.Visible : Visibility.Collapsed
                };
                _chargeSlider.ValueChanged += (_, _) =>
                {
                    if (_syncingChargeSlider)
                    {
                        return;
                    }
                    _owner.WideSetBatteryLimitSlider((int)Math.Round(_chargeSlider.Value));
                    if (_chargeSliderText != null) _chargeSliderText.Text = (int)Math.Round(_chargeSlider.Value) + "%";
                };
                _chargeSliderText = new TextBlock
                {
                    Text = sliderValue + "%",
                    Style = (Style)FindResource("MutedText"),
                    Width = 46,
                    VerticalAlignment = VerticalAlignment.Center,
                    Visibility = (sliderOn && WpfBackend.ChargeLimitSliderAllowed) ? Visibility.Visible : Visibility.Collapsed
                };
                Grid sliderRow = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = (sliderOn && WpfBackend.ChargeLimitSliderAllowed) ? Visibility.Visible : Visibility.Collapsed };
                _chargeSliderRow = sliderRow;
                sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                sliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_chargeSliderText, 1);
                sliderRow.Children.Add(_chargeSlider);
                sliderRow.Children.Add(_chargeSliderText);
                battery.Children.Add(sliderRow);
            }
        }
        // GCU 没有宝龙达阈值面板，但「无极限充」属于 EC 传输，必须单独显示。
        if (!_owner.WideChargeLimitVisible)
        {
            bool gcuExperiment = _owner.WideChargeExperimentSupported;
            if (gcuExperiment)
            {
                WrapPanel gcuExtraRow = new() { Orientation = Orientation.Horizontal };
                CheckBox gcuExperimentBox = new() { Content = WpfStrings.MainWindow_xaml_Content_3, Style = (Style)FindResource("HeaderSwitch"), IsChecked = _owner.WideBatteryLimitSlider().Toggle, Margin = new Thickness(0, 9, 16, 0) };
                gcuExperimentBox.Click += (_, _) =>
                {
                    _owner.WideSetChargeExperiment(gcuExperimentBox.IsChecked == true);
                    UpdateChargeSliderVisibility();
                };
                _chargeExperiment = gcuExperimentBox;
                gcuExtraRow.Children.Add(gcuExperimentBox);
                (bool gcuSliderOn, _) = _owner.WideBatteryLimitSlider();
                gcuExtraRow.Children.Add(CreateChargeGatePinRow(gcuSliderOn));
                battery.Children.Add(gcuExtraRow);
            }
            if (gcuExperiment)
            {
                (bool gcuSliderOn, int gcuSliderValue) = _owner.WideBatteryLimitSlider();
                _chargeSlider = new Slider { Minimum = 40, Maximum = 100, Value = gcuSliderValue, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), Style = (Style)FindResource("RoundSlider"), Visibility = gcuSliderOn ? Visibility.Visible : Visibility.Collapsed };
                _chargeSlider.ValueChanged += (_, _) =>
                {
                    if (_syncingChargeSlider)
                    {
                        return;
                    }
                    _owner.WideSetBatteryLimitSlider((int)Math.Round(_chargeSlider.Value));
                    if (_chargeSliderText != null) _chargeSliderText.Text = (int)Math.Round(_chargeSlider.Value) + "%";
                };
                _chargeSliderText = new TextBlock { Text = gcuSliderValue + "%", Style = (Style)FindResource("MutedText"), Width = 46, VerticalAlignment = VerticalAlignment.Center, Visibility = gcuSliderOn ? Visibility.Visible : Visibility.Collapsed };
                Grid gcuSliderRow = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = gcuSliderOn ? Visibility.Visible : Visibility.Collapsed };
                _chargeSliderRow = gcuSliderRow;
                gcuSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                gcuSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_chargeSliderText, 1);
                gcuSliderRow.Children.Add(_chargeSlider);
                gcuSliderRow.Children.Add(_chargeSliderText);
                battery.Children.Add(gcuSliderRow);
            }
        }

        _bluetoothBatteryText = new TextBlock
        {
            Style = (Style)FindResource("MutedText"),
            Margin = new Thickness(0, 3, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        UpdateBluetoothBatteryGap();
        RefreshBluetoothBattery(_owner.BluetoothBatterySummary);
        battery.Children.Add(_bluetoothBatteryText);

        Grid batteryLayout = new();
        batteryLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        batteryLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid batteryGlyph = new() { Width = 48, Height = 48 };
        Border batteryBody = new()
        {
            Width = 32,
            Height = 20,
            CornerRadius = new CornerRadius(5),
            BorderBrush = (Brush)FindResource("MutedBrush"),
            BorderThickness = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Child = new Border
            {
                Width = 18,
                Height = 12,
                CornerRadius = new CornerRadius(2),
                Background = (Brush)FindResource("AccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0)
            }
        };
        Border batteryTip = new()
        {
            Width = 4,
            Height = 8,
            CornerRadius = new CornerRadius(2),
            Background = (Brush)FindResource("MutedBrush"),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            // 电池尾部小凸起紧贴电池体，原 4px 间距看起来断开
            Margin = new Thickness(0, 0, 8, 0)
        };
        batteryGlyph.Children.Add(batteryBody);
        batteryGlyph.Children.Add(batteryTip);
        Viewbox batteryIcon = new()
        {
            Width = 48,
            Height = 48,
            Margin = new Thickness(0, 0, 16, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = batteryGlyph
        };
        Grid.SetColumn(battery, 1);
        batteryLayout.Children.Add(batteryIcon);
        batteryLayout.Children.Add(battery);
        BatteryCardHost.Content = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0), Child = batteryLayout };

        (string displayInfo, int currentHz, int maxHz, bool auto, int brightness) = _owner.WideDisplay();
        DisplayInfoText.Text = displayInfo;
        // BuildHomeExtras 会在后端就绪时重建；先清掉上一次的亮度行/自动刷新，避免出现两排亮度。
        DisplayDetailsPanel.Children.Clear();
        _miniledRowAdded = false;
        for (int i = DisplayInfoRow.Children.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(DisplayInfoRow.Children[i], DisplayInfoText))
            {
                DisplayInfoRow.Children.RemoveAt(i);
            }
        }
        BuildRefreshRateButtons(_owner.WideRefreshRates(), currentHz);
        StackPanel brightnessRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        brightnessRow.Children.Add(new TextBlock { Text = WpfStrings.Brightness, Style = (Style)FindResource("MutedText"), Width = 54, VerticalAlignment = VerticalAlignment.Center });
        _displayBrightness = new Slider { Minimum = 0, Maximum = 100, Value = brightness, Width = 220, Style = (Style)FindResource("RoundSlider") };
        _displayBrightness.ValueChanged += (_, _) =>
        {
            int value = (int)Math.Round(_displayBrightness.Value);
            if (_displayBrightnessText != null)
            {
                _displayBrightnessText.Text = value + "%";
            }
            if (!_syncingDisplayBrightness) _owner?.WideSetBrightness(value);
        };
        _displayBrightnessText = new TextBlock { Text = brightness + "%", Style = (Style)FindResource("MutedText"), Width = 46, TextAlignment = TextAlignment.Right };
        brightnessRow.Children.Add(_displayBrightness);
        brightnessRow.Children.Add(_displayBrightnessText);
        _autoRefresh = null;
        if (_owner.SupportsAutoRefresh)
        {
            _autoRefresh = new CheckBox
            {
                Content = WpfStrings.MainWindow_xaml_Content_5,
                Style = (Style)FindResource("HeaderSwitch"),
                IsChecked = auto,
                Margin = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_autoRefresh, 1);
            DisplayInfoRow.Children.Add(_autoRefresh);
            _autoRefresh.Click += (_, _) => _owner?.WideSetAutoRefresh(_autoRefresh.IsChecked == true);
        }
        DisplayDetailsPanel.Children.Add(brightnessRow);
        // MiniLED 分区控光：亮度下面一行，常显（便于核对通道与状态）；不支持时开关置灰并给原因。
        StackPanel miniledRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        TextBlock miniledLabel = new()
        {
            Text = WpfStrings.L("MiniLED 分区控光", "MiniLED local dimming"),
            Style = (Style)FindResource("MutedText"),
            Width = 110,
            VerticalAlignment = VerticalAlignment.Center
        };
        miniledRow.Children.Add(miniledLabel);
        CheckBox miniled = new()
        {
            Content = WpfStrings.L("开启", "On"),
            Style = (Style)FindResource("HeaderSwitch"),
            IsChecked = _owner.MiniledOn,
            IsEnabled = _owner.SupportsMiniled,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        miniled.Click += async (_, _) =>
        {
            bool target = miniled.IsChecked == true;
            bool ok = await _owner.SetMiniledAsync(target);
            if (!ok)
            {
                miniled.IsChecked = _owner.MiniledOn;
            }
        };
        miniledRow.Children.Add(miniled);
        // 分区控光无通道时不占位：后面的 Overdrive 开关要能自动左移。
        TextBlock miniledHint = new()
        {
            Text = string.Empty,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        miniledRow.Children.Add(miniledHint);
        TextBlock overdriveLabel = new()
        {
            Text = "Overdrive",
            Style = (Style)FindResource("MutedText"),
            Margin = new Thickness(22, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        miniledRow.Children.Add(overdriveLabel);
        CheckBox overdrive = new()
        {
            Content = WpfStrings.L("开启", "On"),
            Style = (Style)FindResource("HeaderSwitch"),
            IsChecked = _owner.LcdOverdrive,
            IsEnabled = _owner.SupportsLcdOverdrive,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        overdrive.Click += async (_, _) =>
        {
            if (!_owner.SupportsLcdOverdrive)
            {
                overdrive.IsChecked = _owner.LcdOverdrive;
                return;
            }
            bool target = overdrive.IsChecked == true;
            overdrive.IsEnabled = false;
            try
            {
                bool ok = await _owner.SetOverdriveAsync(target);
                if (!ok)
                {
                    overdrive.IsChecked = _owner.LcdOverdrive;
                }
            }
            finally
            {
                overdrive.IsEnabled = _owner.SupportsLcdOverdrive;
            }
        };
        miniledRow.Children.Add(overdrive);
        TextBlock overdriveHint = new()
        {
            Text = _owner.SupportsLcdOverdrive
                ? string.Empty
                : string.Empty,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0)
        };
        miniledRow.Children.Add(overdriveHint);
        // 分区控光与 Overdrive 各自独立判断：无通道就把整项（标签+开关+提示）一起收起来，
        // 只藏开关会留下一条孤立文字。
        bool miniledRowSupported = _owner.SupportsMiniled;
        bool overdriveRowSupported = _owner.SupportsLcdOverdrive;
        miniledLabel.Visibility = miniledRowSupported ? Visibility.Visible : Visibility.Collapsed;
        miniled.Visibility = miniledRowSupported ? Visibility.Visible : Visibility.Collapsed;
        miniledHint.Visibility = Visibility.Collapsed;
        overdriveLabel.Visibility = overdriveRowSupported ? Visibility.Visible : Visibility.Collapsed;
        overdrive.Visibility = overdriveRowSupported ? Visibility.Visible : Visibility.Collapsed;
        overdriveHint.Visibility = Visibility.Collapsed;
        // 分区控光收起后 Overdrive 左移，不留固定 22px 空位。
        overdriveLabel.Margin = miniledRowSupported ? new Thickness(22, 0, 10, 0) : new Thickness(0, 0, 10, 0);
        miniledRow.Visibility = (miniledRowSupported || overdriveRowSupported) ? Visibility.Visible : Visibility.Collapsed;
        DisplayDetailsPanel.Children.Add(miniledRow);
        _miniledSwitch = miniled;
        _overdriveSwitch = overdrive;
        _miniledRowAdded = true;
        // 刷新时（RefreshHomeExtras）靠这三个字段隐藏；此前从未赋值，隐藏逻辑等于死代码。
        _displayToggleRow = miniledRow;
        _miniledLabel = miniledLabel;
        _overdriveLabel = overdriveLabel;
    }

    private void BuildRefreshRateButtons(int[] rates, int currentHz)
    {
        DisplayRefreshPanel.Children.Clear();
        _displayRefreshButtons.Clear();
        // 固定行高，避免第二行按钮与第一行文字/边框叠在一起。
        DisplayRefreshPanel.ItemHeight = 44;
        DisplayRefreshPanel.ItemWidth = double.NaN;
        _refreshRatesSignature = string.Join(",", rates);
        foreach (int hz in rates)
        {
            int target = hz;
            ToggleButton button = new()
            {
                Content = hz + " Hz",
                Tag = hz.ToString(),
                Style = (Style)FindResource("SegmentButton"),
                IsChecked = Math.Abs(hz - currentHz) <= 2,
                Height = 42,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            button.Click += (_, _) => _owner?.WideSetRefresh(target);
            DisplayRefreshPanel.Children.Add(button);
            _displayRefreshButtons.Add((button, hz));
        }
    }

    private void BuildIgpuSavingControls()
    {
        if (_owner == null || HomeIgpuSavingPanel == null)
        {
            return;
        }
        StackPanel row = new() { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = WpfStrings.MainWindow_xaml_Text_14, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        string[] labels = { WpfStrings.StateOff, WpfStrings.StateOn, WpfStrings.StateAuto };
        string[] modes = { "OFF", "ON", "AUTO" };
        for (int i = 0; i < labels.Length; i++)
        {
            string mode = modes[i];
            ToggleButton button = new() { Content = labels[i], Style = (Style)FindResource("SegmentButton"), Margin = new Thickness(0, 0, 6, 0) };
            button.Click += async (_, _) =>
            {
                foreach (ToggleButton other in _igpuSavingButtons) other.IsChecked = ReferenceEquals(other, button);
                await _owner.WideSetIgpuSavingAsync(mode);
                RefreshIgpuSaving();
            };
            row.Children.Add(button);
            _igpuSavingButtons.Add(button);
        }
        _igpuSavingState = new TextBlock { Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        row.Children.Add(_igpuSavingState);
        HomeIgpuSavingPanel.Children.Add(row);
        HomeIgpuSavingPanel.Visibility = (_owner.WideIgpuSavingSupported || UiQaShowAll.Enabled)
            ? Visibility.Visible : Visibility.Collapsed;
        RefreshIgpuSaving();
    }

    private void RefreshIgpuSaving()
    {
        if (_owner == null || HomeIgpuSavingPanel == null) return;
        bool supported = _owner.WideIgpuSavingSupported || UiQaShowAll.Enabled;
        HomeIgpuSavingPanel.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        int mode = _owner.WideIgpuSavingMode;
        foreach (ToggleButton button in _igpuSavingButtons)
        {
            button.IsEnabled = supported;
        }
        if (_igpuSavingButtons.Count >= 3)
        {
            _igpuSavingButtons[0].IsChecked = mode == 1;
            _igpuSavingButtons[1].IsChecked = mode == 0;
            _igpuSavingButtons[2].IsChecked = mode == 3;
        }
        if (_igpuSavingState != null)
        {
            // 动态状态串（开/关/自动/未知）走资源，中文保持原文。
            _igpuSavingState.Text = supported
                ? mode switch
                {
                    0 => WpfStrings.IgpuSavingCurrentOn,
                    1 => WpfStrings.IgpuSavingCurrentOff,
                    3 => WpfStrings.IgpuSavingCurrentAuto,
                    _ => WpfStrings.IgpuSavingCurrentUnknown
                }
                : WpfStrings.IgpuSavingCurrentUnsupported;
        }
    }

    private void BuildScreenControls()
    {
        if (_owner == null)
        {
            return;
        }
        (bool calibEnabled, _, _) = _owner.WideCalibration();
        ScreenCalibrationToggle.IsChecked = calibEnabled;
        (bool effectEnabled, _, _) = _owner.WideDisplayEffect();
        ScreenEffectToggle.IsChecked = effectEnabled;
        BuildCalibrationOptions();
        BuildEffectOptions();
        BuildScreenFeatures();
        LoadCalibrationSettings();
        _effectCommitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _effectCommitTimer.Tick += async (_, _) =>
        {
            _effectCommitTimer.Stop();
            await CommitEffectProfileAsync();
        };
        BuildEffectEditor();
        // 屏幕页创建后立即按当前后端连接状态做一次门控（未连接 ⇒ 编辑/开关禁用并提示）
        UpdateScreenBackendGating();
    }

    private void BuildDisplayModeOptions()
    {
        if (_screenView == null) return;
        _syncingDisplayModes = true;
        try
        {
            _displayModeDevice = DisplayModeSettings.DeviceName;
            DisplayMode? current = DisplayModeSettings.ReadCurrent(_displayModeDevice);
            _displayModeRefresh = current?.RefreshRate ?? 0;
            _displayModes.Clear();
            _displayModes.AddRange(DisplayModeSettings.ReadAvailable(_displayModeDevice));
            DisplayResolutionCombo.Items.Clear();
            DisplayRefreshCombo.Items.Clear();
            foreach (string resolution in _displayModes
                .Select(mode => $"{mode.Width} × {mode.Height}")
                .Distinct())
                DisplayResolutionCombo.Items.Add(resolution);

            if (current is DisplayMode active)
            {
                string resolution = $"{active.Width} × {active.Height}";
                if (!DisplayResolutionCombo.Items.Contains(resolution))
                    DisplayResolutionCombo.Items.Add(resolution);
                DisplayResolutionCombo.SelectedItem = resolution;
                RefreshDisplayRefreshOptions(active.RefreshRate);
                DisplayParametersHint.Text = WpfStrings.L(
                    $"当前 {active.Width} × {active.Height}，{active.RefreshRate} Hz。切换后需在 15 秒内确认。",
                    $"Current {active.Width} × {active.Height} at {active.RefreshRate} Hz. Confirm changes within 15 seconds.");
            }
            else
            {
                DisplayParametersHint.Text = WpfStrings.L("未能读取当前显示器的显示模式。", "Could not read the current display mode.");
            }
            DisplayScaling scaling = DisplayModeSettings.ReadScaling(_displayModeDevice);
            DisplayDpiCombo.Items.Clear();
            foreach (int preset in scaling.Presets)
                DisplayDpiCombo.Items.Add($"{preset}%");
            if (scaling.CustomPercent is int customDpi)
            {
                DisplayDpiCombo.SelectedIndex = -1;
                DisplayDpiCombo.Text = $"{customDpi}%";
            }
            else if (scaling.PresetPercent is int presetDpi)
            {
                DisplayDpiCombo.SelectedItem = $"{presetDpi}%";
            }
            else
            {
                DisplayDpiCombo.Text = "";
                DisplayDpiCombo.SelectedIndex = -1;
            }
            DisplayDpiCombo.ToolTip = WpfStrings.L("选用当前显示器支持的比例，或输入 100%–500% 的自定义缩放。自定义缩放注销后生效。",
                "Choose a scale supported by this display or enter a custom scale from 100% to 500%. Custom scaling takes effect after signing out.");
            if (scaling.CustomPercent.HasValue)
                DisplayParametersHint.Text = WpfStrings.L("Windows 已配置自定义缩放。切回预设比例后，需注销才能退出自定义缩放。",
                    "Windows custom scaling is configured. Switching back to a preset requires signing out.");
            DisplayParametersApplyButton.IsEnabled = current.HasValue;
        }
        finally
        {
            _syncingDisplayModes = false;
        }
    }

    private void DisplayResolution_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingDisplayModes) RefreshDisplayRefreshOptions(_displayModeRefresh);
    }

    private void RefreshDisplayRefreshOptions(int preferredRate)
    {
        if (DisplayResolutionCombo.SelectedItem is not string resolution) return;
        string[] dimensions = resolution.Split('×', StringSplitOptions.TrimEntries);
        if (dimensions.Length != 2
            || !int.TryParse(dimensions[0], out int width)
            || !int.TryParse(dimensions[1], out int height))
            return;

        DisplayRefreshCombo.Items.Clear();
        int[] rates = _displayModes
            .Where(mode => mode.Width == width && mode.Height == height)
            .Select(mode => mode.RefreshRate)
            .Where(rate => rate > 0 || rate == preferredRate)
            .Distinct()
            .OrderBy(rate => rate)
            .ToArray();
        foreach (int rate in rates)
            DisplayRefreshCombo.Items.Add($"{rate} Hz");
        if (rates.Length > 0)
        {
            int selectedRate = rates.MinBy(rate => Math.Abs(rate - preferredRate));
            DisplayRefreshCombo.SelectedItem = $"{selectedRate} Hz";
        }
    }

    private void DisplayParametersApply_Click(object sender, RoutedEventArgs e)
    {
        if (_applyingDisplayParameters || _displayModeDevice is not string device) return;
        if (!string.Equals(device, DisplayModeSettings.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            BuildDisplayModeOptions();
            DisplayParametersHint.Text = WpfStrings.L("显示器已变更，请重新选择设置。", "The display has changed. Select the settings again.");
            return;
        }

        if (DisplayModeSettings.ReadCurrent(device) is not DisplayMode oldMode
            || DisplayResolutionCombo.SelectedItem is not string resolution
            || DisplayRefreshCombo.SelectedItem is not string refresh
            || !int.TryParse(refresh.Replace("Hz", "", StringComparison.OrdinalIgnoreCase).Trim(), out int refreshRate))
        {
            return;
        }

        string[] dimensions = resolution.Split('×', StringSplitOptions.TrimEntries);
        string dpiText = DisplayDpiCombo.Text.Trim().TrimEnd('%', '％').Trim();
        int? dpiPercent = null;
        if (dpiText.Length > 0)
        {
            if (!int.TryParse(dpiText, out int percent) || percent is < 100 or > 500)
            {
                DisplayParametersHint.Text = WpfStrings.L("请输入 100%–500% 的有效缩放比例。", "Enter a valid scaling value from 100% to 500%.");
                return;
            }
            dpiPercent = percent;
        }
        if (dimensions.Length != 2
            || !int.TryParse(dimensions[0], out int width)
            || !int.TryParse(dimensions[1], out int height))
        {
            return;
        }

        DisplayMode target = new(width, height, refreshRate);
        DisplayScaling scaling = DisplayModeSettings.ReadScaling(device);
        bool usePreset = dpiPercent is int scale && DisplayDpiCombo.SelectedItem is string selectedScale
            && selectedScale == $"{scale}%" && scaling.Presets.Contains(scale);
        bool scaleChanged = dpiPercent.HasValue && (scaling.CustomPercent.HasValue
            ? usePreset || dpiPercent != scaling.CustomPercent
            : !usePreset || dpiPercent != scaling.PresetPercent);
        if (target == oldMode && !scaleChanged) return;
        _applyingDisplayParameters = true;
        string result;
        try
        {
            result = ApplyDisplayParameters(device, oldMode, target, scaling,
                scaleChanged ? dpiPercent : null, usePreset);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[display-settings] " + ex.Message);
            result = WpfStrings.L("应用显示设置失败。", "Could not apply display settings.");
        }
        finally
        {
            _applyingDisplayParameters = false;
        }
        BuildDisplayModeOptions();
        DisplayParametersHint.Text = result;
    }

    private string ApplyDisplayParameters(string device, DisplayMode oldMode, DisplayMode target,
        DisplayScaling scaling, int? dpiPercent, bool usePreset)
    {
        bool changeMode = target != oldMode;
        bool scaleNeedsSignOut = dpiPercent.HasValue && (!usePreset || scaling.CustomPercent.HasValue);
        bool modeApplied = false;
        bool modeSaved = false;
        bool presetApplied = false;
        bool keepChanges = false;
        bool restored = true;
        string result = WpfStrings.L("已恢复原来的显示设置。", "The previous display settings have been restored.");
        try
        {
            if (changeMode)
            {
                if (!DisplayModeSettings.TryTest(device, target) || !DisplayModeSettings.TryApply(device, target, persist: false))
                    return WpfStrings.L("显示器或驱动拒绝了该显示模式。", "The display or graphics driver rejected this mode.");
                modeApplied = true;
            }
            if (dpiPercent is int preset && usePreset && !scaleNeedsSignOut)
            {
                if (!DisplayModeSettings.TrySetPresetDpi(device, preset))
                    throw new InvalidOperationException("Windows rejected the requested display scale.");
                presetApplied = true;
            }
            if (ConfirmDisplayMode(target, dpiPercent, scaleNeedsSignOut, changeMode))
            {
                if (changeMode)
                {
                    if (!DisplayModeSettings.TryApply(device, target, persist: true))
                        throw new InvalidOperationException("Could not persist the display mode.");
                    modeSaved = true;
                    ScreenControl.LastApplyTick = Environment.TickCount64;
                }
                if (scaleNeedsSignOut && dpiPercent is int scale)
                {
                    bool saved;
                    if (usePreset)
                    {
                        presetApplied = DisplayModeSettings.TrySetPresetDpi(device, scale);
                        saved = presetApplied && DisplayModeSettings.TryDisableCustomDpi();
                    }
                    else
                    {
                        saved = DisplayModeSettings.TrySetCustomDpi(scale);
                    }
                    if (!saved) throw new InvalidOperationException("Could not save the display scale.");
                }
                keepChanges = true;
                if (target.RefreshRate != oldMode.RefreshRate && _probe?.Hw?.IsGcuConnected == true)
                    _ = _probe.SwitchRefreshRateAsync(target.RefreshRate);
                result = scaleNeedsSignOut
                    ? WpfStrings.L("缩放设置已保存，注销 Windows 后生效。", "Scaling settings saved. Sign out of Windows to apply them.")
                    : WpfStrings.L("显示设置已确认。", "Display settings confirmed.");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[display-settings] " + ex.Message);
            result = WpfStrings.L("应用显示设置失败，已恢复原来的设置。", "Could not apply display settings. The previous settings were restored.");
        }
        finally
        {
            if (!keepChanges)
            {
                if (modeApplied) restored = DisplayModeSettings.TryApply(device, oldMode, persist: modeSaved);
                if (presetApplied && scaling.PresetPercent is int previousScale)
                    restored &= DisplayModeSettings.TrySetPresetDpi(device, previousScale);
                if (scaling.CustomPercent is int previousCustom && dpiPercent.HasValue)
                    restored &= DisplayModeSettings.TrySetCustomDpi(previousCustom);
            }
        }
        return restored ? result : WpfStrings.L("Windows 未能恢复原来的显示设置。", "Windows could not restore the previous display settings.");
    }

    private bool ConfirmDisplayMode(DisplayMode target, int? dpiPercent, bool scaleNeedsSignOut, bool modeChanges)
    {
        Window dialog = new()
        {
            Owner = this,
            Title = WpfStrings.L("保留显示设置？", "Keep these display settings?"),
            Width = 390,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.ToolWindow,
            Background = (Brush)FindResource("WindowBgBrush"),
            Foreground = (Brush)FindResource("TextBrush"),
            FontFamily = FontFamily
        };
        TextBlock countdown = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) };
        Button keep = new()
        {
            Content = WpfStrings.L("保留更改", "Keep changes"),
            Style = (Style)FindResource("FlatButton"),
            MinWidth = 92
        };
        Button revert = new()
        {
            Content = WpfStrings.L("恢复", "Revert"),
            Style = (Style)FindResource("FlatButton"),
            IsCancel = true,
            MinWidth = 72
        };
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(revert);
        buttons.Children.Add(keep);
        StackPanel content = new() { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock
        {
            Text = $"{target.Width} × {target.Height} · {target.RefreshRate} Hz" + (dpiPercent is int dpi ? $" · {dpi}%" : ""),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        content.Children.Add(countdown);
        content.Children.Add(buttons);
        dialog.Content = content;
        keep.Click += (_, _) => dialog.DialogResult = true;
        revert.Click += (_, _) => dialog.DialogResult = false;
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
        long deadline = Environment.TickCount64 + 15_000;
        void UpdateCountdown()
        {
            int remaining = (int)Math.Max(0, (deadline - Environment.TickCount64 + 999) / 1000);
            countdown.Text = modeChanges
                ? WpfStrings.L($"{remaining} 秒后将恢复之前的显示模式。", $"The previous display mode returns in {remaining} seconds.")
                : WpfStrings.L($"{remaining} 秒内确认保存缩放设置。", $"Confirm the scaling setting within {remaining} seconds.");
            if (scaleNeedsSignOut)
                countdown.Text += WpfStrings.L(" 缩放需注销 Windows 后生效。", " Scaling takes effect after signing out.");
            if (remaining <= 0)
            {
                dialog.DialogResult = false;
            }
        }
        UpdateCountdown();
        timer.Tick += (_, _) => UpdateCountdown();
        dialog.Loaded += (_, _) => timer.Start();
        dialog.Closed += (_, _) => timer.Stop();
        return dialog.ShowDialog() == true && Environment.TickCount64 < deadline;
    }

    /// <summary>自定义 ICC 导入/删除后重建宽屏档位按钮（只刷界面，不下发硬件）。</summary>
    internal void ReloadCalibrationOptions()
    {
        if (_owner == null || ScreenCalibrationOptionsCombo == null)
        {
            return;
        }
        LoadCalibrationSettings();
        BuildCalibrationOptions();
        (bool calibEnabled, _, _) = _owner.WideCalibration();
        ScreenCalibrationToggle.IsChecked = calibEnabled;
    }

    private void BuildCalibrationOptions()
    {
        if (_owner == null) return;
        (_, (string Label, object? Tag)[] options, int selected) = _owner.WideCalibration();
        _calibrationOptionSignature = string.Join("\u0001", options.Select(option => option.Label));
        _syncingCalibrationOptions = true;
        try
        {
            ScreenCalibrationOptionsCombo.Items.Clear();
            for (int index = 0; index < options.Length; index++)
            {
                ScreenCalibrationOptionsCombo.Items.Add(new ComboBoxItem
                {
                    Content = options[index].Label,
                    Tag = index
                });
            }
            ScreenCalibrationOptionsCombo.SelectedIndex = options.Length == 0
                ? -1
                : Math.Clamp(selected, 0, options.Length - 1);
        }
        finally
        {
            _syncingCalibrationOptions = false;
        }
    }

    private void CalibrationOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCalibrationOptions
            || ScreenCalibrationOptionsCombo.SelectedItem is not ComboBoxItem { Tag: int index })
            return;
        _owner?.WideSetCalibrationIndex(index);
    }

    private void BuildEffectOptions()
    {
        if (_owner == null) return;
        ScreenEffectOptionsPanel.Children.Clear();
        _effectOptionButtons.Clear();
        (_, (string Label, object? Tag)[] options, int selected) = _owner.WideDisplayEffect();
        for (int i = 0; i < options.Length; i++)
        {
            int index = i;
            ToggleButton button = new()
            {
                Content = options[i].Label,
                Style = (Style)FindResource("SegmentButton"),
                IsChecked = i == selected,
                Margin = new Thickness(0, 0, 8, 8)
            };
            button.Click += (_, _) =>
            {
                _owner.WideSetDisplayEffectIndex(index);
                foreach (ToggleButton item in _effectOptionButtons) item.IsChecked = ReferenceEquals(item, button);
                BuildEffectEditor();
            };
            _effectOptionButtons.Add(button);
            ScreenEffectOptionsPanel.Children.Add(button);
        }
    }

    private void BuildScreenFeatures()
    {
        if (_owner == null || ScreenFeaturesPanel == null) return;
        ScreenFeaturesPanel.Children.Clear();
        _screenFeatures.Clear();
        ScreenFeaturesCard.Visibility = Visibility.Collapsed;
        AddScreenFeature(WpfStrings.L("显示响应加速", "Display overdrive"), () => _owner.SupportsLcdOverdrive, () => _owner.LcdOverdrive,
            on => _ = _owner.SetLcdOverdriveAsync(on));
        AddScreenFeature(WpfStrings.L("MiniLED 分区控光", "MiniLED local dimming"), () => _owner.SupportsMiniled, () => _owner.MiniledOn,
            on => { if (_owner.MiniledOn != on) _owner.ToggleMiniled(); });
        AddScreenFeature("HDR Color Control", () => _owner.SupportsHdrControl, () => _owner.HdrControlOn,
            on => { if (_owner.HdrControlOn != on) _owner.ToggleHdrControl(); });
        if (_owner.SupportsFhd)
        {
            Button fhd = new()
            {
                Content = WpfStrings.MainWindow_xaml_Content_6,
                Style = (Style)FindResource("FlatButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 8, 8)
            };
            fhd.Click += (_, _) => _owner.ToggleFhd();
            ScreenFeaturesPanel.Children.Add(fhd);
        }
        ScreenFeaturesCard.Visibility = ScreenFeaturesPanel.Children.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddScreenFeature(string label, Func<bool> supported, Func<bool> get, Action<bool> set)
    {
        bool isSupported = false;
        try { isSupported = supported(); } catch { }
        if (!isSupported) return;
        ToggleButton button = new()
        {
            Content = label,
            Style = (Style)FindResource("SegmentButton"),
            IsChecked = get(),
            Margin = new Thickness(0, 0, 8, 8)
        };
        button.Click += (_, _) =>
        {
            try { set(button.IsChecked == true); } catch { }
        };
        ScreenFeaturesPanel.Children.Add(button);
        _screenFeatures.Add((button, get, set));
    }

    private void LoadCalibrationSettings()
    {
        _syncingCalibrationUi = true;
        try
        {
            CalibrationStartupSwitch.IsChecked = AppConfig.Is("calib_apply_on_startup");
            CalibrationCustomSwitch.IsChecked = AppConfig.Is("calib_custom_on");
            RefreshIccList();
        }
        finally
        {
            _syncingCalibrationUi = false;
        }
    }

    private void RefreshIccList()
    {
        CalibrationIccCombo.IsEnabled = AppConfig.Is("calib_custom_on");
        CalibrationIccCombo.Items.Clear();
        foreach (string name in IccHelper.ListCustomIccFiles().Where(file => !IccHelper.IsFactoryIcc(file)))
        {
            CalibrationIccCombo.Items.Add(name);
        }
        string saved = AppConfig.GetString("calib_custom_icc") ?? "";
        int selected = CalibrationIccCombo.Items.IndexOf(saved);
        if (selected >= 0) CalibrationIccCombo.SelectedIndex = selected;
    }

    private async void ScreenCalibrationToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!IsWideBackendConnected)
        {
            bool localIcc = MROToolkit.Display.IccHelper.HasFactoryIccFile()
                || MROToolkit.Display.IccHelper.ListCustomIccFiles().Count > 0;
            if (localIcc && _owner != null)
            {
                bool ok = await _owner.SetLocalCalibrationEnabledAsync(ScreenCalibrationToggle.IsChecked == true);
                if (!ok)
                {
                    ScreenCalibrationToggle.IsChecked = !(ScreenCalibrationToggle.IsChecked == true);
                    StatusText.Text = WpfStrings.DisplayCalibrationFailed;
                }
                BuildCalibrationOptions();
                return;
            }
            // 未连接时点了也不下发（开关已禁用，这里是键盘/并发路径的兜底）
            ScreenCalibrationToggle.IsChecked = !(ScreenCalibrationToggle.IsChecked == true);
            StatusText.Text = WpfStrings.StatusCalibrationNeedsBackend;
            return;
        }
        _owner?.WideSetCalibrationEnabled(ScreenCalibrationToggle.IsChecked == true);
        BuildCalibrationOptions();
    }

    private void ScreenEffectToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!IsWideBackendConnected)
        {
            ScreenEffectToggle.IsChecked = !(ScreenEffectToggle.IsChecked == true);
            StatusText.Text = WpfStrings.StatusEffectNeedsBackend;
            return;
        }
        _owner?.WideSetDisplayEffectEnabled(ScreenEffectToggle.IsChecked == true);
        BuildEffectOptions();
    }

    private void CalibrationStartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingCalibrationUi) return;
        AppConfig.Set("calib_apply_on_startup", CalibrationStartupSwitch.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
    }

    private async void CalibrationCustomSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingCalibrationUi) return;
        bool on = CalibrationCustomSwitch.IsChecked == true;
        AppConfig.Set("calib_custom_on", on ? 1 : 0);
        AppConfig.Flush();
        if (on)
        {
            _syncingCalibrationUi = true;
            try
            {
                RefreshIccList();
            }
            finally
            {
                _syncingCalibrationUi = false;
            }
        }
        CalibrationIccCombo.IsEnabled = on;
        if (!on)
        {
            await Task.Run(IccHelper.ClearAllIcc);
            if (AppConfig.Get("calib_mode") == 999)
            {
                AppConfig.Set("calib_mode", 1);
                AppConfig.Flush();
            }
        }
        _owner?.NotifyCustomCalibrationChanged();
    }

    private async void CalibrationIccCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCalibrationUi || CalibrationIccCombo.SelectedItem is not string name) return;
        AppConfig.Set("calib_custom_icc", name);
        AppConfig.Flush();
        _owner?.NotifyCustomCalibrationChanged();
        if (!IsWideBackendConnected && ScreenCalibrationToggle?.IsChecked == true && _owner != null)
        {
            if (!await _owner.SetLocalCalibrationEnabledAsync(true))
            {
                StatusText.Text = WpfStrings.DisplayCalibrationFailed;
            }
        }
    }

    private void CalibrationImportIcc_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Filter = WpfStrings.L("ICC 配置文件|*.icc;*.icm|所有文件|*.*", "ICC profiles|*.icc;*.icm|All files|*.*"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        string? imported = IccHelper.ImportIcc(dialog.FileName);
        if (string.IsNullOrWhiteSpace(imported))
        {
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_15;
            return;
        }
        AppConfig.Set("calib_custom_icc", imported);
        AppConfig.Flush();
        _syncingCalibrationUi = true;
        try
        {
            RefreshIccList();
            int index = CalibrationIccCombo.Items.IndexOf(imported);
            if (index >= 0) CalibrationIccCombo.SelectedIndex = index;
            // 导入后把「自定义」档位补进档位列表，并立刻刷新两个窗口的档位按钮。
            _owner?.NotifyCustomCalibrationChanged();
        }
        finally
        {
            _syncingCalibrationUi = false;
        }
    }

    private void BuildEffectEditor()
    {
        _effectCommitTimer?.Stop();
        ScreenEffectSliderPanel.Children.Clear();
        _effectSliders.Clear();
        _effectValues.Clear();
        if (_owner == null) return;
        _currentEffectMode = _owner.WideSelectedDisplayEffectMode();
        DisplayEffectProfile? profile = null;
        if (_probe?.Hw != null && _probe.Hw.DisplayEffectProfiles.TryGetValue(_currentEffectMode, out DisplayEffectProfile? found))
        {
            profile = found;
        }
        profile ??= MROToolkit.Desktop.Services.WpfBackend.DefaultColorEffectProfile(_currentEffectMode);
        AddEffectRow("brightness", WpfStrings.L("亮度", "Brightness"), 0, 100, profile.Brightness, v => v + "%");
        AddEffectRow("colortemp", WpfStrings.L("色温", "Color temp"), 30, 100, profile.ColorTemp / 100, v => (v * 100) + "K");
        AddEffectRow("saturation", WpfStrings.L("饱和度", "Saturation"), 5, 25, (int)Math.Round(profile.VibrantValue * 10), v => (v * 0.1).ToString("0.0"));
        AddEffectRow("gamma", WpfStrings.L("伽玛", "Gamma"), 50, 200, (int)Math.Round(profile.Gamma * 100), v => (v * 0.01).ToString("0.00"));
        AddEffectRow("r", WpfStrings.L("红", "Red"), 0, 255, (int)profile.ColorR, v => v.ToString());
        AddEffectRow("g", WpfStrings.L("绿", "Green"), 0, 255, (int)profile.ColorG, v => v.ToString());
        AddEffectRow("b", WpfStrings.L("蓝", "Blue"), 0, 255, (int)profile.ColorB, v => v.ToString());
        AddEffectRow("contrast", WpfStrings.L("对比度", "Contrast"), 5, 20, (int)Math.Round(profile.Constrast * 10), v => (v * 0.1).ToString("0.0"));
    }

    private void AddEffectRow(string key, string label, int min, int max, int value, Func<int, string> format)
    {
        Grid row = new() { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center });
        Slider slider = new()
        {
            Style = (Style)FindResource("RoundSlider"),
            Minimum = min,
            Maximum = max,
            Value = value,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        TextBlock valueText = new()
        {
            Text = format(value),
            TextAlignment = TextAlignment.Right,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueText, 2);
        row.Children.Add(valueText);
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = format((int)Math.Round(e.NewValue));
            if (_effectCommitTimer == null) return;
            _effectCommitTimer.Stop();
            _effectCommitTimer.Start();
        };
        _effectSliders[key] = slider;
        _effectValues[key] = valueText;
        ScreenEffectSliderPanel.Children.Add(row);
    }

    private int EffectValue(string key) => _effectSliders.TryGetValue(key, out Slider? slider) ? (int)Math.Round(slider.Value) : 0;

    private async Task CommitEffectProfileAsync()
    {
        if (_probe?.Service == null || string.IsNullOrWhiteSpace(_currentEffectMode)) return;
        DisplayEffectProfile profile = new()
        {
            Name = _currentEffectMode,
            Brightness = EffectValue("brightness"),
            ColorTemp = EffectValue("colortemp") * 100,
            ColorR = EffectValue("r"),
            ColorG = EffectValue("g"),
            ColorB = EffectValue("b"),
            VibrantValue = EffectValue("saturation") * 0.1f,
            Constrast = EffectValue("contrast") * 0.1f,
            Gamma = EffectValue("gamma") * 0.01f
        };
        bool hasGcuProfile = _probe.Hw != null && _probe.Hw.DisplayEffectProfiles.ContainsKey(_currentEffectMode);
        if (hasGcuProfile)
        {
            await _probe.Service.ApplyDisplayEffectProfile(profile);
        }
        else
        {
            MROToolkit.Desktop.Services.WpfBackend.ApplyLocalColorProfile(profile.Name, profile.Brightness,
                profile.ColorTemp, profile.ColorR, profile.ColorG, profile.ColorB,
                profile.VibrantValue, profile.Constrast, profile.Gamma);
        }
    }

    private async void ScreenEffectReset_Click(object sender, RoutedEventArgs e)
    {
        if (!IsWideBackendConnected)
        {
            StatusText.Text = WpfStrings.StatusEffectResetNeedsBackend;
            return;
        }
        if (string.IsNullOrWhiteSpace(_currentEffectMode)) return;
        bool hasGcuProfile = _probe?.Hw != null && _probe.Hw.DisplayEffectProfiles.ContainsKey(_currentEffectMode);
        if (hasGcuProfile && _probe?.Service != null)
        {
            if (await _probe.Service.ResetDisplayEffectProfile(_currentEffectMode))
            {
                await _probe.Service.RequestDisplayEffectStatus();
                await Task.Delay(500);
            }
        }
        else
        {
            MROToolkit.Desktop.Services.WpfBackend.ApplyLocalColorEffect(_currentEffectMode);
        }
        BuildEffectEditor();
    }

    private void RefreshScreenControls()
    {
        if (_owner == null || ScreenCalibrationToggle == null || ScreenEffectToggle == null) return;
        (bool calibEnabled, (string Label, object? Tag)[] calibOptions, int calibSelected) = _owner.WideCalibration();
        ScreenCalibrationToggle.IsChecked = calibEnabled;
        string calibSignature = string.Join("\u0001", calibOptions.Select(option => option.Label));
        if (calibSignature != _calibrationOptionSignature)
        {
            BuildCalibrationOptions();
        }
        else if (calibSelected >= 0 && calibSelected < ScreenCalibrationOptionsCombo.Items.Count)
        {
            _syncingCalibrationOptions = true;
            ScreenCalibrationOptionsCombo.SelectedIndex = calibSelected;
            _syncingCalibrationOptions = false;
        }
        foreach ((ToggleButton button, Func<bool> get, Action<bool> _) in _screenFeatures)
        {
            try { button.IsChecked = get(); } catch { }
        }
        (bool effectEnabled, (string Label, object? Tag)[] effectOptions, int effectSelected) = _owner.WideDisplayEffect();
        ScreenEffectToggle.IsChecked = effectEnabled;
        if (_effectOptionButtons.Count != effectOptions.Length) BuildEffectOptions();
        for (int i = 0; i < _effectOptionButtons.Count; i++) _effectOptionButtons[i].IsChecked = i == effectSelected;
    }

    /// <summary>：宽屏后端是否已连接（BackendProbe 或迷你窗当前后端，任一在线即视为已连接）。</summary>
    private bool IsWideBackendConnected =>
        _probe?.Connected == true || _owner?.CurrentBackend?.Connected == true;

    /// <summary>
    ///  （P2 真机前收口）：屏幕页「后端未连接门控」——
    /// 需要后端的编辑/开关/特性在未连接时禁用 + tooltip/状态栏提示，避免"可点但无任何效果"；
    ///  校色「设置」里含本地 ICC（导入/选中/开机应用，与 GCU 无关）⇒ 不整体禁用，只提示需要后端的部分。
    ///  只改 IsEnabled/可见性/提示文本，不改任何能力位、不伪造可用性。
    /// </summary>
    private void UpdateScreenBackendGating()
    {
        // 屏幕页是按需创建的：未创建时本方法只做无操作（等 EnsureScreenView→BuildScreenControls 再调用）
        if (ScreenEffectEditorPanel is null || ScreenEffectToggle is null || ScreenCalibrationToggle is null)
        {
            return;
        }
        bool connected = IsWideBackendConnected;
        if (_screenBackendConnected == connected)
        {
            return;   // 状态未变化：不重复改 UI（传感器 2 s tick 会周期调用）
        }
        _screenBackendConnected = connected;
        try
        {
            string? tip = connected ? null : WpfStrings.L("后端未连接：需要 GCU/厂商服务在线后才可编辑", "Backend not connected: GCU/vendor service must be online to edit");
            ScreenEffectEditorPanel.IsEnabled = connected;
            ScreenEffectEditorPanel.ToolTip = tip;
            ToolTipService.SetShowOnDisabled(ScreenEffectEditorPanel, true);
            ScreenEffectToggle.IsEnabled = connected;
            ScreenEffectToggle.ToolTip = tip;
            ScreenEffectOptionsPanel.IsEnabled = connected;
            bool localIcc = MROToolkit.Display.IccHelper.HasFactoryIccFile()
                || MROToolkit.Display.IccHelper.ListCustomIccFiles().Count > 0;
            bool calibrationEditable = connected || localIcc;
            ScreenCalibrationToggle.IsEnabled = calibrationEditable;
            ScreenCalibrationToggle.ToolTip = calibrationEditable ? null : tip;
            ScreenCalibrationOptionsCombo.IsEnabled = calibrationEditable;
            ScreenFeaturesPanel.IsEnabled = connected;
            BuildEffectEditor();
        }
        catch
        {
            // UI 门控失败不影响功能（只影响是否可点）；异常吞掉，避免影响 2 s 刷新
        }
        Logger.WriteLineIfChanged("wide-screen-backend-gate",
            connected
                ? "[wide-screen] 后端已连接 ⇒ 启用屏幕效果编辑/校色开关/档位/显示特性 ✅"
                : "[wide-screen] 后端未连接 ⇒ 禁用屏幕效果编辑/校色开关/档位/显示特性（本地 ICC 设置保留）✅");
    }

    private void UpdateChargeSliderVisibility()
    {
        if (_chargeSlider != null && _chargeExperiment != null)
        {
            _chargeSlider.Visibility = _chargeExperiment.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_chargeSliderText != null && _chargeExperiment != null)
        {
            _chargeSliderText.Visibility = _chargeExperiment.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_chargeSliderRow != null && _chargeSlider != null)
        {
            _chargeSliderRow.Visibility = _chargeSlider.Visibility;
        }
        if (_chargeGatePin != null && _chargeExperiment != null)
        {
            _chargeGatePin.Refresh(_chargeExperiment.IsChecked == true && WpfBackend.ChargeLimitSliderAllowed);
        }
        UpdateBluetoothBatteryGap();
    }

    private void UpdateBluetoothBatteryGap()
    {
        if (_bluetoothBatteryText == null)
        {
            return;
        }
        double gap = 10;
        if (_chargeSliderRow is { Visibility: Visibility.Visible })
        {
            gap = 3;
        }
        else if (_chargeStatus is { Visibility: Visibility.Visible } && _chargeStatus.Text.Length > 0)
        {
            gap = 5;
        }
        _bluetoothBatteryText.Margin = new Thickness(0, gap, 0, 0);
    }

    private ChargeGatePinRow CreateChargeGatePinRow(bool sliderOn)
    {
        var row = new ChargeGatePinRow((Style)FindResource("HeaderSwitch"), (Style)FindResource("RoundCombo"),
            text => StatusText.Text = text);
        row.Margin = new Thickness(0, 9, 0, 0);
        row.Refresh(sliderOn && WpfBackend.ChargeLimitSliderAllowed);
        _chargeGatePin = row;
        return row;
    }

    private async Task ChangeWideGpuOverclockAsync(bool requested)
    {
        if (_owner == null) return;
        StatusText.Text = requested ? WpfStrings.GpuOverclockOnPending : WpfStrings.GpuOverclockOffPending;
        bool ok = await _owner.WideSetGpuOverclockAsync(requested);
        UpdateWideGpuOverclock();
        StatusText.Text = ok
            ? WpfStrings.GpuOverclockPrefix + (requested ? WpfStrings.IgpuSavingOnPreview_Content : WpfStrings.OriginalStyleWindow_Content_5)
            : WpfStrings.GpuOverclockFailed;
    }

    internal void UpdateWideGpuOverclock()
    {
        bool? state = _owner?.WideGpuOverclockAvailable == true ? _owner.GpuOverclockDisplayedOn : null;
        HomePerf狂暴.GpuOverclockState = state;
        if (HomePerf静音狂暴 != null)
            HomePerf静音狂暴.GpuOverclockState = state;
    }

    private void RefreshHomeExtras()
    {
        if (_owner == null)
        {
            return;
        }
        if (_batteryModePanel != null)
        {
            _batteryModePanel.Visibility = _owner.WideBatteryModeVisible ? Visibility.Visible : Visibility.Collapsed;
        }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("home-caps")) { ApplyHomeCapabilities(); }
        // 分区控光的开关状态跟随硬件当前值；不支持时保持置灰。
        bool miniledSupported = _owner.SupportsMiniled;
        bool overdriveSupported = _owner.SupportsLcdOverdrive;
        if (_displayToggleRow != null)
        {
            _displayToggleRow.Visibility = (miniledSupported || overdriveSupported) ? Visibility.Visible : Visibility.Collapsed;
        }
        // 只在这两项的可用性发生变化时落一行（默认日志级别可见），便于核对开关行为什么出现或消失。
        Logger.WriteErrorIfChanged("display-toggle-row",
            "[display] 分区控光可用=" + (miniledSupported ? "是" : "否")
            + " · Overdrive 可用=" + (overdriveSupported ? "是" : "否")
            + " ⇒ 显示卡片开关行=" + ((miniledSupported || overdriveSupported) ? "显示" : "整行隐藏（标签/开关/提示都不显示）"));
        // 控制模式卡片（GCU 模式 / EC 模式）的可见性同样只在翻转时落一行：门控在后端求值
        // （宝龙达声明为不支持），界面只读结论，不在前端再判一次硬件。
        Logger.WriteErrorIfChanged("settings-control-mode",
            "[settings] 控制模式卡片=" + (_owner.IsTongfangFamilyForSettings ? "显示" : "隐藏")
            + " · 依据=" + _owner.ControlModeCardReason);
        if (_miniledLabel != null)
        {
            _miniledLabel.Visibility = miniledSupported ? Visibility.Visible : Visibility.Collapsed;
        }
        if (_miniledSwitch != null)
        {
            _miniledSwitch.Visibility = miniledSupported ? Visibility.Visible : Visibility.Collapsed;
            _miniledSwitch.IsChecked = _owner.MiniledOn;
            _miniledSwitch.IsEnabled = miniledSupported;
        }
        if (_overdriveLabel != null)
        {
            _overdriveLabel.Visibility = overdriveSupported ? Visibility.Visible : Visibility.Collapsed;
            // 分区控光收起后 Overdrive 左移，不留固定 22px 空位。
            _overdriveLabel.Margin = miniledSupported ? new Thickness(22, 0, 10, 0) : new Thickness(0, 0, 10, 0);
        }
        if (_overdriveSwitch != null)
        {
            _overdriveSwitch.Visibility = overdriveSupported ? Visibility.Visible : Visibility.Collapsed;
            _overdriveSwitch.IsChecked = _owner.LcdOverdrive;
            _overdriveSwitch.IsEnabled = overdriveSupported;
        }
        PerfCurrentText.Text = _owner.WidePerformanceText;
        GpuCurrentText.Text = _owner.WideGpuModeText;
        bool silentTurboVisible = !WpfBackend.Tongfang30Preview && _owner.WideSilentTurboVisible;
        HomePerf静音.Visibility = WpfBackend.Tongfang30Preview || _owner.WideSilentModeVisible ? Visibility.Visible : Visibility.Collapsed;
        HomePerf狂暴.Visibility = WpfBackend.Tongfang30Preview || _owner.WideTurboModeVisible ? Visibility.Visible : Visibility.Collapsed;
        EnsureWideSilentTurboButton(silentTurboVisible);
        EnsureWideExtremeButton(!WpfBackend.Tongfang30Preview && _owner.WideExtremeModeVisible);
        _homeView?.UpdateModeLayout();
        HomePerf狂暴.Content = silentTurboVisible ? WpfStrings.TurboHighEnergy : WpfStrings.ModeTurbo;
        UpdateWideGpuOverclock();
        if (!_owner.WideModeSwitchPending)
        {
            int currentMode = _owner.WideCurrentMode;
            bool? silentTurbo = _owner.WideSilentTurboState;
            HomePerf静音.IsChecked = currentMode == 2;
            HomePerf平衡.IsChecked = currentMode == 0;
            if (HomePerf静音狂暴 != null) HomePerf静音狂暴.IsChecked = currentMode == 1 && silentTurbo == true;
            HomePerf狂暴.IsChecked = currentMode == 1 && (!silentTurboVisible || silentTurbo == false);
            if (HomePerf极致 != null) HomePerf极致.IsChecked = currentMode == MROToolkit.Desktop.Services.WpfBackend.NucExtremeVisualMode;
            HomePerf自定义.IsChecked = currentMode is 3 or 4;
        }
        // 按实际 GPU 模式枚举高亮，不再依赖本地化文案匹配（语言/文案变化不会失配）。
        int gpuMode = _probe?.CurrentGpuMode ?? -1;
        int pendingGpu = _probe?.PendingGpuTarget ?? -1;
        if (_probe?.HasPendingGpuRestart == true && pendingGpu >= 0)
        {
            gpuMode = pendingGpu;
        }
        if (gpuMode >= 0)
        {
            HomeGpu混合.IsChecked = gpuMode == 1;
            HomeGpu独显.IsChecked = gpuMode == 2;
            HomeGpu集显.IsChecked = gpuMode == 0;
        }
        else
        {
            string gpu = _owner.WideGpuModeText;
            HomeGpu混合.IsChecked = gpu.Contains(WpfStrings.GpuModeHybrid) || gpu.Contains(WpfStrings.GpuHybrid);
            HomeGpu独显.IsChecked = gpu.Contains(WpfStrings.GpuModeDedicated) || gpu.Contains(WpfStrings.GpuDedicated);
            HomeGpu集显.IsChecked = gpu.Contains(WpfStrings.GpuModeIntegrated) || gpu.Contains(WpfStrings.GpuIntegrated);
        }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("home-quick-tiles")) { RefreshQuickTiles(); }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("wide-switches")) { RefreshMoreSwitches(); }
        (string batteryInfo, int batteryMode, string batteryCharge) = MROToolkit.Desktop.Services.UiTrace.Measure("home-battery", () => _owner.WideBattery());
        if (_batteryInfoText != null)
        {
            _batteryInfoText.Text = batteryInfo;
            _batteryInfoText.ToolTip = batteryInfo;
        }
        for (int i = 0; i < _batteryModeButtons.Count; i++)
        {
            _batteryModeButtons[i].IsChecked = i == batteryMode;
        }
        if (_chargeLimitText != null)
        {
            _chargeLimitText.Text = batteryCharge;
            _chargeLimitText.Visibility = !string.IsNullOrWhiteSpace(batteryCharge)
                && !string.Equals(batteryCharge, _chargeStatus?.Text, StringComparison.Ordinal)
                ? Visibility.Visible : Visibility.Collapsed;
        }
        (string info, int currentHz, int maxHz, bool auto, int brightness) = MROToolkit.Desktop.Services.UiTrace.Measure("home-display", () => _owner.WideDisplay());
        DisplayInfoText.Text = info;
        if (_displayBrightnessText != null) _displayBrightnessText.Text = brightness + "%";
        if (_displayBrightness != null
            && !_displayBrightness.IsMouseCaptureWithin
            && Math.Abs(_displayBrightness.Value - brightness) >= 0.5)
        {
            _syncingDisplayBrightness = true;
            try { _displayBrightness.Value = brightness; }
            finally { _syncingDisplayBrightness = false; }
        }
        int[] refreshRates = MROToolkit.Desktop.Services.UiTrace.Measure("home-refresh-rates", () => _owner.WideRefreshRates());
        string refreshSignature = string.Join(",", refreshRates);
        if (refreshSignature != _refreshRatesSignature)
        {
            BuildRefreshRateButtons(refreshRates, currentHz);
        }
        else
        {
            foreach ((ToggleButton button, int hz) in _displayRefreshButtons)
            {
                button.IsChecked = Math.Abs(hz - currentHz) <= 2;
            }
        }
        if (_autoRefresh != null) _autoRefresh.IsChecked = auto;
        using (MROToolkit.Desktop.Services.UiTrace.Phase("home-liquid")) { RefreshLiquidCooling(); }
        using (MROToolkit.Desktop.Services.UiTrace.Phase("home-screen")) { RefreshScreenControls(); }
        (bool limitEnabled2, string lowText2, string highText2, string limitStatus2, bool experiment2) = MROToolkit.Desktop.Services.UiTrace.Measure("home-charge-limit", () => _owner.WideChargeLimit());
        if (_chargeLimitSwitch != null) _chargeLimitSwitch.IsChecked = limitEnabled2;
        if (_chargeLow != null && !_chargeLow.IsKeyboardFocusWithin) _chargeLow.Text = lowText2;
        if (_chargeHigh != null && !_chargeHigh.IsKeyboardFocusWithin) _chargeHigh.Text = highText2;
        if (_chargeStatus != null) _chargeStatus.Text = limitStatus2;
        if (_chargeExperiment != null) _chargeExperiment.IsChecked = experiment2;
        (bool sliderOn, int sliderValue) = _owner.WideBatteryLimitSlider();
        if (_chargeSlider != null)
        {
            _chargeSlider.Visibility = (sliderOn && WpfBackend.ChargeLimitSliderAllowed) ? Visibility.Visible : Visibility.Collapsed;
            if (_chargeSliderRow != null)
            {
                _chargeSliderRow.Visibility = _chargeSlider.Visibility;
            }
            if (_chargeSliderText != null)
            {
                _chargeSliderText.Visibility = (sliderOn && WpfBackend.ChargeLimitSliderAllowed) ? Visibility.Visible : Visibility.Collapsed;
                _chargeSliderText.Text = sliderValue + "%";
            }
            UpdateBluetoothBatteryGap();
            if (!_chargeSlider.IsMouseCaptureWithin && Math.Abs(_chargeSlider.Value - sliderValue) > 1)
            {
                _syncingChargeSlider = true;
                _chargeSlider.Value = sliderValue;
                _syncingChargeSlider = false;
            }
        }
    }

    private static bool HasAnyCustomRange()
    {
        return MROToolkit.Desktop.Services.WpfBackend.Pl1Adjustable || MROToolkit.Desktop.Services.WpfBackend.Pl2Adjustable || MROToolkit.Desktop.Services.WpfBackend.Pl4Adjustable
            || MROToolkit.Desktop.Services.WpfBackend.TccAdjustable || MROToolkit.Desktop.Services.WpfBackend.GpuTgpAdjustable || MROToolkit.Desktop.Services.WpfBackend.GpuDynamicBoostAdjustable
            || MROToolkit.Desktop.Services.WpfBackend.SupportsFeatureWithCapability("PerfTuning", "CpuPerformanceTuning") || MROToolkit.Desktop.Services.WpfBackend.SupportsFeatureWithCapability("PerfTuning", "FanSettings");
    }

    private void ApplyHomeCapabilities()
    {
        if (WpfBackend.Tongfang30Preview)
        {
            HomePerf静音.CustomConfigAvailable = true;
            HomePerf平衡.CustomConfigAvailable = true;
            HomePerf狂暴.CustomConfigAvailable = true;
            HomePerf自定义.Visibility = Visibility.Visible;
            NavCustom.Visibility = Visibility.Visible;
        }
        MechrevoDeviceCapabilities? caps = _probe?.Capabilities;
        if (caps == null)
        {
            if (WpfBackend.HideIp3FanCurvePage) NavFan.Visibility = Visibility.Collapsed;
            return;
        }
        // 能力判据都经 WpfBackend 读后端实例；本页可能早于"后端就绪"回调渲染，先把桥接对象对齐，
        // 否则门面拿到的是空实例，显卡模式等按钮会被判成不支持而消失。
        if (_probe?.Hw != null && !ReferenceEquals(MROToolkit.Desktop.Services.WpfBackend.Hw, _probe.Hw))
        {
            MROToolkit.Desktop.Services.WpfBackend.Attach(_probe.Hw, _probe.Service);
        }
        bool nucNoGpu = MROToolkit.Desktop.Services.WpfBackend.MachineIsIntelNuc;
        bool ecLocal = MROToolkit.Desktop.Services.WpfBackend.EcModeActive;
        // 宽屏这里原来自己拼了一套判据（按独显/按机型），和后端不一致 ⇒ 同一台机器窄屏看得到、宽屏看不到。
        // 判据统一走 FeatureVisibility.CustomMode，界面只取结论。
        bool sharedProfiles = _owner?.SharedModeProfilesAvailable == true;
        HomePerf静音.CustomConfigAvailable = sharedProfiles;
        HomePerf平衡.CustomConfigAvailable = sharedProfiles;
        HomePerf狂暴.CustomConfigAvailable = sharedProfiles;
        if (HomePerf静音狂暴 != null) HomePerf静音狂暴.CustomConfigAvailable = sharedProfiles;
        RefreshCustomPageModeSelection();
        bool customAllowed = WpfBackend.ShowCustomModeFor(_probe);
        HomePerf自定义.Visibility = customAllowed ? Visibility.Visible : Visibility.Collapsed;
        string? ip3SmuTip = WpfBackend.Ip3SmuUnavailableTip(_probe);
        if (_probe?.IsIp3Mold == true)
        {
            HomePerf自定义.IsEnabled = ip3SmuTip == null;
            HomePerf自定义.ToolTip = ip3SmuTip;
            ToolTipService.SetShowOnDisabled(HomePerf自定义, true);
        }
        bool gpuRowHidden = WpfBackend.GpuModeRowHidden(_probe);
        bool gpuHotSwap = MROToolkit.Desktop.Services.WpfBackend.FeatureOrHardware("GpuHotSwap", MROToolkit.Desktop.Services.WpfBackend.CapabilityFlag("GpuHotSwap"));
        bool directSupported = MROToolkit.Desktop.Services.WpfBackend.FeatureOrHardware("GpuModeSwitch", MROToolkit.Desktop.Services.WpfBackend.SupportsDgpuDirectIfKnown ?? false);
        bool gpuSwitchSupported = MROToolkit.Desktop.Services.WpfBackend.FeatureOrHardware("GpuModeSwitch", _probe?.Hw?.CanOfferGpuModeSwitch ?? (MROToolkit.Desktop.Services.WpfBackend.CapabilityFlag("DgpuDirect") || MROToolkit.Desktop.Services.WpfBackend.CapabilityFlag("IgpuOnly") || gpuHotSwap));
        bool gpuSupported = !nucNoGpu && !gpuRowHidden
            && (gpuSwitchSupported || directSupported || gpuHotSwap);
        HomeGpuCard.Visibility = gpuSupported ? Visibility.Visible : Visibility.Collapsed;
        HomeGpu独显.Visibility = directSupported ? Visibility.Visible : Visibility.Collapsed;
        HomeGpu集显.Visibility = (MROToolkit.Desktop.Services.WpfBackend.FeatureOrHardware("IgpuOnly", MROToolkit.Desktop.Services.WpfBackend.CanOfferIgpuOnlyIfKnown ?? MROToolkit.Desktop.Services.WpfBackend.CapabilityFlag("IgpuOnly")))
            ? Visibility.Visible : Visibility.Collapsed;
        HomeGpuColumn.Width = gpuSupported ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        HomeMidColumn.Width = gpuSupported ? new GridLength(12) : new GridLength(0);
        Grid.SetColumn(HomePerfCard, 0);
        Grid.SetColumnSpan(HomePerfCard, gpuSupported ? 1 : 3);
        bool localIccAvailable = MROToolkit.Display.IccHelper.HasFactoryIccFile()
            || MROToolkit.Display.IccHelper.ListCustomIccFiles().Count > 0;
        bool calibrationVisible = MROToolkit.Desktop.Services.WpfBackend.SupportsFeature("ColorCalibration",
            _owner?.SupportsOemCalibration == true || localIccAvailable);
        var platformFacts = MROToolkit.Desktop.Services.DisplayPlatformFacts.Read();
        bool hasWindowsRefresh = platformFacts.WindowsRefreshAvailable;
        bool hasWmiBrightness = platformFacts.WmiBrightnessAvailable;
        bool displaySupported = MROToolkit.Desktop.Services.WpfBackend.SupportsFeature("RefreshRate",
            hasWindowsRefresh || hasWmiBrightness || WpfBackend.BackendSupportsDisplayRefresh(_probe))
            || calibrationVisible || _owner?.SupportsLcdOverdrive == true || _owner?.SupportsMiniled == true;
        HomeDisplayCard.Visibility = displaySupported ? Visibility.Visible : Visibility.Collapsed;
        HomeDisplayColumn.Width = displaySupported ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        HomeDisplayGap.Width = displaySupported ? new GridLength(10) : new GridLength(0);
        Grid.SetColumn(BatteryCardHost, displaySupported ? 2 : 0);
        Grid.SetColumnSpan(BatteryCardHost, displaySupported ? 1 : 3);
        bool canLimit = !ForceBatterySummaryPreview
            && WpfBackend.ShowChargeLimitCard
            && WpfBackend.FeatureOrHardware("ChargeLimit", _owner?.WideBatteryModeVisible == true);
        BatteryCardHost.Visibility = canLimit ? Visibility.Visible : Visibility.Collapsed;
        if (_homeView != null)
        {
            var summary = _homeView.BatterySummary;
            Grid.SetColumn(summary, displaySupported ? 2 : 0);
            Grid.SetColumnSpan(summary, displaySupported ? 1 : 3);
            summary.Visibility = canLimit ? Visibility.Collapsed : Visibility.Visible;
            if (!canLimit)
            {
                var battery = PowerStatusService.ReadBatterySummary();
                _homeView.SetBatterySummary(battery.Percent, battery.Source, battery.Details);
                _homeView.SetBluetoothBattery(_owner?.BluetoothBatterySummary ?? "");
            }
        }
        // 旧判据必须走门控回退参数，不能 OR 在门控外面，否则后端声明 Unsupported 也会被显示出来
        bool hasLighting = MROToolkit.Desktop.Services.WpfBackend.FeatureState("KeyboardLight") == 1
            || MROToolkit.Desktop.Services.WpfBackend.SupportsFeature("Lightbar", _probe?.Hw?.SupportsLightbar == true)
            || MROToolkit.Desktop.Services.WpfBackend.SupportsFeature("LogoLight", _probe?.Hw?.SupportsLogoLight == true)
            || (ecLocal && (MROToolkit.Desktop.Services.WpfBackend.EcKeyboardActiveNow
                || MROToolkit.Desktop.Services.WpfBackend.IteHasLightbar
                || MROToolkit.Desktop.Services.WpfBackend.IteHasUsbLogo
                || MROToolkit.Desktop.Services.WpfBackend.IteHasHinge));
        NavLighting.Visibility = hasLighting || WpfBackend.IsIp3BacklightReadOnly(_probe)
            ? Visibility.Visible : Visibility.Collapsed;
        NavCustom.Visibility = customAllowed && ip3SmuTip == null ? Visibility.Visible : Visibility.Collapsed;
        NavFan.Visibility = !WpfBackend.HideIp3FanCurvePage && (WpfBackend.MachineIsIntelNuc
            || (customAllowed && _probe?.IsIp3Mold != true && !WpfBackend.IsXingyaoPlatform)
            || WpfBackend.ResolveFanCurveSupport(FanCurveTarget.LegacyFanCurve))
            ? Visibility.Visible : Visibility.Collapsed;
        NavScreen.Visibility = displaySupported ? Visibility.Visible : Visibility.Collapsed;
        if (ScreenCalibrationCard != null)
        {
            ScreenCalibrationCard.Visibility = calibrationVisible
                ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScreenEffectCard != null)
        {
            ScreenEffectCard.Visibility = _owner?.WideDisplayEffectSupported == true ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ScreenCalibrationCard != null && ScreenEffectCard != null
            && !displaySupported
            && ScreenCalibrationCard.Visibility != Visibility.Visible && ScreenEffectCard.Visibility != Visibility.Visible)
        {
            NavScreen.Visibility = Visibility.Collapsed;
        }
    }

    private void BuildLiquidCard()
    {
        if (_owner == null || HomePage == null || _liquidCard != null)
        {
            return;
        }
        Grid? root = HomePage.Content as Grid;
        if (root == null)
        {
            return;
        }
        Grid? homeStack = root.Children.OfType<Grid>().FirstOrDefault(child => child.Name == "HomeStack");
        if (homeStack == null)
        {
            return;
        }
        if (homeStack.RowDefinitions.Count < 4)
        {
            homeStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        Border card = new()
        {
            Style = (Style)FindResource("Card"),
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = _owner.WideLiquidVisible ? Visibility.Visible : Visibility.Collapsed
        };
        Grid.SetRow(card, 3);
        StackPanel panel = new();
        Grid header = new();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Viewbox icon = new()
        {
            Width = 18,
            Height = 18,
            Margin = new Thickness(0, 0, 8, 0),
            Child = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M8,1 C8,1 3,7 3,10.5 A5,5 0 0 0 13,10.5 C13,7 8,1 8,1 Z"),
                Fill = (Brush)FindResource("MutedBrush"),
                Stretch = Stretch.Uniform
            }
        };
        StackPanel titleRow = new() { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(icon);
        titleRow.Children.Add(new TextBlock { Text = WpfStrings.LiquidSystem, Style = (Style)FindResource("CardTitle"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(titleRow, 0);
        header.Children.Add(titleRow);
        _liquidStatusButton = new Button { Content = WpfStrings.NotConnected, Style = (Style)FindResource("FlatButton"), HorizontalAlignment = HorizontalAlignment.Right };
        _liquidStatusButton.Click += async (_, _) =>
        {
            bool ok = await _owner.WideLiquidStatusActionAsync();
            if (_liquidStatusButton != null)
            {
                _liquidStatusButton.Content = _owner.WideLiquidConnected ? WpfStrings.LiquidConnected : WpfStrings.LiquidDisconnected;
            }
            StatusText.Text = ok ? WpfStrings.L("水冷状态已更新", "Liquid cooling status updated") : WpfStrings.L("刷新水冷状态失败", "Failed to refresh liquid cooling status");
        };
        Button pairButton = new()
        {
            Content = "配对",
            Style = (Style)FindResource("FlatButton"),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        pairButton.Click += (_, _) => _owner?.WideOpenLiquidPairing();
        Grid.SetColumn(pairButton, 2);
        header.Children.Add(pairButton);
        Grid.SetColumn(_liquidStatusButton, 3);
        header.Children.Add(_liquidStatusButton);
        panel.Children.Add(header);
        Grid combos = new() { Margin = new Thickness(0, 8, 0, 0) };
        combos.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        combos.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        combos.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        combos.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock pumpLabel = new() { Text = WpfStrings.Pump, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        combos.Children.Add(pumpLabel);
        _liquidPumpCombo = CreateLiquidCombo(new[] { (WpfStrings.AutoOption, "-1"), ("45%", "0"), ("60%", "1"), ("90%", "2") });
        _liquidPumpCombo.SelectionChanged += async (_, _) => await SetLiquidComboAsync(pump: true);
        Grid.SetColumn(_liquidPumpCombo, 1);
        combos.Children.Add(_liquidPumpCombo);
        TextBlock fanLabel = new() { Text = WpfStrings.Fan, Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        Grid.SetColumn(fanLabel, 2);
        combos.Children.Add(fanLabel);
        _liquidFanCombo = CreateLiquidCombo(new[] { (WpfStrings.AutoOption, "-1"), ("40%", "0"), ("50%", "1"), ("60%", "2"), ("90%", "3"), ("自定义曲线", "curve") });
        _liquidFanCombo.SelectionChanged += async (_, _) => await SetLiquidComboAsync(pump: false);
        Grid.SetColumn(_liquidFanCombo, 3);
        combos.Children.Add(_liquidFanCombo);
        panel.Children.Add(combos);
        _liquidCurveCanvas = new WaterCoolerCurveCanvas
        {
            Height = 190,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _liquidCurveDirty = false;
        _liquidCurveCanvas.Changed += () => _liquidCurveDirty = true;
        panel.Children.Add(_liquidCurveCanvas);
        Grid pumpThresholds = new()
        {
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = WpfStrings.L("曲线控制时，低于启泵温度会停泵。", "In curve mode, the pump stops below the start temperature.")
        };
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pumpThresholds.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock startLabel = new() { Text = "启泵", Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        pumpThresholds.Children.Add(startLabel);
        _liquidPumpStartSlider = new Slider { Style = (Style)FindResource("RoundSlider"), Minimum = 30, Maximum = 90, Value = 55, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_liquidPumpStartSlider, 1);
        pumpThresholds.Children.Add(_liquidPumpStartSlider);
        _liquidPumpStartValue = new TextBlock { Text = "55°C", Width = 46, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(_liquidPumpStartValue, 2);
        pumpThresholds.Children.Add(_liquidPumpStartValue);
        TextBlock turboLabel = new() { Text = "狂暴", Style = (Style)FindResource("MutedText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        Grid.SetColumn(turboLabel, 3);
        pumpThresholds.Children.Add(turboLabel);
        _liquidPumpTurboSlider = new Slider { Style = (Style)FindResource("RoundSlider"), Minimum = 35, Maximum = 100, Value = 90, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_liquidPumpTurboSlider, 4);
        pumpThresholds.Children.Add(_liquidPumpTurboSlider);
        _liquidPumpTurboValue = new TextBlock { Text = "90°C", Width = 46, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(_liquidPumpTurboValue, 5);
        pumpThresholds.Children.Add(_liquidPumpTurboValue);
        _liquidPumpStartSlider.ValueChanged += (_, _) =>
        {
            if (_liquidPumpStartValue != null) _liquidPumpStartValue.Text = (int)Math.Round(_liquidPumpStartSlider.Value) + "°C";
            if (_liquidCurveSyncing) return;
            _liquidCurveDirty = true;
            if (_liquidPumpTurboSlider != null && _liquidPumpTurboSlider.Value < _liquidPumpStartSlider.Value + 5)
            {
                _liquidPumpTurboSlider.Value = _liquidPumpStartSlider.Value + 5;
            }
        };
        _liquidPumpTurboSlider.ValueChanged += (_, _) =>
        {
            if (_liquidPumpTurboValue != null) _liquidPumpTurboValue.Text = (int)Math.Round(_liquidPumpTurboSlider.Value) + "°C";
            if (_liquidCurveSyncing) return;
            _liquidCurveDirty = true;
            if (_liquidPumpStartSlider != null && _liquidPumpStartSlider.Value > _liquidPumpTurboSlider.Value - 5)
            {
                _liquidPumpStartSlider.Value = Math.Max(30, _liquidPumpTurboSlider.Value - 5);
            }
        };
        panel.Children.Add(pumpThresholds);
        Grid curveActions = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        curveActions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        curveActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        curveActions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _liquidCurveApplyButton = new Button { Content = "应用曲线", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        _liquidCurveApplyButton.Click += async (_, _) => await ApplyWideLiquidCurveAsync();
        Grid.SetColumn(_liquidCurveApplyButton, 1);
        curveActions.Children.Add(_liquidCurveApplyButton);
        Button restore = new() { Content = "恢复默认", Style = (Style)FindResource("FlatButton"), Padding = new Thickness(12, 4, 12, 4) };
        restore.Click += (_, _) =>
        {
            if (_liquidCurveApplying) return;
            _liquidCurveDirty = true;
            _liquidCurveCanvas?.Load(WaterCoolerCurve.DefaultPoints);
            if (_liquidPumpStartSlider != null) _liquidPumpStartSlider.Value = 55;
            if (_liquidPumpTurboSlider != null) _liquidPumpTurboSlider.Value = 90;
        };
        Grid.SetColumn(restore, 2);
        curveActions.Children.Add(restore);
        panel.Children.Add(curveActions);
        _liquidCurveCanvas.Tag = curveActions;
        _liquidPumpStartSlider.Tag = pumpThresholds;
        Grid lightRow = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        lightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lightRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lightRow.Children.Add(new TextBlock
        {
            Text = WpfStrings.L("灯光", "Lighting"),
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        _liquidLightCombo = new ComboBox
        {
            Style = (Style)FindResource("RoundCombo"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        _liquidLightCombo.SelectionChanged += async (_, _) => await SetLiquidLightComboAsync();
        Grid.SetColumn(_liquidLightCombo, 1);
        lightRow.Children.Add(_liquidLightCombo);
        _liquidLightColorButton = new Button
        {
            Content = WpfStrings.L("颜色", "Color"),
            //  收口：宽屏根资源里没有 "MiniButton"（各子窗口有自己的局部同名样式）⇒
            //   原来直接 FindResource 会在宽窗构造时抛 ResourceReferenceKeyNotFoundException（启动崩溃）。
            //    有就用，没有回退到既有 FlatButton（ 不新增/不伪造样式资源；等 MainWindow.xaml 补定义后自动恢复）。
            Style = TryFindResource("MiniButton") as Style ?? (Style)FindResource("FlatButton"),
            MinWidth = 52,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _liquidLightColorButton.Click += async (_, _) => await PickLiquidLightColorAsync();
        Grid.SetColumn(_liquidLightColorButton, 2);
        lightRow.Children.Add(_liquidLightColorButton);
        _liquidLightStatus = new TextBlock
        {
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_liquidLightStatus, 3);
        lightRow.Children.Add(_liquidLightStatus);
        panel.Children.Add(lightRow);
        _liquidLightRow = lightRow;
        card.Child = panel;
        homeStack.Children.Add(card);
        _liquidCard = card;
        RefreshLiquidCooling();
    }

    private static ComboBox CreateLiquidCombo((string Label, string Tag)[] items)
    {
        ComboBox combo = new() { Style = (Style)Application.Current.FindResource("RoundCombo"), Width = 110 };
        foreach ((string label, string tag) in items)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        return combo;
    }

    private async Task SetLiquidComboAsync(bool pump)
    {
        if (_liquidSyncing || _owner == null)
        {
            return;
        }
        ComboBox? combo = pump ? _liquidPumpCombo : _liquidFanCombo;
        if (combo?.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string tag = item.Tag as string ?? "";
        if (!pump && string.Equals(tag, "curve", StringComparison.OrdinalIgnoreCase))
        {
            _owner?.WideOpenLiquidCurve();
            return;
        }
        int profile = int.TryParse(tag, out int parsed) ? parsed : -1;
        bool ok = pump
            ? await _owner.WideSetLiquidPumpAsync(profile)
            : await _owner.WideSetLiquidFanAsync(profile);
        StatusText.Text = ok ? (pump ? WpfStrings.L("水泵档位已下发", "Pump profile sent") : WpfStrings.L("风扇档位已下发", "Fan profile sent")) : WpfStrings.L("水冷档位下发失败", "Failed to send liquid cooling profile");
    }

    private async Task SetLiquidLightComboAsync()
    {
        if (_liquidLightSyncing || _owner == null || _liquidLightCombo?.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string profile = item.Tag as string ?? "";
        if (profile.Length == 0)
        {
            return;
        }
        bool ok = await _owner.WideApplyLiquidLightAsync(profile, _owner.WideLiquidLightColor);
        if (_liquidLightStatus != null)
        {
            _liquidLightStatus.Text = ok ? WpfStrings.L("灯光已下发", "Lighting sent") : WpfStrings.L("灯光下发失败", "Failed to send lighting");
        }
        StatusText.Text = ok ? WpfStrings.L("水冷灯光已下发", "Liquid cooling lighting sent") : WpfStrings.L("水冷灯光下发失败", "Failed to send liquid cooling lighting");
    }

    private async Task PickLiquidLightColorAsync()
    {
        if (_owner == null)
        {
            return;
        }
        ColorPickerWindow picker = new(_owner.WideLiquidLightColor);
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color color)
        {
            return;
        }
        LiquidCoolingLightService.SaveColor(color);
        string profile = _owner.WideLiquidLightProfile;
        if (!LiquidCoolingLightService.IsCustom(profile))
        {
            profile = "custom_static";
        }
        bool ok = await _owner.WideApplyLiquidLightAsync(profile, color);
        if (_liquidLightStatus != null)
        {
            _liquidLightStatus.Text = ok ? WpfStrings.L("颜色已下发", "Color sent") : WpfStrings.L("颜色下发失败", "Failed to send color");
        }
        StatusText.Text = ok ? WpfStrings.L("水冷颜色已下发", "Liquid cooling color sent") : WpfStrings.L("水冷颜色下发失败", "Failed to send liquid cooling color");
        if (_liquidLightColorButton != null)
        {
            _liquidLightColorButton.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
        }
    }

    internal void RefreshFromOwner()
    {
        RefreshHomeExtras();
        // 迷你窗可能刚新建/删除自定义配置；切回宽屏时同步重建自定义列表。
        RefreshCustomModeEditor();
    }

    internal void RefreshLiquidCooling()
    {
        if (_liquidCard == null || _owner == null)
        {
            return;
        }
        bool visible = _owner.WideLiquidVisible;
        _liquidCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            return;
        }
        bool supported = _owner.WideLiquidSupported;
        if (_liquidStatusButton != null)
        {
            _liquidStatusButton.Content = supported
                ? (_owner.WideLiquidConnected ? WpfStrings.LiquidConnected : WpfStrings.LiquidDisconnected)
                : _owner.WideLiquidStatus;
        }
        bool curveEnabled = _owner.WideLiquidCurveEnabled;
        if (_liquidFanCombo != null) _liquidFanCombo.IsEnabled = supported;
        _liquidSyncing = true;
        if (_liquidPumpCombo != null)
        {
            _liquidPumpCombo.IsEnabled = supported && !curveEnabled;
            OriginalStyleWindow.SyncLiquidPumpChoices(_liquidPumpCombo, _owner.WideLiquidUsesBlePumpProfiles, curveEnabled);
            SelectLiquidCombo(_liquidPumpCombo, curveEnabled ? -1 : _owner.WideLiquidPump);
        }
        SelectLiquidCombo(_liquidFanCombo, _owner.WideLiquidFan);
        _liquidSyncing = false;
        if (_liquidCurveCanvas != null)
        {
            bool curveSupported = _owner.WideLiquidCurveSupported;
            _liquidCurveCanvas.Visibility = Visibility.Visible;
            _liquidCurveCanvas.IsEnabled = !_liquidCurveApplying;
            if (_liquidCurveCanvas.Tag is Grid actions)
            {
                actions.Visibility = Visibility.Visible;
            }
            if (_liquidCurveApplyButton != null)
            {
                _liquidCurveApplyButton.IsEnabled = curveSupported && !_liquidCurveApplying;
            }
            if (_liquidPumpStartSlider != null && _liquidPumpStartSlider.Tag is Grid thresholds)
            {
                thresholds.Visibility = Visibility.Visible;
                _liquidPumpStartSlider.IsEnabled = curveSupported && !_liquidCurveApplying;
            }
            if (_liquidPumpTurboSlider != null)
            {
                _liquidPumpTurboSlider.IsEnabled = curveSupported && !_liquidCurveApplying;
            }
            if (!_liquidCurveDirty && !_liquidCurveApplying)
            {
                _liquidCurveCanvas.Load(_owner.WideLiquidCurvePoints);
                _liquidCurveSyncing = true;
                try
                {
                    if (_liquidPumpStartSlider != null) _liquidPumpStartSlider.Value = WaterCoolerCurve.PumpStartTemp;
                    if (_liquidPumpTurboSlider != null) _liquidPumpTurboSlider.Value = WaterCoolerCurve.PumpTurboTemp;
                }
                finally
                {
                    _liquidCurveSyncing = false;
                }
            }
        }
        bool lightSupported = _owner.WideLiquidLightSupported;
        if (_liquidLightRow != null)
        {
            // 宽屏水冷卡可见时，灯光行始终可见；未连接时置灰。
            _liquidLightRow.Visibility = Visibility.Visible;
        }
        if (!lightSupported)
        {
            _liquidLightSyncing = true;
            try
            {
                if (_liquidLightCombo != null)
                {
                    _liquidLightCombo.Items.Clear();
                    _liquidLightCombo.Items.Add(new ComboBoxItem { Content = "未连接/不支持", Tag = "" });
                    _liquidLightCombo.SelectedIndex = 0;
                    _liquidLightCombo.IsEnabled = false;
                }
                if (_liquidLightColorButton != null)
                {
                    _liquidLightColorButton.IsEnabled = false;
                }
                if (_liquidLightStatus != null)
                {
                    _liquidLightStatus.Text = "水冷未连接";
                }
            }
            finally
            {
                _liquidLightSyncing = false;
            }
        }
        if (lightSupported)
        {
            IReadOnlyList<LiquidLightOption> options = _owner.WideLiquidLightOptions;
            string saved = _owner.WideLiquidLightProfile;
            int selected = 0;
            _liquidLightSyncing = true;
            try
            {
                if (_liquidLightCombo != null)
                {
                    _liquidLightCombo.Items.Clear();
                    for (int i = 0; i < options.Count; i++)
                    {
                        LiquidLightOption option = options[i];
                        _liquidLightCombo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Profile });
                        if (string.Equals(option.Profile, saved, StringComparison.Ordinal))
                        {
                            selected = i;
                        }
                    }
                    _liquidLightCombo.SelectedIndex = selected;
                    _liquidLightCombo.IsEnabled = true;
                }
                if (_liquidLightColorButton != null)
                {
                    System.Drawing.Color color = _owner.WideLiquidLightColor;
                    _liquidLightColorButton.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
                    _liquidLightColorButton.IsEnabled = true;
                }
                if (_liquidLightStatus != null)
                {
                    _liquidLightStatus.Text = string.IsNullOrWhiteSpace(saved) ? "" : WpfStrings.L("已保存：", "Saved: ") + saved;
                }
            }
            finally
            {
                _liquidLightSyncing = false;
            }
        }
    }

    private async System.Threading.Tasks.Task ApplyWideLiquidCurveAsync()
    {
        if (_owner == null || _liquidCurveCanvas == null || _liquidCurveApplying)
        {
            return;
        }
        int start = (int)Math.Round(_liquidPumpStartSlider?.Value ?? 55);
        int turbo = (int)Math.Round(_liquidPumpTurboSlider?.Value ?? 90);
        var points = _liquidCurveCanvas.Points;
        _liquidCurveApplying = true;
        _liquidCurveDirty = true;
        RefreshLiquidCooling();
        bool ok = false;
        try
        {
            ok = await _owner.WideSetLiquidCurveAsync(points, start, turbo);
            if (ok) _liquidCurveDirty = false;
        }
        catch (Exception ex)
        {
            Logger.WriteError("[water-curve] 应用失败：" + ex.Message);
        }
        finally
        {
            _liquidCurveApplying = false;
            RefreshLiquidCooling();
        }
        StatusText.Text = ok ? "水冷曲线已应用（未验证）" : "水冷曲线应用失败：请确认 BLE 水冷已连接";
    }

    private static void SelectLiquidCombo(ComboBox? combo, int value)
    {
        if (combo == null) return;
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && item.Tag is string tag
                && (value == -3 ? tag == "curve" : int.TryParse(tag, out int profile) && profile == value))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        // -2/未知档位时回退到第一个“自动”，不要留下空下拉
        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private static bool ResolveWideLightVisible(string key, bool supported)
    {
        string mode = AppConfig.GetString(key) ?? "auto";
        if (string.Equals(mode, "show", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(mode, "hide", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return supported;
    }

    internal void RefreshCustomModeEditor(bool followOwner = false)
    {
        if (_customModeInlineWindow == null && _fanView == null) return;
        try
        {
            string id = ResolveWideConfiguration(followOwner && !HasPendingInlineFanEdits);
            if (string.IsNullOrWhiteSpace(id)) return;
            if (_customModeInlineWindow is { EditingSharedProfile: false } editor
                && !string.Equals(editor.SelectedModeId, id, StringComparison.Ordinal))
            {
                editor.BindMode(id);
                id = editor.SelectedModeId ?? id;
            }
            RefreshInlineFanCurveMode(id);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[wide] Refresh mode editors: " + ex.Message);
        }
    }

    private void ApplyWideUiVisibilityFromOwner()
    {
        if (Dispatcher.CheckAccess())
        {
            BuildLightingCards();
            RefreshIgpuSaving();
        }
        else
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                BuildLightingCards();
                RefreshIgpuSaving();
            }));
        }
    }

    private void ReleaseLightingEditors()
    {
        foreach (DispatcherTimer timer in _lightCardApplyTimers)
        {
            timer.Stop();
        }
        _lightCardApplyTimers.Clear();
        foreach (LightEditorWindow oldEditor in _inlineLightEditors)
        {
            oldEditor.Close();
        }
        _inlineLightEditors.Clear();
        _inlineLightEditorWindow?.Close();
        _inlineLightEditorWindow = null;
    }

    private TextBlock? _ip3BacklightStatus;

    internal void RefreshIp3BacklightStatus()
    {
        if (_ip3BacklightStatus != null)
        {
            string status = WpfBackend.Ip3BacklightStatus(WpfBackend.HwOrProgram);
            _ip3BacklightStatus.Text = WpfStrings.L("键盘背光（只读）", "Keyboard backlight (read-only)") + "  " + status;
        }
    }

    private void BuildLightingCards()
    {
        if (LightingCardsGrid == null)
        {
            return;
        }
        // 重建前先清空（OnBackendReady 会再次调用本方法；原来不清空导致灯光卡整组重复 ）
        // 先把旧卡的合并计时器停掉再拆 UI，避免旧卡 pending 的 slider 值在重建后补发
        ReleaseLightingEditors();
        LightingCardsGrid.Children.Clear();
        _keyboardCardEditableBody = null;
        _keyboardConsoleButton = null;
        BuildLightingGlobalControls();
        var hw = WpfBackend.HwOrProgram;
        _ip3BacklightStatus = null;
        if (hw?.Ip3BacklightReadOnly == true)
        {
            _ip3BacklightStatus = new TextBlock { Margin = new Thickness(0, 6, 0, 6), TextWrapping = TextWrapping.Wrap };
            LightingCardsGrid.Children.Add(_ip3BacklightStatus);
            RefreshIp3BacklightStatus();
        }
        //  （宽屏 HID / 白色背光入口）：能力判定与迷你窗同判据；
        //    判定异常/无设备一律按「不支持」处理 ⇒ 不建对应入口、不伪造能力
        bool hidKeyboard = false;
        bool whiteKeyboard = false;
        try
        {
            hidKeyboard = WideIsHidKeyboard();
            whiteKeyboard = WideIsWhiteBacklightKeyboard();
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 键盘能力判定异常（按不支持处理，⛔ 不伪造能力）：" + ex);
        }
        LogKeyboardCapabilityDecision(hidKeyboard, whiteKeyboard);
        (string Effect, string Name)[] keyboardEffects;
        try
        {
            keyboardEffects = _owner?.WideKeyboardEffects() ?? Array.Empty<(string, string)>();
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 读取键盘效果表失败（本次不建键盘卡，⛔ 不伪造能力）：" + ex);
            keyboardEffects = Array.Empty<(string, string)>();
        }
        if (MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda == true && keyboardEffects.Length > 0)
        {
            // 与迷你窗 EffectsForCurrentBackend 同判据（宝龙达固件只支持 单色/彩虹；
            //    能力位驱动、不硬编码机型）⇒ 宽屏内联卡与完整编辑器都不再露出无效效果
            keyboardEffects = new[]
            {
                ("Single", MROToolkit.Properties.Strings.EffectSingle),
                ("Rainbow", MROToolkit.Properties.Strings.EffectRainbow)
            };
        }
        var channels = new List<(string Topic, string Title, (string Effect, string Name)[] Effects)>
        {
            ("Keyboard/Ctrl", WpfStrings.LightingKeyboard, keyboardEffects),
            ("HidLightbar/Ctrl", WpfStrings.LightingStrip, LightingCatalog.CurrentLightbarEffects()),
            ("HidLightbar_Logo/Ctrl", WpfStrings.LightingLogo, LightingCatalog.CurrentLogoEffects()),
            ("HidLightbar_Hinge/Ctrl", WpfStrings.LightingHinge, LightingCatalog.HingeEffects),
            ("HidLightbar_Sync/Ctrl", WpfStrings.LightingSync, LightingCatalog.SyncEffects)
        };
        bool hasKeyboard = MROToolkit.Desktop.Services.WpfBackend.FeatureState("KeyboardLight") == 1;
        if (MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily == true)
        {
            // NUC/UMI：HID 单键 RGB 优先；没有 HID 时看 EC 单区支持位（0x766 bit2）。
                hasKeyboard = hasKeyboard
                || WpfBackend.rgb?.IsConnected == true
                || (hw?.IsNucOnly == true && MROToolkit.Desktop.Services.WpfBackend.IsNucSingleZoneKeyboard());
        }
        if (MROToolkit.Desktop.Services.WpfBackend.EcKeyboardActiveNow)
        {
            hasKeyboard = MROToolkit.Desktop.Services.WpfBackend.EcKeyboardControllableNow;
        }
        bool legacyKeyboard = hasKeyboard;
        hasKeyboard = _owner?.ResolveLightChannelForMini("Keyboard/Ctrl", legacyKeyboard) ?? legacyKeyboard;
        if (hw?.IsIp3Mold == true) hasKeyboard = hw.Ip3BacklightAvailable;
        bool hasLightbar = (hw?.SupportsLightbar ?? false)
            || MROToolkit.Desktop.Services.WpfBackend.LocalLightbarSupported;
        bool legacyLightbar = hasLightbar;
        hasLightbar = _owner?.ResolveLightChannelForMini("HidLightbar/Ctrl", legacyLightbar) ?? legacyLightbar;
        bool hasLogo = (hw?.SupportsLogoLight ?? false)
            || MROToolkit.Desktop.Services.WpfBackend.LocalLogoSupported;
        bool logoSupport = _owner?.ResolveLightChannelForMini("HidLightbar_Logo/Ctrl", hasLogo) ?? hasLogo;
        bool logoVisible = ResolveWideLightVisible("light_logo_ui", logoSupport);
        bool hasHinge = (hw?.SupportsHingeLight ?? false)
            || MROToolkit.Desktop.Services.WpfBackend.LocalHingeSupported;
        bool hasSync = hw?.SupportsSyncLight ?? false;
        bool legacyHinge = hasHinge;
        bool legacySync = hasSync;
        hasHinge = _owner?.ResolveLightChannelForMini("HidLightbar_Hinge/Ctrl", legacyHinge) ?? legacyHinge;
        hasSync = _owner?.ResolveLightChannelForMini("HidLightbar_Sync/Ctrl", legacySync) ?? legacySync;
        foreach ((string topic, string title, (string Effect, string Name)[] effects) in channels)
        {
            bool supported = topic switch
            {
                "Keyboard/Ctrl" => hasKeyboard,
                "HidLightbar/Ctrl" => ResolveWideLightVisible("light_strip_ui", hasLightbar),
                "HidLightbar_Logo/Ctrl" => logoVisible,
                "HidLightbar_Hinge/Ctrl" => hasHinge,
                _ => hasSync
            };
            if (effects.Length > 0 && supported)
            {
                bool isKeyboard = string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal);
                LightingCardsGrid.Children.Add(BuildLightCard(
                    topic,
                    title,
                    effects,
                    hidKeyboard: isKeyboard && hidKeyboard,
                    whiteKeyboard: isKeyboard && whiteKeyboard));
            }
        }
    }

    private void BuildLightingGlobalControls()
    {
        if (_owner == null || _lightingView == null) return;
        LightingOffBatteryToggle.IsChecked = _owner.WideLightOffOnBattery;
        bool? alwaysOn = _owner.Ip3BacklightAlwaysState;
        _lightingView.LightingIdleControls.Visibility = _owner.UsesIp3Lighting ? Visibility.Collapsed : Visibility.Visible;
        _lightingView.Ip3BacklightAlwaysSwitch.Visibility = alwaysOn.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (_lightingView.Ip3BacklightAlwaysSwitch.IsEnabled)
            _lightingView.Ip3BacklightAlwaysSwitch.IsChecked = alwaysOn == true;
        if (_owner.UsesIp3Lighting) return;

        ComboBox combo = new() { Style = (Style)FindResource("RoundCombo"), Width = 180, Height = 34,
            HorizontalAlignment = HorizontalAlignment.Left };
        int current = _owner.WideLightIdleSeconds();
        foreach ((string label, int seconds) in _owner.WideLightIdleOptions())
        {
            ComboBoxItem item = new() { Content = label, Tag = seconds };
            combo.Items.Add(item);
            if (seconds == current) combo.SelectedItem = item;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: int seconds })
                _owner.WideSetLightIdleSeconds(seconds);
        };
        LightingIdlePanel.Children.Clear();
        LightingIdlePanel.Children.Add(combo);
    }

    private async void CalibrationDeleteIcc_Click(object sender, RoutedEventArgs e)
    {
        if (CalibrationIccCombo.SelectedItem is not string file) return;
        if (MessageBox.Show(this, WpfStrings.DeleteButton_Content + " " + file + "？",
            WpfStrings.CalibrationSettingsWindow_Text_3, MessageBoxButton.YesNo,
            MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        bool deleted = await Task.Run(() => IccHelper.DeleteIcc(file));
        if (!deleted) StatusText.Text = WpfStrings.DisplayCalibrationFailed;
        _owner?.NotifyCustomCalibrationChanged();
    }

    private async void LightingIp3BacklightAlwaysSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_owner != null && sender is CheckBox control)
            StatusText.Text = await _owner.ApplyIp3BacklightAlwaysAsync(control);
    }

    private void LightingOffBatteryToggle_Click(object sender, RoutedEventArgs e)
    {
        _owner?.WideSetLightOffOnBattery(LightingOffBatteryToggle.IsChecked == true);
    }

    private Border BuildInlineEditorCard(string topic, string title, (string Effect, string Name)[] effects, bool whiteBacklightOnly)
    {
        LightEditorWindow editor = new(topic, title, effects, whiteBacklightOnly, ApplyWideLightIntentAsync);
        editor.ObservePowerFrom(_owner);
        editor.PrepareWideInline();
        UIElement? editorContent = editor.Content as UIElement;
        editor.Content = null;
        CheckBox power = new()
        {
            Style = (Style)FindResource("HeaderSwitch"),
            IsChecked = editor.PowerOn,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        editor.BindPowerIndicator(power);
        power.Click += (_, _) => editor.SetPower(power.IsChecked == true);
        StackPanel header = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("CardTitle"), VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(power);
        if (topic == LightingTopics.Keyboard && !whiteBacklightOnly && WpfBackend.SupportsFirmwareWelcome)
        {
            Button welcome = new()
            {
                Content = "固件灯效存档",
                Style = (Style)FindResource("GhostButton"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            welcome.Click += (_, _) => FirmwareArchiveWindow.Open(welcome);
            header.Children.Add(welcome);
        }
        Grid layout = new();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(header, 0);
        layout.Children.Add(header);
        if (editorContent != null)
        {
            Grid.SetRow(editorContent, 1);
            layout.Children.Add(editorContent);
        }
        if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
        {
            TextBlock hint = new()
            {
                Text = whiteBacklightOnly
                    ? WpfStrings.L("白色背光键盘", "White backlit keyboard")
                    : WpfStrings.L("单分区键盘", "Single-zone keyboard"),
                Style = (Style)FindResource("MutedText"),
                Margin = new Thickness(6, 0, 6, 2)
            };
            Grid.SetRow(hint, 2);
            layout.Children.Add(hint);
        }
        _inlineLightEditors.Add(editor);
        if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
            return BuildKeyboardCard(layout);
        return new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 10), Child = layout };
    }

    private Border BuildLightCard(string topic, string title, (string Effect, string Name)[] effects, bool hidKeyboard = false, bool whiteKeyboard = false)
    {
        // 非 HID 通道直接内联完整编辑器（原二级菜单已验证可下发），不再由宽屏自绘一套控件。
        if (!hidKeyboard)
        {
            return BuildInlineEditorCard(topic, title, effects, whiteKeyboard);
        }
        LightChannelSettings settings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, effects[0].Effect);
        bool keyboardChannel = string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal);
        bool gradeLightChannel = IsGradeLightChannel(topic);
        //  （当前设备）：HID 单键键盘亮度是连续的 0..100 ⇒ 主界面卡也按百分比给；
        //   EC / 白色背光 / 宝龙达仍按各自档位（4 档 / 2 档 / 校准上限）。
        bool hidContinuous = keyboardChannel && MROToolkit.Desktop.Services.WpfBackend.IsHidKeyboardNow();
        int maxLight = whiteKeyboard ? 2 : (hidContinuous ? 100 : (keyboardChannel || gradeLightChannel ? 4 : 100));
        int light = whiteKeyboard
            ? (settings.Light >= 3 ? 2 : Math.Clamp(settings.Light, 1, 2))
            : hidContinuous
                ? settings.RestoreBrightnessPercent
                : gradeLightChannel || keyboardChannel
                    ? Math.Clamp(settings.Light, 0, 4)
                    : Math.Clamp(settings.Light * 25, 0, 100);
        int colorArgb = settings.ColorArgb;
        int breathingIndex = Math.Clamp(settings.BreathingIndex, 1, 4);
        bool singleZoneKeyboard = topic == "Keyboard/Ctrl"
            && MROToolkit.Desktop.Services.WpfBackend.Hw is { } keyboardHw
            && MROToolkit.Desktop.Services.LightingFacts.IsSingleZoneRgb(keyboardHw.Capabilities.KeyboardType);
        Slider? sliderRef = null;
        Slider? speedRef = null;
        bool powerOn = settings.PowerOn;
        string selectedEffect = Array.Exists(effects, item => item.Effect == settings.Effect) ? settings.Effect : effects[0].Effect;
        if (hidKeyboard && WpfBackend.rgb is { } hidState)
        {
            // HID 键盘卡初始状态以 HID 键盘配置为准（与迷你窗 FillKeyboardEffects 同判据）
            string hidEffect = "hid:" + hidState.KbHidMode;
            if (Array.Exists(effects, item => item.Effect == hidEffect))
            {
                selectedEffect = hidEffect;
            }
            powerOn = hidState.KbPowerOn;
            // HID 真实亮度优先（设备连着时比存档新）；连续机型直接取百分比，其它仍按档位回读。
            int liveHidBrightness = MROToolkit.Desktop.Services.WpfBackend.CurrentHidBrightness();
            light = hidContinuous
                ? Math.Clamp(liveHidBrightness >= 0 ? liveHidBrightness : light, 0, 100)
                : Math.Clamp(MROToolkit.Desktop.Services.WpfBackend.MapHidBrightnessToLevel(hidState.Brightness), 0, maxLight);
        }
        ToggleButton? powerRef = null;
        Action<string>? updateEffectUi = null;
        bool lightUiSyncing = false;
        StackPanel colorSection = new();
        StackPanel mixSection = new();
        WrapPanel mixPanel = new();
        StackPanel breathSection = new();
        WrapPanel breathPanel = new();
        List<Button> breathButtons = new();
        List<Button> mixButtons = new();
        StackPanel manualSection = new();
        WrapPanel manualPanel = new();
        List<Button> manualButtons = new();
        int[] manualIndexes = (settings.ManualIndexes ?? LightChannelSettings.DefaultManualIndexes).ToArray();
        int[] mixColors = (MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, "ColorMarquee").MixColors ?? LightChannelSettings.DefaultMixColors).ToArray();
        void RefreshMixButtons()
        {
            for (int i = 0; i < mixColors.Length && i < mixButtons.Count; i++)
            {
                System.Drawing.Color c = System.Drawing.Color.FromArgb(mixColors[i]);
                mixButtons[i].Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
                mixButtons[i].ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
        }
        void SaveMixColors()
        {
            try
            {
                LightChannelSettings current = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, selectedEffect) with { MixColors = (int[])mixColors.Clone() };
                MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(topic, current);
                LightChannelSettings marquee = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, "ColorMarquee") with { MixColors = (int[])mixColors.Clone() };
                MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(topic, marquee);
            }
            catch
            {
            }
        }
        DispatcherTimer lightApplyTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        lightApplyTimer.Tick += (_, _) =>
        {
            lightApplyTimer.Stop();
            _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, powerRef?.IsChecked == true, channelPowerOsd: true);
        };
        _lightCardApplyTimers.Add(lightApplyTimer);
        // 速度改动单独一路 500ms 防抖：拖动时一次都不下发，停下后只下发最后一次。
        DispatcherTimer speedApplyTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        speedApplyTimer.Tick += (_, _) =>
        {
            speedApplyTimer.Stop();
            _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, powerRef?.IsChecked == true, channelPowerOsd: true);
        };
        _lightCardApplyTimers.Add(speedApplyTimer);

        Grid layout = new();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });

        StackPanel left = new();
        CheckBox power = new()
        {
            Style = (Style)FindResource("HeaderSwitch"),
            IsChecked = powerOn,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        StackPanel header = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("CardTitle"), VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(power);
        if (hidKeyboard)
        {
            Button hidEdit = new()
            {
                Content = WpfStrings.L("HID 编辑", "HID editor"),
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            };
            hidEdit.Click += (_, _) => OpenWideHidKeyboardEditor(title);
            header.Children.Add(hidEdit);
        }
        _owner?.BindLightPower(topic, power);
        powerRef = power;
        left.Children.Add(header);
        TextBlock hint = new()
        {
            Text = WpfStrings.AdjustHint,
            Style = (Style)FindResource("MutedText"),
            Margin = new Thickness(0, 4, 0, 10)
        };
        left.Children.Add(hint);
        Grid effectRow = new() { Margin = new Thickness(0, 4, 0, 8) };
        effectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        effectRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock effectLabel = new()
        {
            Text = WpfStrings.L("效果", "Effect"),
            Style = (Style)FindResource("MutedText"),
            Width = 42,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        effectRow.Children.Add(effectLabel);
        ComboBox effectCombo = new() { Style = (Style)FindResource("RoundCombo"), MinWidth = 160 };
        foreach ((string effect, string name) in effects)
        {
            effectCombo.Items.Add(new ComboBoxItem { Content = name, Tag = effect });
            if (effect == selectedEffect)
                effectCombo.SelectedIndex = effectCombo.Items.Count - 1;
        }
        Grid.SetColumn(effectCombo, 1);
        effectRow.Children.Add(effectCombo);
        effectCombo.SelectionChanged += (_, _) =>
        {
            if (effectCombo.SelectedItem is not ComboBoxItem { Tag: string effectId }) return;
            selectedEffect = effectId;
            updateEffectUi?.Invoke(effectId);
            _ = ApplyLightCardAsync(topic, effectId, sliderRef!, speedRef!, colorArgb, mixColors,
                breathingIndex, manualIndexes, power.IsChecked == true);
        };
        left.Children.Add(effectRow);
        if (effects.Any(item => item.Name.EndsWith(" *", StringComparison.Ordinal)))
            left.Children.Add(new TextBlock { Text = "带 * 号的是软件灯效", Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 0, 0, 6) });
        Grid.SetColumn(left, 0);
        layout.Children.Add(left);

        StackPanel right = new() { VerticalAlignment = VerticalAlignment.Center };
        Border swatch = new()
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(5),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255,
                (byte)((colorArgb >> 16) & 0xFF), (byte)((colorArgb >> 8) & 0xFF), (byte)(colorArgb & 0xFF)))
        };
        TextBlock colorLabel = new()
        {
            Text = WpfStrings.L("自定义颜色", "Custom color"),
            Style = (Style)FindResource("MutedText"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        StackPanel colorContent = new() { Orientation = Orientation.Horizontal };
        colorContent.Children.Add(swatch);
        colorContent.Children.Add(colorLabel);
        Button color = new()
        {
            Content = colorContent,
            Style = (Style)FindResource("GhostButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 0, 8),
            ToolTip = $"#{colorArgb:X8}"
        };
        color.Click += (_, _) =>
        {
            if (ColorPickerWindow.ChooseCustomColor(this, System.Drawing.Color.FromArgb(colorArgb)) is System.Drawing.Color picked)
            {
                colorArgb = picked.ToArgb();
                swatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255, picked.R, picked.G, picked.B));
                color.ToolTip = $"#{colorArgb:X8}";
                _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, power.IsChecked == true);
            }
        };
        UniformGrid presets = new()
        {
            Columns = 8,
            Width = 240,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 2)
        };
        (string Name, int Argb)[] palette = ColorPickerWindow.PresetColors
            .Select(presetColor => (Name: $"#{presetColor.R:X2}{presetColor.G:X2}{presetColor.B:X2}", Argb: presetColor.ToArgb()))
            .ToArray();
        foreach ((string name, int argbValue) in palette)
        {
            int presetArgb = argbValue;
            Button preset = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255,
                    (byte)((presetArgb >> 16) & 0xFF), (byte)((presetArgb >> 8) & 0xFF), (byte)(presetArgb & 0xFF))),
                BorderBrush = (Brush)FindResource("CardBorderBrush"),
                BorderThickness = new Thickness(1),
                ToolTip = name
            };
            preset.Click += (_, _) =>
            {
                colorArgb = presetArgb;
                swatch.Background = preset.Background;
                color.ToolTip = $"#{colorArgb:X8}";
                _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, power.IsChecked == true);
            };
            presets.Children.Add(preset);
        }
        colorSection.Children.Add(presets);
        colorSection.Children.Add(color);
        for (int i = 0; i < 7; i++)
        {
            int index = i;
            System.Drawing.Color c = System.Drawing.Color.FromArgb(mixColors[index]);
            Button mixSwatch = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                BorderBrush = (Brush)FindResource("CardBorderBrush"),
                BorderThickness = new Thickness(1),
                ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            };
            mixSwatch.Click += (_, _) =>
            {
                ColorPickerWindow picker = new(System.Drawing.Color.FromArgb(mixColors[index])) { Owner = this };
                if (picker.ShowDialog() == true && picker.Result is System.Drawing.Color picked)
                {
                    mixColors[index] = picked.ToArgb();
                    RefreshMixButtons();
                    SaveMixColors();
                    _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, power.IsChecked == true);
                }
            };
            mixButtons.Add(mixSwatch);
            mixPanel.Children.Add(mixSwatch);
        }
        mixSection.Children.Add(new TextBlock { Text = WpfStrings.LightEditorWindow_Text_5, Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 0, 0, 4) });
        mixSection.Children.Add(mixPanel);
        for (int i = 0; i < 4; i++)
        {
            int index = i + 1;
            System.Drawing.Color c = System.Drawing.Color.FromArgb(MROToolkit.Desktop.Services.WpfBackend.BreathingPaletteColor(i));
            Button breathSwatch = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                BorderBrush = (Brush)FindResource("CardBorderBrush"),
                BorderThickness = new Thickness(index == breathingIndex ? 2 : 0)
            };
            breathSwatch.Click += (_, _) =>
            {
                breathingIndex = index;
                for (int j = 0; j < breathButtons.Count; j++)
                {
                    breathButtons[j].BorderThickness = new Thickness(j + 1 == breathingIndex ? 2 : 0);
                }
                _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, power.IsChecked == true);
            };
            breathButtons.Add(breathSwatch);
            breathPanel.Children.Add(breathSwatch);
        }
        breathSection.Children.Add(new TextBlock { Text = WpfStrings.LightBreathingColor, Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 0, 0, 4) });
        breathSection.Children.Add(breathPanel);
        void RefreshManualButtons()
        {
            for (int i = 0; i < manualButtons.Count && i < manualIndexes.Length; i++)
            {
                System.Drawing.Color c = System.Drawing.Color.FromArgb(
                    LightChannelSettings.ManualPalette[Math.Clamp(manualIndexes[i], 1, 29) - 1]);
                manualButtons[i].Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
                manualButtons[i].ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
        }
        for (int i = 0; i < 6; i++)
        {
            int index = i;
            manualIndexes[index] = Math.Clamp(manualIndexes[index], 1, 29);
            System.Drawing.Color c = System.Drawing.Color.FromArgb(
                LightChannelSettings.ManualPalette[manualIndexes[index] - 1]);
            Button manualSwatch = new()
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                BorderBrush = (Brush)FindResource("CardBorderBrush"),
                BorderThickness = new Thickness(1),
                ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            };
            manualSwatch.Click += (_, _) =>
            {
                ColorPickerWindow picker = new(System.Drawing.Color.FromArgb(
                    LightChannelSettings.ManualPalette[Math.Clamp(manualIndexes[index], 1, 29) - 1])) { Owner = this };
                if (picker.ShowDialog() == true && picker.Result is System.Drawing.Color picked)
                {
                    manualIndexes[index] = NearestManualPaletteIndex(picked);
                    RefreshManualButtons();
                    _ = ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors, breathingIndex, manualIndexes, power.IsChecked == true);
                }
            };
            manualButtons.Add(manualSwatch);
            manualPanel.Children.Add(manualSwatch);
        }
        manualSection.Children.Add(new TextBlock { Text = WpfStrings.L("手动分区颜色", "Manual zone colors"), Style = (Style)FindResource("MutedText"), Margin = new Thickness(0, 0, 0, 4) });
        manualSection.Children.Add(manualPanel);
        right.Children.Add(colorSection);
        right.Children.Add(mixSection);
        right.Children.Add(breathSection);
        right.Children.Add(manualSection);
        Slider slider = new() { Style = (Style)FindResource("RoundSlider"), Minimum = whiteKeyboard ? 1 : 0, Maximum = maxLight, Value = light };
        sliderRef = slider;
        TextBlock value = new()
        {
            Text = hidContinuous ? light + "%" : light + "/" + maxLight,
            Style = (Style)FindResource("MutedText"),
            Width = 48,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid brightness = new() { Margin = new Thickness(0, 2, 0, 8) };
        brightness.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        brightness.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        brightness.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock brightnessLabel = new() { Text = WpfStrings.Brightness, Style = (Style)FindResource("MutedText"), MinWidth = 42, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)) { brightnessLabel.Width = 42; }
        brightness.Children.Add(brightnessLabel);
        Grid.SetColumn(slider, 1);
        brightness.Children.Add(slider);
        Grid.SetColumn(value, 2);
        brightness.Children.Add(value);
        Slider speed = new()
        {
            Style = (Style)FindResource("RoundSlider"),
            Minimum = 0,
            Maximum = 4,
            Value = Math.Clamp(settings.Speed, 0, 4)
        };
        speedRef = speed;
        Grid speedRow = new() { Margin = new Thickness(0, 0, 0, 0) };
        speedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        speedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        speedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock speedLabel = new() { Text = WpfStrings.Speed, Style = (Style)FindResource("MutedText"), MinWidth = 42, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)) { speedLabel.Width = 42; }
        TextBlock speedText = new()
        {
            Text = (int)speed.Value + "/4",
            Style = (Style)FindResource("MutedText"),
            Width = 44,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        speedRow.Children.Add(speedLabel);
        Grid.SetColumn(speed, 1);
        speedRow.Children.Add(speed);
        Grid.SetColumn(speedText, 2);
        speedRow.Children.Add(speedText);
        left.Children.Add(speedRow);
        left.Children.Add(brightness);
        // 速度滑块：拖动过程中只改数字（ 不重启灯效：轮播每次重启都从第一个颜色开始），松手后再下发。
        bool speedDragging = false;
        speed.AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
            new System.Windows.Controls.Primitives.DragStartedEventHandler((_, _) =>
            {
                speedDragging = true;
                speedApplyTimer.Stop();
            }));
        speed.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) =>
            {
                speedDragging = false;
                speedApplyTimer.Stop();
                speedApplyTimer.Start();
            }));
        speed.ValueChanged += (_, _) =>
        {
            speedText.Text = (int)Math.Round(speed.Value) + "/" + (int)speed.Maximum;
            if (lightUiSyncing || speedDragging) return;
            speedApplyTimer.Stop();
            speedApplyTimer.Start();
        };
        Grid.SetColumn(right, 2);
        layout.Children.Add(right);
        power.Click += async (_, _) =>
        {
            lightApplyTimer.Stop();
            speedApplyTimer.Stop();
            power.IsEnabled = false;
            try
            {
                await ApplyLightCardAsync(topic, selectedEffect, sliderRef!, speedRef!, colorArgb, mixColors,
                    breathingIndex, manualIndexes, power.IsChecked == true, powerClick: true);
            }
            finally
            {
                if (_owner?.DisplayedLightPower(topic) is bool displayed)
                {
                    power.SetCurrentValue(ToggleButton.IsCheckedProperty, displayed);
                }
                power.IsEnabled = true;
            }
        };
        slider.ValueChanged += (_, _) =>
        {
            int currentLight = (int)Math.Round(slider.Value);
            value.Text = hidContinuous ? currentLight + "%" : currentLight + "/" + maxLight;
            if (lightUiSyncing) return;
            lightApplyTimer.Stop();
            lightApplyTimer.Start();
        };
        updateEffectUi = effect =>
        {
            lightUiSyncing = true;
            try
            {
                bool hidEffect = effect.StartsWith("hid:", StringComparison.Ordinal);
                int hidColorMode = -1;
                bool hidColorEffect = hidEffect
                    && int.TryParse(effect.AsSpan(4), out hidColorMode) && HidStreamerEffects.HasColor(hidColorMode);
                bool manual = keyboardChannel && !hidEffect && string.Equals(effect, "Manual", StringComparison.Ordinal);
                bool breathPalette = keyboardChannel && !hidEffect && singleZoneKeyboard && string.Equals(effect, "Breathing", StringComparison.Ordinal);
                bool singleColor;
                bool mixColor;
                if (hidEffect)
                {
                    singleColor = hidColorEffect;
                    mixColor = false;
                }
                else if (LightingCatalog.IsLightbarColorBreathing(topic, effect))
                {
                    singleColor = false;
                    mixColor = true;
                }
                else if (gradeLightChannel)
                {
                    int colorMode = LightingCatalog.LightEffectColorMode(effect);
                    singleColor = colorMode == 1;
                    mixColor = colorMode == 7;
                }
                else if (keyboardChannel)
                {
                    singleColor = !manual && !breathPalette
                        && !string.Equals(effect, "Rainbow", StringComparison.Ordinal)
                        && MROToolkit.Desktop.Services.LightingFacts.IsSingleColorEffect(effect);
                    mixColor = false;
                }
                else
                {
                    // 老 LightForm：非 Gen40 灯条/Logo/铰链/同步没有七色混色；
                    // 单色系灯效（含呼吸/波浪/冲击等）走一个单色选择器。
                    singleColor = !breathPalette && MROToolkit.Desktop.Services.LightingFacts.IsSingleColorEffect(effect);
                    mixColor = false;
                }
                bool speedApplicable = EffectSupportsSpeed(topic, effect, hidEffect);
                (int speedMin, int speedMax, string speedLabelText) = EffectSpeedInfo(topic, effect);
                colorSection.Visibility = singleColor ? Visibility.Visible : Visibility.Collapsed;
                mixSection.Visibility = mixColor ? Visibility.Visible : Visibility.Collapsed;
                breathSection.Visibility = breathPalette ? Visibility.Visible : Visibility.Collapsed;
                manualSection.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
                speedRow.Visibility = speedApplicable ? Visibility.Visible : Visibility.Collapsed;
                speedLabel.Text = speedLabelText;
                LightChannelSettings effectSettings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, effect);
                if (breathPalette)
                {
                    breathingIndex = Math.Clamp(effectSettings.BreathingIndex, 1, 4);
                    for (int j = 0; j < breathButtons.Count; j++)
                    {
                        breathButtons[j].BorderThickness = new Thickness(j + 1 == breathingIndex ? 2 : 0);
                    }
                }
                if (manual)
                {
                    manualIndexes = (effectSettings.ManualIndexes ?? LightChannelSettings.DefaultManualIndexes).ToArray();
                    for (int j = 0; j < manualIndexes.Length; j++)
                    {
                        manualIndexes[j] = Math.Clamp(manualIndexes[j], 1, 29);
                    }
                    RefreshManualButtons();
                }
                if (mixColor && effectSettings.MixColors is { Length: 7 } savedMix)
                {
                    mixColors = (int[])savedMix.Clone();
                    RefreshMixButtons();
                }
                int effectLight = gradeLightChannel || keyboardChannel
                    ? effectSettings.Light
                    : Math.Clamp(effectSettings.Light * 25, 0, 100);
                if (hidContinuous) effectLight = WpfBackend.rgb?.Brightness ?? light;
                slider.Value = Math.Clamp(effectLight, 0, maxLight);
                speed.Minimum = speedMin;
                speed.Maximum = speedMax;
                int selectedSpeed = hidEffect && HidStreamerEffects.IsFirmware(hidColorMode)
                    ? WpfBackend.rgb?.FirmwareSpeed ?? 5 : effectSettings.Speed;
                speed.Value = Math.Clamp(selectedSpeed, speedMin, speedMax);
                colorArgb = effectSettings.EffectiveColorArgb();
                swatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(255,
                    (byte)((colorArgb >> 16) & 0xFF), (byte)((colorArgb >> 8) & 0xFF), (byte)(colorArgb & 0xFF)));
                color.ToolTip = $"#{colorArgb:X8}";
                value.Text = (int)Math.Round(slider.Value) + "/" + maxLight;
                speedText.Text = (int)Math.Round(speed.Value) + "/" + speedMax;
            }
            finally
            {
                lightUiSyncing = false;
            }
        };
        updateEffectUi(selectedEffect);
        if (whiteKeyboard)
        {
            // 白色背光键盘按能力只保留「电源 + 2 档亮度」，不显示不支持的 RGB 效果/颜色/速度
            hint.Text = WpfStrings.LightWhiteKeyboardHint;
            effectRow.Visibility = Visibility.Collapsed;
            colorSection.Visibility = Visibility.Collapsed;
            mixSection.Visibility = Visibility.Collapsed;
            breathSection.Visibility = Visibility.Collapsed;
            manualSection.Visibility = Visibility.Collapsed;
            speedRow.Visibility = Visibility.Collapsed;
        }
        if (keyboardChannel) return BuildKeyboardCard(layout);
        return new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 10), Child = layout };
    }

    /// <summary>键盘灯效卡：顶部来源切换条始终可操作，TopLapRGB 接管时禁用并灰显 MRT 原生编辑区。</summary>
    private Border BuildKeyboardCard(UIElement editableBody)
    {
        bool topLapRgb = MROToolkit.Desktop.Services.TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected;
        bool locked = topLapRgb || _keyboardSourceSwitching;
        editableBody.IsEnabled = !locked;
        editableBody.Opacity = locked ? 0.45 : 1.0;
        if (editableBody is FrameworkElement element) _keyboardCardEditableBody = element;
        StackPanel content = new();
        content.Children.Add(BuildKeyboardLightingSourcePanel());
        if (topLapRgb)
        {
            content.Children.Add(new TextBlock
            {
                Text = WpfStrings.KeyboardLightingNativeLockedHint,
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
        content.Children.Add(editableBody);
        return new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 10), Child = content };
    }

    private UIElement BuildKeyboardLightingSourcePanel()
    {
        bool topLapRgb = MROToolkit.Desktop.Services.TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected;
        StackPanel panel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        };
        panel.Children.Add(new TextBlock
        {
            Text = topLapRgb ? WpfStrings.KeyboardLightingSourceTopLapRgb : WpfStrings.KeyboardLightingSourceNative,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center
        });
        if (topLapRgb)
        {
            Button console = new()
            {
                Content = WpfStrings.KeyboardLightingOpenConsole,
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = !_keyboardSourceSwitching
            };
            console.Click += (_, _) => MROToolkit.Desktop.Services.TopLapRgbHostService.TryOpenConsoleFromLightingEntry(this);
            _keyboardConsoleButton = console;
            panel.Children.Add(console);
        }
        Button toggle = new()
        {
            Content = _keyboardSourceSwitching
                ? WpfStrings.KeyboardLightingSwitching
                : topLapRgb ? WpfStrings.KeyboardLightingSwitchToNative : WpfStrings.KeyboardLightingSwitchToTopLapRgb,
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !_keyboardSourceSwitching
        };
        toggle.Click += KeyboardLightingSourceSwitch_Click;
        panel.Children.Add(toggle);
        return panel;
    }

    private async void KeyboardLightingSourceSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_keyboardSourceSwitching) return;
        bool toTopLapRgb = !MROToolkit.Desktop.Services.TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected;
        _keyboardSourceSwitching = true;
        if (sender is Button button)
        {
            button.Content = WpfStrings.KeyboardLightingSwitching;
            button.IsEnabled = false;
        }
        if (_keyboardConsoleButton != null) _keyboardConsoleButton.IsEnabled = false;
        if (_keyboardCardEditableBody != null)
        {
            _keyboardCardEditableBody.IsEnabled = false;
            _keyboardCardEditableBody.Opacity = 0.45;
        }
        bool ok;
        try
        {
            ok = toTopLapRgb
                ? await Task.Run(() => MROToolkit.Desktop.Services.TopLapRgbHostService.SwitchToTopLapRgbAsync())
                : await Task.Run(() => MROToolkit.Desktop.Services.TopLapRgbHostService.SwitchToLegacyAsync());
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 键盘灯效来源切换异常：" + ex.GetType().Name + " " + ex.Message);
            ok = false;
        }
        finally
        {
            _keyboardSourceSwitching = false;
        }
        if (!IsLoaded) return;
        RebuildLightingCards();
        _owner?.RefreshKeyboardLightingSourceUi();
        if (!ok)
        {
            string message = toTopLapRgb
                ? WpfStrings.KeyboardLightingSwitchToTopLapRgbFailed
                : WpfStrings.KeyboardLightingSwitchToNativeFailed;
            if (toTopLapRgb && !string.IsNullOrEmpty(MROToolkit.Desktop.Services.TopLapRgbHostService.StatusMessage))
                message += " " + MROToolkit.Desktop.Services.TopLapRgbHostService.StatusMessage;
            MessageBox.Show(this, message, "MROToolkit", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    ///  （宽屏 HID / 完整灯光编辑器入口）：与迷你窗 <c>KeyboardLightEdit_Click</c> 同判据 —
    /// HID 可达（<see cref="KeyboardLightPathPolicy" />）⇒ HID 编辑器；非 HID 固件键盘 ⇒ 完整 <see cref="LightEditorWindow" />。
    /// </summary>
    private static bool WideIsHidKeyboard()
    {
        // 判据只有服务层一处（Services/KeyboardChannelPolicy），窗口只做转发。
        return KeyboardChannelPolicy.IsHidKeyboard(MROToolkit.Desktop.Services.WpfBackend.HwOrProgram);
    }

    /// <summary>
    /// 白色背光键盘判据（能力位驱动，不硬编码机型）：
    /// 非 HID、非宝龙达；无界 APU 白键盘，或固件效果表为空（<see cref="KeyboardFirmwareEffects.Visible" />）。
    /// 这类键盘只有「电源 + 4 档亮度」，没有 RGB 效果/颜色。
    /// </summary>
    private static bool WideIsWhiteBacklightKeyboard()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        if (hw?.IsIp3Mold == true) return hw.Ip3BacklightAvailable;
        try
        {
            if (MROToolkit.Desktop.Services.WpfBackend.EcKeyboardActiveNow)
            {
                return MROToolkit.Desktop.Services.WpfBackend.EcKeyboardIsWhiteNow;
            }
            if (hw == null || !hw.SupportsKeyboard || WideIsHidKeyboard() || MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda)
            {
                return false;
            }
            // NUC/UMI 单区 RGB 不是白色背光，走 LightEditorWindow 的四档单区效果。
            if (MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily)
            {
                return false;
            }
            if (MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu)
            {
                return true;
            }
            return KeyboardFirmwareEffects.Visible(hw.Capabilities.KeyboardType).Length == 0;
        }
        catch
        {
            // 能力读取异常 ⇒ 按「非白色背光」处理（ 不伪造能力；不隐藏入口，页面不崩）
            return false;
        }
    }

    /// <summary>
    /// 补齐键盘能力位判定日志，供验收/真机从日志确认「HID/白色背光入口为什么出现或不出现」。
    ///  只写日志（WriteLineIfChanged 去重），不改任何可见性/能力值。
    /// </summary>
    private void LogKeyboardCapabilityDecision(bool hidKeyboard, bool whiteKeyboard)
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        try
        {
            int keyboardType = -1;
            int firmwareVisible = -1;
            string solution = "";
            bool supportsKeyboard = false;
            bool usesBaolongda = false;
            bool wujie = false;
            bool gcuZonePath = false;
            if (hw != null)
            {
                keyboardType = hw.Capabilities.KeyboardType;
                solution = hw.KeyboardSolution;
                supportsKeyboard = hw.SupportsKeyboard;
                usesBaolongda = MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda;
                wujie = MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu;
                gcuZonePath = KeyboardFirmwareEffects.IsGcuZoneKeyboardPath(keyboardType);
                firmwareVisible = KeyboardFirmwareEffects.Visible(keyboardType).Length;
            }
            string reason = hw == null
                ? "hw=null（后端尚未就绪）"
                : !supportsKeyboard
                    ? "SupportsKeyboard=false（无键盘灯能力）"
                    : usesBaolongda
                        ? "UsesBaolongda=true（固件键盘，走单色/彩虹）"
                        : wujie
                            ? "WujieSmuApu=true（白色背光：仅电源+亮度）"
                            : gcuZonePath
                                ? "IsGcuZoneKeyboardPath=true（固件/HID 回退路径）"
                                : hidKeyboard ? "HID 可达（HID 键盘已连接且未回退）" : "非 HID 固件键盘";
            Logger.WriteLineIfChanged("wide-light-keyboard-cap",
                $"[wide-light] 键盘能力判定：hid={hidKeyboard} white={whiteKeyboard} hw={(hw == null ? "null" : "ok")}"
                + $" connected={IsWideBackendConnected} KeyboardType={keyboardType} solution={solution}"
                + $" firmwareVisible={firmwareVisible} rgb={(WpfBackend.rgb == null ? "null" : "ok")} 原因={reason}");
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 键盘能力判定日志失败（已吞掉，不影响入口）：" + ex.GetType().Name);
        }
    }

    private Task<bool> ApplyWideLightIntentAsync(string topic, string effect, int light, int speed, int color, bool on)
    {
        return _owner != null
            ? _owner.WideApplyLightAsync(topic, effect, light, speed, color, on)
            : Task.FromResult(false);
    }

    /// <summary>：打开与迷你窗等价的完整灯光编辑器（颜色/亮度/速度/电源/七色/单分区四色全部保留）。</summary>
    private void OpenWideLightEditor(string topic, string title, (string Effect, string Name)[] effects, bool whiteBacklightOnly = false)
    {
        try
        {
            Logger.WriteLine("[wide-light] 内联完整灯光编辑器：" + topic + " white=" + whiteBacklightOnly);
            WpfBackend.Attach(_probe?.Hw, _probe?.Service);
            var editor = new LightEditorWindow(topic, title, effects, whiteBacklightOnly, ApplyWideLightIntentAsync);
            editor.ObservePowerFrom(_owner);
            MountInlineLightEditor(editor);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 打开完整灯光编辑器失败：" + ex);
            StatusText.Text = string.Format(WpfStrings.StatusLightEditorOpenFailed, ex.Message);
        }
    }

    /// <summary>打开与迷你窗共用的 HID 键盘编辑器。</summary>
    private void OpenWideHidKeyboardEditor(string title)
    {
        if (MROToolkit.Desktop.Services.TopLapRgbHostService.TryOpenConsoleFromLightingEntry(this)) return;
        if ((!IsWideBackendConnected && !MROToolkit.Desktop.Services.WpfBackend.EcKeyboardIsHidNow) || (_probe?.Hw ?? WpfBackend.Hw) is null)
        {
            StatusText.Text = WpfStrings.StatusHidEditorNeedsBackend;
            return;
        }
        try
        {
            WpfBackend.Attach(_probe?.Hw, _probe?.Service);
            var rgb = WpfBackend.rgb;
            if (rgb == null)
            {
                rgb = MROToolkit.Desktop.Services.WpfBackend.CreatePerKeyRgb();
                rgb.LoadConfig();
                WpfBackend.rgb = rgb;
            }
            var perKeyView = MROToolkit.Desktop.Services.PerKeyRgbView.Attach();
            if (perKeyView == null)
            {
                return;
            }
            var editor = new HidKeyboardWindow(perKeyView);
            editor.ObservePowerFrom(_owner);
            MountInlineLightEditor(editor);
            Logger.WriteLineIfChanged("wide-light-hid-editor", $"[wide-light] HID 键盘编辑器已内联：{title}");
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 打开 HID 键盘编辑器失败：" + ex);
            StatusText.Text = string.Format(WpfStrings.StatusHidEditorOpenFailed, ex.Message);
        }
    }

    /// <summary>把二级编辑器内容直接挂到灯光页，而不是另开窗口。</summary>
    private void MountInlineLightEditor(Window editor)
    {
        try
        {
            if (LightingCardsGrid == null || editor.Content is not UIElement content)
            {
                editor.Owner = this;
                editor.ShowDialog();
                return;
            }
            ReleaseLightingEditors();
            _inlineLightEditorWindow = editor;
            editor.Content = null;
            StackPanel host = new();
            Button back = new()
            {
                Content = WpfStrings.LightInlineBack,
                Style = (Style)FindResource("GhostButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10)
            };
            back.Click += (_, _) => CloseInlineLightEditor();
            host.Children.Add(back);
            host.Children.Add(content);
            LightingCardsGrid.Children.Clear();
            LightingCardsGrid.Children.Add(host);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[wide-light] 内联灯光编辑器失败：" + ex);
            RebuildLightingCards();
        }
    }

    private void CloseInlineLightEditor()
    {
        RebuildLightingCards();
    }

    private void RebuildLightingCards()
    {
        // BuildLightingCards 内部会先清空，重复调用安全
        BuildLightingCards();
    }

    internal void RefreshKeyboardLightingSourceUi()
    {
        if (_lightingView != null) RebuildLightingCards();
    }

    private static bool IsGradeLightChannel(string topic)
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        return (string.Equals(topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
                || string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal))
            && hw != null
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda
            && MROToolkit.Desktop.Services.WpfBackend.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen40;
    }

    private static bool EffectSupportsSpeed(string topic, string effect, bool hidKeyboard)
    {
        if (hidKeyboard || effect.StartsWith("hid:", StringComparison.Ordinal))
        {
            return effect.StartsWith("hid:", StringComparison.Ordinal) && int.TryParse(effect.AsSpan(4), out int mode)
                && HidStreamerEffects.IsFirmware(mode) && HidStreamerEffects.HasSpeed(mode);
        }
        if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
        {
            return string.Equals(effect, "Manual", StringComparison.Ordinal);
        }
        return effect is not ("Single" or "Static" or "Off" or "TurnedOff");
    }

    private static (int Min, int Max, string Label) EffectSpeedInfo(string topic, string effect)
    {
        if (effect.StartsWith("hid:", StringComparison.Ordinal) && int.TryParse(effect.AsSpan(4), out int mode)
            && HidStreamerEffects.IsFirmware(mode)) return (1, 10, WpfStrings.Speed);
        if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal)
            && string.Equals(effect, "Manual", StringComparison.Ordinal))
        {
            return (2, 10, WpfStrings.L("色彩间隔", "Color interval"));
        }
        return (0, 4, WpfStrings.Speed);
    }

    private static int NearestManualPaletteIndex(System.Drawing.Color color)
    {
        int best = 1;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < LightChannelSettings.ManualPalette.Length; i++)
        {
            System.Drawing.Color candidate = System.Drawing.Color.FromArgb(LightChannelSettings.ManualPalette[i]);
            int distance = (candidate.R - color.R) * (candidate.R - color.R)
                + (candidate.G - color.G) * (candidate.G - color.G)
                + (candidate.B - color.B) * (candidate.B - color.B);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i + 1;
            }
        }
        return best;
    }

    private async Task ApplyLightCardAsync(string topic, string effect, Slider slider, Slider speed, int colorArgb, int[] mixColors, int breathingIndex, int[] manualIndexes, bool powerOn, bool channelPowerOsd = false, bool powerClick = false)
    {
        try
        {
            void PublishAppliedPower()
            {
                if (powerClick || (topic == LightingTopics.Logo
                    && !WpfBackend.LoadLightChannelSettings(topic, effect).PowerExplicit))
                {
                    WpfBackend.SaveLightChannelPower(topic, powerOn, "灯光卡片开关");
                    _owner?.ShowAppliedLightPower(topic, powerOn);
                }
            }

            bool keyboardChannel = string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal);
            bool gradeLightChannel = IsGradeLightChannel(topic);
            bool hidContinuous = keyboardChannel && MROToolkit.Desktop.Services.WpfBackend.IsHidKeyboardNow();
            int sliderLight = (int)Math.Round(slider.Value);
            int light = hidContinuous || keyboardChannel || gradeLightChannel
                ? sliderLight
                : Math.Clamp(sliderLight * 4 / 100, 0, 4);
            bool speedApplicable = EffectSupportsSpeed(topic, effect, effect.StartsWith("hid:", StringComparison.Ordinal));
            int speedValue = speedApplicable ? (int)Math.Round(speed.Value) : 0;
            if (topic == "Keyboard/Ctrl" && WideIsWhiteBacklightKeyboard())
            {
                if (_owner != null)
                {
                    bool whiteOk = await _owner.WideApplyWhiteBacklightAsync(light, powerOn);
                    if (whiteOk)
                    {
                        PublishAppliedPower();
                    }
                    StatusText.Text = whiteOk ? WpfStrings.L("白色背光已下发", "White backlight sent") : WpfStrings.L("白色背光下发失败", "Failed to send white backlight");
                }
                return;
            }
            LightChannelSettings current = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, effect);
            LightChannelSettings settings = current with
            {
                Effect = effect,
                //  HID 连续机型：存精确百分比 + 折算档位（EC 回落用）；其它通道保持原档位语义。
                Light = hidContinuous ? MROToolkit.Desktop.Services.WpfBackend.MapPercentToLevel(light) : light,
                BrightnessPct = hidContinuous ? light : current.BrightnessPct,
                Speed = speedValue,
                ColorArgb = colorArgb,
                MixColors = (int[])mixColors.Clone(),
                ManualIndexes = (int[])manualIndexes.Clone(),
                BreathingIndex = breathingIndex,
                UsePresetColor = false
            };
            MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(topic, settings);
            if (_owner == null)
            {
                StatusText.Text = WpfStrings.StatusLightSavedOffline;
                return;
            }
            bool ok = await _owner.WideApplyLightAsync(topic, effect, light, speedValue, colorArgb, powerOn, channelPowerOsd);
            if (ok)
            {
                PublishAppliedPower();
            }
            StatusText.Text = ok
                ? WpfStrings.L("灯光已下发：", "Lighting sent: ") + topic + " / " + effect
                : WpfStrings.L("灯光下发失败：", "Failed to send lighting: ") + topic + " / " + effect;
        }
        catch (Exception ex)
        {
            StatusText.Text = string.Format(WpfStrings.StatusLightEditFailed, ex.Message);
        }
    }

    private void WideDock_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string name) return;
        switch (name)
        {
            case "退出":
                Application.Current.Shutdown();
                return;
            case "设置":
                if (_owner != null)
                {
                    SettingsWindow settings = new(_owner);
                    settings.Owner = this;
                    settings.ShowDialog();
                }
                return;
            case "赞助":
                ShowInlineWindow(new SponsorWindow(), WpfStrings.MainWindow_Text_3);
                return;
            case "悬浮窗":
            case "诊断":
                _ = RunDockActionAsync(name);
                return;
            case "检查更新":
                new UpdateWindow { Owner = this }.ShowDialog();
                return;
        }
    }

    private async Task RunDockActionAsync(string name)
    {
        if (_owner == null) return;
        await _owner.WideDockActionAsync(name);
        StatusText.Text = name + WpfStrings.L(" 已执行", " executed");
    }

    private void ShowInlineWindow(Window window, string title)
    {
        if (window.Content is not UIElement content)
        {
            window.Close();
            return;
        }
        window.Content = null;
        InlineOverlayTitle.Text = title;
        InlineOverlayContent.Content = content;
        InlineOverlay.Visibility = Visibility.Visible;
        _inlineWindow = window;
    }

    private void InlineOverlayClose_Click(object sender, RoutedEventArgs e)
    {
        InlineOverlay.Visibility = Visibility.Collapsed;
        InlineOverlayContent.Content = null;
        if (_inlineWindow != null)
        {
            _inlineWindow.Close();
            _inlineWindow = null;
        }
    }

    private void CustomMode_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new CustomModeWindow { Owner = this }.ShowDialog();
                StatusText.Text = WpfStrings.MainWindow_xaml_Text_19;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_20 + ex.Message;
        }
    }

    private void FanCurveCpu_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new FanCurveWindow("balanced", showCpu: true, showGpu: false) { Owner = this }.ShowDialog();
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_21;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_22 + ex.Message;
        }
    }

    private void FanCurveGpu_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new FanCurveWindow("balanced", showCpu: false, showGpu: true) { Owner = this }.ShowDialog();
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_23;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_24 + ex.Message;
        }
    }

    private void ApplyDarkTitleBar(bool dark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int flag = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, 20, ref flag, sizeof(int));
        }
        catch
        {
        }
    }

    private const int WM_GETMINMAXINFO = 0x0024;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct WidePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WideRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WideMinMaxInfo
    {
        public WidePoint Reserved;
        public WidePoint MaxSize;
        public WidePoint MaxPosition;
        public WidePoint MinTrackSize;
        public WidePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WideMonitorInfo
    {
        public int Size;
        public WideRect Monitor;
        public WideRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref WideMonitorInfo info);

    private static IntPtr WideWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_GETMINMAXINFO || lParam == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        try
        {
            WideMinMaxInfo info = Marshal.PtrToStructure<WideMinMaxInfo>(lParam);
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            WideMonitorInfo monitorInfo = new() { Size = Marshal.SizeOf<WideMonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref monitorInfo))
            {
                info.MaxPosition.X = monitorInfo.Work.Left - monitorInfo.Monitor.Left;
                info.MaxPosition.Y = monitorInfo.Work.Top - monitorInfo.Monitor.Top;
                info.MaxSize.X = monitorInfo.Work.Right - monitorInfo.Work.Left;
                info.MaxSize.Y = monitorInfo.Work.Bottom - monitorInfo.Work.Top;
                Marshal.StructureToPtr(info, lParam, false);
                handled = true;
            }
        }
        catch
        {
        }
        return IntPtr.Zero;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}

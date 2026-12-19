using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using MROToolkit;
using MROToolkit.Mode;
using MROToolkit.Desktop.Services;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class CustomModeWindow : Window
{
    private readonly List<MROToolkit.Mode.PerfModeDefinition> _modes = new();
    private bool _suppressPlanApply;
    private bool _firmwareMode;
    private int _modeComboSyncDepth;
    private long _modeSwitchSeq;
    private CancellationTokenSource? _modeActivationDebounceCts;
    private bool _loadingUi;
    private bool _dirty;
    private bool _syncingPowerWalls;
    private bool _syncingPl4Unit;
    private bool _pl4DefaultRestoring;
    private int _gpuPowerLimitReadSequence;
    private int _pl4Unit = 1;
    private readonly DispatcherTimer _powerWallTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _powerWallBusy;
    private static string UnsetMark => WpfStrings.CustomUnsetMark;
    private static string PowerWallUnsetHint => WpfStrings.CustomPowerWallUnsetHint;
    private int _firmwareVisualMode;
    private int _firmwareProfileIndex;
    private MROToolkit.Mode.PerfModeDefinition? _current;
    private MROToolkit.Mode.PerfModeSettings _settings = MROToolkit.Mode.PerfModeSettings.Default;
    private string _cleanUiSignature = "";
    private int? _sharedVisualMode;
    private FanCurveWindow? _fanCurveWindow;
    private string? _fanCurveWindowModeId;
    private bool _fanCurveWindowProfileOnly;

    private string? _sharedBuiltInId;
    private string? _boundSharedProfileId;
    private bool _wideInline;

    internal int? SharedVisualMode => _sharedVisualMode;
    internal bool EditingSharedProfile => _sharedVisualMode.HasValue;
    internal bool CanChangeEditorContext() => (ApplyButton.IsEnabled || WpfBackend.Tongfang30Preview)
        && ConfirmDiscardUnsavedForModeSwitch();

    public CustomModeWindow(string? initialModeId = null) : this(initialModeId, null)
    {
    }

    internal CustomModeWindow(string? initialModeId, int? sharedVisualMode)
    {
        if (sharedVisualMode is int visualMode)
        {
            _sharedVisualMode = visualMode;
            _sharedBuiltInId = PerfModeService.SharedBuiltInId(visualMode);
            _boundSharedProfileId = initialModeId;
        }
        InitializeComponent();
        MROToolkit.Desktop.Services.EcTakeoverInteraction.Attach(this);
        WireNumericBoxes();
        // 后端判定这台机没有可写风扇曲线时不显示入口。
        if (WpfBackend.MachineIsEmdoorEwmi
            || (!WpfBackend.Tongfang30Preview && !WpfBackend.FanCurveSupported()))
        {
            FanCurveButton.Visibility = Visibility.Collapsed;
        }
        MROToolkit.Desktop.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        AddHandler(Slider.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>((_, _) => MarkDirty()), true);
        AddHandler(CheckBox.CheckedEvent,
            new RoutedEventHandler((_, _) => MarkDirty()), true);
        AddHandler(CheckBox.UncheckedEvent,
            new RoutedEventHandler((_, _) => MarkDirty()), true);
        AddHandler(ComboBox.SelectionChangedEvent,
            new SelectionChangedEventHandler((_, e) =>
            {
                // ModeCombo 的选择项也属于 ModeCombo.Items；ComboBox 路由事件的
                // OriginalSource 可能是 ComboBoxItem，不能再只判断 ComboBox。
                if (e.AddedItems.OfType<object>().Any(item => ModeCombo.Items.Contains(item)))
                {
                    return;
                }
                MarkDirty();
            }), true);
        if (WpfBackend.MachineIsEmdoorEwmi)
        {
            PowerWallStatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            _powerWallTimer.Tick += async (_, _) => await UpdatePowerWallStatusAsync();
            Loaded += (_, _) => _powerWallTimer.Start();
            Closed += (_, _) => _powerWallTimer.Stop();
        }
        ApplyDeviceRanges();
        ApplyCpuPowerLabels();
        LoadModes(initialModeId);
    }

    private void WireNumericBoxes()
    {
        Wire(Pl1Text, Pl1Slider);
        Wire(Pl2Text, Pl2Slider, NormalizeAfterPl2Edit);
        Wire(Pl4Text, Pl4Slider, NormalizeAfterPl4Edit);
        Wire(TccText, TccSlider);
        Wire(StapmTimeText, StapmTimeSlider);
        Wire(SmuSlowLimitText, SmuSlowLimitSlider);
        Wire(SmuSlowTimeText, SmuSlowTimeSlider);
        Wire(SmuFastTimeText, SmuFastTimeSlider);
        Wire(DbText, DbSlider);
        Wire(GpuTgpText, GpuTgpSlider);
        Wire(GpuPowerLimitText, GpuPowerLimitSlider);
        Wire(CoreOffsetText, CoreOffsetSlider);
        Wire(MemoryOffsetText, MemoryOffsetSlider);
        Wire(FanDelayText, FanDelaySlider);
    }

    private void Wire(TextBox box, Slider slider, Action? afterCommit = null)
    {
        box.LostFocus += (_, _) =>
        {
            CommitNumeric(box, slider);
            afterCommit?.Invoke();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                CommitNumeric(box, slider);
                afterCommit?.Invoke();
                e.Handled = true;
            }
        };
    }

    /// <summary>提交 fPPT 文本后按当前平台的功耗差值校正。</summary>
    private void NormalizeAfterPl4Edit()
    {
        if (_loadingUi || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int floor = ApplyPl4Floor();
            if ((int)Math.Round(Pl4Slider.Value) < floor)
            {
                Pl4Slider.Value = floor;
            }
            if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }

    /// <summary>文本框填入 sPPT 后：PL1 高于 sPPT 就压到与 sPPT 相同，并把 fPPT 抬到下限以上。</summary>
    private void NormalizeAfterPl2Edit()
    {
        if (_loadingUi || Pl1Slider == null || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            if ((int)Math.Round(Pl1Slider.Value) > pl2)
            {
                Pl1Slider.Value = pl2;
            }
            int floor = ApplyPl4Floor();
            if ((int)Math.Round(Pl4Slider.Value) < floor)
            {
                Pl4Slider.Value = floor;
            }
            if (Pl1Text != null) Pl1Text.Text = ((int)Math.Round(Pl1Slider.Value)).ToString();
            if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }

    private static void CommitNumeric(TextBox box, Slider slider)
    {
        if (int.TryParse(box.Text, out int value))
        {
            value = Math.Clamp(value, (int)slider.Minimum, (int)slider.Maximum);
            slider.Value = value;
        }
        box.Text = ((int)Math.Round(slider.Value)).ToString();
    }

    private void ApplyCpuPowerLabels()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        bool amd = MROToolkit.Desktop.Services.WpfBackend.IsAmdCpu() || MROToolkit.Desktop.Services.WpfBackend.UsesAmdPowerFields() == true;
        if (amd)
        {
            // SMU 自定义功耗判据下：PL1 写 stapm，PL2 实际写 fast（fPPT），慢速另有独立一行（sPPT 慢速限制）
            // 标签必须区分清楚，避免同一页面出现两个表示慢速上限的字段。
            bool smu = WpfBackend.CustomPowerUsesSmu();
            Pl1Label.Text = "SPL";
            Pl2Label.Text = smu ? "fPPT" : "sPPT";
            Pl4Label.Text = "fPPT";
        }
        else
        {
            Pl1Label.Text = WpfStrings.Pl1Label_Text;
            Pl2Label.Text = WpfStrings.Pl2Label_Text;
            // Intel 平台上这个限值叫 PL4；AMD 才叫 fPPT（见上方 amd 分支）。
            Pl4Label.Text = "PL4";
        }
    }

    internal void RefreshDeviceLimits()
    {
        ApplyDeviceRanges();
        ApplyCpuPowerLabels();
        if (MROToolkit.Desktop.Services.WpfBackend.HwOrProgram is { } hw)
        {
            ApplyHardwareControlLimits();
        }
        if (_current != null)
        {
            LoadSettingsToUi(_settings);
        }
        if (MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig())
        {
            GpuOcSwitch.IsEnabled = true;
            if (!WpfBackend.UsesSmartApcGpuPower)
            {
                DbSwitch.IsEnabled = true;
                GpuTgpSlider.IsEnabled = true;
            }
            UpdateDbSliderState();
        }
    }

    private void ApplyDeviceRanges()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        SetRange(Pl1Slider, MROToolkit.Desktop.Services.WpfBackend.Pl1Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl1Maximum);
        SetRange(Pl2Slider, MROToolkit.Desktop.Services.WpfBackend.Pl2Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl2Maximum);
        SetRange(Pl4Slider, MROToolkit.Desktop.Services.WpfBackend.Pl4Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
        SetRange(TccSlider, MROToolkit.Desktop.Services.WpfBackend.TccMinimum, MROToolkit.Desktop.Services.WpfBackend.TccMaximum);
        SetRange(GpuTgpSlider, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMaximum);
        SetRange(DbSlider, MROToolkit.Desktop.Services.WpfBackend.GpuDbMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuDbMaximum);
        SetRange(CoreOffsetSlider, MROToolkit.Desktop.Services.WpfBackend.GpuCoreOffsetUserMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuCoreOffsetUserMaximum);
        SetRange(MemoryOffsetSlider, MROToolkit.Desktop.Services.WpfBackend.GpuMemoryOffsetUserMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuMemoryOffsetUserMaximum);
    }

    private static void SetRange(Slider slider, int minimum, int maximum)
    {
        if (slider == null || minimum < 0 || maximum <= minimum)
        {
            return;
        }
        slider.Minimum = minimum;
        slider.Maximum = maximum;
        slider.Value = Math.Clamp(slider.Value, minimum, maximum);
    }

    internal void PrepareInline()
    {
        if (ContentScroll.Parent is not Grid grid || ContentScroll.Content is not UIElement inner)
        {
            return;
        }
        grid.Children.Remove(ContentScroll);
        if (inner is FrameworkElement element)
        {
            Grid.SetRow(element, 1);
        }
        grid.Children.Add(inner);
    }

    public void SetDark(bool dark)
    {
    }

    private void LoadModes(string? selectedId)
    {
        _modeComboSyncDepth++;
        try
        {
        _firmwareMode = false;
        ModeCombo.IsEnabled = true;
        NewButton.Visibility = Visibility.Visible;
        RenameButton.Visibility = Visibility.Visible;
        DeleteButton.Visibility = Visibility.Visible;
        ApplyButton.Visibility = Visibility.Visible;
        NewButton.IsEnabled = true;
        RenameButton.IsEnabled = true;
        DeleteButton.IsEnabled = true;
        ApplyButton.IsEnabled = true;
        _modes.Clear();
        bool emdoorTwoMode = WpfBackend.MachineIsEmdoorEwmi;
        _modes.AddRange(MROToolkit.Mode.ModeSettings.Modes.Where(mode =>
            (!EditingSharedProfile || mode.IsCustom || mode.Id == _sharedBuiltInId)
            && (mode.IsCustom || !emdoorTwoMode || Services.PerfModeCapabilities.IsOffered(mode, WpfBackend.HwOrProgram))));
        string? target = selectedId
            ?? MROToolkit.AppConfig.GetString("customwin_last_mode")
            ?? MROToolkit.Mode.PerfModeService.Instance?.DisplayedModeId
            ?? MROToolkit.Mode.ModeSettings.ActiveModeId;
        if (emdoorTwoMode
            && (string.Equals(target, MROToolkit.Mode.PerfModeDefinition.BuiltInId(MROToolkit.Mode.PerfModeKind.Silent), StringComparison.Ordinal)
                || string.Equals(target, MROToolkit.Mode.PerfModeDefinition.BuiltInId(MROToolkit.Mode.PerfModeKind.SilentTurbo), StringComparison.Ordinal)))
        {
            target = MROToolkit.Mode.PerfModeDefinition.BuiltInId(MROToolkit.Mode.PerfModeKind.Balanced);
        }
        MROToolkit.Mode.PerfModeDefinition? targetMode = _modes.FirstOrDefault(m => string.Equals(m.Id, target, StringComparison.Ordinal));
        if (targetMode == null)
        {
            targetMode = (emdoorTwoMode ? _modes.FirstOrDefault(m => m.Kind == MROToolkit.Mode.PerfModeKind.Balanced) : null)
                ?? _modes.FirstOrDefault(m => m.Id == _sharedBuiltInId)
                ?? _modes.FirstOrDefault(m => m.IsCustom) ?? _modes.FirstOrDefault();
        }
        if (targetMode == null)
        {
            return;
        }
        target = targetMode.Id;
        ModeCombo.Items.Clear();
        var options = EditingSharedProfile
            ? _modes.Select(mode => new ConfigOption(mode.Id, mode.IsCustom
                ? ModeName(mode)
                : WpfStrings.L("本档默认配置", "Default configuration")))
            : ConfigurationsFor(target);
        foreach (ConfigOption option in options)
        {
            ModeCombo.Items.Add(new ComboBoxItem { Content = option.Name, Tag = option.Id });
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, target, StringComparison.Ordinal))
            {
                ModeCombo.SelectedIndex = i;
                ApplyMode(target);
                return;
            }
        }
    
        }
        finally
        {
            _modeComboSyncDepth--;
        }
}

    private void ContentScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || ContentScroll == null)
        {
            return;
        }
        // 鼠标在 Slider / ComboBox 上时，子控件会把滚轮吃掉；这里统一转发给内部滚动区。
        // 已经滚到边界时不要标记 Handled，让外层宽屏页面继续滚动。
        bool canScroll = e.Delta > 0
            ? ContentScroll.VerticalOffset > 0
            : ContentScroll.VerticalOffset < ContentScroll.ScrollableHeight;
        if (!canScroll)
        {
            return;
        }
        ContentScroll.ScrollToVerticalOffset(ContentScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private string BuildUiSignature()
    {
        static int S(Slider slider) => (int)Math.Round(slider.Value);
        static string C(ComboBox combo) => combo.SelectedItem is ComboBoxItem item ? item.Tag as string ?? "" : "";
        return string.Join("|",
            S(Pl1Slider), S(Pl2Slider), S(Pl4Slider), S(TccSlider), S(DbSlider), S(GpuTgpSlider),
            S(FanDelaySlider), S(CoreOffsetSlider), S(MemoryOffsetSlider), S(StapmTimeSlider),
            S(SmuSlowLimitSlider), S(SmuSlowTimeSlider), S(SmuFastTimeSlider), S(GpuPowerLimitSlider),
            TccSwitch.IsChecked == true, DbSwitch.IsChecked == true,
            FanSensitivitySwitch.IsChecked == true, GpuOcSwitch.IsChecked == true,
            C(PowerModeCombo), C(PowerPlanCombo), C(CpuBoostCombo),
            ProcFreqAcBox?.Text.Trim() ?? "", ProcFreqDcBox?.Text.Trim() ?? "");
    }

    private void MarkDirty()
    {
        // 2 秒功耗墙刷新会程序化写 PL4 滑块；那不算用户修改，否则迷你窗会误报“未应用”。
        if (_loadingUi || _firmwareMode || _syncingPowerWalls || _syncingPl4Unit
            || _modeComboSyncDepth > 0 || _current == null)
        {
            return;
        }
        if (_dirty)
        {
            // 已经是脏状态：仍要刷新"哪些项没应用"，否则改第二项时提示还停在第一次。
            StatusText.Text = DirtySummaryText();
            return;
        }
        _dirty = true;
        ApplyButton.Content = WpfStrings.CustomModeWindow_xaml_Content;
        StatusText.Text = DirtySummaryText();
    }

    /// <summary>与各项控件一一对应的用户可读名称（顺序必须与 BuildUiSignature 一致）。</summary>
    private static readonly string[] SignatureLabels =
    {
        "CPU 功耗 SPL", "CPU 功耗 sPPT", "CPU 功耗 fPPT", "CPU 温度墙", "GPU 动态加速",
        "GPU 功耗上限", "风扇灵敏度", "GPU 核心偏移", "GPU 显存偏移", "STAPM 时间",
        "SMU 慢速功率", "SMU 慢速时间", "SMU 快速时间", "GPU 功耗限制", "CPU 温度墙开关",
        "GPU 动态加速开关", "风扇灵敏度开关", "GPU 超频开关", "Windows 电源模式", "电源计划",
        "CPU 睿频模式", "处理器最大频率（插电）", "处理器最大频率（离电）"
    };

    /// <summary>列出与"已应用配置"不一致的项；没有可比的快照时退回通用文案。</summary>
    private string DirtySummaryText()
    {
        string generic = WpfStrings.CustomModeWindow_xaml_Text;
        if (string.IsNullOrEmpty(_cleanUiSignature))
        {
            return generic;
        }
        string[] now = BuildUiSignature().Split('|');
        string[] clean = _cleanUiSignature.Split('|');
        List<string> changed = new List<string>();
        for (int i = 0; i < now.Length && i < clean.Length; i++)
        {
            if (!string.Equals(now[i], clean[i], StringComparison.Ordinal) && i < SignatureLabels.Length)
            {
                changed.Add(SignatureLabels[i]);
            }
        }
        return changed.Count == 0 ? generic : "有未应用修改：" + string.Join("、", changed);
    }

    /// <summary>
    /// 功耗墙状态每 2 秒刷新一次；采样可能走 LHM/ACPI，放到后台线程，
    /// 避免某个传感器驱动阻塞 UI 线程导致自定义窗口「未响应」。
    /// </summary>
    private async Task UpdatePowerWallStatusAsync()
    {
        if (_powerWallBusy)
        {
            return;
        }
        _powerWallBusy = true;
        try
        {
            string text = await Task.Run(() =>
            {
                MROToolkit.Desktop.Services.PowerStatusService.ObservePowerWall();
                return MROToolkit.Desktop.Services.PowerStatusService.ReadPowerWallText();
            });
            if (!IsLoaded)
            {
                return;
            }
            PowerWallStatusText.Text = text;
            PowerWallStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }
        catch
        {
            if (IsLoaded)
            {
                PowerWallStatusText.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _powerWallBusy = false;
        }
    }

    private void UpdateRouteHint(MROToolkit.Mode.PerfModeDefinition mode)
    {
        try
        {
            var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
            if (MROToolkit.Desktop.Services.WpfBackend.MachineIsEmdoorEwmi)
            {
                RouteHintText.Text = WpfStrings.L("自定义档仅应用 Windows 电源设置", "Custom mode applies Windows power settings only");
                return;
            }
            if (WpfBackend.MachineIsWujie16Pro
                || MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda == true
                || MROToolkit.Desktop.Services.WpfBackend.MachineIsSmuCustomApu == true)
            {
                RouteHintText.Text = MROToolkit.Properties.Strings.PerfModeHintLocalApply;
                return;
            }
            int? slot = MROToolkit.Mode.PerfModeService.Instance?.SlotOf(mode.Id);
            if (!mode.IsCustom)
            {
                RouteHintText.Text = mode.IsEmulatedBuiltIn
                    ? string.Format(MROToolkit.Properties.Strings.PerfModeHintEmulated, slot.HasValue ? (slot.Value + 1).ToString() : "?")
                    : MROToolkit.Properties.Strings.PerfModeHintVendor;
            }
            else
            {
                RouteHintText.Text = slot.HasValue
                    ? string.Format(MROToolkit.Properties.Strings.PerfModeHintCustom, slot.Value + 1)
                    : MROToolkit.Properties.Strings.PerfModeHintCustomUnassigned;
            }
        }
        catch
        {
            RouteHintText.Text = "";
        }
    }

    private static string ModeName(MROToolkit.Mode.PerfModeDefinition mode)
    {
        return MROToolkit.Mode.PerfModeText.Name(mode);
    }

    /// <summary>宽屏内嵌：操作按钮移到顶部；右侧已有风扇曲线卡，隐藏该按钮。</summary>
    internal void PrepareWideInline()
    {
        _wideInline = true;
        UpdateInlineFanButton();
        if (ActionPanel.Parent is Panel parent)
        {
            parent.Children.Remove(ActionPanel);
        }
        ActionPanel.Margin = new Thickness(0, 6, 0, 12);
        foreach (object child in ActionPanel.Children)
        {
            if (child is Button button)
            {
                button.Height = 30;
                button.MinWidth = 78;
                button.Padding = new Thickness(12, 3, 12, 3);
                button.FontSize = 11;
                button.Margin = new Thickness(0, 0, 6, 0);
            }
        }
        HeaderPanel.Children.Add(ActionPanel);
    }

    private void UpdateInlineFanButton()
    {
        if (!_wideInline) return;
        FanCurveButton.Visibility = !WpfBackend.MachineIsEmdoorEwmi && EditingSharedProfile
            && (WpfBackend.Tongfang30Preview || WpfBackend.FanCurveSupported())
            ? Visibility.Visible : Visibility.Collapsed;
    }

    internal sealed record ConfigOption(string Id, string Name);

    internal static ConfigOption[] ConfigurationsFor(string modeId)
    {
        var modes = MROToolkit.Mode.ModeSettings.Modes;
        var target = modes.FirstOrDefault(mode => string.Equals(mode.Id, modeId, StringComparison.Ordinal));
        if (target == null) return Array.Empty<ConfigOption>();
        return modes.Where(mode => mode.IsCustom == target.IsCustom
                && (mode.IsCustom || mode.Id == target.Id || Services.PerfModeCapabilities.IsOffered(mode, WpfBackend.HwOrProgram)))
            .Select(mode => new ConfigOption(mode.Id, ModeName(mode))).ToArray();
    }

    internal string? SelectedModeId => _current?.Id;

    public void BindMode(string id)
    {
        // 已加载过列表时只切当前配置，不再清空/重建下拉框；重建会让快速切换看起来回弹。
        // 但列表里找不到该 id（例如宽屏页先建成了内置档列表）时必须重建，否则会停在“平衡”等旧项。
        bool inCombo = ModeCombo.Items.OfType<ComboBoxItem>()
            .Any(item => item.Tag is string tag && string.Equals(tag, id, StringComparison.Ordinal));
        if (!_firmwareMode
            && inCombo
            && _modes.Any(m => string.Equals(m.Id, id, StringComparison.Ordinal)))
        {
            ApplyMode(id);
            return;
        }
        LoadModes(id);
    }

    internal void BindSharedCustomProfile(int visualMode, string id)
    {
        _modeActivationDebounceCts?.Cancel();
        _sharedVisualMode = visualMode;
        _sharedBuiltInId = PerfModeService.SharedBuiltInId(visualMode);
        _boundSharedProfileId = id;
        UpdateInlineFanButton();
        LoadModes(id);
    }

    internal void ClearSharedCustomProfile()
    {
        if (!EditingSharedProfile) return;
        _sharedVisualMode = null;
        _sharedBuiltInId = null;
        _boundSharedProfileId = null;
        EditorTitle.Text = WpfStrings.CustomModeWindow_Text_23;
        EditorSelectionLabel.Text = WpfStrings.CustomModeWindow_Text_22;
        UpdateInlineFanButton();
        _modeComboSyncDepth++;
        try { ModeCombo.Items.Clear(); }
        finally { _modeComboSyncDepth--; }
    }

    public async Task<bool> SelectModeAsync(string id)
    {
        // 切换已存在的配置时不要重建 ModeCombo 列表，否则会先清空/重填，
        // 用户看到的就是“选中后回弹”。直接加载该配置并立即刷新界面。
        if (!string.Equals(SelectedModeId, id, StringComparison.Ordinal))
        {
            BindMode(id);
        }
        if (EditingSharedProfile || WpfBackend.Tongfang30Preview) return true;
        MROToolkit.Mode.PerfModeService? perf = MROToolkit.Mode.PerfModeService.Instance;
        if (perf == null)
        {
            return false;
        }
        try
        {
            var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
            if (MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily == true)
            {
                // 本地 ACPI/EC 自定义档：不走 GCU 固件槽，交给 PerfModeService 单点写活动档并广播。
                perf.NotifyExternalSwitch(id);
                return true;
            }
            MROToolkit.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(id, "wpf-editor", forceParameters: true);
            // 固件档位没切成功但当前设备已把该配置标为活动 ⇒ 也算切换完成（参数已下发）。
            if (outcome?.ModeSwitched == true)
            {
                return true;
            }
            bool active = string.Equals(MROToolkit.Mode.ModeSettings.ActiveModeId, id, StringComparison.Ordinal);
            if (!active)
            {
                Logger.WriteLine("[perfmode] 配置切换未完成：id=" + id + " ModeSwitched=" + (outcome?.ModeSwitched));
            }
            return active;
        }
        catch
        {
            return false;
        }
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_firmwareMode || _modeComboSyncDepth > 0)
        {
            return;
        }
        if (ModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string id)
        {
            return;
        }
        if (!TrySelectConfiguration(id))
        {
            RevertModeComboSelection();
        }
    }

    internal bool TrySelectConfiguration(string id)
    {
        if (_firmwareMode || !_modes.Any(mode => string.Equals(mode.Id, id, StringComparison.Ordinal))) return false;
        if (string.Equals(SelectedModeId, id, StringComparison.Ordinal)) return true;
        MROToolkit.Mode.PerfModeDefinition? targetMode = _modes.FirstOrDefault(mode => string.Equals(mode.Id, id, StringComparison.Ordinal));
        if (targetMode?.IsCustom == true && !ConfirmIntelMsrApplyConflict()) return false;
        if (!ConfirmDiscardUnsavedForModeSwitch()) return false;

        long seq = ++_modeSwitchSeq;
        // 先同步加载新配置，完全不等旧的后端激活；旧请求由 PerfModeService 的
        // _activationCts 取消，这里只保证界面立即显示最后一次选择。
        _modeComboSyncDepth++;
        try
        {
            ApplyMode(id);
        }
        finally
        {
            _modeComboSyncDepth--;
        }
        if (!EditingSharedProfile && !WpfBackend.Tongfang30Preview) _ = DebounceActivateAsync(id, seq);
        return true;
    }

    private async Task DebounceActivateAsync(string id, long seq)
    {
        _modeActivationDebounceCts?.Cancel();
        CancellationTokenSource cts = new();
        _modeActivationDebounceCts = cts;
        StatusText.Text = WpfStrings.L("正在自动切换配置…", "Auto-switching configuration...");
        try
        {
            // 快速连续切换时只让最后一次进入后端激活，避免中间档位反复切固件槽/超时。
            await Task.Delay(400, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested || seq != _modeSwitchSeq)
        {
            return;
        }
        await ActivateAndRefreshAsync(id, seq);
    }

    private async Task ActivateAndRefreshAsync(string id, long seq)
    {
        bool switched = false;
        try
        {
            switched = await SelectModeAsync(id).ConfigureAwait(true);
        }
        catch
        {
        }
        if (seq != _modeSwitchSeq)
        {
            return;
        }
        if (!string.Equals(SelectedModeId, id, StringComparison.Ordinal)) return;
        SyncModeComboToCurrent();
        QueueModeComboSync();
        if (_current != null)
        {
            // 配置本身已经加载（ApplyMode 已执行）⇒ 不再提示"切换未完成"，避免误导；
            // 固件档位是否切换只在日志里体现。
            StatusText.Text = WpfStrings.L("已加载配置：", "Configuration loaded: ") + ModeName(_current)
                + (switched ? "" : WpfStrings.L("（本机接管，未改固件档位）", " (local takeover; firmware slot unchanged)"));
        }
    }

    private bool ConfirmDiscardUnsavedForModeSwitch()
    {
        bool fanDirty = FanCurveWindow.HasAnyUnsavedChanges();
        if (_dirty && !string.IsNullOrEmpty(_cleanUiSignature)
            && string.Equals(BuildUiSignature(), _cleanUiSignature, StringComparison.Ordinal))
        {
            _dirty = false;
        }
        if (!_dirty && !fanDirty)
        {
            return true;
        }
        Logger.WriteError("[custom-dirty] 切换配置提示未应用：_dirty=" + _dirty + " fanDirty=" + fanDirty);
        MessageBoxResult result = ShowDialogMessage(
            WpfStrings.L(
                "当前配置有未应用的修改（含风扇曲线），切换配置会丢弃这些修改。继续？",
                "The current configuration has unsaved changes (including fan curves). Switching will discard them. Continue?"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return false;
        }
        FanCurveWindow.DiscardAllUnsavedChanges();
        _dirty = false;
        return true;
    }

    private void RevertModeComboSelection()
    {
        if (_current == null)
        {
            return;
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item
                && item.Tag is string id
                && string.Equals(id, _current.Id, StringComparison.Ordinal))
            {
                _modeComboSyncDepth++;
                try
                {
                    ModeCombo.SelectedIndex = i;
                }
                finally
                {
                    _modeComboSyncDepth--;
                }
                return;
            }
        }
    }

    private void QueueModeComboSync()
    {
        // ComboBox 在 SelectionChanged 返回后还会提交一次选中项；这里延后到本次事件结束再对齐，
        // 否则快速切换时会出现“当前模式 2、下拉框仍显示 1”。
        Dispatcher.BeginInvoke(new Action(SyncModeComboToCurrent), DispatcherPriority.Background);
    }

    private void SyncModeComboToCurrent()
    {
        if (_current == null)
        {
            return;
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item
                && item.Tag is string id
                && string.Equals(id, _current.Id, StringComparison.Ordinal))
            {
                if (ModeCombo.SelectedIndex != i)
                {
                    _modeComboSyncDepth++;
                    try
                    {
                        ModeCombo.SelectedIndex = i;
                    }
                    finally
                    {
                        _modeComboSyncDepth--;
                    }
                }
                return;
            }
        }
    }

    public void BindFirmwareProfile(int visualMode, int profileIndex)
    {
        try
        {
            _firmwareMode = true;
            _firmwareVisualMode = visualMode;
            _firmwareProfileIndex = Math.Clamp(profileIndex, 0, MROToolkit.Mode.VendorModeDefaults.MaxProfileCount - 1);
            MROToolkit.Mode.PerfModeKind kind = visualMode switch
            {
                2 => MROToolkit.Mode.PerfModeKind.Silent,
                1 => MROToolkit.Mode.PerfModeKind.Turbo,
                _ => MROToolkit.Mode.PerfModeKind.Balanced
            };
            string storeId = "fw" + visualMode + "p" + _firmwareProfileIndex;
            MROToolkit.Mode.PerfModeSettings stored = MROToolkit.Mode.ModeSettings.Load(storeId);
            bool fanAllZero = (stored.CpuFanDuty == null || stored.CpuFanDuty.All(v => v == 0))
                && (stored.GpuFanDuty == null || stored.GpuFanDuty.All(v => v == 0));
            if (stored.IsUntouched || fanAllZero)
            {
                // 旧版配置编辑器可能把 fwXpY 的风扇曲线写成全 0；
                // 首次打开必须回退到厂商默认曲线，不能让用户看到 0% 再手动“恢复默认”。
                stored = MROToolkit.Mode.VendorModeDefaults.ComposeProfile(kind, MROToolkit.Desktop.Services.WpfBackend.HwOrProgram, _firmwareProfileIndex);
            }
            MROToolkit.Mode.PerfModeDefinition mode = new(
                MROToolkit.Mode.PerfModeDefinition.BuiltInId(kind), kind, null, stored);
            _modes.Clear();
            _modes.Add(mode);
            _current = mode;
            _settings = stored;
            ModeCombo.Items.Clear();
            ModeCombo.Items.Add(new ComboBoxItem
            {
                Content = ModeName(mode) + string.Format(WpfStrings.CustomConfigSuffixFormat, _firmwareProfileIndex + 1),
                Tag = mode.Id
            });
            ModeCombo.SelectedIndex = 0;
            ModeCombo.IsEnabled = false;
            // 固件配置编辑只针对当前模式的某一个配置，模式管理按钮不适用 ⇒ 直接隐藏，避免“看得见点不了”。
            NewButton.Visibility = Visibility.Collapsed;
            RenameButton.Visibility = Visibility.Collapsed;
            DeleteButton.Visibility = Visibility.Collapsed;
            ApplyButton.Visibility = Visibility.Visible;
            ApplyButton.IsEnabled = true;
            LoadSettingsToUi(stored);
            Title = WpfStrings.CustomModeWindow_xaml_Title + ModeName(mode) + string.Format(WpfStrings.CustomConfigSuffixFormat, _firmwareProfileIndex + 1);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_3;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_4 + ex.Message;
        }
    }

    /// <summary>当前自定义配置切换后通知外部（宽屏内联曲线窗口需要跟着换成该配置的曲线）。</summary>
    internal event Action<string>? ActiveConfigChanged;

    private void ApplyMode(string id)
    {
        if (_firmwareMode)
        {
            return;
        }
        MROToolkit.Mode.PerfModeDefinition? mode = _modes.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));
        if (mode == null)
        {
            return;
        }
        _current = mode;
        _settings = _sharedVisualMode is int visualMode && !mode.IsCustom
            ? PerfModeService.Instance?.GetSharedBuiltInDefaults(visualMode) ?? PerfModeSettings.Default
            : ModeSettings.Load(id);
        LoadSettingsToUi(_settings);
        _dirty = false;
        ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
        Title = WpfStrings.CustomModeWindow_xaml_Title + ModeName(mode);
        StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_5 + ModeName(mode);
        UpdateRouteHint(mode);
        SyncModeComboToCurrent();
        QueueModeComboSync();
        if (EditingSharedProfile)
        {
            string modeName = _sharedVisualMode switch
            {
                2 => WpfStrings.ModeSilent,
                1 => WpfStrings.ModeTurbo,
                _ => WpfStrings.ModeBalanced
            };
            Title = WpfStrings.CustomModeWindow_xaml_Title + modeName;
            EditorTitle.Text = Title;
            EditorSelectionLabel.Text = WpfStrings.L("配置", "Configuration");
            RouteHintText.Text = id == _boundSharedProfileId
                ? WpfStrings.L("此档当前绑定的配置", "Configuration assigned to this mode")
                : WpfStrings.L("应用后记住此档的配置", "Apply to remember this mode’s configuration");
            if (WpfBackend.Tongfang30Preview)
                StatusText.Text = WpfStrings.L("同方 30 系界面预览", "Tongfang 30-series UI preview");
            return;
        }
        if (!WpfBackend.Tongfang30Preview)
        {
            MROToolkit.AppConfig.Set("customwin_last_mode", id);
            MROToolkit.AppConfig.Flush();
        }
        ActiveConfigChanged?.Invoke(id);
    }

    private void LoadSettingsToUi(MROToolkit.Mode.PerfModeSettings s)
    {
        _loadingUi = true;
        try
        {
        bool emdoorSoftware = WpfBackend.MachineIsEmdoorEwmi;
        SetSlider(Pl1Slider, Pl1Text, s.Pl1 ?? 65);
        SetSlider(Pl2Slider, Pl2Text, s.Pl2 ?? 65);
        SetSlider(Pl4Slider, Pl4Text, s.Pl4 ?? 100);
        ApplyPl4Floor();
        if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        TccSwitch.IsChecked = s.TccOn == true;
        SetSlider(TccSlider, TccText, s.TccTarget ?? 95);
        _linkedGpuPower = null;
        DbSwitch.IsChecked = s.GpuDynamicBoostOn == true;
        SetSlider(DbSlider, DbText, s.GpuDynamicBoost ?? 25);
        int defaultTgp = 100;
        if (WpfBackend.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen50)
        {
            int reported = WpfBackend.GpuTgp;
            defaultTgp = reported > 0 ? reported : Math.Max(0, WpfBackend.GpuTgpMinimum);
        }
        SetSlider(GpuTgpSlider, GpuTgpText, s.GpuTgp ?? defaultTgp);
        FanSensitivitySwitch.IsChecked = s.FanSwitchSpeedOn == true;
        GpuOcSwitch.IsChecked = s.GpuOverclockOn == true;
        SetSlider(FanDelaySlider, FanDelayText, s.FanSwitchSpeedMs ?? 300);
        SetSlider(CoreOffsetSlider, CoreOffsetText, s.GpuCoreOffset ?? 0);
        SetSlider(MemoryOffsetSlider, MemoryOffsetText, s.GpuMemoryOffset ?? 0);
        UpdateGpuOcWarnings();
        // 开关状态先应用，再按新状态刷新滑块可用性；否则切换配置时 GPU OC 滑块会停在旧状态。
        DbSlider.IsEnabled = DbSwitch.IsChecked == true;
        ApplyTccEnabledState();
        FanSensitivitySwitch_Changed(FanSensitivitySwitch, new RoutedEventArgs());
        CoreOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        MemoryOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        SelectComboInt(PowerModeCombo, s.WindowsPowerMode);
        if (ProcFreqAcBox != null)
        {
            ProcFreqAcBox.Text = s.ProcessorMaxFreqAc?.ToString() ?? "";
        }
        if (ProcFreqDcBox != null)
        {
            ProcFreqDcBox.Text = s.ProcessorMaxFreqDc?.ToString() ?? "";
        }
        SelectComboInt(CpuBoostCombo, s.CpuBoost);
        LoadPowerPlans(s.PowerPlanGuid);
        SetSlider(StapmTimeSlider, StapmTimeText, s.StapmTimeSeconds ?? 28);
        SetSlider(SmuSlowLimitSlider, SmuSlowLimitText, s.SmuSlowLimit ?? 65);
        SetSlider(SmuSlowTimeSlider, SmuSlowTimeText, s.SmuSlowTimeSeconds ?? 28);
        SetSlider(SmuFastTimeSlider, SmuFastTimeText, s.SmuFastTimeSeconds ?? 5);
        if (!emdoorSoftware && !_firmwareMode && _current?.IsCustom != true && MROToolkit.Desktop.Services.WpfBackend.HwOrProgram is { } liveHw)
        {
            LoadLiveHardware();
        }
        _ = RefreshGpuPowerLimitAsync(s.GpuPowerLimitW);
        if (MROToolkit.Desktop.Services.WpfBackend.HwOrProgram != null)
        {
            ApplyHardwareControlLimits();
            if (_smartApcGpuPower is { } gpuRange)
            {
                // 按本次读到的范围加载，避免旧范围先钳掉已保存的值。
                SetSlider(GpuTgpSlider, GpuTgpText, s.GpuTgp ?? gpuRange.BaseMaxWatts);
                DbSwitch.IsChecked = s.GpuDynamicBoostOn ?? (gpuRange.DbMaxWatts > 0);
                UpdateDbSliderState();
                SetSlider(DbSlider, DbText, s.GpuDynamicBoost ?? gpuRange.DbMaxWatts);
            }
            bool smuPower = WpfBackend.CustomPowerUsesSmu();
            StapmTimeRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
            SmuSlowLimitRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
            SmuSlowTimeRow.Visibility = smuPower ? Visibility.Visible : Visibility.Collapsed;
            SmuFastTimeRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        }
        bool nucDirectRows = MROToolkit.Desktop.Services.WpfBackend.NucGpuModeSupported(MROToolkit.Desktop.Services.WpfBackend.HwOrProgram);
        bool intelMsrRows = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram != null
            && MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily;
        _ = nucDirectRows;
        _ = intelMsrRows;
        // 只有自定义档才允许改参数：其它模式（静音/平衡/狂暴/固件档）把参数区置灰，
        // 不再出现"看着能点、点了没反应"。固件配置编辑器（_firmwareMode）不受影响。
        bool parameterEditable = _firmwareMode || _current?.IsCustom == true;
        bool locked = !parameterEditable;
        CpuPowerCard.IsEnabled = parameterEditable;
        TempGpuCard.IsEnabled = parameterEditable;
        FanCard.IsEnabled = parameterEditable;
        //  （当前设备）：系统分类（电源模式 / 电源计划 / CPU Boost / 处理器最大频率）走 Windows 侧、
        //   不走固件 ⇒ 非自定义档也保持可编辑，不再跟着参数区一起置灰。
        bool sharedDefault = EditingSharedProfile && _current?.IsCustom != true;
        SystemCard.IsEnabled = !sharedDefault;
        RenameButton.IsEnabled = !sharedDefault;
        DeleteButton.IsEnabled = !sharedDefault;
        RestoreButton.IsEnabled = !sharedDefault;
        FanCurveButton.IsEnabled = !sharedDefault;
        CpuPowerCard.Opacity = locked ? 0.45 : 1.0;
        TempGpuCard.Opacity = locked ? 0.45 : 1.0;
        FanCard.Opacity = locked ? 0.45 : 1.0;
        SystemCard.Opacity = 1.0;
        CpuPowerCard.Visibility = emdoorSoftware ? Visibility.Collapsed : Visibility.Visible;
        if (emdoorSoftware) FanCurveButton.Visibility = Visibility.Collapsed;
        // 参数区锁定时仍允许「应用」：Apply_Click 只提交系统项（见那里的 parameterEditable 分段）。
        ApplyButton.IsEnabled = !WpfBackend.Tongfang30Preview;
        if (WpfBackend.Tongfang30Preview)
        {
            NewButton.IsEnabled = false;
            RenameButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
        }
        var hwForRows = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        // 显卡行的显示判据在后端（FeatureVisibility），界面只取结论。
        bool apuOrNoDgpu = !WpfBackend.Tongfang30Preview && !WpfBackend.ShowDgpuRows;
        // Intel 星耀只开放 PL1/PL2：fPPT、温度/GPU、风扇/超频都不显示。
        bool intelXingyaoMsr = hwForRows != null
            && MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
            && MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform
            && !hwForRows.IsNucUmiFamily;
        bool wujieApu = hwForRows?.WujieSmuApu == true;
        bool smuPowerRows = WpfBackend.CustomPowerUsesSmu();
        bool gcuTongfangMachine = IsGcuTongfangMachine();
        bool gcuTongfangIntel = IsGcuTongfangIntel();
        // fPPT（PL4）行同样由后端判：只看当前设备有没有可写的 PL4 通道，不看有没有独显。
        Pl4Row.Visibility = WpfBackend.ShowPl4Row
            ? Visibility.Visible : Visibility.Collapsed;
        DbRow.Visibility = (emdoorSoftware || apuOrNoDgpu || intelXingyaoMsr) ? Visibility.Collapsed : Visibility.Visible;
        // 没有独显（无界办公本等）不显示 GPU 超频/动态加速卡片。
        TempGpuCard.Visibility = (emdoorSoftware || apuOrNoDgpu || intelXingyaoMsr)
            ? Visibility.Collapsed : Visibility.Visible;
        // PL4 判据属于同方模具的 EC 通道，EC 模式也要能显示；不再要求 GCU 服务在位。
        bool tongfangMoldIntel = hwForRows != null
            && !hwForRows.UsesBaolongda
            && !hwForRows.IsNucUmiFamily
            && MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
            && (hwForRows.IsTongfangFamily
                || MROToolkit.Desktop.Services.WpfBackend.TongfangFamily());
        // PL4 判据只属于同方模具 Intel 机型：星耀 / 无界不显示。
        bool pl4UnitAvailable = !EditingSharedProfile && tongfangMoldIntel
            && !MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform
            && hwForRows?.WujieSmuApu != true;
        Pl4UnitRow.Visibility = pl4UnitAvailable ? Visibility.Visible : Visibility.Collapsed;
        _syncingPl4Unit = true;
        try
        {
            bool open = MROToolkit.AppConfig.Exists("pl4_edit_open")
                && MROToolkit.AppConfig.Is("pl4_edit_open");
            Pl4EditSwitch.IsChecked = open;
            Pl4UnitControls.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (EditingSharedProfile)
            {
                Pl4UnitSwitch.IsEnabled = false;
            }
            else if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool pl4Double, out byte pl4Raw))
            {
                _pl4Unit = pl4Double ? 2 : 1;
                // 内层开关始终按 EC 实际读取值显示（外层未打开时只读显示，不允许拨动）。
                Pl4UnitSwitch.IsChecked = pl4Double;
                Pl4UnitSwitch.IsEnabled = open;
                // 记录来源，便于排障时不猜：EC 读到什么就显示什么。
                Logger.WriteErrorIfChanged("pl4-unit-init", "[pl4-unit] 初始 EC 读数=0x" + pl4Raw.ToString("X2") + " ⇒ 双倍EC值=" + pl4Double + " · 外层开关=" + open);
                Pl4UnitStatus.Text = Pl4StatusText(pl4Double, pl4Raw);
                if (open)
                {
                    // 实验开关打开才按 EC 判据覆盖；关闭时不动判据门控。
                    WpfBackend.SetPl4UnitDouble(pl4Double);
                    RecordPl4Default(pl4Double);
                    UpdatePl4SavedHint();
                    // 记录过的判据与 EC 不一致时对齐一次（一致则不写）。
                    if (Pl4UnitAutoApply.ApplyIfNeeded("打开自定义"))
                    {
                        if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool nowDouble, out byte nowRaw))
                        {
                            _pl4Unit = nowDouble ? 2 : 1;
                            Pl4UnitSwitch.IsChecked = nowDouble;
                            Pl4UnitStatus.Text = Pl4StatusText(nowDouble, nowRaw);
                        }
                    }
                    RefreshPl4Readback("");
                }
            }
            else
            {
                Pl4UnitSwitch.IsChecked = false;
                Pl4UnitSwitch.IsEnabled = false;
                Pl4UnitStatus.Text = "本机 EC 地址 0x0727 读取失败（判据按后端回报显示）";
                if (open)
                {
                    // 读不到就回落后端判据，不要沿用旧判据。
                    MROToolkit.Desktop.Services.WpfBackend.ClearPl4UnitOverride();
                }
            }
        }
        finally
        {
            _syncingPl4Unit = false;
        }
        UpdatePl4SavedHint();
        // 30 系 NUC/UMI 是固定基础 TGP，只能调 Dynamic Boost；基础 TGP 行直接隐藏。
        bool fixedBaseTgp = hwForRows != null
            && (hwForRows.IsNucUmiFamily)
            && hwForRows.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen30;
        bool tgpAdjustable = WpfBackend.UsesSmartApcGpuPower
            ? _smartApcGpuPower is { } range && range.BaseMaxWatts > range.FloorWatts
            : WpfBackend.GpuTgpAdjustable || WpfBackend.MachineIsNucUmiFamily;
        GpuTgpRow.Visibility = (apuOrNoDgpu || fixedBaseTgp || intelXingyaoMsr || !tgpAdjustable)
            ? Visibility.Collapsed : Visibility.Visible;
        FanCard.Visibility = !emdoorSoftware && WpfBackend.ShowFanCard
            ? Visibility.Visible : Visibility.Collapsed;
        StapmTimeRow.Visibility = (smuPowerRows && !wujieApu && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        SmuSlowLimitRow.Visibility = (smuPowerRows && !wujieApu && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        SmuSlowTimeRow.Visibility = smuPowerRows && !wujieApu ? Visibility.Visible : Visibility.Collapsed;
        SmuFastTimeRow.Visibility = Visibility.Collapsed;
        if (hwForRows?.UsesWujie16ProWmi == true)
        {
            CpuPowerCard.Visibility = Visibility.Visible;
            TccRow.Visibility = Visibility.Visible;
            Pl4Row.Visibility = Visibility.Collapsed;
            DbRow.Visibility = Visibility.Collapsed;
            TempGpuCard.Visibility = Visibility.Collapsed;
            GpuTgpRow.Visibility = Visibility.Collapsed;
            FanCard.Visibility = Visibility.Collapsed;
            FanCurveButton.Visibility = Visibility.Collapsed;
        }
        LoadLinkedGpuPower(s);
        UpdateDbSliderState();
        _cleanUiSignature = BuildUiSignature();
    
        }
        finally
        {
            _loadingUi = false;
        }
}

    private void LoadLiveHardware()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        if (MROToolkit.Desktop.Services.WpfBackend.Pl1 > 0) SetSlider(Pl1Slider, Pl1Text, MROToolkit.Desktop.Services.WpfBackend.Pl1);
        if (MROToolkit.Desktop.Services.WpfBackend.Pl2 > 0) SetSlider(Pl2Slider, Pl2Text, MROToolkit.Desktop.Services.WpfBackend.Pl2);
        if (MROToolkit.Desktop.Services.WpfBackend.Pl4 > 0) SetSlider(Pl4Slider, Pl4Text, MROToolkit.Desktop.Services.WpfBackend.Pl4);
        if (MROToolkit.Desktop.Services.WpfBackend.TccTarget > 0) SetSlider(TccSlider, TccText, MROToolkit.Desktop.Services.WpfBackend.TccTarget);
        TccSwitch.IsChecked = MROToolkit.Desktop.Services.WpfBackend.TccSwitch;
        if (MROToolkit.Desktop.Services.WpfBackend.GpuTgp > 0) SetSlider(GpuTgpSlider, GpuTgpText, MROToolkit.Desktop.Services.WpfBackend.GpuTgp);
        DbSwitch.IsChecked = MROToolkit.Desktop.Services.WpfBackend.GpuDbSwitch;
        if (MROToolkit.Desktop.Services.WpfBackend.GpuDb > 0) SetSlider(DbSlider, DbText, MROToolkit.Desktop.Services.WpfBackend.GpuDb);
        FanSensitivitySwitch.IsChecked = MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeedEnabled;
        if (MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeed > 0) SetSlider(FanDelaySlider, FanDelayText, MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeed);
        GpuOcSwitch.IsChecked = MROToolkit.Desktop.Services.WpfBackend.HwGpuOverclockEnabled;
        SetSlider(CoreOffsetSlider, CoreOffsetText, MROToolkit.Desktop.Services.WpfBackend.EffectiveGpuCoreClockOffset);
        SetSlider(MemoryOffsetSlider, MemoryOffsetText, MROToolkit.Desktop.Services.WpfBackend.EffectiveGpuMemoryClockOffset);
        DbSlider.IsEnabled = DbSwitch.IsChecked == true;
        ApplyTccEnabledState();
        FanSensitivitySwitch_Changed(FanSensitivitySwitch, new RoutedEventArgs());
        CoreOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        MemoryOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
    }

    private void LoadPowerPlans(string? selectedGuid)
    {
        _suppressPlanApply = true;
        try
        {
            PowerPlanCombo.Items.Clear();
            PowerPlanCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.CustomModeWindow_Content_4, Tag = "" });
            foreach ((string guid, string name) in MROToolkit.Desktop.Services.WpfBackend.WinPowerPlanPlans())
            {
                PowerPlanCombo.Items.Add(new ComboBoxItem { Content = name, Tag = guid });
            }
            int index = 0;
            if (!string.IsNullOrWhiteSpace(selectedGuid))
            {
                for (int i = 1; i < PowerPlanCombo.Items.Count; i++)
                {
                    if (PowerPlanCombo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, selectedGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
            }
            PowerPlanCombo.SelectedIndex = index;
        }
        finally
        {
            _suppressPlanApply = false;
        }
    }

    private void PowerPlan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EditingSharedProfile || WpfBackend.Tongfang30Preview || _suppressPlanApply || _current == null)
        {
            return;
        }
        MarkDirty();
        if (_firmwareMode)
        {
            _dirty = true;
            ApplyButton.Content = WpfStrings.CustomModeWindow_xaml_Content;
            StatusText.Text = WpfStrings.L("系统参数已修改，点击应用后生效", "System settings changed. Click Apply to commit them.");
        }
    }

    private void ApplyPowerWallVisuals()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        if (hw == null || (!MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda && !MROToolkit.Desktop.Services.WpfBackend.MachineIsSmuCustomApu))
        {
            Pl1Label.Text = WpfStrings.CustomModeWindow_xaml_Text_9;
            Pl2Label.Text = WpfStrings.CustomModeWindow_xaml_Text_10;
            TccLabel.Text = WpfStrings.CustomModeWindow_xaml_Text_11;
            return;
        }
        bool pl1Unset = MROToolkit.Desktop.Services.WpfBackend.BaolongdaPl1Unset;
        bool pl2Unset = MROToolkit.Desktop.Services.WpfBackend.BaolongdaPl2Unset;
        bool tccUnset = MROToolkit.Desktop.Services.WpfBackend.BaolongdaTempWallUnset;
        bool smu = WpfBackend.CustomPowerUsesSmu();
        // AMD 走 SMU 时用短名（SPL/STAPM、fPPT），与 ApplyCpuPowerLabels 保持一致；
        // Intel 30 系仍用原来的 SMU 长名，避免把 AMD 术语套到 Intel 上。
        bool amdSmu = MROToolkit.Desktop.Services.WpfBackend.IsAmdCpu() || MROToolkit.Desktop.Services.WpfBackend.UsesAmdPowerFields();
        string pl1Base = smu ? (amdSmu ? "SPL" : MROToolkit.Properties.Strings.SmuStapmLimitLabel) : WpfStrings.CustomPowerPl1Label;
        string pl2Base = smu ? (amdSmu ? "fPPT" : MROToolkit.Properties.Strings.SmuFastLimitLabel) : WpfStrings.CustomPowerPl2Label;
        Pl1Label.Text = pl1Base + (pl1Unset ? UnsetMark : "");
        Pl2Label.Text = pl2Base + (pl2Unset ? UnsetMark : "");
        TccLabel.Text = WpfStrings.CustomModeWindow_xaml_Text_11 + (tccUnset ? UnsetMark : "");
        Pl1Label.ToolTip = pl1Unset ? PowerWallUnsetHint : null;
        Pl2Label.ToolTip = pl2Unset ? PowerWallUnsetHint : null;
        TccLabel.ToolTip = tccUnset ? PowerWallUnsetHint : null;
        if (_current?.IsCustom == true && _settings.IsUntouched)
        {
            Pl1Slider.Value = Pl1Slider.Minimum;
            Pl2Slider.Value = Pl2Slider.Minimum;
            TccSwitch.IsChecked = false;
            TccSlider.Value = TccSlider.Minimum;
            GpuOcSwitch.IsChecked = false;
            CoreOffsetSlider.Value = 0;
            MemoryOffsetSlider.Value = 0;
        }
    }

    private async Task RefreshGpuPowerLimitAsync(int? savedWatts)
    {
        int sequence = ++_gpuPowerLimitReadSequence;
        if (!WpfBackend.MachineIsBaolongda)
        {
            GpuPowerLimitRow.Visibility = Visibility.Collapsed;
            return;
        }

        (int MinimumWatts, int MaximumWatts, int CurrentWatts)? result;
        try
        {
            result = await WpfBackend.ReadBaolongdaGpuPowerLimitAsync();
        }
        catch
        {
            result = null;
        }
        if (sequence != _gpuPowerLimitReadSequence)
        {
            return;
        }

        bool visible = result is { } bounds && bounds.MaximumWatts > bounds.MinimumWatts;
        GpuPowerLimitRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible || result is not { } available)
        {
            return;
        }

        int minW = available.MinimumWatts;
        int maxW = available.MaximumWatts;
        GpuPowerLimitSlider.Minimum = minW;
        GpuPowerLimitSlider.Maximum = maxW;
        int value = savedWatts is >= 0 && savedWatts <= maxW && savedWatts >= minW
            ? savedWatts.Value : available.CurrentWatts;
        SetSlider(GpuPowerLimitSlider, GpuPowerLimitText, value);
    }

    private static void SetSliderRange(System.Windows.Controls.Slider slider, int min, int max)
    {
        if (min >= 0 && max > min)
        {
            slider.Minimum = min;
            slider.Maximum = max;
        }
    }

    private static bool IsGcuTongfangMachine()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        return hw != null
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily
            && MROToolkit.Desktop.Services.WpfBackend.IsGcuServiceInstalled;
    }

    private static bool IsGcuTongfangIntel()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        return IsGcuTongfangMachine()
            && MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
            && !MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform;
    }

    private WpfBackend.GpuTgpRange? _smartApcGpuPower;

    private void ApplyHardwareControlLimits()
    {
        var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        if (WpfBackend.MachineIsEmdoorEwmi)
        {
            return;
        }
        if (MROToolkit.Desktop.Services.WpfBackend.MachineIsSmuCustomApu)
        {
            Pl1Slider.Minimum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().PlMin;
            Pl1Slider.Maximum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().PlMax;
            Pl2Slider.Minimum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().PlMin;
            Pl2Slider.Maximum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().PlMax;
            TccSlider.Minimum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().TccMin;
            TccSlider.Maximum = MROToolkit.Desktop.Services.WpfBackend.SmuLimits().TccMax;
        }
        else
        {
            SetSliderRange(Pl1Slider, MROToolkit.Desktop.Services.WpfBackend.Pl1Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl1Maximum);
            SetSliderRange(Pl2Slider, MROToolkit.Desktop.Services.WpfBackend.Pl2Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl2Maximum);
        if (MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig()
            && MROToolkit.Desktop.Services.WpfBackend.TryReadTurboPl1Pl2(out int turboPl1, out int turboPl2))
            {
                // OpenRevo：默认上限 = 工厂 Turbo PL + 25W。
                if (turboPl1 > 0)
                {
                    SetSliderRange(Pl1Slider, 15, turboPl1 + 25);
                    Pl1Slider.Value = Math.Clamp(Pl1Slider.Value, 15, turboPl1 + 25);
                }
                if (turboPl2 > 0)
                {
                    SetSliderRange(Pl2Slider, 15, turboPl2 + 25);
                    Pl2Slider.Value = Math.Clamp(Pl2Slider.Value, 15, turboPl2 + 25);
                }
            }
        }
        SetSliderRange(Pl4Slider, MROToolkit.Desktop.Services.WpfBackend.Pl4Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
        // GCU Intel 的 PL4/fPPT 可能只回当前值、不回范围；给可调范围，避免 fPPT 被整行隐藏。
        if (IsGcuTongfangMachine() && (MROToolkit.Desktop.Services.WpfBackend.Pl4Minimum < 0 || MROToolkit.Desktop.Services.WpfBackend.Pl4Maximum <= MROToolkit.Desktop.Services.WpfBackend.Pl4Minimum))
        {
            SetSliderRange(Pl4Slider, 5, 300);
        }
        if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool pl4DoubleUnit))
        {
            _pl4Unit = pl4DoubleUnit ? 2 : 1;
            // 寄存器绝对上限 255×单位；界面默认上限按工厂 Turbo PL4 + 50W，和 OpenRevo 一致。
            int pl4Unit = pl4DoubleUnit ? 2 : 1;
            int pl4AbsMax = 255 * pl4Unit;
            int pl4DefaultMax = pl4AbsMax;
            if (MROToolkit.Desktop.Services.WpfBackend.TryReadTurboPl4(out byte turboPl4Raw))
            {
                int turboPl4 = turboPl4Raw * pl4Unit;
                if (turboPl4 > 0)
                {
                    pl4DefaultMax = Math.Min(turboPl4 + 50, pl4AbsMax);
                }
            }
            SetSliderRange(Pl4Slider, 5, pl4DefaultMax);
            Pl4Slider.Value = Math.Clamp(Pl4Slider.Value, 5, pl4DefaultMax);
        }
        SetSliderRange(TccSlider, MROToolkit.Desktop.Services.WpfBackend.TccMinimum, MROToolkit.Desktop.Services.WpfBackend.TccMaximum);
        SetSliderRange(GpuTgpSlider, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMaximum);
        SetSliderRange(DbSlider, MROToolkit.Desktop.Services.WpfBackend.GpuDbMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuDbMaximum);
        bool smartApc = WpfBackend.UsesSmartApcGpuPower;
        _smartApcGpuPower = null;
        if (MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig() && MROToolkit.Desktop.Services.WpfBackend.TryGetGpuTgpRange(hw, out var gpuCaps))
        {
            if (smartApc) _smartApcGpuPower = gpuCaps;
            SetSliderRange(GpuTgpSlider, gpuCaps.FloorWatts, gpuCaps.BaseMaxWatts);
            GpuTgpSlider.Value = Math.Clamp(GpuTgpSlider.Value, gpuCaps.FloorWatts, gpuCaps.BaseMaxWatts);
            SetSliderRange(DbSlider, 0, gpuCaps.DbMaxWatts);
            DbSlider.Value = Math.Clamp(DbSlider.Value, 0, gpuCaps.DbMaxWatts);
        }
        SetSliderRange(FanDelaySlider, MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeedMinimum, Math.Min(MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeedMaximum, 12700));
        if (WpfBackend.MachineIsWujie16Pro)
        {
            SetSliderRange(Pl1Slider, 5, 100);
            SetSliderRange(Pl2Slider, 5, 100);
            if (MROToolkit.Desktop.Services.WpfBackend.TccMinimum < 0
                || MROToolkit.Desktop.Services.WpfBackend.TccMaximum <= MROToolkit.Desktop.Services.WpfBackend.TccMinimum)
            {
                SetSliderRange(TccSlider, 75, 100);
            }
        }
        bool nucDirectUi = (MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily)
            && !MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig();
        bool intelXingyaoMsr = MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
            && MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily
            && !MROToolkit.Desktop.Services.WpfBackend.IsGcuServiceInstalled;
        if (intelXingyaoMsr)
        {
            // 358H 实测可接受上限 100W；PL2 也不超过 100W。
            SetSliderRange(Pl1Slider, 5, 100);
            SetSliderRange(Pl2Slider, 5, 100);
        }
        if (nucDirectUi)
        {
            // NUC/UMI 也优先用设备/显卡物理范围，能力位缺失时才回退固定范围。
            SetSliderRange(Pl1Slider, MROToolkit.Desktop.Services.WpfBackend.Pl1Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl1Maximum);
            SetSliderRange(Pl2Slider, MROToolkit.Desktop.Services.WpfBackend.Pl2Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl2Maximum);
            SetSliderRange(Pl4Slider, MROToolkit.Desktop.Services.WpfBackend.Pl4Minimum, MROToolkit.Desktop.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
            SetSliderRange(TccSlider, MROToolkit.Desktop.Services.WpfBackend.TccMinimum, MROToolkit.Desktop.Services.WpfBackend.TccMaximum);
            SetSliderRange(GpuTgpSlider, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuTgpMaximum);
            SetSliderRange(DbSlider, MROToolkit.Desktop.Services.WpfBackend.GpuDbMinimum, MROToolkit.Desktop.Services.WpfBackend.GpuDbMaximum);
            SetSliderRange(FanDelaySlider, MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeedMinimum, Math.Min(MROToolkit.Desktop.Services.WpfBackend.FanSwitchSpeedMaximum, 12700));
            if (MROToolkit.Desktop.Services.WpfBackend.TryGetGpuTgpRange(hw, out var nucGpuCaps))
            {
                SetSliderRange(GpuTgpSlider, nucGpuCaps.FloorWatts, nucGpuCaps.BaseMaxWatts);
                SetSliderRange(DbSlider, 0, nucGpuCaps.DbMaxWatts);
            }
            if (Pl1Slider.Maximum <= Pl1Slider.Minimum) SetSliderRange(Pl1Slider, 5, 200);
            if (Pl2Slider.Maximum <= Pl2Slider.Minimum) SetSliderRange(Pl2Slider, 5, 250);
            if (Pl4Slider.Maximum <= Pl4Slider.Minimum) SetSliderRange(Pl4Slider, 5, 250);
            if (TccSlider.Maximum <= TccSlider.Minimum) SetSliderRange(TccSlider, 75, 100);
            if (GpuTgpSlider.Maximum <= GpuTgpSlider.Minimum) SetSliderRange(GpuTgpSlider, 60, 175);
            if (DbSlider.Maximum <= DbSlider.Minimum) SetSliderRange(DbSlider, 0, 30);
            if (FanDelaySlider.Maximum <= FanDelaySlider.Minimum) SetSliderRange(FanDelaySlider, 100, 10000);
        }
        // 30 系固件配置编辑器是完整参数页；能力位滞后时不能把整页做成只读。
        bool vendorProfile = _firmwareMode;
        bool ecPowerUi = MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig();
        TccSwitch.IsEnabled = nucDirectUi || MROToolkit.Desktop.Services.WpfBackend.TccAdjustable || vendorProfile || ecPowerUi;
        DbSwitch.IsEnabled = nucDirectUi || MROToolkit.Desktop.Services.WpfBackend.GpuDynamicBoostAdjustable || vendorProfile || ecPowerUi;
        GpuTgpSlider.IsEnabled = nucDirectUi || MROToolkit.Desktop.Services.WpfBackend.GpuTgpAdjustable || vendorProfile || ecPowerUi;
        // 风扇转换灵敏度（EC 1927）只对同方 EC 那套 16 点曲线表成立：其它通道没有这一位，整行不显示。
        bool fanSensitivityVisible = MROToolkit.Desktop.Services.WpfBackend.IsTongfangFamily
            && MROToolkit.Desktop.Services.WpfBackend.FanCurve16Supported();
        if (FanSensitivityRow != null)
        {
            FanSensitivityRow.Visibility = fanSensitivityVisible ? Visibility.Visible : Visibility.Collapsed;
        }
        FanSensitivitySwitch.IsEnabled = fanSensitivityVisible
            && (nucDirectUi || MROToolkit.Desktop.Services.WpfBackend.SupportsFanSwitchSpeed || vendorProfile || ecPowerUi);
        GpuOcSwitch.IsEnabled = nucDirectUi || MROToolkit.Desktop.Services.WpfBackend.SupportsGpuOverclock || vendorProfile || ecPowerUi;
        if (smartApc)
        {
            GpuTgpSlider.IsEnabled = _smartApcGpuPower is { } range && range.BaseMaxWatts > range.FloorWatts;
            DbSwitch.IsEnabled = _smartApcGpuPower is { DbMaxWatts: > 0 };
        }
        if (!MROToolkit.Desktop.Services.WpfBackend.GpuTgpAdjustable && !nucDirectUi && !ecPowerUi)
        {
            GpuTgpSlider.Opacity = 0.45;
        }
        if (!MROToolkit.Desktop.Services.WpfBackend.GpuDynamicBoostAdjustable && !nucDirectUi && !ecPowerUi)
        {
            DbSwitch.Opacity = 0.45;
            DbSlider.Opacity = 0.45;
        }
        else
        {
            DbSwitch.Opacity = 1.0;
            if (DbSwitch.IsChecked == true) DbSlider.Opacity = 1.0;
        }
        FanDelaySlider.Maximum = Math.Min(FanDelaySlider.Maximum, 1000);
        FanDelaySlider.Value = Math.Clamp(FanDelaySlider.Value, FanDelaySlider.Minimum, FanDelaySlider.Maximum);
    }

    /// <summary>读"处理器最大频率"输入框：空 = 不改变；0 或 400~6000 之间才算有效。</summary>
    private static int? ParseProcFreq(TextBox? box)
    {
        if (box == null)
        {
            return null;
        }
        string text = box.Text.Trim();
        if (text.Length == 0)
        {
            return null;
        }
        if (!int.TryParse(text, out int value))
        {
            return null;
        }
        if (value == 0)
        {
            return 0;
        }
        return (value >= 400 && value <= 6000) ? value : (int?)null;
    }

    private static void SetSlider(Slider slider, TextBox text, int value)
    {
        value = (int)Math.Clamp(value, slider.Minimum, slider.Maximum);
        slider.Value = value;
        text.Text = value.ToString();
    }

    private static void SelectComboInt(ComboBox combo, int? value)
    {
        combo.SelectedIndex = 0;
        if (value.HasValue)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item && item.Tag is string text
                    && int.TryParse(text, out int parsed) && parsed == value.Value)
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
    }

    private static void SelectComboBool(ComboBox combo, bool? value)
    {
        combo.SelectedIndex = 0;
        if (value.HasValue)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item && item.Tag is string text
                    && int.TryParse(text, out int parsed) && (parsed == 1) == value.Value)
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
    }

    // 三个功耗滑块都按整数步进；这里再按四舍五入取值，保证显示值、保存值、下发值始终一致
    //（此前按截断取整，滑块落在 89.x 时会把 90 存成 89）。
    private void Pl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pl1 = (int)Math.Round(e.NewValue);
        if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
        // PL2 ≥ PL1：抬 PL1 时把 PL2 一起带上（只夹数值，不动滑块量程）。
        if (!_loadingUi && Pl2Slider != null && (int)Math.Round(Pl2Slider.Value) < pl1)
        {
            Pl2Slider.Value = pl1;
        }
        SyncPowerWalls("pl1");
    }

    private void Pl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pl2 = (int)Math.Round(e.NewValue);
        if (Pl2Text != null) Pl2Text.Text = pl2.ToString();
        SyncPowerWalls("pl2");
    }

    private void Pl4_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(e.NewValue)).ToString();
        SyncPowerWalls("fppt");
    }

    private void RefreshPl4Readback(string prefix)
    {
        try
        {
            if (Pl4Slider == null || Pl4Text == null)
            {
                return;
            }
            if (!MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool doubleUnit, out byte gateRaw)
                || !MROToolkit.Desktop.Services.WpfBackend.EcPl4TryReadWatts(out int watts, out byte raw, out _))
            {
                if (!string.IsNullOrEmpty(prefix))
                {
                    Pl4UnitStatus.Text = prefix + "PL4 回读失败";
                    // 读不到就回落后端判据，不要沿用旧判据。
                    MROToolkit.Desktop.Services.WpfBackend.ClearPl4UnitOverride();
                }
                return;
            }
            // 内层开关始终跟 EC 实际值一致（不写 EC），避免出现"显示与读取不一致"。
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = doubleUnit;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            _syncingPowerWalls = true;
            try
            {
                // EC 门控为权威，防止 GCU 回报把 Pl4Scale 改回去。
                WpfBackend.SetPl4UnitDouble(doubleUnit);
                Pl4Slider.Value = Math.Clamp(watts, (int)Pl4Slider.Minimum, (int)Pl4Slider.Maximum);
                Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
            }
            finally
            {
                _syncingPowerWalls = false;
            }
            Pl4UnitStatus.Text = prefix + Pl4StatusText(doubleUnit, gateRaw) + " · PL4回读=" + watts + "W";
        }
        catch
        {
        }
    }

    private static string Pl4DefaultKey()
    {
        string board = MROToolkit.Desktop.Services.WpfBackend.BoardProduct();
        foreach (char ch in System.IO.Path.GetInvalidFileNameChars())
        {
            board = board.Replace(ch, '_');
        }
        return "pl4_unit_default_" + (string.IsNullOrWhiteSpace(board) ? "unknown" : board.Trim());
    }

    /// <summary>开关右侧的绿色状态：显示用户已设置的判据（没设置则不显示）。</summary>
    private void UpdatePl4SavedHint()
    {
        if (Pl4UnitSavedHint == null)
        {
            return;
        }
        if (Pl4UnitAutoApply.TryGetDesired(out bool desired))
        {
            Pl4UnitSavedHint.Text = desired ? "已设置双倍" : "已设置单倍";
            Pl4UnitSavedHint.Visibility = Visibility.Visible;
        }
        else
        {
            Pl4UnitSavedHint.Text = "";
            Pl4UnitSavedHint.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>当前设备 PL4 判据说明（不带裸 EC 术语，便于用户理解）。</summary>
    private static string Pl4StatusText(bool doubleUnit, byte raw)
    {
        return "本机默认为" + (doubleUnit ? "双倍" : "单倍") + " PL4 上限 · 开关开解锁双倍上限 PL4 · 开关关关闭双倍 PL4 · EC地址 0x" + raw.ToString("X2");
    }

    private void RecordPl4Default(bool defaultDouble)
    {
        string key = Pl4DefaultKey();
        if (MROToolkit.AppConfig.Exists(key))
        {
            return;
        }
        MROToolkit.AppConfig.Set(key, defaultDouble ? 1 : 0);
        MROToolkit.AppConfig.Flush();
        Pl4UnitStatus.Text += " · 已记录默认=" + (defaultDouble ? "2W/LSB" : "1W/LSB");
    }

    private bool ReadPl4Default()
    {
        string key = Pl4DefaultKey();
        if (MROToolkit.AppConfig.Exists(key))
        {
            return MROToolkit.AppConfig.Get(key, 0) != 0;
        }
        return MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool actual) && actual;
    }

    private void Pl4EditSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || _syncingPl4Unit || Pl4UnitControls == null)
        {
            return;
        }
        bool open = Pl4EditSwitch.IsChecked == true;
        Pl4UnitControls.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MROToolkit.AppConfig.Set("pl4_edit_open", open ? 1 : 0);
        MROToolkit.AppConfig.Flush();
        if (!open)
        {
            // 实验开关关闭：撤掉本次覆盖，判据交回后端/EC 自身。
            // 关闭外层 = 复位：清掉记录，之后不再自动下发。
            Pl4UnitAutoApply.Reset();
            UpdatePl4SavedHint();
            MROToolkit.Desktop.Services.WpfBackend.ClearPl4UnitOverride();
            return;
        }
        // 首次打开：先按 EC 实际读取值显示，未拨动前不写 EC。
        if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool ecDouble, out byte ecRaw))
        {
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = ecDouble;
                Pl4UnitSwitch.IsEnabled = true;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            _pl4Unit = ecDouble ? 2 : 1;
            WpfBackend.SetPl4UnitDouble(ecDouble);
            RecordPl4Default(ecDouble);
            Pl4UnitStatus.Text = Pl4StatusText(ecDouble, ecRaw);
            RefreshPl4Readback("");
        }
        else
        {
            Pl4UnitStatus.Text = "本机 EC 地址 0x0727 读取失败（判据按后端回报显示）";
        }
    }

    private void Pl4UnitDefault_Click(object sender, RoutedEventArgs e)
    {
        bool target = ReadPl4Default();
        _pl4DefaultRestoring = true;
        try
        {
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = target;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            Pl4UnitSwitch_Changed(Pl4UnitSwitch, new RoutedEventArgs());
        }
        finally
        {
            _pl4DefaultRestoring = false;
        }
        // 复位：清掉用户记录，之后 LM 不再自动下发。
        Pl4UnitAutoApply.Reset();
        UpdatePl4SavedHint();
        Pl4UnitStatus.Text = "已恢复本机默认（" + (target ? "双倍" : "单倍") + " PL4 上限） · 之后不再自动下发";
    }

    private void Pl4UnitSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingPl4Unit || _loadingUi || Pl4UnitSwitch == null)
        {
            return;
        }
        bool target = Pl4UnitSwitch.IsChecked == true;
        if (!MROToolkit.Desktop.Services.WpfBackend.EcPl4Supported())
        {
            _syncingPl4Unit = true;
            try
            {
                if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool actual, out byte raw))
                {
                    Pl4UnitSwitch.IsChecked = actual;
                    Pl4UnitStatus.Text = Pl4StatusText(actual, raw) + " · 本机不可写，仅显示";
                    RefreshPl4Readback("仅预览 · ");
                }
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            return;
        }
        if (!MROToolkit.Desktop.Services.WpfBackend.EcPl4TrySetDouble(target, out string detail))
        {
            _syncingPl4Unit = true;
            try
            {
                if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool actual, out byte raw))
                {
                    Pl4UnitSwitch.IsChecked = actual;
                    Pl4UnitStatus.Text = Pl4StatusText(actual, raw);
                }
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            Pl4UnitStatus.Text = detail;
            return;
        }
        Pl4UnitStatus.Text = detail;
        int newUnit = target ? 2 : 1;
        if (newUnit != _pl4Unit)
        {
            int maxNew = 255 * newUnit;
            if (MROToolkit.Desktop.Services.WpfBackend.TryReadTurboPl4(out byte turboRaw))
            {
                int turboPl4 = turboRaw * newUnit;
                if (turboPl4 > 0)
                {
                    maxNew = Math.Min(turboPl4 + 50, 255 * newUnit);
                }
            }
            double ratio = (double)newUnit / _pl4Unit;
            Pl4Slider.Maximum = maxNew;
            Pl4Slider.Value = Math.Clamp(Pl4Slider.Value * ratio, 5, maxNew);
            _pl4Unit = newUnit;
        }
        WpfBackend.SetPl4UnitDouble(target);
        RefreshPl4Readback(detail + " · ");
        if (!_pl4DefaultRestoring)
        {
            Pl4UnitAutoApply.Record(target);
        }
        MROToolkit.AppConfig.Flush();
        UpdatePl4SavedHint();
    }

    /// <summary>PL4 下限由当前 PL2 和平台要求的功耗差值决定。</summary>
    private int ApplyPl4Floor()
    {
        if (Pl2Slider == null || Pl4Slider == null)
        {
            return 0;
        }
        int pl2 = (int)Math.Round(Pl2Slider.Value);
        int floor = Math.Min((int)Pl4Slider.Maximum, pl2 + WpfBackend.CustomPl4HeadroomWatts);
        // 只抬数值，不动滑块量程：改 Minimum 会把整条滑轨的比例一起改掉，
        // 降低 sPPT 时 fPPT 的填充反而变高，看着像反向联动。
        if ((int)Math.Round(Pl4Slider.Value) < floor)
        {
            Pl4Slider.Value = floor;
        }
        return floor;
    }

    private void SyncPowerWalls(string source)
    {
        if (_loadingUi || _syncingPowerWalls
            || Pl1Slider == null || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int pl1 = (int)Math.Round(Pl1Slider.Value);
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            // PL1 ≤ PL2：sPPT 压到 SPL 以下时把 SPL 一起压低（只夹数值，不改量程）。
            if (pl1 > pl2)
            {
                pl1 = pl2;
                Pl1Slider.Value = pl1;
                if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
            }
            int fppt = (int)Math.Round(Pl4Slider.Value);
            // 用户降低 PL4 时，联动降低 PL2 和 PL1 以满足平台要求的差值。
            int headroom = WpfBackend.CustomPl4HeadroomWatts;
            if (source == "fppt" && fppt < pl2 + headroom)
            {
                int newPl2 = Math.Max((int)Math.Round(Pl2Slider.Minimum), fppt - headroom);
                if (newPl2 < pl2)
                {
                    pl2 = newPl2;
                    Pl2Slider.Value = pl2;
                    if (pl1 > pl2)
                    {
                        pl1 = pl2;
                        Pl1Slider.Value = pl1;
                    }
                }
            }
            int pl4Floor = ApplyPl4Floor();
            if (fppt < pl4Floor)
            {
                fppt = pl4Floor;
            }
            if ((int)Math.Round(Pl4Slider.Value) != fppt) Pl4Slider.Value = fppt;
            if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
            if (Pl2Text != null) Pl2Text.Text = pl2.ToString();
            if (Pl4Text != null) Pl4Text.Text = fppt.ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }
    private void Tcc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TccText != null) TccText.Text = ((int)e.NewValue).ToString(); }
    private void Db_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (DbText != null) DbText.Text = ((int)Math.Round(e.NewValue)).ToString();
        if (!_loadingUi && !_syncingGpuPower && _linkedGpuPower is { } budget)
            SyncLinkedGpuPower(budget.GpuForDb((int)Math.Round(e.NewValue)));
    }

    private void GpuTgp_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GpuTgpText != null) GpuTgpText.Text = ((int)Math.Round(e.NewValue)).ToString();
        if (!_loadingUi && !_syncingGpuPower && _linkedGpuPower != null)
            SyncLinkedGpuPower((int)Math.Round(e.NewValue));
    }

    private int? ReadGpuTgpSetting() => WpfBackend.UsesSmartApcGpuPower && !GpuTgpSlider.IsEnabled
        ? _settings.GpuTgp : (int)Math.Round(GpuTgpSlider.Value);

    private bool PreserveDbSetting => WpfBackend.UsesSmartApcGpuPower && !DbSwitch.IsEnabled;
    private void StapmTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (StapmTimeText != null) StapmTimeText.Text = ((int)e.NewValue).ToString(); }
    private void SmuSlowLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuSlowLimitText != null) SmuSlowLimitText.Text = ((int)e.NewValue).ToString(); }
    private void SmuSlowTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuSlowTimeText != null) SmuSlowTimeText.Text = ((int)e.NewValue).ToString(); }
    private void SmuFastTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuFastTimeText != null) SmuFastTimeText.Text = ((int)e.NewValue).ToString(); }
    private void DbSwitch_Changed(object sender, RoutedEventArgs e) => UpdateDbSliderState();

    private void UpdateDbSliderState()
    {
        if (DbSlider == null || DbSwitch == null) return;
        bool enabled = DbSwitch.IsChecked == true && (!WpfBackend.UsesSmartApcGpuPower || _smartApcGpuPower is { DbMaxWatts: > 0 });
        DbSlider.IsEnabled = enabled;
        DbSlider.IsHitTestVisible = enabled;
        DbSlider.Opacity = enabled ? 1.0 : 0.45;
        if (_linkedGpuPower != null && DbText != null)
        {
            DbText.IsEnabled = enabled;
            DbText.Opacity = enabled ? 1.0 : 0.45;
        }
    }
	private void TccSwitch_Changed(object sender, RoutedEventArgs e) { ApplyTccEnabledState(); MarkDirty(); }

	/// <summary>温度墙开关关掉时滑块跟着置灰（只设 IsEnabled 在自定义样式上不加透明度，看着还是可拖）。</summary>
	private void ApplyTccEnabledState()
	{
		if (TccSlider == null || TccSwitch == null)
		{
			return;
		}

		bool on = TccSwitch.IsChecked == true;
		TccSlider.IsEnabled = on;
		TccSlider.IsHitTestVisible = on;
		TccSlider.Opacity = on ? 1.0 : 0.4;
	}
    private GpuPowerBudget? _linkedGpuPower;
    private bool _syncingGpuPower;

    private void LoadLinkedGpuPower(PerfModeSettings settings)
    {
        bool useLinkedLayout = !_firmwareMode && (WpfBackend.Tongfang30Preview || WpfBackend.UsesLinkedGpuPower);
        _linkedGpuPower = useLinkedLayout ? WpfBackend.GetLinkedGpuPowerBudget() : null;
        int dbIndex = GpuSettingsPanel.Children.IndexOf(DbRow);
        int gpuIndex = GpuSettingsPanel.Children.IndexOf(GpuTgpRow);
        if ((gpuIndex < dbIndex) != useLinkedLayout)
        {
            GpuSettingsPanel.Children.Remove(GpuTgpRow);
            GpuSettingsPanel.Children.Insert(GpuSettingsPanel.Children.IndexOf(DbRow) + (useLinkedLayout ? 0 : 1), GpuTgpRow);
        }

        GpuTgpLabel.Text = useLinkedLayout ? WpfStrings.L("GPU 功耗", "GPU power") : WpfStrings.CustomModeWindow_Text_7;
        GpuTgpSlider.IsSnapToTickEnabled = useLinkedLayout || WpfBackend.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen50;
        DbSlider.IsSnapToTickEnabled = useLinkedLayout;
        GpuTgpSlider.TickFrequency = DbSlider.TickFrequency = 1;
        DbText.IsEnabled = true;
        DbText.Opacity = 1;
        GpuTgpRow.IsEnabled = true;
        DbRow.IsEnabled = true;
        if (!useLinkedLayout) return;

        GpuTgpRow.Visibility = Visibility.Visible;
        DbRow.Visibility = Visibility.Visible;
        bool available = _linkedGpuPower != null;
        GpuTgpRow.IsEnabled = available;
        DbRow.IsEnabled = available;
        if (_linkedGpuPower is { } budget)
        {
            GpuTgpSlider.IsEnabled = true;
            GpuTgpSlider.Opacity = 1;
            DbSwitch.IsEnabled = true;
            DbSwitch.Opacity = 1;
            SetSliderRange(DbSlider, 0, budget.MaxDbWatts);
            SetSliderRange(GpuTgpSlider, budget.BaseWatts, budget.MaxWatts);
            int gpu = settings.GpuTgp ?? budget.GpuForDb(settings.GpuDynamicBoost ?? budget.MaxDbWatts);
            SyncLinkedGpuPower(gpu);
        }
        else
        {
            GpuTgpText.Text = DbText.Text = "—";
        }
    }

    private void SyncLinkedGpuPower(int gpuWatts)
    {
        if (_linkedGpuPower is not { } budget) return;
        _syncingGpuPower = true;
        try
        {
            SetSlider(GpuTgpSlider, GpuTgpText, budget.ClampGpu(gpuWatts));
            SetSlider(DbSlider, DbText, budget.DbForGpu(gpuWatts));
        }
        finally
        {
            _syncingGpuPower = false;
        }
    }

    private PerfModeSettings PreserveUnavailableLinkedPower(PerfModeSettings edited) =>
        WpfBackend.UsesLinkedGpuPower && !_firmwareMode && _linkedGpuPower == null
            ? edited with
            {
                GpuTgp = _settings.GpuTgp,
                GpuDynamicBoost = _settings.GpuDynamicBoost,
                GpuDynamicBoostOn = _settings.GpuDynamicBoostOn
            }
            : edited;

    private void GpuOcSwitch_Changed(object sender, RoutedEventArgs e)
    {
        bool on = GpuOcSwitch?.IsChecked == true;
        if (CoreOffsetSlider != null) CoreOffsetSlider.IsEnabled = on;
        if (MemoryOffsetSlider != null) MemoryOffsetSlider.IsEnabled = on;
        MarkDirty();
    }
    private void GpuPowerLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (GpuPowerLimitText != null) GpuPowerLimitText.Text = ((int)e.NewValue).ToString(); }
    private void FanDelay_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (FanDelayText != null) FanDelayText.Text = ((int)e.NewValue).ToString(); }
    private void FanSensitivitySwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (FanDelaySlider == null || FanSensitivitySwitch == null)
        {
            return;
        }
        bool on = FanSensitivitySwitch.IsChecked == true;
        FanDelaySlider.IsEnabled = on;
        FanDelaySlider.IsHitTestVisible = on;
        FanDelaySlider.Opacity = on ? 1.0 : 0.4;
        if (FanDelayText != null)
        {
            FanDelayText.IsEnabled = on;
            FanDelayText.Opacity = on ? 1.0 : 0.4;
        }
    }
    private void CoreOffset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CoreOffsetText != null) CoreOffsetText.Text = ((int)e.NewValue).ToString();
        UpdateGpuOcWarnings();
    }

    private void MemoryOffset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MemoryOffsetText != null) MemoryOffsetText.Text = ((int)e.NewValue).ToString();
        UpdateGpuOcWarnings();
    }

    private void UpdateGpuOcWarnings()
    {
        if (CoreOffsetText == null || MemoryOffsetText == null)
        {
            return;
        }
        bool gen50 = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram?.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen50;
        int core = (int)Math.Round(CoreOffsetSlider.Value);
        int mem = (int)Math.Round(MemoryOffsetSlider.Value);
        int coreWarn = gen50 ? 300 : 150;
        int memWarn = gen50 ? 2000 : 1000;
        bool coreHigh = core >= coreWarn;
        bool memHigh = mem >= memWarn;
        CoreOffsetText.Foreground = coreHigh ? System.Windows.Media.Brushes.Red : null;
        if (!coreHigh)
        {
            CoreOffsetText.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        }
        MemoryOffsetText.Foreground = memHigh ? System.Windows.Media.Brushes.Red : null;
        if (!memHigh)
        {
            MemoryOffsetText.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        }
        CoreOffsetText.ToolTip = coreHigh ? $"核心偏移 {core} MHz 已超过安全提示线 {coreWarn} MHz，可能损坏硬件" : null;
        MemoryOffsetText.ToolTip = memHigh ? $"显存偏移 {mem} MHz 已超过安全提示线 {memWarn} MHz，可能损坏硬件" : null;
    }

    private async Task ApplyEcExperimentalCustomAsync(string modeId)
    {
        ApplyButton.IsEnabled = false;
        try
        {
            int pl1 = (int)Math.Round(Pl1Slider.Value);
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            int pl4 = (int)Math.Round(Pl4Slider.Value);
            int? tcc = TccSwitch.IsChecked == true ? (int)TccSlider.Value : null;
            MROToolkit.Mode.PerfModeSettings edited = _settings with
            {
                Pl1 = pl1,
                Pl2 = pl2,
                Pl4 = pl4,
                TccOn = TccSwitch.IsChecked == true,
                TccTarget = (int)TccSlider.Value,
                GpuDynamicBoostOn = PreserveDbSetting ? _settings.GpuDynamicBoostOn : DbSwitch.IsChecked == true,
                GpuDynamicBoost = PreserveDbSetting ? _settings.GpuDynamicBoost : (int)DbSlider.Value,
                GpuTgp = ReadGpuTgpSetting(),
                GpuOverclockOn = GpuOcSwitch.IsChecked == true,
                GpuCoreOffset = (int)CoreOffsetSlider.Value,
                GpuMemoryOffset = (int)MemoryOffsetSlider.Value,
                StapmTimeSeconds = StapmTimeRow.Visibility == Visibility.Visible ? (int)StapmTimeSlider.Value : (int?)null,
                SmuSlowLimit = SmuSlowLimitRow.Visibility == Visibility.Visible ? (int)SmuSlowLimitSlider.Value : (int?)null,
                SmuSlowTimeSeconds = SmuSlowTimeRow.Visibility == Visibility.Visible ? (int)SmuSlowTimeSlider.Value : (int?)null,
                SmuFastTimeSeconds = SmuFastTimeRow.Visibility == Visibility.Visible ? (int)SmuFastTimeSlider.Value : (int?)null,
                FanSwitchSpeedOn = FanSensitivitySwitch.IsChecked == true,
                FanSwitchSpeedMs = (int)FanDelaySlider.Value,
                WindowsPowerMode = PowerModeCombo.SelectedItem is ComboBoxItem pm && pm.Tag is string pmText && int.TryParse(pmText, out int pmValue) ? pmValue : (int?)null,
                PowerPlanGuid = PowerPlanCombo.SelectedItem is ComboBoxItem plan && plan.Tag is string planTag && !string.IsNullOrWhiteSpace(planTag) ? planTag : null,
                CpuBoost = CpuBoostCombo.SelectedItem is ComboBoxItem cb && cb.Tag is string cbText && int.TryParse(cbText, out int cbValue) ? cbValue : (int?)null,
                FanBoost = null, // 强冷不再随自定义配置保存（只有快捷开关一个入口）
                // 处理器最大频率：留空 = 不改变（null），0 = 不限制；超出合理范围直接丢弃，避免把 1MHz 这种值写进去。
                ProcessorMaxFreqAc = ParseProcFreq(ProcFreqAcBox),
                ProcessorMaxFreqDc = ParseProcFreq(ProcFreqDcBox)
            };
            edited = PreserveUnavailableLinkedPower(edited);
            if (edited.GpuOverclockOn == true)
            {
                int defaultCoreOffset = WpfBackend.DefaultGpuCoreOffsetMhz;
                int defaultMemoryOffset = WpfBackend.DefaultGpuMemoryOffsetMhz;
                if ((edited.GpuCoreOffset ?? 0) == 0)
                {
                    edited = edited with { GpuCoreOffset = defaultCoreOffset };
                    CoreOffsetSlider.Value = defaultCoreOffset;
                }
                if ((edited.GpuMemoryOffset ?? 0) == 0)
                {
                    edited = edited with { GpuMemoryOffset = defaultMemoryOffset };
                    MemoryOffsetSlider.Value = defaultMemoryOffset;
                }
            }
            if (_current?.Id != null)
            {
                MROToolkit.Mode.ModeSettings.Save(modeId, edited);
            }
            int pl4ForEc = pl4;
            if (MROToolkit.Desktop.Services.WpfBackend.EcPl4TryRead(out bool pl4Double) && pl4Double)
            {
                pl4ForEc = Math.Max(0, pl4 / 2);
            }
            // 先落模式字节，再写自定义门控和 trigger，避免门控被后续模式写入清掉。
            MROToolkit.Desktop.Services.WpfBackend.TrySetCustomModeGate();
            bool cpuOk = MROToolkit.Desktop.Services.NucPerfApplyService.ApplyCpuCustom(
                pl1, pl2, pl4ForEc, tcc, out string detail);
        if (cpuOk)
        {
            MROToolkit.Desktop.Services.PowerWallRestore.Save(pl1, pl2, pl4);
        }
            MROToolkit.Desktop.Services.WpfBackend.GcuTryApplyMode(3, out string customModeDetail);
            detail += " · " + customModeDetail;
            IReadOnlyList<MROToolkit.Mode.PerfApplyStep> systemSteps =
                MROToolkit.Mode.PerfModeApplyPlanner.BuildSystemSettings(edited);
            bool systemOk = true;
            string systemSummary = "Windows 系统设置未配置";
            if (systemSteps.Count > 0)
            {
                MROToolkit.Desktop.Services.WpfBackend.EnsurePerfModeService();
                MROToolkit.Mode.PerfModeService? systemSettingsService = MROToolkit.Mode.PerfModeService.Instance;
                MROToolkit.Mode.PerfApplyOutcome? systemOutcome = systemSettingsService == null
                    ? null
                    : await systemSettingsService.ApplySystemSettingsAsync(modeId, edited, "EC 自定义配置");
                systemOk = systemOutcome != null && !systemOutcome.AnyFailed;
                systemSummary = systemOutcome == null
                    ? "Windows 系统设置服务未就绪"
                    : MROToolkit.Mode.PerfModeText.Summary(systemOutcome);
                Logger.WriteLine("[ec-custom-system] mode=" + modeId + " success=" + systemOk
                    + " · " + (systemOutcome?.Describe() ?? systemSummary));
            }
            // 不显示的项：不下发、也不参与成功/失败判定。
            bool gpuPowerOk = true;
            string gpuPowerDetail = "未显示（未下发）";
            var powerHw = WpfBackend.HwOrProgram;
            bool useLinkedPower = !_firmwareMode && _current?.IsCustom == true && TempGpuCard.IsVisible
                && WpfBackend.UsesLinkedGpuPower;
            int tgp = edited.GpuTgp.GetValueOrDefault();
            bool smartApcPowerVisible = WpfBackend.UsesSmartApcGpuPower
                && _smartApcGpuPower is { DbMaxWatts: > 0 } && DbRow.IsVisible;
            if (!useLinkedPower && powerHw != null && (GpuTgpRow.IsVisible && tgp > 0 || smartApcPowerVisible))
            {
                gpuPowerOk = WpfBackend.EcGpuPowerTryApply(tgp, edited.GpuDynamicBoost ?? 25,
                    edited.GpuDynamicBoostOn == true, out gpuPowerDetail);
            }
            bool gpuOk = true;
            bool ocVisible = CoreOffsetSlider.IsVisible || GpuOcSwitch.IsVisible;
            if (!ocVisible)
            {
                // 超频项没显示 ⇒ 不下发、不检查（原来会因"直写初始化失败"把整体判成部分失败）。
                detail += " · GPU超频=未显示";
            }
            else if (MROToolkit.Desktop.Services.WpfBackend.HwOrProgram is not { } ocHw)
            {
                gpuOk = false;
            }
            else if (!ocHw.EnsureDirectGpuOverclock())
            {
                gpuOk = false;
                detail += " · GPU超频直写初始化失败";
            }
            else
            {
                if (edited.GpuOverclockOn == true)
                {
                    ocHw.TrySetDirectGpuOverclockField("GpuCoreClockOffsetOC", edited.GpuCoreOffset ?? 0);
                    ocHw.TrySetDirectGpuOverclockField("GpuMemoryClockOffsetOC", edited.GpuMemoryOffset ?? 0);
                    gpuOk = ocHw.TrySetDirectGpuOverclockField("OverClockingSwitch", 1);
                }
                else
                {
                    gpuOk = ocHw.TrySetDirectGpuOverclockField("OverClockingSwitch", 0);
                }
            }
            bool fanOk = true;
            string fanDetail = "未启用曲线";
            // 灵敏度是独立项：即使风扇曲线关闭，也要把 FanRamp(1927) 写进去。
            bool ramp = true;
            string rampDetail = "";
            if (FanDelaySlider.IsVisible)
            {
                ramp = MROToolkit.Desktop.Services.NucPerfApplyService.ApplyFanRamp(
                    edited.FanSwitchSpeedOn == true, edited.FanSwitchSpeedMs ?? 300, out rampDetail);
                fanOk = fanOk && ramp;
                fanDetail += " · " + rampDetail;
            }
            if (FanCurveButton.IsVisible && edited.FanCurveOn != false
                && edited.CpuFanDuty is { Length: 16 } cpuFan
                && edited.GpuFanDuty is { Length: 16 } gpuFan)
            {
                bool curveOk = MROToolkit.Desktop.Services.NucPerfApplyService.ApplyFanCurve(
                    cpuFan, gpuFan, out string curveDetail, out string isoDetail);
                fanOk = fanOk && curveOk;
                fanDetail += " · 曲线=" + curveDetail + " · " + isoDetail;
            }
            if (useLinkedPower && _linkedGpuPower != null)
            {
                gpuPowerOk = WpfBackend.TryApplyLinkedGpuPower(tgp, edited.GpuDynamicBoost.GetValueOrDefault(),
                    edited.GpuDynamicBoostOn == true, out gpuPowerDetail);
            }
            _settings = edited;
            _dirty = false;
            ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
            // 显卡这一组单独给一行结论：动态加速 / 超频偏移写得进去，但没有可信回读，统一标"未验证"。
            string gpuBits = "";
            if (useLinkedPower && _linkedGpuPower != null)
            {
                gpuBits += gpuPowerDetail + " · ";
            }
            else if (edited.GpuDynamicBoostOn == true)
            {
                gpuBits += "动态加速 " + (edited.GpuDynamicBoost ?? 0) + " W · ";
            }
            gpuBits += edited.GpuOverclockOn == true
                ? "核心 +" + (edited.GpuCoreOffset ?? 0) + " MHz · 显存 +" + (edited.GpuMemoryOffset ?? 0) + " MHz"
                : "超频关闭";
            string gpuSummary = "显卡 " + gpuBits + " · " + (gpuOk ? "已应用（未验证）" : "未应用");
            StatusText.Text = (cpuOk && systemOk && gpuOk && gpuPowerOk && fanOk ? "已应用：" : "部分未应用：")
                + detail
                + (systemSteps.Count > 0 ? " · " + systemSummary : "")
                + " · " + gpuSummary
                + (gpuPowerOk ? "" : " · 显卡功耗未下发")
                + (fanOk ? "" : " · 风扇曲线未写入");
            // 技术明细只进日志（界面只留结论，避免一堆地址/回读值糊在脸上）。
            Logger.WriteError("[gcu-ec] 自定义应用 cpu=" + cpuOk + " gpu=" + gpuOk + " fan=" + fanOk + " gpuPower=" + gpuPowerOk + " " + detail + " · " + gpuPowerDetail + " · " + fanDetail);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            StatusText.Text = "EC 自定义应用失败：" + ex.GetType().Name + " " + ex.Message;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (WpfBackend.Tongfang30Preview || _current is not { } current)
        {
            return;
        }
        if (current.IsCustom && !ConfirmIntelMsrApplyConflict())
        {
            return;
        }
        // 这些机器的自定义功耗都不走 EC 功耗墙：
        //   · 无界 APU / 星耀 APU —— 当前设备 SMU
        //   · Intel 星耀 —— 当前设备 MSR
        //   · 无界 16 Pro —— 当前设备 MSR
        //   · 宝龙达（含 30 系蛟龙）—— WMI 功能号 23
        bool vendorPowerChannel = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram != null
            && (MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu
                || MROToolkit.Desktop.Services.WpfBackend.MachineIsSmuCustomApu
                || MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda
                || MROToolkit.Desktop.Services.WpfBackend.MachineIsEmdoorEwmi
                || WpfBackend.MachineIsWujie16Pro
                || (MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
                    && !MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily
                    && MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform));
        //  非自定义档只改系统分类时，不能走 EC 自定义参数下发那套（会把 PL 值重新写一遍固件）。
        if (!EditingSharedProfile && !vendorPowerChannel
            && MROToolkit.Desktop.Services.WpfBackend.LocalPowerConfig()
            && !MROToolkit.Desktop.Services.WpfBackend.MachineGcuConnected
            && (_firmwareMode || _current?.IsCustom == true))
        {
            await ApplyEcExperimentalCustomAsync(current.Id);
            return;
        }
        if (MROToolkit.Desktop.Services.WpfBackend.EnsurePerfModeService())
        {
            // 服务没建成时这里补建一次（启动顺序不同，可能还没建）。
        }
        MROToolkit.Mode.PerfModeService? perf = MROToolkit.Mode.PerfModeService.Instance;
        if (perf == null)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_12;
            return;
        }
        ApplyButton.IsEnabled = false;
        try
        {
            // 本次应用以当前编辑内容为准；取消尚未启动的切换防抖，避免它稍后又在应用后切槽。
            _modeActivationDebounceCts?.Cancel();
            _modeSwitchSeq++;
            // 切换配置后的激活还在进行时，UpdateAsync 会因 PendingModeId 非空直接返回 null
            //（界面显示“没有返回下发结果”）。这里先等激活收尾，再执行本次应用。
            if (!EditingSharedProfile && !await perf.WaitForActivationIdleAsync(TimeSpan.FromSeconds(8)))
            {
                StatusText.Text = WpfStrings.L("配置仍在切换，请稍后再试", "Mode switch still in progress; please retry");
                return;
            }
            int? ReadInt(ComboBox combo)
            {
                return combo.SelectedItem is ComboBoxItem item && item.Tag is string text && int.TryParse(text, out int value)
                    ? value : (int?)null;
            }
            MROToolkit.Mode.PerfModeSettings edited = _settings with
            {
                Pl1 = (int)Math.Round(Pl1Slider.Value),
                Pl2 = (int)Math.Round(Pl2Slider.Value),
                Pl4 = (int)Math.Round(Pl4Slider.Value),
                TccOn = TccSwitch.IsChecked == true,
                TccTarget = (int)TccSlider.Value,
                GpuDynamicBoostOn = PreserveDbSetting ? _settings.GpuDynamicBoostOn : DbSwitch.IsChecked == true,
                GpuDynamicBoost = PreserveDbSetting ? _settings.GpuDynamicBoost : (int)DbSlider.Value,
                GpuTgp = ReadGpuTgpSetting(),
                StapmTimeSeconds = StapmTimeRow.Visibility == Visibility.Visible ? (int)StapmTimeSlider.Value : (int?)null,
                SmuSlowLimit = SmuSlowLimitRow.Visibility == Visibility.Visible ? (int)SmuSlowLimitSlider.Value : (int?)null,
                SmuSlowTimeSeconds = SmuSlowTimeRow.Visibility == Visibility.Visible ? (int)SmuSlowTimeSlider.Value : (int?)null,
                SmuFastTimeSeconds = SmuFastTimeRow.Visibility == Visibility.Visible ? (int)SmuFastTimeSlider.Value : (int?)null,
                FanSwitchSpeedOn = FanSensitivitySwitch.IsChecked == true,
                FanSwitchSpeedMs = (int)FanDelaySlider.Value,
                GpuOverclockOn = GpuOcSwitch.IsChecked == true,
                GpuCoreOffset = (int)CoreOffsetSlider.Value,
                GpuMemoryOffset = (int)MemoryOffsetSlider.Value,
                WindowsPowerMode = ReadInt(PowerModeCombo),
                PowerPlanGuid = PowerPlanCombo.SelectedItem is ComboBoxItem plan && plan.Tag is string planTag && !string.IsNullOrWhiteSpace(planTag) ? planTag : null,
                GpuPowerLimitW = GpuPowerLimitRow.Visibility == Visibility.Visible ? (int)GpuPowerLimitSlider.Value : (int?)null,
                CpuBoost = ReadInt(CpuBoostCombo),
                ProcessorMaxFreqAc = ParseProcFreq(ProcFreqAcBox),
                ProcessorMaxFreqDc = ParseProcFreq(ProcFreqDcBox),
                FanBoost = null, // 强冷不再随自定义配置保存（只有快捷开关一个入口）
            };
            edited = PreserveUnavailableLinkedPower(edited);
            if (!_firmwareMode && _current?.IsCustom != true)
            {
                //  （当前设备）：非自定义档下只有「系统」分类可改（走 Windows 侧、不走固件），
                //   其余卡片是置灰的 ⇒ 一律按原设置提交，不把界面里的旧值当成用户改动写回档位。
                edited = _settings with
                {
                    WindowsPowerMode = edited.WindowsPowerMode,
                    PowerPlanGuid = edited.PowerPlanGuid,
                    CpuBoost = edited.CpuBoost,
                    ProcessorMaxFreqAc = edited.ProcessorMaxFreqAc,
                    ProcessorMaxFreqDc = edited.ProcessorMaxFreqDc,
                };
            }
            if (WpfBackend.MachineIsEmdoorEwmi)
            {
                // 无界 LNL 亿道 EWMI：自定义档只保留 Windows 系统参数，不保存/下发硬件功耗与风扇项。
                edited = new MROToolkit.Mode.PerfModeSettings
                {
                    WindowsPowerMode = edited.WindowsPowerMode,
                    PowerPlanGuid = edited.PowerPlanGuid,
                    CpuBoost = edited.CpuBoost,
                    ProcessorMaxFreqAc = edited.ProcessorMaxFreqAc,
                    ProcessorMaxFreqDc = edited.ProcessorMaxFreqDc,
                };
            }
            if (WpfBackend.MachineIsWujie16Pro)
            {
                // 无界 16 Pro：自定义档只保留本机可用的 PL1/PL2/温度墙与 Windows 系统参数。
                edited = edited with
                {
                    Pl4 = null,
                    GpuTgp = null,
                    GpuDynamicBoostOn = null,
                    GpuDynamicBoost = null,
                    GpuPowerLimitW = null,
                    CpuFanDuty = null,
                    GpuFanDuty = null,
                    CpuCurveTemps = null,
                    GpuCurveTemps = null,
                    FanCurveOn = null,
                    FanSwitchSpeedOn = null,
                    FanSwitchSpeedMs = null,
                    GpuOverclockOn = null,
                    GpuCoreOffset = null,
                    GpuMemoryOffset = null
                };
            }
            if (_sharedVisualMode is int sharedMode)
            {
                if (_current is not { } selected) return;
                string? customId = selected.IsCustom ? selected.Id : null;
                if (customId != null)
                {
                    var stored = ModeSettings.Load(customId);
                    edited = !_dirty ? stored : edited with
                    {
                        CpuFanDuty = stored.CpuFanDuty,
                        GpuFanDuty = stored.GpuFanDuty,
                        CpuCurveTemps = stored.CpuCurveTemps,
                        GpuCurveTemps = stored.GpuCurveTemps,
                        FanCurveOn = stored.FanCurveOn,
                        ProcessorMaxFreqAc = ParseProcFreq(ProcFreqAcBox),
                        ProcessorMaxFreqDc = ParseProcFreq(ProcFreqDcBox)
                    };
                }
                var result = await perf.SaveSharedProfileAsync(sharedMode, customId, edited);
                if (!ReferenceEquals(selected, _current)) return;
                _boundSharedProfileId = selected.Id;
                RouteHintText.Text = WpfStrings.L("此档当前绑定的配置", "Configuration assigned to this mode");
                if (customId != null) _settings = ModeSettings.Load(customId);
                _dirty = false;
                _cleanUiSignature = BuildUiSignature();
                ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                StatusText.Text = result switch
                {
                    PerfModeService.SharedProfileSaveResult.Applied =>
                        WpfStrings.L("档位配置已应用", "Mode configuration applied"),
                    PerfModeService.SharedProfileSaveResult.ApplyFailed =>
                        WpfStrings.L("档位配置应用失败", "Could not apply mode configuration"),
                    _ => WpfStrings.L("已保存，下次切到此档时应用", "Saved and will apply on the next switch to this mode")
                };
                return;
            }
            if (_firmwareMode)
            {
                MROToolkit.Mode.ModeSettings.SaveFirmwareProfile(_firmwareVisualMode, _firmwareProfileIndex, edited);
                // 30 系固件配置只写 fwXpY；不能把同一份字段写进内置档 turbo/balanced/silent，
                // 否则内置档会被改成 NeedsFirmwareSlot，后续切档走固件槽重放并失败。
                _settings = edited;
                _dirty = false;
                ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                StatusText.Text = WpfStrings.L("配置已保存：模式 ", "Configuration saved: mode ") + _firmwareVisualMode + WpfStrings.L(" · 配置 ", " · profile ") + (_firmwareProfileIndex + 1) + WpfStrings.L("（切到该模式后生效）", " (applies after switching to this mode)");
                return;
            }
            bool nucDirect = MROToolkit.Desktop.Services.WpfBackend.NucGpuModeSupported(MROToolkit.Desktop.Services.WpfBackend.HwOrProgram);
            if (nucDirect)
            {
                MROToolkit.Mode.ModeSettings.Save(current.Id, edited);
                (bool ok, string detail) = MROToolkit.Desktop.Services.NucPerfApplyService
                    .ApplyCustom(MROToolkit.Desktop.Services.WpfBackend.HwOrProgram, edited);
                _settings = MROToolkit.Mode.ModeSettings.Load(current.Id);
                StatusText.Text = ok
                    ? WpfStrings.L("自定义功耗墙已应用：", "Custom power limits applied: ") + detail
                    : WpfStrings.L("自定义功耗墙应用失败：", "Failed to apply custom power limits: ") + detail;
                if (ok)
                {
                    _dirty = false;
                    ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                }
                return;
            }
            // 星耀 Intel PTL 没有 GCU 固件槽；自定义按当前设备 MSR 直接下发，避免
            // PerfModeService 走 FirmwareSlot 时返回空结果（界面显示“没有返回下发结果”）。
            bool xingyaoIntelMsr = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram != null
                && MROToolkit.Desktop.Services.WpfBackend.IsIntelCpu()
                && !MROToolkit.Desktop.Services.WpfBackend.MachineIsNucUmiFamily
                && MROToolkit.Desktop.Services.WpfBackend.IsXingyaoPlatform;
            if (xingyaoIntelMsr && _current?.IsCustom == true && WpfBackend.Service != null)
            {
                Dictionary<string, string> fields = new();
                if (edited.Pl1.HasValue) fields["PL1"] = edited.Pl1.Value.ToString();
                if (edited.Pl2.HasValue) fields["PL2"] = edited.Pl2.Value.ToString();
                if (edited.TccTarget.HasValue) fields["CpuTccOffset"] = edited.TccTarget.Value.ToString();
                MROToolkit.Mode.ModeSettings.Save(current.Id, edited);
                bool xyOk = fields.Count == 0 || await WpfBackend.Service.SetCustomDetail(fields);
                _settings = MROToolkit.Mode.ModeSettings.Load(current.Id);
                // Intel 星耀：PL1/PL2/温度墙走当前设备 MSR 直写（与 UXTU 那条路同一套寄存器），不经 EC/GCU。
                StatusText.Text = xyOk
                    ? WpfStrings.L("自定义功耗墙已应用（本机 MSR）：", "Custom power limits applied (local MSR): ") + string.Join(" ", fields.Select(kv => kv.Key + "=" + kv.Value))
                    : WpfStrings.L("自定义功耗墙应用失败（本机 MSR）：", "Failed to apply custom power limits (local MSR): ") + string.Join(" ", fields.Select(kv => kv.Key + "=" + kv.Value));
                if (xyOk)
                {
                    _dirty = false;
                    ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                }
                Logger.WriteError("[xingyao-msr] 自定义应用 " + (xyOk ? "成功" : "失败") + "：" + string.Join(",", fields.Select(kv => kv.Key + "=" + kv.Value)));
                return;
            }
            MROToolkit.Mode.PerfApplyOutcome? outcome = await perf.UpdateAsync(current.Id, _ => edited, "wpf-editor");
            if (outcome == null)
            {
                // 上一次激活还没收尾时 UpdateAsync 会直接返回 null（不是失败）；等收尾后重试一次。
                if (await perf.WaitForActivationIdleAsync(TimeSpan.FromSeconds(5)))
                {
                    outcome = await perf.UpdateAsync(current.Id, _ => edited, "wpf-editor");
                }
            }
            if (outcome == null)
            {
                // 仍然拿不到 ⇒ 直接按当前配置激活一次（自定义档应用就是激活本身）。
                outcome = await perf.ActivateAsync(current.Id, "wpf-editor", forceParameters: true);
            }
            if (outcome == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_13;
                return;
            }
            if (!ReferenceEquals(_current, current)) return;
            _settings = MROToolkit.Mode.ModeSettings.Load(current.Id);
            bool amd = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram?.UsesAmdPowerFields == true;
            string summary = MROToolkit.Mode.PerfModeText.Summary(outcome);
            string failure = outcome.AnyFailed
                ? WpfStrings.CustomFailedSuffix + MROToolkit.Mode.PerfModeText.FailedItems(outcome, amd)
                : "";
            string stale = MROToolkit.Mode.PerfModeText.StaleNote(outcome);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_14 + ModeName(current) + " · " + summary + failure + stale;
            if (!outcome.AnyFailed)
            {
                _dirty = false;
                ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
            if (!_dirty)
            {
                _cleanUiSignature = BuildUiSignature();
            }
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
        {
            return;
        }
        if (ShowDialogMessage(WpfStrings.CustomModeWindow_xaml_MessageBoxShowthis, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        if (EditingSharedProfile)
        {
            if (_sharedVisualMode is int sharedMode && PerfModeService.Instance is { } perf)
            {
                string previousName = ModeName(_current);
                bool resetCustom = _current.IsCustom;
                string? customId = resetCustom ? _current.Id : null;
                if (!await perf.ResetSharedProfileAsync(sharedMode, customId))
                {
                    StatusText.Text = WpfStrings.L("恢复默认失败", "Failed to restore defaults");
                    return;
                }
                _boundSharedProfileId = await perf.GetSharedProfileSelectionAsync(sharedMode);
                LoadModes(resetCustom ? customId : _boundSharedProfileId);
                StatusText.Text = resetCustom
                    ? WpfStrings.CustomModeWindow_xaml_Text_15 + previousName
                    : WpfStrings.L("已清除自定义配置，使用内置档配置：",
                        "Custom configuration cleared; using built-in mode configuration: ") + previousName;
                return;
            }
            _settings = PerfModeSettings.Default;
            LoadSettingsToUi(_settings);
            MarkDirty();
            return;
        }
        MROToolkit.Mode.ModeSettings.Reset(_current.Id);
        _settings = MROToolkit.Mode.ModeSettings.Load(_current.Id);
        LoadSettingsToUi(_settings);
        StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_15 + ModeName(_current);
    }

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? seedFrom = null;
            MROToolkit.Mode.PerfModeService? perf = MROToolkit.Mode.PerfModeService.Instance;
            MROToolkit.Mode.PerfModeDefinition? mode = perf?.AddCustom(seedFrom)
                ?? MROToolkit.Mode.ModeSettings.AddCustom(seedFrom);
            if (mode == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_16;
                return;
            }
            bool gcuMachine = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram != null
                && !MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda
                && !MROToolkit.Desktop.Services.WpfBackend.MachineIsSmuCustomApu
                && !MROToolkit.Desktop.Services.WpfBackend.MachineIsEmdoorEwmi
                && !WpfBackend.MachineIsWujie16Pro;
            if (_sharedVisualMode is int visualMode && perf != null)
            {
                ModeSettings.Save(mode.Id, perf.GetSharedBuiltInDefaults(visualMode));
            }
            else if (gcuMachine)
            {
                var power = WpfBackend.NewProfileGpuPower();
                MROToolkit.Mode.ModeSettings.Save(mode.Id, new MROToolkit.Mode.PerfModeSettings
                {
                    Pl1 = 65,
                    Pl2 = 65,
                    Pl4 = 100,
                    TccOn = false,
                    TccTarget = 95,
                    GpuTgp = power.Tgp,
                    GpuDynamicBoostOn = power.DbOn,
                    GpuDynamicBoost = power.Db,
                    FanSwitchSpeedOn = false,
                    FanSwitchSpeedMs = 300,
                    GpuOverclockOn = false,
                    GpuCoreOffset = 0,
                    GpuMemoryOffset = 0,
                    CpuFanDuty = FanCurveDefaultView.CpuDuties.ToArray(),
                    GpuFanDuty = FanCurveDefaultView.GpuDuties.ToArray()
                });
            }
            LoadModes(mode.Id);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_17 + ModeName(mode);
            if (perf != null && !EditingSharedProfile && ConfirmIntelMsrApplyConflict())
            {
                await perf.ActivateAsync(mode.Id, "wpf-editor-new", forceParameters: true);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_18 + ex.Message;
        }
    }

    /// <summary>宽屏内嵌时 this 从未 Show；不能把它直接当 Owner。</summary>
    private Window? DialogOwner()
    {
        if (IsVisible)
        {
            return this;
        }
        if (Application.Current != null)
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this) && window.IsVisible)
                {
                    return window;
                }
            }
        }
        return null;
    }

    private bool ConfirmIntelMsrApplyConflict()
    {
        if (!CpuTuningService.UsesIntelMsrCustomPower())
        {
            return true;
        }
        if (!CpuTuningService.HasIntelMsrConflict(out string detail))
        {
            return true;
        }
        Logger.WriteError("[msr-conflict] 检测到 CPU 调节软件冲突：" + detail);
        bool proceed = MsrConflictDialog.ConfirmContinue(DialogOwner());
        Logger.WriteError("[msr-conflict] 用户选择：" + (proceed ? "确定继续" : "取消"));
        return proceed;
    }

    private MessageBoxResult ShowDialogMessage(string text, MessageBoxButton buttons, MessageBoxImage image)
    {
        Window? owner = DialogOwner();
        return owner == null
            ? MessageBox.Show(text, "MROToolkit", buttons, image)
            : MessageBox.Show(owner, text, "MROToolkit", buttons, image);
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
        {
            return;
        }
        TextPromptWindow prompt = new(WpfStrings.CustomRenameTitle, WpfStrings.CustomRenamePrompt, ModeName(_current));
        Window? promptOwner = DialogOwner();
        if (promptOwner != null)
        {
            prompt.Owner = promptOwner;
        }
        if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.Value))
        {
            MROToolkit.Mode.ModeSettings.SaveName(_current.Id, prompt.Value.Trim());
            LoadModes(_current.Id);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_19;
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || !_current.IsCustom)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_20;
            return;
        }
        if (ShowDialogMessage(WpfStrings.CustomModeWindow_xaml_MessageBoxShowthis_2 + ModeName(_current) + WpfStrings.CustomDeleteConfirmSuffix, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        string deletedId = _current.Id;
        System.Collections.Generic.List<MROToolkit.Mode.PerfModeDefinition> customs =
            MROToolkit.Mode.ModeSettings.Modes.Where(m => m.IsCustom).ToList();
        int deletedIndex = customs.FindIndex(m => string.Equals(m.Id, deletedId, StringComparison.Ordinal));
        string? previousId = deletedIndex > 0
            ? customs[deletedIndex - 1].Id
            : deletedIndex >= 0 && deletedIndex + 1 < customs.Count ? customs[deletedIndex + 1].Id : null;
        if (_sharedVisualMode is int sharedMode && PerfModeService.Instance is { } perf)
        {
            if (await perf.RemoveSharedProfileAsync(deletedId))
            {
                _boundSharedProfileId = await perf.GetSharedProfileSelectionAsync(sharedMode);
                LoadModes(_boundSharedProfileId);
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_21;
            }
            else
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_22;
            }
            return;
        }
        if (MROToolkit.Mode.ModeSettings.RemoveCustom(deletedId))
        {
            bool stillExists = previousId != null
                && MROToolkit.Mode.ModeSettings.Modes.Any(m => string.Equals(m.Id, previousId, StringComparison.Ordinal));
            if (stillExists)
            {
                LoadModes(previousId);
            }
            else
            {
                MROToolkit.Mode.PerfModeDefinition? next = MROToolkit.Mode.ModeSettings.Modes
                    .FirstOrDefault(m => m.IsCustom);
                LoadModes(next?.Id);
            }
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_21;
        }
        else
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_22;
        }
    }

    private void FanCurve_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var hw = MROToolkit.Desktop.Services.WpfBackend.HwOrProgram;
            if (hw == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_23;
                return;
            }
            string targetId = _firmwareMode
                ? "fw" + _firmwareVisualMode + "p" + _firmwareProfileIndex
                : (_current?.Id ?? "balanced");
            bool profileOnly = EditingSharedProfile;
            if (_fanCurveWindow is { } openWindow)
            {
                if (string.Equals(_fanCurveWindowModeId, targetId, StringComparison.Ordinal)
                    && _fanCurveWindowProfileOnly == profileOnly)
                {
                    if (openWindow.WindowState == WindowState.Minimized)
                    {
                        openWindow.WindowState = WindowState.Normal;
                    }
                    if (!openWindow.IsVisible)
                    {
                        openWindow.Show();
                    }
                    openWindow.Activate();
                    return;
                }
                openWindow.Close();
                if (ReferenceEquals(_fanCurveWindow, openWindow))
                {
                    openWindow.Activate();
                    return;
                }
            }
            FanCurveWindow fanWindow = new(targetId, profileOnly: profileOnly);
            Window? fanOwner = ResolveDialogOwner();
            if (fanOwner != null)
            {
                fanWindow.Owner = fanOwner;
            }
            _fanCurveWindow = fanWindow;
            _fanCurveWindowModeId = targetId;
            _fanCurveWindowProfileOnly = profileOnly;
            fanWindow.Closed += (_, _) =>
            {
                if (ReferenceEquals(_fanCurveWindow, fanWindow))
                {
                    _fanCurveWindow = null;
                    _fanCurveWindowModeId = null;
                }
            };
            fanWindow.Show();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_24 + ex.Message;
        }
    }

    private Window? ResolveDialogOwner()
    {
        if (IsVisible && PresentationSource.FromVisual(this) != null)
        {
            return this;
        }
        Window? main = Application.Current?.MainWindow;
        return main != null && main.IsVisible && !ReferenceEquals(main, this) ? main : null;
    }

    private void CpuTuning_Click(object sender, RoutedEventArgs e)
    {
        if (WpfBackend.Tongfang30Preview) return;
        try
        {
            Window? tuningOwner = ResolveDialogOwner();
            string? conflict = CpuTuningService.ManualTuningBlockReason();
            if (!CpuTuningService.SkipConflictNotice && !CpuTuningWindow.ConfirmTuningEntry(tuningOwner, conflict))
                return;
            conflict = CpuTuningService.ManualTuningBlockReason();
            if (conflict != null)
            {
                StatusText.Text = conflict;
                return;
            }
            CpuTuningWindow tuningWindow = new();
            if (tuningOwner != null)
            {
                tuningWindow.Owner = tuningOwner;
            }
            tuningWindow.Show();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_25 + ex.Message;
        }
    }
}

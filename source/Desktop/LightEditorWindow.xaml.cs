using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MROToolkit;
using MROToolkit.Desktop.Services;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class LightEditorWindow : Window
{
    private async void TopLapRgb_Click(object sender, RoutedEventArgs e)
    {
        TopLapRgbButton.IsEnabled = false;
        try
        {
            if (await TopLapRgbHostService.OpenFromKeyboardEditorAsync(this))
            {
                _powerOwner?.RefreshKeyboardLightingSourceUi();
                Close();
            }
        }
        finally
        {
            TopLapRgbButton.IsEnabled = true;
        }
    }

    private readonly string _topic;
    private OriginalStyleWindow? _powerOwner;
    private bool _powerEditPending;
    private bool _closed;
    private readonly (string Effect, string Name)[] _effects;
    private LightChannelSettings _settings;
    private int _light;
    /// <summary>键盘通道是否按连续亮度（0..100）编辑（HID 单键键盘）。</summary>
    private bool _hidContinuousLight;
    private int _speed;

    /// <summary>当前通道的速度档位上限：单区 EC 轮播 8 档，其它键盘通道 5 档，灯带 4 档。</summary>
    private int _speedMax = 5;
    private int _manualInterval = 5;
    private int _breathingIndex = 1;
    private int[] _manualIndexes = (int[])LightChannelSettings.DefaultManualIndexes.Clone();
    private int _colorArgb;
    private int _monochromeIndex = 4;
    private bool _usePresetColor;
    private InlineColorPicker? _colorPicker;
    private int[] _mixColors = (int[])LightChannelSettings.DefaultMixColors.Clone();
    private bool _gradeBrightness;
    private readonly bool _keyboard;
    private bool _gradeColors;
    private bool _wujieWhite;
    private bool _wmiWhite;
    private bool _logoGrade;
    /// <summary> （ · 宽屏白色背光入口）：白色背光键盘只有 电源 + 2 档亮度，没有灯效/颜色/速度。</summary>
    private readonly bool _whiteBacklightOnly;
    private readonly bool _nucSingleZone;
    /// <summary>EC 模式（GCU 离线）下的键盘编辑器：不走 GCU 服务，直接写 EC。</summary>
    private readonly bool _ecExperimentKeyboard;
    private readonly Func<string, string, int, int, int, bool, Task<bool>>? _applyIntent;

    /// <summary>NUC/UMI 原厂灯带没有速度寄存器，编辑器隐藏速度行；其它机型不受影响。</summary>
    private readonly bool _hideSpeedForNucLightbar;
    private int _lightMax = 4;
    private readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    /// <summary>速度滑块专用防抖：松手后再等 550ms 才下发（拖动中 不重启轮播）。</summary>
    private readonly DispatcherTimer _speedApplyTimer = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private bool _speedDragging;
    private bool _suppressAutoApply;
    private bool _applying;
    private readonly Grid _directionRow = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ComboBox _directionCombo = new();
    private bool _inline;
    private bool _pendingAutoApply;
    private bool _topLapRgbLocked;

    internal event Action<bool>? TopLapRgbLockChanged;
    internal bool IsTopLapRgbLocked => _topLapRgbLocked;

    public LightEditorWindow(string topic, string title, (string Effect, string Name)[] effects, bool whiteBacklightOnly = false,
        Func<string, string, int, int, int, bool, Task<bool>>? applyIntent = null)
    {
        InitializeComponent();
        MROToolkit.Desktop.Services.EcTakeoverInteraction.Attach(this);
        _colorPicker = new InlineColorPicker();
        _colorPicker.ColorChanged += OnColorPickerChanged;
        ColorPickerHost.Children.Add(_colorPicker);
        bool keyboard = string.Equals(topic, LightingTopics.Keyboard, StringComparison.Ordinal);
        TopLapRgbButton.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        bool welcomeSupported = !keyboard || (!whiteBacklightOnly && WpfBackend.SupportsFirmwareWelcome);
        WelcomeAutoCheck.IsChecked = MROToolkit.AppConfig.Is("welcome_auto");
        WelcomeAutoCheck.IsEnabled = welcomeSupported;
        WelcomeButton.IsEnabled = welcomeSupported;
        if (keyboard)
        {
            WelcomeButton.Content = "固件灯效存档";
            WelcomeButton.Visibility = welcomeSupported ? Visibility.Visible : Visibility.Collapsed;
        }
        ManualResetButton.Content = WpfStrings.L("恢复默认六色", "Restore default six colors");
        _topic = topic;
        _effects = effects;
        _applyIntent = applyIntent;
        _whiteBacklightOnly = whiteBacklightOnly && string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal);
        _keyboard = string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal);
        _ecExperimentKeyboard = _keyboard && MROToolkit.Desktop.Services.WpfBackend.EcKbdActive;
        _nucSingleZone = _keyboard && WpfBackend.KeyboardKindOverride is "auto" or "single"
            && ((WpfBackend.MachineIsNucOnly
                    && MROToolkit.Desktop.Services.WpfBackend.rgb?.IsConnected != true
                    && MROToolkit.Desktop.Services.WpfBackend.NucKbdIsSingleZone())
                // EC 模式的同方单区键盘与 NUC 单区同一套 EC 写法。
                || MROToolkit.Desktop.Services.WpfBackend.EcKbdIsSingleZone);
        _hideSpeedForNucLightbar = string.Equals(topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
            && WpfBackend.MachineUsesUmiLightbar;
        Title = title;
        TitleText.Text = title;
        bool gen40 = WpfBackend.HasHardware
            && !MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda
            && (MROToolkit.Desktop.Services.WpfBackend.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen30
                || MROToolkit.Desktop.Services.WpfBackend.DgpuGeneration == MROToolkit.Gpu.DgpuGenerationKind.Gen40);
        _logoGrade = gen40 && string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal);
        bool lightbarGrade = gen40 && string.Equals(topic, "HidLightbar/Ctrl", StringComparison.Ordinal);
        _gradeColors = _logoGrade || lightbarGrade;
        //  （当前设备）：HID 单键键盘亮度是连续的 0..100 ⇒ 键盘通道按百分比编辑；
        //   EC / 白色背光 / 宝龙达仍按档位（_gradeBrightness 语义不变）。
        _hidContinuousLight = _keyboard && MROToolkit.Desktop.Services.WpfBackend.IsHidKeyboardNow();
        _gradeBrightness = (_keyboard && !_hidContinuousLight) || _logoGrade;
        LightSlider.Minimum = 0;
        LightSlider.Maximum = _gradeBrightness ? 4 : 100;
        SpeedSlider.Minimum = _keyboard ? 1 : 0;
        // 单区（EC 软件轮播）八档：1 最慢、8 最快；其它键盘通道仍是五档。
        _speedMax = _keyboard ? (_nucSingleZone ? MROToolkit.Desktop.Services.WpfBackend.NucKbdSpeedLevels : 5) : 4;
        SpeedSlider.Maximum = _speedMax;
        if (_keyboard)
        {
            bool bd = MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda == true;
            if (bd)
            {
                try
                {
                    WpfBackend.EnsureKeyboardLightingCalibration();
                }
                catch
                {
                }
            }
            // 无界目前只有白色背光键盘；GCU 的 Keyboard/Status 有时晚到/不报，
            // 不能因为 KeyboardStatusSeen=false 就把它当普通 RGB 键盘（滑块会落到 0..4）。
            _wujieWhite = MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu == true && _keyboard;
            _wmiWhite = MROToolkit.Desktop.Services.WpfBackend.KeyboardWmiWhite && _keyboard;
            var (statusSeen, solution) = WpfBackend.ReadKeyboardLightingStatus();
            Logger.WriteLine("[light-editor] wujieWhite=" + _wujieWhite
                + " statusSeen=" + statusSeen
                + " solution=" + solution
                + " keyboard=" + _keyboard);
            //  白色背光实际只有 2 档（暗/亮），不是 4 档；
            // 旧注释/旧范围写成 0..4 会让 UI 出现第 3/4 档但下发无效。
            if (_whiteBacklightOnly)
            {
                _lightMax = 2;
                LightSlider.Minimum = 1;
                LightSlider.Maximum = 2;
            }
            else if (_wmiWhite)
            {
                // 白光键盘（厂商信箱）：档数由声明给，ramp 从 1 起，关灯由电源开关表达。
                _lightMax = Math.Max(1, MROToolkit.Desktop.Services.WpfBackend.KeyboardBrightnessMax());
                LightSlider.Minimum = 1;
                LightSlider.Maximum = _lightMax;
            }
            else
            {
                _lightMax = _wujieWhite ? 2 : (bd ? Math.Max(1, MROToolkit.Desktop.Services.WpfBackend.KeyboardBrightnessMax()) : 4);
                if (_hidContinuousLight)
                {
                    // HID 单键键盘：滑块与内部值都按 0..100 连续走。
                    _lightMax = 100;
                }
                LightSlider.Minimum = !_hidContinuousLight && (_nucSingleZone || WpfBackend.IsSingleZoneRgbKeyboard()) ? 1 : 0;
                LightSlider.Maximum = _lightMax;
            }
        }
        // 按档位的通道（亮度 0~4 / 1~2、速度 0~8）滑块必须按整档走，不能停在两档之间；
        // 连续百分比通道（HID 单键 0~100）保持自由拖动。
        bool lightSnapsToTick = LightSlider.Maximum <= 20;
        LightSlider.IsSnapToTickEnabled = lightSnapsToTick;
        LightSlider.TickFrequency = 1;
        LightSlider.SmallChange = 1;
        LightSlider.LargeChange = 1;
        SpeedSlider.IsSnapToTickEnabled = true;
        SpeedSlider.TickFrequency = 1;
        SpeedSlider.SmallChange = 1;
        SpeedSlider.LargeChange = 1;
        _settings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, effects.Length > 0 ? effects[0].Effect : "Single");
        _directionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        _directionRow.ColumnDefinitions.Add(new ColumnDefinition());
        _directionRow.Children.Add(new TextBlock { Text = WpfStrings.LightingDirection, VerticalAlignment = VerticalAlignment.Center });
        _directionCombo.Style = (Style)FindResource("RoundCombo");
        _directionCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.LightingLeftRight, Tag = "LeftRight" });
        _directionCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.LightingRightLeft, Tag = "RightLeft" });
        _directionCombo.SelectedIndex = _settings.Direction == "RightLeft" ? 1 : 0;
        _directionCombo.SelectionChanged += (_, _) => ScheduleAutoApply();
        Grid.SetColumn(_directionCombo, 1);
        _directionRow.Children.Add(_directionCombo);
        Grid.SetRow(_directionRow, EditorRows.RowDefinitions.Count);
        EditorRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        EditorRows.Children.Add(_directionRow);
        _light = _hidContinuousLight
            ? Math.Clamp(_settings.RestoreBrightnessPercent, 0, 100)
            : Math.Clamp(_settings.Light, (int)LightSlider.Minimum, (int)LightSlider.Maximum);
        if (_nucSingleZone && MROToolkit.Desktop.Services.WpfBackend.NucKbdTryReadBrightness(out int nucBrightness))
        {
            _light = nucBrightness;
        }
        if (_keyboard && !_hidContinuousLight && !_wujieWhite && !_wmiWhite && !_whiteBacklightOnly && !_ecExperimentKeyboard
            && WpfBackend.TryGetKeyboardDisplayState(out int actual, out _))
        {
            // 编辑器以硬件当前亮度为准；否则 Fn 调过亮度后，编辑窗口仍显示旧的保存值。
            if (actual >= 0 && actual <= _lightMax)
            {
                _light = actual;
            }
        }
        if (_keyboard && _wujieWhite)
        {
            _light = Math.Clamp(MROToolkit.AppConfig.Get("wujie_kbd_level", 2), 1, 2);
            if (MROToolkit.Desktop.Services.WpfBackend.EcKeyboardTryGet(out bool ecOn, out int ecLevel) && ecOn && ecLevel >= 1 && ecLevel <= 2)
            {
                _light = ecLevel;
            }
        }
        if (_keyboard && _wmiWhite)
        {
            // 该通道不回报亮度（读功能号恒 0），档位以本地记忆为准。
            _light = Math.Clamp(MROToolkit.AppConfig.Get("wmi_kbd_level", _lightMax), 1, _lightMax);
        }
        _speed = Math.Clamp(_settings.Speed, _keyboard ? 1 : 0, _keyboard ? 5 : 4);
        _monochromeIndex = Math.Clamp(_settings.MonochromeIndex, 1, 29);
        _usePresetColor = _settings.UsePresetColor;
        _colorArgb = _settings.EffectiveColorArgb();
        if (_settings.ManualIndexes is { Length: >= 6 } manual)
        {
            _manualIndexes = (int[])manual.Clone();
        }
        _manualInterval = Math.Clamp(_settings.Speed, 2, 10);
        _breathingIndex = Math.Clamp(_settings.BreathingIndex, 1, 4);
        LightChannelSettings mixSettings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(topic, "ColorMarquee");
        if (mixSettings.MixColors is { Length: 7 } mix)
        {
            _mixColors = (int[])mix.Clone();
        }
        PowerCheck.IsChecked = _settings.PowerOn;
        if (_ecExperimentKeyboard && MROToolkit.Desktop.Services.WpfBackend.EcKbdTryReadPower(out bool ecPowerOn))
        {
            // EC 模式没有 GCU 状态包，电源/白光亮度以 EC 回读为准。
            PowerCheck.IsChecked = ecPowerOn;
            // 必须连电源位一起判：关灯时固件把档位位留着记忆（如 0x23 = 关 + 记着"暗"），
            // 只看档位会让编辑窗口在灯已熄灭时仍显示亮度档。
            if (_whiteBacklightOnly && MROToolkit.Desktop.Services.WpfBackend.EcKeyboardTryGet(out bool whiteOn, out int whiteLevel)
                && whiteOn && whiteLevel >= 1 && whiteLevel <= 2)
            {
                _light = whiteLevel;
            }
        }
        if (_keyboard && WpfBackend.TryReadIp3BacklightEditorState(out bool ip3PowerOn, out int ip3LastLitLevel))
        {
            PowerCheck.IsChecked = ip3PowerOn;
            _light = ip3LastLitLevel;
        }
        if (_keyboard && _wujieWhite)
        {
            // 无界白键盘的实际电源状态以 EC 为准；GCU 的 power=False 可能只是状态没回读。
            // 如果 EC 已经是亮的，编辑器不能停在“电源关、滑块不可拖”。
            try
            {
                if (MROToolkit.Desktop.Services.WpfBackend.EcKeyboardTryGet(out bool ecOn, out int ecLevel)
                    && (ecOn || ecLevel > 0))
                {
                    PowerCheck.IsChecked = true;
                }
            }
            catch
            {
            }
        }
        // 后端说这台机型没有可用的亮度档（只能开/关）时不显示亮度行，避免给一个不起作用的滑块。
        if (_keyboard && MROToolkit.Desktop.Services.WpfBackend.EcKbdBrightnessHidden)
        {
            BrightnessRow.Visibility = Visibility.Collapsed;
        }
        if (_keyboard)
        {
            if (_whiteBacklightOnly)
            {
                // 白光键盘没有分区/彩虹，不能再挂单分区那套说明和模式标题（会误导）。
                HintText.Text = "键盘类型：白光";
                StatusText.Text = "";
            }
            else if (!_wmiWhite && (_nucSingleZone || WpfBackend.IsSingleZoneRgbKeyboard()))
            {
                HintText.Visibility = Visibility.Collapsed;
                StatusText.Text = "";
            }
            else
            {
                HintText.Text = WpfStrings.LightEditorWindow_xaml_Text;
                StatusText.Text = WpfStrings.LightEditorWindow_xaml_Text_2;
            }
        }
        _light = Math.Max((int)LightSlider.Minimum, _light);
        _suppressAutoApply = true;
        NetSliderValues();
        LoadEffects();
        RefreshColorUi();
        BuildKeyboardExtra();
        if (_whiteBacklightOnly)
        {
            //  （宽屏白色背光入口）：白色背光键盘按能力只保留「电源 + 2 档亮度」，
            //     不显示不支持的 RGB 效果/颜色/速度/七色等控件
            HintText.Text = WpfStrings.LightWhiteKeyboardHint;
            EffectRow.Visibility = Visibility.Collapsed;
            ColorRow.Visibility = Visibility.Collapsed;
            MixRow.Visibility = Visibility.Collapsed;
            SpeedRow.Visibility = Visibility.Collapsed;
            KeyboardExtraRow.Visibility = Visibility.Collapsed;
        }
        if (_wmiWhite)
        {
            // 白光键盘（厂商信箱亮度档）：只留电源 + 亮度档，其余控件一律不显示。
            HintText.Text = WpfStrings.LightWhiteKeyboardHint;
            EffectRow.Visibility = Visibility.Collapsed;
            ColorRow.Visibility = Visibility.Collapsed;
            MixRow.Visibility = Visibility.Collapsed;
            SpeedRow.Visibility = Visibility.Collapsed;
            KeyboardExtraRow.Visibility = Visibility.Collapsed;
        }
        if (_hideSpeedForNucLightbar)
        {
            // NUC/UMI 原厂只有单色/彩色，没有速度通道。
            SpeedRow.Visibility = Visibility.Collapsed;
        }
        _suppressAutoApply = false;
        PowerCheck.Checked += (_, _) =>
        {
            // 只在“关 → 开”的这一刻兜底：亮度为 0 时给 1 档。
            // 不能放在 ApplyCore 里反复执行，否则用户主动拉到 0 会被一直改回 1。
            if (!_suppressAutoApply && _keyboard && _light <= 0 && LightSlider.Minimum <= 0)
            {
                // HID 连续亮度下 1% 太暗 ⇒ 给 25%（与旧版「1 档」观感一致）。
                _light = _hidContinuousLight ? 25 : 1;
                LightSlider.Value = _light;
                LightText.Text = FormatLightText();
            }
            OnEditorPowerChanged();
        };
        PowerCheck.Unchecked += (_, _) => OnEditorPowerChanged();
        PowerCheck.Click += (_, _) => ApplyPowerChange();
        UpdateEditorPowerUi();
        _applyTimer.Tick += async (_, _) =>
        {
            _applyTimer.Stop();
            await ApplyCoreAsync(fromAuto: true);
        };
        _speedApplyTimer.Tick += async (_, _) =>
        {
            _speedApplyTimer.Stop();
            await ApplyCoreAsync(fromAuto: true);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _applyTimer.Stop();
            _speedApplyTimer.Stop();
            TopLapRgbHostService.StateChanged -= OnTopLapRgbHostStateChanged;
        };
        if (string.Equals(_topic, LightingTopics.Logo, StringComparison.Ordinal))
        {
            TopLapRgbHostService.StateChanged += OnTopLapRgbHostStateChanged;
            RefreshTopLapRgbLock();
        }
        // 拖动中只改数字，松手才下发：轮播每次重启都从第一个颜色开始，拖动时不能反复重启。
        SpeedSlider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
            new System.Windows.Controls.Primitives.DragStartedEventHandler((_, _) =>
            {
                _speedDragging = true;
                _speedApplyTimer.Stop();
            }));
        SpeedSlider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) =>
            {
                _speedDragging = false;
                ScheduleSpeedApply();
            }));
    }

    /// <summary>宽屏卡内联：隐藏标题/提示/电源行，保留效果和完整二级菜单；控件变化直接自动应用。</summary>
    internal void PrepareWideInline()
    {
        _inline = true;
        if (Content is Grid rootElement && rootElement.RowDefinitions.Count > 1)
        {
            rootElement.RowDefinitions[1].Height = GridLength.Auto;
            rootElement.VerticalAlignment = VerticalAlignment.Top;
        }
        TitleText.Visibility = Visibility.Collapsed;
        TopLapRgbButton.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        PowerRow.Visibility = Visibility.Collapsed;
        EditorFooter.Visibility = Visibility.Collapsed;
        EditorRows.ColumnDefinitions.Clear();
        EditorRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        EditorRows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        EditorRows.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        EditorRows.VerticalAlignment = VerticalAlignment.Top;
        PlaceInlineRow(EffectRow, 0, 0);
        PlaceInlineRow(SpeedRow, 0, 1);
        PlaceInlineRow(BrightnessRow, 0, 2);
        PlaceInlineRow(_directionRow, 0, 3);
        Border divider = new()
        {
            Width = 1,
            Background = (System.Windows.Media.Brush)FindResource("CardBorderBrush"),
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(10, 0, 10, 8)
        };
        Grid.SetColumn(divider, 1);
        Grid.SetRow(divider, 0);
        Grid.SetRowSpan(divider, 3);
        EditorRows.Children.Add(divider);
        StackPanel colors = new() { Margin = new Thickness(6, 0, 6, 8) };
        Grid.SetColumn(colors, 2);
        Grid.SetRowSpan(colors, 3);
        foreach (FrameworkElement row in new FrameworkElement[] { ColorRow, MixRow, KeyboardExtraRow })
        {
            EditorRows.Children.Remove(row);
            colors.Children.Add(row);
        }
        EditorRows.Children.Add(colors);
        KeyboardExtraRow.Children.Remove(PerKeyPanel);
        PerKeyPanel.Visibility = Visibility.Collapsed;
        PlaceInlineRow(PerKeyPanel, 0, 4);
        EditorRows.Children.Add(PerKeyPanel);
        ColorLabel.Visibility = Visibility.Collapsed;
        if (_keyboard && !_whiteBacklightOnly && !_wmiWhite)
        {
            RefreshKeyboardUi();
        }
        if (Content is FrameworkElement root)
        {
            root.Margin = new Thickness(0);
        }
    }

    private static void PlaceInlineRow(FrameworkElement element, int column, int row)
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        element.Margin = new Thickness(6, 0, 6, 8);
    }

    internal bool PowerOn => PowerCheck.IsChecked == true;

    internal void BindPowerIndicator(System.Windows.Controls.Primitives.ToggleButton target)
    {
        target.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(PowerCheck.IsChecked))
            {
                Source = PowerCheck,
                Mode = System.Windows.Data.BindingMode.OneWay
            });
    }

    internal void SetPower(bool on)
    {
        if (_topLapRgbLocked)
        {
            return;
        }
        if (PowerOn != on)
        {
            PowerCheck.IsChecked = on;
            ApplyPowerChange();
        }
    }

    private void OnTopLapRgbHostStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnTopLapRgbHostStateChanged));
            return;
        }
        RefreshTopLapRgbLock();
    }

    private void RefreshTopLapRgbLock()
    {
        bool locked = string.Equals(_topic, LightingTopics.Logo, StringComparison.Ordinal)
            && TopLapRgbHostService.OwnsLogoLight;
        if (_topLapRgbLocked == locked) return;
        _topLapRgbLocked = locked;
        EditorRows.IsEnabled = !locked;
        PowerRow.IsEnabled = !locked;
        EditorFooter.IsEnabled = !locked;
        ToolTip = locked ? WpfStrings.TopLapRgbAuxLockedHint : null;
        string? tip = locked ? WpfStrings.TopLapRgbAuxLockedHint : null;
        EditorRows.ToolTip = tip;
        PowerRow.ToolTip = tip;
        EditorFooter.ToolTip = tip;
        ToolTipService.SetShowOnDisabled(EditorRows, locked);
        ToolTipService.SetShowOnDisabled(PowerRow, locked);
        ToolTipService.SetShowOnDisabled(EditorFooter, locked);
        if (locked)
        {
            _applyTimer.Stop();
            _speedApplyTimer.Stop();
            _pendingAutoApply = false;
        }
        else
        {
            UpdateEditorPowerUi();
        }
        TopLapRgbLockChanged?.Invoke(locked);
    }

    private void ApplyPowerChange()
    {
        if (_topLapRgbLocked) return;
        _applyTimer.Stop();
        _speedApplyTimer.Stop();
        _ = ApplyCoreAsync(fromAuto: true);
    }

    internal void ObservePowerFrom(OriginalStyleWindow? owner)
    {
        _powerOwner = owner;
        owner?.ObserveLightPower(_topic, this, ShowPowerFromOwner);
    }

    private void ShowPowerFromOwner(bool on)
    {
        if (_applying || _powerEditPending || PowerOn == on)
        {
            return;
        }
        bool suppressed = _suppressAutoApply;
        _suppressAutoApply = true;
        try
        {
            PowerCheck.IsChecked = on;
        }
        finally
        {
            _suppressAutoApply = suppressed;
        }
    }

    private void OnEditorPowerChanged()
    {
        UpdateEditorPowerUi();
        if (!_suppressAutoApply)
        {
            _powerEditPending = true;
            ScheduleAutoApply();
        }
    }

    private void ScheduleAutoApply()
    {
        if (_closed || _topLapRgbLocked || _suppressAutoApply || (!IsLoaded && !_inline))
        {
            return;
        }
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    /// <summary>速度滑块专用防抖：拖动中不下发，松手后 550ms 再下发一次。</summary>
    private void ScheduleSpeedApply()
    {
        if (_closed || _topLapRgbLocked || _suppressAutoApply || (!IsLoaded && !_inline))
        {
            return;
        }
        _speedApplyTimer.Stop();
        _speedApplyTimer.Start();
    }

    private void UpdateEditorPowerUi()
    {
        bool on = PowerCheck.IsChecked == true;
        // 白键盘只有开关 + 2 档亮度：即使电源开关暂时是关，也允许拖亮度，
        // 拖动时自动开灯（与 23.5.1 的可用性一致）。
        bool brightnessEnabled = on || (_keyboard && (_wujieWhite || _wmiWhite || _whiteBacklightOnly));
        LightSlider.IsEnabled = brightnessEnabled;
        SpeedSlider.IsEnabled = on;
        _directionRow.IsEnabled = on;
        EffectRow.IsEnabled = on;
        ColorRow.IsEnabled = on;
        MixRow.IsEnabled = on;
        KeyboardExtraRow.IsEnabled = on;
        PerKeyPanel.IsEnabled = on;
        double dim = on ? 1.0 : 0.45;
        EffectRow.Opacity = dim;
        BrightnessRow.Opacity = brightnessEnabled ? 1.0 : 0.45;
        SpeedRow.Opacity = dim;
        _directionRow.Opacity = dim;
        ColorRow.Opacity = dim;
        MixRow.Opacity = dim;
        KeyboardExtraRow.Opacity = dim;
        PerKeyPanel.Opacity = dim;
    }

    private void ManualReset_Click(object sender, RoutedEventArgs e)
    {
        _manualIndexes = (int[])LightChannelSettings.DefaultManualIndexes.Clone();
        try
        {
            LightChannelSettings settings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(_topic, SelectedEffect)
                with { ManualIndexes = (int[])_manualIndexes.Clone() };
            MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(_topic, settings);
        }
        catch
        {
        }
        RefreshKeyboardUi();
        ScheduleAutoApply();
    }

    private void ResetMix_Click(object sender, RoutedEventArgs e)
    {
        _mixColors = (int[])LightChannelSettings.DefaultMixColors.Clone();
        try
        {
            LightChannelSettings mixSettings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(_topic, "ColorMarquee");
            MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(_topic, mixSettings with { MixColors = (int[])_mixColors.Clone() });
        }
        catch
        {
        }
        RefreshColorUi();
        ScheduleAutoApply();
    }

    /// <summary>键盘亮度文案：HID 连续机显示百分比，其余显示档位（白色背光仍是亮/暗）。</summary>
    private string FormatLightText()
    {
        if (_wujieWhite || _whiteBacklightOnly)
        {
            return _light >= 2 ? WpfStrings.LightLevelBright : WpfStrings.LightLevelDim;
        }
        if (_wmiWhite)
        {
            return _light + "/" + _lightMax;
        }
        return _hidContinuousLight ? _light + "%" : _light + "/" + _lightMax;
    }

    private void NetSliderValues()
    {
        if (_keyboard)
        {
            LightSlider.Value = _light;
            LightText.Text = FormatLightText();
            SpeedSlider.Value = _speed;
            SpeedText.Text = _speed + "/" + _speedMax;
            return;
        }
        LightSlider.Value = _gradeBrightness ? _light : _light * 25;
        LightText.Text = ((int)LightSlider.Value).ToString();
        SpeedSlider.Value = _speed;
        SpeedText.Text = _speed.ToString();
    }

    private void LoadEffects()
    {
        EffectCombo.Items.Clear();
        string selected = _settings.Effect;
        int selectedIndex = 0;
        for (int i = 0; i < _effects.Length; i++)
        {
            EffectCombo.Items.Add(new ComboBoxItem { Content = _effects[i].Name, Tag = _effects[i].Effect });
            if (string.Equals(_effects[i].Effect, selected, StringComparison.Ordinal))
            {
                selectedIndex = i;
            }
        }
        EffectCombo.SelectedIndex = selectedIndex;
    }

    private string SelectedEffect =>
        EffectCombo.SelectedItem is ComboBoxItem item && item.Tag is string effect
            ? effect
            : (_effects.Length > 0 ? _effects[0].Effect : "Single");

    private void RefreshColorUi()
    {
        _directionRow.Visibility = LightingCatalog.SupportsDirection(_topic, SelectedEffect)
            ? Visibility.Visible : Visibility.Collapsed;
        if (_whiteBacklightOnly)
        {
            // 白色背光只有开/关 + 2 档亮度，没有任何 RGB 颜色/效果行
            ColorRow.Visibility = Visibility.Collapsed;
            MixRow.Visibility = Visibility.Collapsed;
            SpeedRow.Visibility = Visibility.Collapsed;
            KeyboardExtraRow.Visibility = Visibility.Collapsed;
            return;
        }
        string effect = SelectedEffect;
        if (_keyboard)
        {
            MixRow.Visibility = Visibility.Collapsed;
            bool wujie = MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu;
            bool keyboardManual = string.Equals(effect, "Manual", StringComparison.Ordinal);
            bool keyboardBreathing = string.Equals(effect, "Breathing", StringComparison.Ordinal);
            bool keyboardRainbow = string.Equals(effect, "Rainbow", StringComparison.Ordinal);
            bool firmwareSingleZone = WpfBackend.IsSingleZoneRgbKeyboard();
            // EC 单区支持单色/呼吸颜色下发；NUC 固件单区的呼吸是硬件固定色，才隐藏颜色。
            bool colorVisible = _nucSingleZone
                ? string.Equals(effect, "Single", StringComparison.Ordinal)
                : (!wujie && !keyboardManual && !keyboardRainbow
                    && (!keyboardBreathing || !firmwareSingleZone)
                    && KeyboardFirmwareEffects.IsSingleColorEffect(effect));
            ColorRow.Visibility = colorVisible ? Visibility.Visible : Visibility.Collapsed;
            SyncColorPicker();
            RefreshKeyboardUi();
            return;
        }
        bool colorBreathing = LightingCatalog.IsLightbarColorBreathing(_topic, effect);
        if (_gradeColors || colorBreathing)
        {
            int mode = colorBreathing ? 7 : LightingCatalog.LightEffectColorMode(effect);
            ColorRow.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
            MixRow.Visibility = mode == 7 ? Visibility.Visible : Visibility.Collapsed;
            if (mode == 7)
            {
                MixGrid.Children.Clear();
                for (int i = 0; i < 7; i++)
                {
                    System.Drawing.Color c = System.Drawing.Color.FromArgb(_mixColors[i]);
                    Button swatch = new()
                    {
                        Height = 26,
                        Margin = new Thickness(2),
                        Padding = new Thickness(0),
                        Tag = i,
                        Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                        ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                    };
                    swatch.Click += Mix_Click;
                    MixGrid.Children.Add(swatch);
                }
            }
        }
        else
        {
            // 非 Gen40 普通灯带/Logo/铰链/同步：颜色按单色系效果判断，没有七色混色。
            ColorRow.Visibility = KeyboardFirmwareEffects.IsSingleColorEffect(effect)
                ? Visibility.Visible
                : Visibility.Collapsed;
            MixRow.Visibility = Visibility.Collapsed;
        }
        SyncColorPicker();
        RefreshKeyboardUi();
    }

    private void BuildKeyboardExtra()
    {
        if (!string.Equals(_topic, "Keyboard/Ctrl", StringComparison.Ordinal))
        {
            return;
        }
        ManualPaletteGrid.Children.Clear();
        for (int i = 0; i < 6; i++)
        {
            int index = i;
            System.Drawing.Color c = System.Drawing.Color.FromArgb(
                LightChannelSettings.ManualPalette[Math.Clamp(_manualIndexes[i], 1, 29) - 1]);
            Button button = new()
            {
                Height = 26,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Tag = index,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            };
            button.Click += ManualColor_Click;
            ManualPaletteGrid.Children.Add(button);
        }
        BreathGrid.Children.Clear();
        for (int i = 0; i < 4; i++)
        {
            int index = i;
            System.Drawing.Color c = System.Drawing.Color.FromArgb(LightChannelSettings.BreathingPalette[i]);
            Button button = new()
            {
                Height = 26,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Tag = index + 1,
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                ToolTip = WpfStrings.LightEditorWindow_xaml_ToolTip + (index + 1)
            };
            button.Click += BreathColor_Click;
            BreathGrid.Children.Add(button);
        }
    }

    private void RefreshKeyboardUi()
    {
        if (KeyboardExtraRow == null)
        {
            return;
        }
        bool keyboard = string.Equals(_topic, "Keyboard/Ctrl", StringComparison.Ordinal);
        KeyboardExtraRow.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        if (!keyboard)
        {
            PerKeyPanel.Visibility = Visibility.Collapsed;
            return;
        }
        string effect = SelectedEffect;
        bool manual = string.Equals(effect, "Manual", StringComparison.Ordinal);
        bool breathing = string.Equals(effect, "Breathing", StringComparison.Ordinal)
            && (_nucSingleZone
                || MROToolkit.Desktop.Services.WpfBackend.IsSingleZoneRgbKeyboard());
        // 单区只有轮播（Manual）有速度概念，单色/彩虹固定速度。
        SpeedRow.Visibility = _nucSingleZone && manual ? Visibility.Visible : Visibility.Collapsed;
        PerKeyPanel.Visibility = manual && !_nucSingleZone ? Visibility.Visible : Visibility.Collapsed;
        ManualPalettePanel.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
        BreathPanel.Visibility = breathing ? Visibility.Visible : Visibility.Collapsed;
        if (manual && PerKeySlider.Value != _manualInterval)
        {
            PerKeySlider.Value = _manualInterval;
        }
        PerKeyText.Text = _manualInterval + "/10";
        for (int i = 0; i < ManualPaletteGrid.Children.Count; i++)
        {
            if (ManualPaletteGrid.Children[i] is Button button)
            {
                System.Drawing.Color c = System.Drawing.Color.FromArgb(
                    LightChannelSettings.ManualPalette[Math.Clamp(_manualIndexes[i], 1, 29) - 1]);
                button.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
                button.ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            }
        }
        for (int i = 0; i < BreathGrid.Children.Count; i++)
        {
            if (BreathGrid.Children[i] is Button button)
            {
                button.BorderThickness = new Thickness(i + 1 == _breathingIndex ? 2 : 0);
            }
        }
    }

    private void PerKey_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _manualInterval = Math.Clamp((int)Math.Round(e.NewValue), 2, 10);
        if (PerKeyText != null)
        {
            PerKeyText.Text = _manualInterval + "/10";
        }
        ScheduleAutoApply();
    }

    private void BreathColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int index })
        {
            _breathingIndex = Math.Clamp(index, 1, 4);
            RefreshKeyboardUi();
            ScheduleAutoApply();
        }
    }

    private ColorPickerWindow CreateColorPicker(System.Drawing.Color initial)
    {
        ColorPickerWindow picker = new(initial);
        Window? owner = FindColorPickerOwner();
        if (owner != null)
        {
            picker.Owner = owner;
        }
        return picker;
    }

    private Window? FindColorPickerOwner()
    {
        // 宽屏内嵌时 this 是一个从未 Show 过的 Window，直接设 Owner 会抛
        // “无法将 Owner 设置为之前未显示的 Window”。给当前可见窗口当 Owner。
        Window? owner = null;
        if (IsVisible)
        {
            owner = this;
        }
        else if (Application.Current != null)
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this) && window.IsVisible)
                {
                    owner = window;
                    break;
                }
            }
        }
        return owner;
    }

    private void ManualColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index })
        {
            return;
        }
        System.Drawing.Color current = System.Drawing.Color.FromArgb(
            LightChannelSettings.ManualPalette[Math.Clamp(_manualIndexes[index], 1, 29) - 1]);
        ColorPickerWindow picker = CreateColorPicker(current);
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color picked)
        {
            return;
        }
        _manualIndexes[index] = NearestPaletteIndex(picked);
        RefreshKeyboardUi();
        ScheduleAutoApply();
    }

    private static int NearestPaletteIndex(System.Drawing.Color color)
    {
        int best = 1;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < LightChannelSettings.ManualPalette.Length; i++)
        {
            System.Drawing.Color c = System.Drawing.Color.FromArgb(LightChannelSettings.ManualPalette[i]);
            int distance = (c.R - color.R) * (c.R - color.R) + (c.G - color.G) * (c.G - color.G) + (c.B - color.B) * (c.B - color.B);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i + 1;
            }
        }
        return best;
    }

    private void SyncColorPicker()
    {
        _colorPicker?.SetColor(_colorArgb, _usePresetColor && _monochromeIndex > 0 ? _monochromeIndex : null);
    }

    private void OnColorPickerChanged(int argb, int? presetIndex)
    {
        _colorArgb = argb;
        _usePresetColor = presetIndex.HasValue;
        _monochromeIndex = presetIndex ?? 0;
        ScheduleAutoApply();
    }

    private void Effect_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ecExperimentKeyboard && _nucSingleZone && SelectedEffect is not ("Off" or "None"))
        {
            // 切效果即开灯；否则电源关着时选效果会被当成关灯下发。
            if (PowerCheck.IsChecked != true)
            {
                PowerCheck.IsChecked = true;
            }
        }
        RefreshColorUi();
        ScheduleAutoApply();
    }

    private void Light_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // 埋点：拖动滑块到底有没有进到这里（白光键盘常见"拖了没反应"，先分清事件是否到达）。
        Logger.WriteErrorIfChanged("light-slider-" + (int)Math.Round(e.NewValue),
            "[light-editor] 亮度滑块=" + (int)Math.Round(e.NewValue) + " · 白光=" + _whiteBacklightOnly
            + " · EC实验=" + _ecExperimentKeyboard + " · 键盘=" + _keyboard
            + " · 电源勾选=" + (PowerCheck?.IsChecked == true) + " · 已加载=" + IsLoaded);
        if (_keyboard)
        {
            _light = Math.Clamp((int)Math.Round(e.NewValue), (int)LightSlider.Minimum, _lightMax);
            if ((_wujieWhite || _wmiWhite || _whiteBacklightOnly) && PowerCheck is { IsChecked: not true })
            {
                // 拉亮度视为开灯，避免只更新数值但下发时仍按 power=false 处理。
                PowerCheck.IsChecked = true;
            }
            if (LightText != null)
            {
                LightText.Text = FormatLightText();
            }
            ScheduleAutoApply();
            return;
        }
        _light = _gradeBrightness
            ? Math.Clamp((int)Math.Round(e.NewValue), 0, 4)
            : Math.Clamp((int)Math.Round(e.NewValue * 4 / 100.0), 0, 4);
        if (LightText != null)
        {
            LightText.Text = ((int)e.NewValue).ToString();
        }
        ScheduleAutoApply();
    }

    private void Speed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_keyboard)
        {
            _speed = Math.Clamp((int)Math.Round(e.NewValue), 1, _speedMax);
            if (SpeedText != null)
            {
                SpeedText.Text = _speed + "/" + _speedMax;
            }
            if (_speedDragging)
            {
                return;
            }
            ScheduleSpeedApply();
            return;
        }
        _speed = Math.Clamp((int)Math.Round(e.NewValue), 0, 4);
        if (SpeedText != null)
        {
            SpeedText.Text = _speed.ToString();
        }
        if (_speedDragging)
        {
            return;
        }
        ScheduleSpeedApply();
    }

    private void Mix_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index } button || index < 0 || index >= _mixColors.Length)
        {
            return;
        }
        ColorPickerWindow picker = CreateColorPicker(System.Drawing.Color.FromArgb(_mixColors[index]));
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color picked)
        {
            return;
        }
        _mixColors[index] = picked.ToArgb();
        System.Drawing.Color c = picked;
        button.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B));
        button.ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        try
        {
            LightChannelSettings mixSettings = MROToolkit.Desktop.Services.WpfBackend.LoadLightChannelSettings(_topic, "ColorMarquee");
            MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings(_topic, mixSettings with { MixColors = (int[])_mixColors.Clone() });
        }
        catch
        {
        }
        ScheduleAutoApply();
    }

    private void WelcomeAuto_Changed(object sender, RoutedEventArgs e)
    {
        MROToolkit.AppConfig.Set("welcome_auto", WelcomeAutoCheck.IsChecked == true ? 1 : 0);
        MROToolkit.AppConfig.Flush();
    }

    private async void Welcome_Click(object sender, RoutedEventArgs e)
    {
        if (_keyboard)
        {
            FirmwareArchiveWindow.Open((FrameworkElement)sender);
            return;
        }
        if (!MROToolkit.Desktop.Services.WpfBackend.IsHidKeyboardNow())
        {
            StatusText.Text = "欢迎模式灯效仅支持 ITE HID 键盘";
            return;
        }
        if (Owner is OriginalStyleWindow owner)
        {
            await owner.TriggerWelcomeEffectAsync("迷你窗");
            StatusText.Text = "欢迎模式灯效已触发";
            return;
        }
        if (!await MROToolkit.Desktop.Services.WpfBackend.TriggerWelcomeAsync("迷你窗"))
        {
            StatusText.Text = "欢迎模式灯效仅支持 ITE HID 键盘";
            return;
        }
        StatusText.Text = "欢迎模式灯效已触发";
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        _applyTimer.Stop();
        await ApplyCoreAsync(fromAuto: false);
    }

    private async Task<bool> ApplyCoreAsync(bool fromAuto)
    {
        if (_closed)
        {
            return false;
        }
        if (_topLapRgbLocked)
        {
            if (!fromAuto) StatusText.Text = WpfStrings.TopLapRgbAuxLockedHint;
            return false;
        }
        if (_applying)
        {
            if (fromAuto)
            {
                _pendingAutoApply = true;
            }
            return false;
        }
        _applying = true;
        try
        {
            // 软件内调节键盘灯时不要再弹亮度 OSD；Fn 键的亮度 OSD 不受影响。
            if (_keyboard)
            {
                OriginalStyleWindow.SuppressKeyboardBrightnessOsd(3000);
            }
            // 单键 RGB 的 HID/固件写可能较慢；先让出一次 UI 线程，避免拖动时窗口被判无响应。
            await Task.Yield();
            string effect = SelectedEffect;
            bool power = PowerCheck.IsChecked == true;
            bool powerWasOn = _powerOwner?.DisplayedLightPower(_topic) ?? _settings.PowerOn;
            bool powerEdited = _powerEditPending;
            _powerEditPending = false;
            bool manualKeyboard = string.Equals(_topic, "Keyboard/Ctrl", StringComparison.Ordinal)
                && string.Equals(effect, "Manual", StringComparison.Ordinal);
            int applySpeed = _keyboard ? (manualKeyboard ? _manualInterval : 0) : _speed;
            LightChannelSettings next = _settings with
            {
                Effect = effect,
                Direction = LightingCatalog.SupportsDirection(_topic, effect)
                    ? (_directionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "None"
                    : _settings.Direction,
                Light = _wmiWhite
                    ? _light
                    : ((_wujieWhite || _whiteBacklightOnly)
                        ? (_light >= 2 ? 4 : 2)
                        : (_hidContinuousLight ? MROToolkit.Desktop.Services.WpfBackend.MapPercentToLevel(_light) : _light)),
                //  HID 连续机型额外记精确百分比；其它通道原样保留（-1 = 从没记过）。
                BrightnessPct = _hidContinuousLight ? _light : _settings.BrightnessPct,
                // 单区（EC）轮播的档位就是 _speed(1~5)；只有 HID 单键 Manual 才是“每键时间 2~10”。
                Speed = _nucSingleZone
                    ? Math.Clamp(_speed, 1, _speedMax)
                    : (manualKeyboard ? _manualInterval : (_keyboard ? _settings.Speed : _speed)),
                ColorArgb = _colorArgb,
                UsePresetColor = _usePresetColor,
                MonochromeIndex = _monochromeIndex,
                MixColors = (int[])_mixColors.Clone(),
                ManualIndexes = (int[])_manualIndexes.Clone(),
                BreathingIndex = _breathingIndex,
                PowerOn = power
            };
            bool powerChanged = powerWasOn != power;
            LightChannelSettings saved = WpfBackend.LoadLightChannelSettings(_topic, effect);
            // 部分设备从存档取灯效参数，先保存参数，电源意图由成功结果提交。
            _settings = next with { PowerOn = saved.PowerOn, PowerExplicit = saved.PowerExplicit };
            WpfBackend.SaveLightChannelSettings(_topic, _settings);

            bool Complete(bool applied)
            {
                if (applied)
                {
                    if (powerEdited || powerChanged || ((_nucSingleZone || _whiteBacklightOnly) && !fromAuto)
                        || (_topic == LightingTopics.Logo && !saved.PowerExplicit))
                    {
                        WpfBackend.SaveLightChannelPower(_topic, power, "灯光编辑器");
                        _settings = _settings with { PowerOn = power, PowerExplicit = true };
                        _powerOwner?.ShowAppliedLightPower(_topic, power);
                    }
                }
                return applied;
            }

            bool ok = true;
            if (!_keyboard && _applyIntent != null)
            {
                bool applied = await _applyIntent(_topic, effect, _light, applySpeed, _colorArgb, power);
                if (!fromAuto || !applied)
                {
                    StatusText.Text = applied ? WpfStrings.LightSavedApplied : WpfStrings.LightSavedUnconfirmed;
                }
                return Complete(applied);
            }
            if (string.Equals(_topic, LightingTopics.Logo, StringComparison.Ordinal))
            {
                LogoApplyResult logoResult = await LogoLightControl.ApplyFullAsync(
                    WpfBackend.Hw,
                    WpfBackend.Service,
                    effect,
                    power,
                    _light,
                    _speed,
                    _colorArgb).ConfigureAwait(false);
                if (!fromAuto || !logoResult.Ok)
                {
                    StatusText.Text = logoResult.Ok
                        ? WpfStrings.LightSavedApplied
                        : WpfStrings.LightSavedUnconfirmed;
                }
                return Complete(logoResult.Ok);
            }
            var service = WpfBackend.Service;
            if (service == null && !_ecExperimentKeyboard)
            {
                if (!fromAuto)
                {
                    StatusText.Text = WpfStrings.LightEditorWindow_xaml_Text_3;
                }
                return false;
            }
            if (string.Equals(_topic, "Keyboard/Ctrl", StringComparison.Ordinal))
            {
                if (WpfBackend.IsIp3BacklightAvailable)
                {
                    ServiceResult result = await (_powerOwner?.Services?.Lighting.SetIp3BacklightAsync(_light, power)
                        ?? Task.FromResult(ServiceResult.Fail(WpfStrings.LightKeyboardPowerFailed)));
                    return Complete(result.Ok);
                }
                if (_ecExperimentKeyboard && MROToolkit.Desktop.Services.WpfBackend.EcKbdIsWhite)
                {
                    // EC 模式白光：只有电源 + 2 档亮度。
                    return Complete(WpfBackend.EcKbdApplyWhite(power, _light >= 2 ? 2 : 1));
                }
                if (_ecExperimentKeyboard && (MROToolkit.Desktop.Services.WpfBackend.EcKbdIsHid || !MROToolkit.Desktop.Services.WpfBackend.EcKbdControllable))
                {
                    // HID 单键/四分区由 HidKeyboardWindow 处理；这里不要再落 EC 白光。
                    return false;
                }
                if (_nucSingleZone)
                {
                    int[] cycleColors = new int[_manualIndexes.Length];
                    for (int i = 0; i < _manualIndexes.Length; i++)
                    {
                        int paletteIndex = Math.Clamp(_manualIndexes[i], 1, LightChannelSettings.ManualPalette.Length);
                        cycleColors[i] = LightChannelSettings.ManualPalette[paletteIndex - 1];
                    }
                    int nucSpeed = _nucSingleZone
                        ? Math.Clamp(_speed, 1, _speedMax)
                        : (manualKeyboard
                            ? Math.Clamp((_manualInterval - 2) / 2, 1, 5)
                            : Math.Clamp(_speed, 1, 5));
                    int nucColor = string.Equals(effect, "Breathing", StringComparison.Ordinal)
                        ? _breathingIndex switch
                        {
                            1 => unchecked((int)0xFFFFFFFF),
                            2 => unchecked((int)0xFFFF0000),
                            3 => unchecked((int)0xFF00FF00),
                            4 => unchecked((int)0xFF0000FF),
                            _ => _colorArgb
                        }
                        : _colorArgb;
                    bool singleZoneApplied = MROToolkit.Desktop.Services.WpfBackend.NucKbdApply(
                        effect, power, _light, nucSpeed, nucColor, cycleColors);
                    return Complete(singleZoneApplied);
                }
                if (_applyIntent != null && !_wujieWhite && !_wmiWhite && !_whiteBacklightOnly)
                {
                    bool applied = await _applyIntent("Keyboard/Ctrl", effect, _light, applySpeed, _colorArgb, power);
                    if (!fromAuto || !applied)
                    {
                        StatusText.Text = applied ? WpfStrings.LightSavedApplied : WpfStrings.LightSavedUnconfirmed;
                    }
                    return Complete(applied);
                }
                if (service == null) return Complete(false);
                if (power)
                {
                    await service.SetKeyboardPower(true);
                    if (!powerWasOn)
                    {
                        await Task.Delay(300);
                    }
                    if (_wujieWhite || _wmiWhite)
                    {
                        // 白光键盘：只写亮度档；信箱通道不回报亮度，档位记本地。
                        ok = await service.SetKeyboardBrightnessPreservingEffect(_wmiWhite ? _light : (_light >= 2 ? 4 : 2));
                        if (ok && _wmiWhite)
                        {
                            MROToolkit.AppConfig.Set("wmi_kbd_level", _light);
                        }
                        return Complete(ok);
                    }
                    if (_whiteBacklightOnly)
                    {
                        // 白色背光只有 2 档亮度，硬件协议用 2/4 两档；
                        // 不下发效果/颜色。
                        ok = await service.SetKeyboardBrightnessPreservingEffect(_light >= 2 ? 4 : 2);
                        return Complete(ok);
                    }
                    bool baolongda = MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda;
                    System.Drawing.Color? color = baolongda
                        ? System.Drawing.Color.FromArgb(WpfBackend.HasHardware ? _settings.EffectiveColorArgb() : _colorArgb)
                        : (string.Equals(effect, "Single", StringComparison.Ordinal)
                            ? System.Drawing.Color.FromArgb(_colorArgb)
                            : null);
                    ok = await service.SetKeyboardEffect(effect, _light, applySpeed, "None", color, save: true);
                    if (ok)
                    {
                        ok = await service.SetKeyboardBrightnessPreservingEffect(_light);
                    }
                }
                else
                {
                    ok = await service.SetKeyboardPower(false);
                }
            }
            else if (power)
            {
                bool nucLightbar = string.Equals(_topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
                    && WpfBackend.MachineUsesUmiLightbar;
                if (nucLightbar)
                {
                    // NUC X15 专用灯带走本地 ACPI 通道；XAML 编辑器原来走 GCU service，
                    // 彩虹/混色的亮度和颜色根本没下发。
                    MROToolkit.Desktop.Services.WpfBackend.NucLightbarSetPower(true);
                    if (!powerWasOn)
                    {
                        await Task.Delay(600);
                    }
                    System.Drawing.Color nucColor = System.Drawing.Color.FromArgb(_colorArgb);
                    ok = MROToolkit.Desktop.Services.WpfBackend.NucLightbarSetEffect(effect, nucColor, _light);
                }
                else if (WpfBackend.MachineIsNucUmiFamily
                    && string.Equals(_topic, "HidLightbar/Ctrl", StringComparison.Ordinal))
                {
                    // 其它 NUC/UMI 灯带走同方通用通道（USB 7001 或 EC 直连）。
                    ok = WpfBackend.LocalTongfangLightbarApply(effect, true, _light, _speed, _colorArgb, out _);
                }
                else
                {
                    if (service == null) return Complete(false);
                    await service.SetLightPower(_topic, true);
                    if (!powerWasOn)
                    {
                        await Task.Delay(600);
                    }
                    System.Drawing.Color? color = KeyboardFirmwareEffects.IsSingleColorEffect(effect)
                        ? System.Drawing.Color.FromArgb(_colorArgb)
                        : null;
                    ok = await service.SetLightEffect(_topic, effect, _light, _speed, _settings.Direction, color);
                }
            }
            else
            {
                bool nucLightbarOff = string.Equals(_topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
                    && WpfBackend.MachineUsesUmiLightbar;
                bool umiGeneralLightbarOff = string.Equals(_topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
                    && WpfBackend.MachineIsNucUmiFamily && !WpfBackend.MachineUsesUmiLightbar;
                ok = nucLightbarOff
                    ? MROToolkit.Desktop.Services.WpfBackend.NucLightbarSetPower(false)
                    : umiGeneralLightbarOff
                        ? WpfBackend.LocalTongfangLightbarApply("Single", false, 0, 0, _colorArgb, out _)
                        : service != null && await service.SetLightPower(_topic, false);
            }
            if (ok)
            {
                if (powerChanged)
                {
                    MROToolkit.Desktop.OsdService.Show(OriginalStyleWindow.LightChannelGlyph(_topic),
                        OriginalStyleWindow.LightChannelTitle(_topic), power ? WpfStrings.StateOn : WpfStrings.StateOff);
                }
            }
            if (!fromAuto || !ok)
            {
                StatusText.Text = ok ? WpfStrings.LightSavedApplied : WpfStrings.LightSavedUnconfirmed;
            }
            return Complete(ok);
        }
        catch (Exception ex)
        {
            if (!fromAuto)
            {
                StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
            }
            return false;
        }
        finally
        {
            _applying = false;
            if (_powerOwner?.DisplayedLightPower(_topic) is bool displayed)
            {
                ShowPowerFromOwner(displayed);
            }
            if (_pendingAutoApply)
            {
                _pendingAutoApply = false;
                if (!_closed)
                {
                    _applyTimer.Start();
                }
            }
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

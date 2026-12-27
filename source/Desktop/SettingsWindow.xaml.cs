using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using MROToolkit;
using MROToolkit.Helpers;
using Microsoft.Win32;

using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;
namespace MROToolkit.Desktop;

public partial class SettingsWindow : Window
{
    private readonly OriginalStyleWindow _owner;
    private readonly bool _embedded;
    private readonly FrameworkElement? _viewRoot;
    private readonly PeripheralsService _peripheralsService = new();
    private bool _peripheralRefreshScheduled;
    private bool _syncing = true;
    private bool _logoChannelSyncing;
    private (string label, int value)[] _logoChannelOptions = Array.Empty<(string, int)>();
    private bool _overlaySyncing;
    private bool _controlModeSwitching;
    private bool _isolated;

    public SettingsWindow(OriginalStyleWindow owner)
        : this(owner, embedded: false)
    {
    }

    internal SettingsWindow(OriginalStyleWindow owner, bool embedded)
    {
        InitializeComponent();
        _embedded = embedded;
        _viewRoot = Content as FrameworkElement;
        if (_embedded && _viewRoot != null)
        {
            _viewRoot.Margin = new Thickness(0);
            _viewRoot.Resources = Resources;
            Resources = new ResourceDictionary();
        }
        SettingsNavigation.SelectedIndex = 0;
        RepositoryLinkText.Text = MROToolkit.Update.UpdateChecker.RepositoryUrl;
        try
        {
			// 非同方模具本身按声明支持走，不需要纠偏 ⇒ 一律不出现。
			// 声明表写死没有该通道的机型（Code 01、无界 X）连卡片都不出现：声明优先于纠偏。
			bool tongfangMold = owner.IsTongfangFamilyForSettings;
			CorrectionCard.Visibility = tongfangMold ? Visibility.Visible : Visibility.Collapsed;
			CorrectionTitle.Text = WpfStrings.SettingsManualOverrides;
			KeyboardKindTitle.Text = WpfStrings.SettingsKeyboardLightingType;
			if (!tongfangMold || WpfBackend.CpuLacksIgpuSilicon || !owner.GpuModeSwitchRowAvailable)
				IgpuModeCard.Visibility = Visibility.Collapsed;
			if (!tongfangMold || owner.LightbarDeclaredNone)
				StripRowCard.Visibility = Visibility.Collapsed;
			if (!tongfangMold || owner.LogoDeclaredNone)
			{
				LogoRowCard.Visibility = Visibility.Collapsed;
				LogoChannelRow.Visibility = Visibility.Collapsed;
				LogoChannelHint.Visibility = Visibility.Collapsed;
			}

			string kbdKind = (MROToolkit.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim().ToLowerInvariant();
			foreach (ComboBoxItem item in KbdKindCombo.Items)
			{
				if (string.Equals(item.Tag as string, kbdKind, StringComparison.Ordinal))
				{
					KbdKindCombo.SelectedItem = item;
					break;
				}
			}

			if (KbdKindCombo.SelectedItem == null)
			{
				KbdKindCombo.SelectedIndex = 0;
			}
        }
        catch
        {
        }
        if (!_embedded)
        {
            MROToolkit.Desktop.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        }
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.Resources["AppFontFamily"];
        _owner = owner;
        if (!_embedded)
        {
            Owner = owner;
        }
        _owner.BackendReady += OwnerBackendReady;
        MROToolkit.Update.UpdateChecker.UpdateAvailabilityChanged += OnUpdateAvailabilityChanged;
        if (!_embedded)
        {
            Closed += (_, _) => CleanupSubscriptions();
        }
        RefreshUpdateNotice(MROToolkit.Update.UpdateChecker.HasAvailableUpdate);
        try
        {
            LoadState();
            LoadOverlayState();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.SettingsLoadExceptionPrefix + ex.Message);
        }
        if (!_embedded)
        {
            SourceInitialized += (_, _) =>
            {
                ApplyDarkTitleBar();
                RemoveMinMaxButtons();
            };
            Loaded += (_, _) =>
            {
                LoadCustomButtonAction();
                PositionAdjacentToOwner();
                SchedulePeripheralBatteryRefresh();
            };
        }
    }

    private bool IsViewVisible => _embedded ? _viewRoot?.IsVisible == true : IsVisible;

    private object ViewResource(object key)
    {
        return _viewRoot != null ? _viewRoot.FindResource(key) : FindResource(key);
    }

    internal void OnEmbeddedActivated()
    {
        if (!_embedded)
        {
            return;
        }
        try
        {
            LoadState();
            LoadOverlayState();
            SyncBackdropSwitch();
            HookMicaTintFlush();
            LoadCustomButtonAction();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.SettingsLoadExceptionPrefix + ex.Message);
        }
        _peripheralRefreshScheduled = false;
        SchedulePeripheralBatteryRefresh();
    }

    internal void DisposeEmbedded()
    {
        if (!_embedded)
        {
            return;
        }
        CleanupSubscriptions();
    }

    private void CleanupSubscriptions()
    {
        _owner.BackendReady -= OwnerBackendReady;
        OverlayWindow.ItemMaskChanged -= OnOverlayItemMaskChanged;
        MROToolkit.Update.UpdateChecker.UpdateAvailabilityChanged -= OnUpdateAvailabilityChanged;
    }

    private Window? DialogOwner()
    {
        if (!_embedded)
        {
            return this;
        }
        if (Application.Current != null)
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this) && window.IsVisible && window is MainWindow)
                {
                    return window;
                }
            }
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this) && window.IsVisible)
                {
                    return window;
                }
            }
        }
        return _owner.IsVisible ? _owner : null;
    }

    private MessageBoxResult ShowConfirm(string message, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        Window? owner = DialogOwner();
        return owner != null
            ? MessageBox.Show(owner, message, caption, buttons, image)
            : MessageBox.Show(message, caption, buttons, image);
    }

    private MessageBoxResult ShowConfirm(string message, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
    {
        Window? owner = DialogOwner();
        return owner != null
            ? MessageBox.Show(owner, message, caption, buttons, image, defaultResult)
            : MessageBox.Show(message, caption, buttons, image, defaultResult);
    }

    private void ShowOwnedDialog(Window dialog)
    {
        if (DialogOwner() is { } owner)
        {
            dialog.Owner = owner;
        }
        dialog.ShowDialog();
    }

	private void SettingsNavigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!ReferenceEquals(e.Source, SettingsNavigation)
			|| SettingsNavigation.SelectedItem is not ListBoxItem selected)
		{
			return;
		}
		FrameworkElement[] pages = { GeneralPage, AppearancePage, KeysTrayPage, OverlayPage, AdvancedPage, UpdatesPage };
		for (int index = 0; index < pages.Length; index++)
		{
			pages[index].Visibility = index == SettingsNavigation.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
		}
		SettingsPageTitle.Text = selected.Content as string ?? string.Empty;
		SettingsScrollViewer.ScrollToTop();
	}

	private void OnUpdateAvailabilityChanged(bool available)
	{
		if (!Dispatcher.CheckAccess())
		{
			Dispatcher.BeginInvoke(new Action(() => RefreshUpdateNotice(available)));
			return;
		}
		RefreshUpdateNotice(available);
	}

	private void RefreshUpdateNotice(bool available)
	{
		SettingsUpdateNotice.Visibility = available && !UpdatePolicy.TemporarilyHidden
			? Visibility.Visible : Visibility.Collapsed;
	}

	private void KbdKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_syncing || !(KbdKindCombo.SelectedItem is ComboBoxItem item))
		{
			return;
		}

		string tag = item.Tag as string ?? "auto";
		MROToolkit.AppConfig.Set("kbd_kind_override", tag);
		// 立刻重探一次，免得用户改完还得重启才生效。
		try { WpfBackend.MarkEcKeyboardActive(); } catch { }
		MROToolkit.AppConfig.Flush();
		_owner.RefreshKeyboardTypeUi();
		Status(WpfStrings.SettingsKeyboardOverridePrefix + item.Content);
	}

    private void OwnerBackendReady()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                LoadState();
            }
            catch
            {
            }
        }));
    }

    /// <summary>
    ///  外设电量：与旧版 <c>RefreshPeripheralsBattery</c> 同一时机（设置页可见后延迟 2.5s、后台读一次）。
    /// <para> 不新增定时器/高频轮询；服务内部 60s 缓存，失败或没有设备时卡片保持隐藏。</para>
    /// </summary>
    private void SchedulePeripheralBatteryRefresh()
    {
        if (_peripheralRefreshScheduled)
        {
            return;
        }
        _peripheralRefreshScheduled = true;
        _ = RefreshPeripheralBatteryAsync();
    }

    private async Task RefreshPeripheralBatteryAsync()
    {
        try
        {
            // 旧版 SettingsForm 在界面显示后 Task.Delay(2500) 再调 RefreshPeripheralsBattery，
            // 这里沿用同一延迟，避免和设置页自身的加载/主题/后端刷新抢资源。
            await Task.Delay(2500);
            if (!IsViewVisible)
            {
                _peripheralRefreshScheduled = false;
                return;
            }

            IReadOnlyList<PeripheralBatteryInfo> items = await _peripheralsService.GetAsync();
            ApplyPeripheralBatteries(items);
        }
        catch
        {
            // 读取失败（无蓝牙/HID 权限、无设备等）：保持卡片隐藏，不弹错
            TryHidePeripheralCard();
        }
    }

    private void ApplyPeripheralBatteries(IReadOnlyList<PeripheralBatteryInfo> items)
    {
        try
        {
            PeripheralBatteryPanel.Children.Clear();
            if (items == null || items.Count == 0)
            {
                TryHidePeripheralCard();
                return;
            }

            foreach (PeripheralBatteryInfo item in items.Take(3))
            {
                Grid row = new() { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock name = new()
                {
                    Text = item.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock source = new()
                {
                    Text = item.Source,
                    Style = (Style)ViewResource("Hint"),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock percent = new()
                {
                    Text = item.Percent + "%",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(source, 1);
                Grid.SetColumn(percent, 2);
                row.Children.Add(name);
                row.Children.Add(source);
                row.Children.Add(percent);
                PeripheralBatteryPanel.Children.Add(row);
            }

            PeripheralBatteryStatus.Text = items.Count > 3 ? WpfStrings.PeripheralCountPrefix + items.Count + WpfStrings.UnitDevicesSuffix : "";
            PeripheralBatteryCard.Visibility = Visibility.Visible;
        }
        catch
        {
            TryHidePeripheralCard();
        }
    }

    private void TryHidePeripheralCard()
    {
        try
        {
            PeripheralBatteryCard.Visibility = Visibility.Collapsed;
            PeripheralBatteryStatus.Text = "";
        }
        catch
        {
        }
    }

    private void LoadOverlayState()
    {
        _overlaySyncing = true;
        try
        {
            int mode = Math.Clamp(MROToolkit.AppConfig.Get("overlay_wpf_mode", 1), 0, 2);
            int opacity = Math.Clamp(MROToolkit.AppConfig.Get("overlay_opacity", 72), 30, 100);
            // 默认 2 秒（与 Core 采样泵的 DefaultSampleIntervalMs 一致，改一处不够）。
        int interval = Math.Clamp(MROToolkit.AppConfig.Get("overlay_interval_ms", 2000), 500, 10000);
            foreach (ComboBoxItem item in OverlayModeCombo.Items)
            {
                if (item.Tag as string == mode.ToString())
                {
                    OverlayModeCombo.SelectedItem = item;
                    break;
                }
            }
            OverlayOpacitySlider.Value = opacity;
            OverlayOpacityText.Text = opacity + "%";
            OverlayLockCheck.IsChecked = _owner?.WideOverlayLocked == true;
            OverlaySingleLineLabel.Text = WpfStrings.SettingsSingleLineLayout;
            OverlaySingleLineCheck.IsChecked = OverlayWindow.ReadSavedSingleLine();
            LoadOverlayItems();
            _overlaySyncing = true;
            // 点悬浮窗会改显示项目，设置这里跟着同步勾选。
            OverlayWindow.ItemMaskChanged -= OnOverlayItemMaskChanged;
            OverlayWindow.ItemMaskChanged += OnOverlayItemMaskChanged;
            foreach (ComboBoxItem item in OverlayIntervalCombo.Items)
            {
                if (item.Tag as string == interval.ToString())
                {
                    OverlayIntervalCombo.SelectedItem = item;
                    break;
                }
            }
            string homeStyle = MROToolkit.AppConfig.GetString("wide_home_sensor_style") ?? "bars";
            HomeSensorStyleCombo.SelectedItem = HomeSensorStyleCombo.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, homeStyle, StringComparison.OrdinalIgnoreCase))
                ?? HomeSensorStyleCombo.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }
        catch
        {
        }
        finally
        {
            _overlaySyncing = false;
        }
    }

    private void HomeSensorStyle_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_overlaySyncing || HomeSensorStyleCombo?.SelectedItem is not ComboBoxItem item
            || item.Tag is not string style) return;
        MROToolkit.AppConfig.Set("wide_home_sensor_style", style);
        MROToolkit.AppConfig.Flush();
        _owner.RefreshWideSensorStyle();
    }

    private (int Mode, int Opacity, int Interval) OverlayValues()
    {
        int mode = 1;
        int interval = 1000;
        double opacity = 80;
        if (OverlayModeCombo?.SelectedItem is ComboBoxItem modeItem
            && modeItem.Tag is string modeText && int.TryParse(modeText, out int parsedMode))
        {
            mode = parsedMode;
        }
        if (OverlayIntervalCombo?.SelectedItem is ComboBoxItem intervalItem
            && intervalItem.Tag is string intervalText && int.TryParse(intervalText, out int parsedInterval))
        {
            interval = parsedInterval;
        }
        if (OverlayOpacitySlider != null)
        {
            opacity = OverlayOpacitySlider.Value;
        }
        return (mode, (int)Math.Round(opacity), interval);
    }

    private void ApplyOverlayValues(bool resetPosition = false)
    {
        if (_overlaySyncing || _owner == null || OverlayOpacitySlider == null)
        {
            return;
        }
        (int mode, int opacity, int interval) = OverlayValues();
        MROToolkit.AppConfig.Set("overlay_wpf_mode", mode);
        MROToolkit.AppConfig.Set("overlay_opacity", opacity);
        MROToolkit.AppConfig.Set("overlay_interval_ms", interval);
        // 同一个「刷新间隔」也决定硬件采样的节奏（Core 侧会夹在安全范围里）。
        MROToolkit.HardwareControl.SetLocalSampleInterval(interval);
        _owner.ApplyOverlayAppearance(opacity, mode, interval, resetPosition);
    }

    private void OverlayMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        ApplyOverlayValues();
        // 选档位等于套用该档位的预设显示项目（自定义勾选留给单独的复选框）。
        if (_overlaySyncing || _owner == null)
        {
            return;
        }
        // 档位只决定行内项目，电池开关保持用户当前勾选。
        int mask = OverlayWindow.PresetFor(OverlayValues().Mode) | (SelectedItemMask() & OverlayWindow.ItemBattery);
        MROToolkit.AppConfig.Set("overlay_items", mask | OverlayWindow.ItemsMarker);
        ApplyItemChecks(mask);
        _owner.ApplyOverlayItems(mask);
    }

    private void LoadOverlayItems()
    {
        int mode = Math.Clamp(MROToolkit.AppConfig.Get("overlay_wpf_mode", 1), 0, 2);
        ApplyItemChecks(OverlayWindow.ResolveSavedItems(mode));
    }

    private void ApplyItemChecks(int mask)
    {
        _overlaySyncing = true;
        try
        {
            OverlayItemCpuTemp.IsChecked = (mask & OverlayWindow.ItemCpuTemp) != 0;
            OverlayItemCpuFreq.IsChecked = (mask & OverlayWindow.ItemCpuFreq) != 0;
            OverlayItemCpuRpm.IsChecked = (mask & OverlayWindow.ItemCpuRpm) != 0;
            OverlayItemCpuDuty.IsChecked = (mask & OverlayWindow.ItemCpuDuty) != 0;
            OverlayItemCpuPower.IsChecked = (mask & OverlayWindow.ItemCpuPower) != 0;
            OverlayItemCpuUsage.IsChecked = (mask & OverlayWindow.ItemCpuUsage) != 0;
            OverlayItemCpuMemory.IsChecked = (mask & OverlayWindow.ItemCpuMemory) != 0;
            OverlayItemGpuTemp.IsChecked = (mask & OverlayWindow.ItemGpuTemp) != 0;
            OverlayItemGpuFreq.IsChecked = (mask & OverlayWindow.ItemGpuFreq) != 0;
            OverlayItemGpuRpm.IsChecked = (mask & OverlayWindow.ItemGpuRpm) != 0;
            OverlayItemGpuDuty.IsChecked = (mask & OverlayWindow.ItemGpuDuty) != 0;
            OverlayItemGpuPower.IsChecked = (mask & OverlayWindow.ItemGpuPower) != 0;
            OverlayItemGpuUsage.IsChecked = (mask & OverlayWindow.ItemGpuUsage) != 0;
            OverlayItemGpuMemory.IsChecked = (mask & OverlayWindow.ItemGpuMemory) != 0;
            OverlayItemBattery.IsChecked = (mask & OverlayWindow.ItemBattery) != 0;
        }
        catch
        {
        }
        finally
        {
            _overlaySyncing = false;
        }
    }

    private int SelectedItemMask()
    {
        int mask = 0;
        if (OverlayItemCpuTemp.IsChecked == true) mask |= OverlayWindow.ItemCpuTemp;
        if (OverlayItemCpuFreq.IsChecked == true) mask |= OverlayWindow.ItemCpuFreq;
        if (OverlayItemCpuRpm.IsChecked == true) mask |= OverlayWindow.ItemCpuRpm;
        if (OverlayItemCpuDuty.IsChecked == true) mask |= OverlayWindow.ItemCpuDuty;
        if (OverlayItemCpuPower.IsChecked == true) mask |= OverlayWindow.ItemCpuPower;
        if (OverlayItemCpuUsage.IsChecked == true) mask |= OverlayWindow.ItemCpuUsage;
        if (OverlayItemCpuMemory.IsChecked == true) mask |= OverlayWindow.ItemCpuMemory;
        if (OverlayItemGpuTemp.IsChecked == true) mask |= OverlayWindow.ItemGpuTemp;
        if (OverlayItemGpuFreq.IsChecked == true) mask |= OverlayWindow.ItemGpuFreq;
        if (OverlayItemGpuRpm.IsChecked == true) mask |= OverlayWindow.ItemGpuRpm;
        if (OverlayItemGpuDuty.IsChecked == true) mask |= OverlayWindow.ItemGpuDuty;
        if (OverlayItemGpuPower.IsChecked == true) mask |= OverlayWindow.ItemGpuPower;
        if (OverlayItemGpuUsage.IsChecked == true) mask |= OverlayWindow.ItemGpuUsage;
        if (OverlayItemGpuMemory.IsChecked == true) mask |= OverlayWindow.ItemGpuMemory;
        if (OverlayItemBattery.IsChecked == true) mask |= OverlayWindow.ItemBattery;
        return mask;
    }

    private void OverlayItem_Click(object sender, RoutedEventArgs e)
    {
        if (_overlaySyncing)
        {
            return;
        }
        int mask = SelectedItemMask();
        MROToolkit.AppConfig.Set("overlay_items", mask | OverlayWindow.ItemsMarker);
        _owner?.ApplyOverlayItems(mask);
    }

    /// <summary>悬浮窗那边点了切换：把勾选和档位一起拉回来，避免界面与实际显示不一致。</summary>
    private void OnOverlayItemMaskChanged(int mask)
    {
        try
        {
            ApplyItemChecks(mask);
            int preset = OverlayWindow.NearestPreset(mask);
            _overlaySyncing = true;
            try
            {
                foreach (ComboBoxItem item in OverlayModeCombo.Items)
                {
                    if (string.Equals(item.Tag as string, preset.ToString(), StringComparison.Ordinal))
                    {
                        OverlayModeCombo.SelectedItem = item;
                        break;
                    }
                }
            }
            finally
            {
                _overlaySyncing = false;
            }
        }
        catch
        {
        }
    }

    private void OverlayOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityText != null)
        {
            OverlayOpacityText.Text = ((int)Math.Round(e.NewValue)) + "%";
        }
        ApplyOverlayValues();
    }

    private void OverlayInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        ApplyOverlayValues();
    }

    private void OverlayToggle_Click(object sender, RoutedEventArgs e)
    {
        _owner.ToggleOverlayFromSettings();
        Status(WpfStrings.OverlayStateToggled);
    }

    private void OverlaySingleLine_Click(object sender, RoutedEventArgs e)
    {
        _owner?.SetOverlaySingleLine(OverlaySingleLineCheck.IsChecked == true);
    }

    private void OverlayLock_Click(object sender, RoutedEventArgs e)
    {
        bool locked = OverlayLockCheck.IsChecked == true;
        _owner?.SetOverlayLockedFromSettings(locked);
		Status(locked ? WpfStrings.SettingsOverlayLocked : WpfStrings.SettingsOverlayUnlocked);
    }

    private void OverlayReset_Click(object sender, RoutedEventArgs e)
    {
        ApplyOverlayValues(resetPosition: true);
        Status(WpfStrings.OverlayPositionReset);
    }

    private void LoadState()
    {
        _syncing = true;
        DarkButton.IsChecked = _owner.IsDark;
        LightButton.IsChecked = !_owner.IsDark;
        FollowSystemCheck.IsChecked = AppConfig.Is("ui_theme_follow_system");
        StartupCheck.IsChecked = Startup.IsScheduled();
        EfficiencyCard.Visibility = BackgroundEfficiency.Available ? Visibility.Visible : Visibility.Collapsed;
        EfficiencyTitle.Text = WpfStrings.SettingsBackgroundEfficiencyMode;
        EfficiencyHint.Text = WpfStrings.SettingsEfficiencyHint;
        EfficiencyCheck.IsChecked = BackgroundEfficiency.Enabled;
        WaterCoolingCheck.IsChecked = AppConfig.Is("force_liquid_cooling_menu");
        TraySensorTooltipCheck.IsChecked = _owner.WideTraySensorEnabled;
        AboutVersionText.Text = "MROToolkit " + MROToolkit.Desktop.Services.WpfBackend.ReleaseLabel;
        CheckUpdatesCheck.IsChecked = MROToolkit.Update.UpdateChecker.AutoCheckEnabled;

        string language = AppConfig.GetString("language") ?? "zh-CN";
        LanguageCombo.SelectedIndex = language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        string level = AppConfig.GetString("log_level") ?? "error";
        LogLevelCombo.SelectedIndex = level switch
        {
            "off" => 0,
            "all" => 2,
            _ => 1
        };

        foreach (ComboBox combo in new[] { IgpuCombo, StripCombo, LogoCombo })
        {
            string value = AppConfig.GetString((string)combo.Tag) ?? "auto";
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, value, StringComparison.OrdinalIgnoreCase)) ?? combo.Items[0];
        }
        InitLogoChannelChoices();

        string? accentText = AppConfig.GetString("ui_accent_color");
        if (!string.IsNullOrWhiteSpace(accentText))
        {
            try
            {
                ApplyAccent((Color)ColorConverter.ConvertFromString(accentText), save: false);
            }
            catch
            {
            }
        }
        string iconMode = AppTheme.IconMode;
        IconColorModeCombo.SelectedItem = IconColorModeCombo.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, iconMode, StringComparison.OrdinalIgnoreCase))
            ?? IconColorModeCombo.Items[0];
        UpdateIconColorControls();
        try
        {
            Color iconColor = (Color)ColorConverter.ConvertFromString(
                AppConfig.GetString("ui_icon_color")
                ?? AppConfig.GetString("ui_accent_color")
                ?? "#3B82F6");
            IconColorSwatch.Background = new SolidColorBrush(iconColor);
        }
        catch
        {
        }

        RefreshOfficialConsole();
        RefreshPawnIO();
        BackgroundOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_bg_opacity", 100), 0, 100);
        BackgroundScrimSlider.Value = Math.Clamp(AppConfig.Get("ui_bg_scrim", 35), 0, 100);
        BackgroundBlurSlider.Value = Math.Clamp(AppConfig.Get("ui_bg_blur", OriginalStyleWindow.DefaultBackgroundBlur), 0, 40);
        BackgroundOpacityText.Text = (int)BackgroundOpacitySlider.Value + "%";
        BackgroundScrimText.Text = (int)BackgroundScrimSlider.Value + "%";
        BackgroundBlurText.Text = ((int)BackgroundBlurSlider.Value).ToString();
        WideBackgroundOpacitySlider.Value = Math.Clamp(AppConfig.Get("wide_bg_opacity", 100), 0, 100);
        WideBackgroundOpacityText.Text = (int)WideBackgroundOpacitySlider.Value + "%";
        WideBackgroundBlurSlider.Value = Math.Clamp(AppConfig.Get("wide_bg_blur", OriginalStyleWindow.DefaultBackgroundBlur), 0, 40);
        WideBackgroundBlurText.Text = ((int)WideBackgroundBlurSlider.Value).ToString();
        WideBackgroundScrimSlider.Value = MainWindow.WideBackgroundScrimPercent;
        WideBackgroundScrimText.Text = (int)WideBackgroundScrimSlider.Value + "%";
        RefreshBackgroundPathText();
        RefreshWideBackgroundPathText();
        DockOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_dock_opacity", 40), 0, 100);
        DockOpacityText.Text = (int)DockOpacitySlider.Value + "%";
        CardOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_card_opacity", 40), 0, 100);
        CardOpacityText.Text = (int)CardOpacitySlider.Value + "%";
        ButtonOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_button_opacity", 60), 0, 100);
        ButtonOpacityText.Text = (int)ButtonOpacitySlider.Value + "%";
        CheckUpdateButton.Visibility = MROToolkit.Desktop.Services.UpdatePolicy.TemporarilyHidden
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (FeedbackButtonsPanel != null)
        {
            FeedbackButtonsPanel.Visibility = AppConfig.Is("ui_show_privacy_feedback")
                ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ControlModeCard != null)
        {
            // 门控结论由后端给出（固定 TongfangEC / 非同一律不支持），这里只做绑定。
            ControlModeCard.Visibility = WpfBackend.ShowControlModeCard ? Visibility.Visible : Visibility.Collapsed;
            // 导入 / 移除 GCU 只给提供 TongfangGCU 的机型。
            if (GcuPackagePanel != null)
            {
                GcuPackagePanel.Visibility = WpfBackend.SupportsGcuControlMode ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        if (ControlModeCombo != null && !_controlModeSwitching)
        {
            RefreshControlModeSelection();
        }
        if (PerfOnBatteryCheck != null)
        {
            PerfOnBatteryCheck.IsChecked = AppConfig.Is("perf_allow_on_battery");
        }
        LoadCustomButtonAction();
        _syncing = false;
        if (TrayCustomExpandCheck != null)
        {
            TrayCustomExpandCheck.Content = WpfStrings.SettingsExpandCustomProfiles;
            TrayCustomExpandCheck.IsChecked = TrayMenuConfig.ExpandCustom;
        }
        BuildTrayMenuOptions();
    }

    private void BuildTrayMenuOptions()
    {
        if (TrayMenuPanel == null) return;
        TrayMenuPanel.Children.Clear();
        HashSet<string> enabled = _owner.Services != null ? _owner.Services.TrayMenu.LoadEnabled() : TrayMenuConfig.Load();
        foreach ((string key, string label) in TrayMenuConfig.Catalog)
        {
            CheckBox box = new()
            {
                Content = label,
                IsChecked = enabled.Contains(key),
                Tag = key,
                Margin = new Thickness(0, 0, 14, 8)
            };
            box.Click += (_, _) =>
            {
                List<string> selected = new();
                foreach (object child in TrayMenuPanel.Children)
                {
                    if (child is CheckBox item && item.IsChecked == true && item.Tag is string itemKey)
                    {
                        selected.Add(itemKey);
                    }
                }
                if (_owner.Services != null) { _owner.Services.TrayMenu.SaveEnabled(selected); } else { TrayMenuConfig.Save(selected); }
                _owner.WideRefreshTrayMenu();
                Status(WpfStrings.TraySaved);
            };
            TrayMenuPanel.Children.Add(box);
        }
    }

    private void LoadCustomButtonAction()
    {
        _syncing = true;
        try
        {
            // 判据在 WpfBackend：同方家族（含 NUC/UMI）都提供改绑，固件没有独立性能键的机型不显示。
            bool eligible = MROToolkit.Desktop.Services.WpfBackend.PerformanceKeyRebindVisible;
            CustomButtonCard.Visibility = eligible ? Visibility.Visible : Visibility.Collapsed;
            if (!eligible)
            {
                return;
            }
            string action = AppConfig.GetString("perf_key_action") ?? "mode";
            int actionIndex = 0;
            for (int i = 0; i < CustomButtonActionCombo.Items.Count; i++)
            {
                if (CustomButtonActionCombo.Items[i] is ComboBoxItem item
                    && string.Equals(item.Tag as string, action, StringComparison.OrdinalIgnoreCase))
                {
                    actionIndex = i;
                    break;
                }
            }
            CustomButtonActionCombo.SelectedIndex = actionIndex;
            CustomButtonQuickRow.Visibility = action == "quick" ? Visibility.Visible : Visibility.Collapsed;
            CustomButtonAppRow.Visibility = action == "app" ? Visibility.Visible : Visibility.Collapsed;
            UpdateCustomButtonAppPath();

            CustomButtonQuickCombo.Items.Clear();
            string savedKey = AppConfig.GetString("perf_key_quick") ?? "fanboost";
            int quickIndex = 0;
            int i2 = 0;
            foreach (QuickSwitchItem item in QuickSwitchService.CustomButtonQuickItems())
            {
                if (string.Equals(item.Key, "cpuadvperf", StringComparison.OrdinalIgnoreCase)
                    && _owner.CurrentBackend?.SupportsQuick(item.Key) != true)
                {
                    continue;
                }
                CustomButtonQuickCombo.Items.Add(new ComboBoxItem { Content = item.Label, Tag = item.Key });
                if (string.Equals(item.Key, savedKey, StringComparison.OrdinalIgnoreCase))
                {
                    quickIndex = i2;
                }
                i2++;
            }
            if (CustomButtonQuickCombo.Items.Count > 0)
            {
                CustomButtonQuickCombo.SelectedIndex = quickIndex;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void CustomButtonAction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        string action = (CustomButtonActionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "mode";
        AppConfig.Set("perf_key_action", action);
        if (action == "quick" && string.IsNullOrWhiteSpace(AppConfig.GetString("perf_key_quick")))
        {
            AppConfig.Set("perf_key_quick", "fanboost");
        }
        AppConfig.Flush();
        CustomButtonQuickRow.Visibility = action == "quick" ? Visibility.Visible : Visibility.Collapsed;
        CustomButtonAppRow.Visibility = action == "app" ? Visibility.Visible : Visibility.Collapsed;
        UpdateCustomButtonAppPath();
    }

    private void UpdateCustomButtonAppPath()
    {
        string path = AppConfig.GetString("perf_key_app") ?? "";
        CustomButtonAppPath.Text = string.IsNullOrWhiteSpace(path) ? WpfStrings.SettingsAppNotSelected : path;
        CustomButtonAppPath.ToolTip = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private void CustomButtonChooseApp_Click(object sender, RoutedEventArgs e)
    {
        if (AppLauncherService.PickAndRemember(WpfStrings.SettingsPickPerformanceKeyApp))
        {
            UpdateCustomButtonAppPath();
        }
    }

    private void CustomButtonQuick_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (CustomButtonQuickCombo.SelectedItem is ComboBoxItem item && item.Tag is string key)
        {
            AppConfig.Set("perf_key_quick", key);
            AppConfig.Flush();
        }
    }

    private void RestartApplicationForControlMode()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe",
                    "/c timeout /t 2 >nul & start \"\" \"" + exe + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                });
            }
        }
        catch
        {
        }
        Application.Current.Shutdown();
    }

    private void OpenUserConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = MROToolkit.SettingsBackup.RoamingDirectory;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status(WpfStrings.SettingsOpenUserConfigFolderFailed + ex.Message);
        }
    }

    private void PerfOnBattery_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("perf_allow_on_battery", PerfOnBatteryCheck.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        _owner?.ReloadCapabilities();
    }

    private async void ImportGcu_Click(object sender, RoutedEventArgs e)
    {
        if (ImportGcuButton != null)
        {
            ImportGcuButton.IsEnabled = false;
        }
        try
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = WpfStrings.SettingsGcuImporting;
            }
            using SettingsOwnerWindow owner = new(DialogOwner() ?? _owner);
            // 手动点「导入 GCU 包」：直接进选包流程，不再多弹一层确认。
            await GcuPackageImport.OfferAsync(owner, askConfirm: false);
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = WpfStrings.ControlModeImportFinishedHint;
            }
        }
        catch (Exception ex)
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = WpfStrings.SettingsGcuImportFailed + ex.Message;
            }
        }
        finally
        {
            if (ImportGcuButton != null)
            {
                ImportGcuButton.IsEnabled = true;
            }
        }
    }

    private async void RemoveGcu_Click(object sender, RoutedEventArgs e)
    {
        if (RemoveGcuButton != null)
        {
            RemoveGcuButton.IsEnabled = false;
        }
        try
        {
            using SettingsOwnerWindow owner = new(DialogOwner() ?? _owner);
            (bool Ok, string Detail) result = await GcuPackageRemoval.RemoveAsync(owner);
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = result.Detail.Replace(Environment.NewLine, " · ");
            }
            if (result.Ok)
            {
                Status(WpfStrings.ControlModeRemovedSuggestion);
            }
        }
        catch (Exception ex)
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = WpfStrings.SettingsGcuRemoveFailed + ex.Message;
            }
        }
        finally
        {
            if (RemoveGcuButton != null)
            {
                RemoveGcuButton.IsEnabled = true;
            }
        }
    }

    /// <summary>把 WPF 窗口句柄包成 WinForms 弹窗所需的 owner。</summary>
    private sealed class SettingsOwnerWindow : System.Windows.Forms.IWin32Window, IDisposable
    {
        private readonly WindowInteropHelper _helper;

        public SettingsOwnerWindow(Window window)
        {
            _helper = new WindowInteropHelper(window);
        }

        public nint Handle => _helper.Handle;

        public void Dispose()
        {
        }
    }

    private async void ControlMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _controlModeSwitching || !WpfBackend.ShowControlModeCard
            || ControlModeCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string modeName = item.Tag as string ?? string.Empty;
        bool ecMode = string.Equals(modeName, "TongfangEC", StringComparison.OrdinalIgnoreCase);
        _controlModeSwitching = true;
        ControlModeCombo.IsEnabled = false;
        GcuPackagePanel.IsEnabled = false;
        try
        {
            string prompt = ecMode
                ? WpfStrings.ControlModeSwitchToEcPrompt
                : WpfStrings.ControlModeSwitchToGcuPrompt;
            if (ShowConfirm(prompt, WpfStrings.SettingsControlModeTitle,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!ecMode && !WpfBackend.IsGcuServiceInstalled)
            {
                await _owner.AskGcuOrEcOnStartupAsync(askOnce: false);
                if (!WpfBackend.IsGcuServiceInstalled)
                {
                    Status(WpfStrings.ControlModeInstallGcuRequired);
                    return;
                }
            }

            ControlModeStatus.Text = ecMode
                ? WpfStrings.SettingsStoppingGCUServices
                : WpfStrings.SettingsStartingGCUServices;
            ControlModeProgress.IsIndeterminate = true;
            ControlModeProgress.Visibility = Visibility.Visible;

            (bool Ok, string Detail) result = await WpfBackend.SetControlModeAsync(modeName);
            if (!result.Ok)
            {
                Status(result.Detail);
                return;
            }
        }
        finally
        {
            ControlModeProgress.IsIndeterminate = false;
            ControlModeProgress.Visibility = Visibility.Collapsed;
            RefreshControlModeSelection();
            GcuPackagePanel.IsEnabled = true;
            ControlModeCombo.IsEnabled = true;
            _controlModeSwitching = false;
        }

        Status(WpfStrings.SettingsControlModeChangedRestarting);
        RestartApplicationForControlMode();
    }

    private void RefreshControlModeSelection()
    {
        bool ecMode = WpfBackend.EcModeActive;
        ControlModeCombo.SelectedIndex = ecMode ? 1 : 0;
        ControlModeStatus.Text = ecMode
            ? string.Format(WpfStrings.ControlModeCurrentFormat, WpfStrings.ControlModeTongfangEc)
            : string.Format(WpfStrings.ControlModeCurrentFormat, WpfStrings.ControlModeTongfangGcu);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_controlModeSwitching)
        {
            e.Cancel = true;
        }
    }

    private void TrayCustomExpand_Click(object sender, RoutedEventArgs e)
    {
        TrayMenuConfig.SetExpandCustom(TrayCustomExpandCheck.IsChecked == true);
        _owner.WideRefreshTrayMenu();
        Status(WpfStrings.TraySaved);
    }

    private void Dark_Click(object sender, RoutedEventArgs e)
    {
        DarkButton.IsChecked = true;
        LightButton.IsChecked = false;
        FollowSystemCheck.IsChecked = false;
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Set("ui_dark_theme", 1);
        AppConfig.Flush();
        _owner.ApplyThemeFromSettings(true);
        ApplyDarkTitleBar();
    }

    private void Light_Click(object sender, RoutedEventArgs e)
    {
        LightButton.IsChecked = true;
        DarkButton.IsChecked = false;
        FollowSystemCheck.IsChecked = false;
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Set("ui_dark_theme", 0);
        AppConfig.Flush();
        _owner.ApplyThemeFromSettings(false);
        ApplyDarkTitleBar();
    }

    private void FollowSystem_Click(object sender, RoutedEventArgs e)
    {
        bool on = FollowSystemCheck.IsChecked == true;
        AppConfig.Set("ui_theme_follow_system", on ? 1 : 0);
        if (on)
        {
            bool systemDark = IsSystemDarkTheme();
            _owner.ApplyThemeFromSettings(systemDark);
            DarkButton.IsChecked = systemDark;
            LightButton.IsChecked = !systemDark;
            ApplyDarkTitleBar();
        }
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return value is int i && i == 0;
        }
        catch
        {
            return true;
        }
    }

    private void PickAccent_Click(object sender, RoutedEventArgs e)
    {
        using System.Windows.Forms.ColorDialog dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).R,
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).G,
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).B)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }
        ApplyAccent(Color.FromArgb(dialog.Color.A, dialog.Color.R, dialog.Color.G, dialog.Color.B), save: true);
        Status(WpfStrings.AccentSaved);
    }

    private void DefaultAccent_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("ui_accent_color", "");
        ApplyAccent(Color.FromRgb(59, 130, 246), save: false);
        Status(WpfStrings.AccentReset);
    }

    private void IconColorMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || IconColorModeCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        AppTheme.SetIconMode(item.Tag as string ?? "default");
        UpdateIconColorControls();
        Status(WpfStrings.SettingsIconColorSaved);
    }

    private void UpdateIconColorControls()
    {
        PickIconColorButton.IsEnabled = AppTheme.UsesCustomIcon;
        IconColorSwatch.Opacity = AppTheme.UsesCustomIcon ? 1 : 0.4;
    }

    private void PickIconColor_Click(object sender, RoutedEventArgs e)
    {
        Color current = IconColorSwatch.Background is SolidColorBrush brush
            ? brush.Color : Color.FromRgb(59, 130, 246);
        using System.Windows.Forms.ColorDialog dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(current.R, current.G, current.B)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }
        Color color = Color.FromArgb(255, dialog.Color.R, dialog.Color.G, dialog.Color.B);
        IconColorSwatch.Background = new SolidColorBrush(color);
        AppTheme.SetIconColor(color);
        Status(WpfStrings.SettingsIconColorSaved);
    }

    private void ApplyAccent(Color color, bool save)
    {
        AppTheme.ApplyAccent(color);
        AccentSwatch.Background = new SolidColorBrush(color);
        if (save)
        {
            AppConfig.Set("ui_accent_color", "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"));
        }
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LanguageCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        AppConfig.Set("language", item.Tag as string ?? "zh-CN");
        AppConfig.Flush();
        // 立即同步 GCU 悬浮窗语言；MRT 自身界面仍按提示重启生效。
        _owner.SyncGcuLanguage(item.Tag as string ?? "zh-CN");
        MessageBoxResult restart = ShowConfirm(
            WpfStrings.LanguageRestartPrompt,
            WpfStrings.LanguageRestartTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (restart == MessageBoxResult.Yes)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    Process.Start(new ProcessStartInfo(
                        "cmd.exe",
                        "/c timeout /t 2 >nul & start \"\" \"" + exe + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
            }
            catch
            {
            }
            Application.Current.Shutdown();
        }
        else
        {
            Status(WpfStrings.LanguageSaved);
        }
    }

    private void LogLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LogLevelCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        AppConfig.Set("log_level", item.Tag as string ?? "error");
        Status(WpfStrings.LogLevelSaved);
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = CheckUpdatesCheck.IsChecked == true;
        AppConfig.Set("check_updates", enabled ? 1 : 0);
        AppConfig.Flush();
        Status(enabled ? WpfStrings.SettingsStartupUpdateChecksEnabled : WpfStrings.SettingsStartupUpdateChecksDisabled);
    }

    private void Efficiency_Click(object sender, RoutedEventArgs e)
    {
        if (!_syncing) BackgroundEfficiency.SetEnabled(EfficiencyCheck.IsChecked == true);
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        bool on = StartupCheck.IsChecked == true;
        try
        {
            bool ok = on ? Startup.Schedule() : Startup.UnSchedule();
            if (!ok)
            {
                StartupCheck.IsChecked = !on;
                Status(WpfStrings.StartupSettingFailed);
                return;
            }
            AppConfig.Set("startup_enabled", on ? 1 : 0);
            Status(on ? WpfStrings.StartupEnabled : WpfStrings.StartupDisabled);
        }
        catch (Exception ex)
        {
            StartupCheck.IsChecked = !on;
            Status(WpfStrings.StartupSettingExceptionPrefix + ex.Message);
        }
    }

    private void WaterCooling_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("force_liquid_cooling_menu", WaterCoolingCheck.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        _owner.ApplyUiVisibilityFromConfig();
        Status(WpfStrings.LiquidMenuSaved);
    }

    private void Correction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || sender is not ComboBox { Tag: string key, SelectedItem: ComboBoxItem { Tag: string value } item }) return;
        AppConfig.Set(key, value);
        AppConfig.Flush();
        _owner.ApplyUiVisibilityFromConfig();
        string prefix = key switch
        {
            "igpu_only_ui" => WpfStrings.IgpuModeDisplayPrefix,
            "light_strip_ui" => WpfStrings.LightStripRowPrefix,
            _ => WpfStrings.LogoRowPrefix
        };
        Status(prefix + item.Content);
    }

    private void InitLogoChannelChoices()
    {
        LogoChannelTitle.Text = WpfStrings.SettingsLogoLightChannel;
        int current = AppConfig.Get("logo_channel", 0);
        if (current != 0 && current != 1 && current != 2)
        {
            // 3（试运行）这类只给排查用的值不该出现在常规配置里，读到时归零并写回。
            current = 0;
            AppConfig.Set("logo_channel", 0);
            AppConfig.Flush();
        }
        (string label, int value)[] options = new (string, int)[]
        {
            (WpfStrings.SettingsAutoPerDeclaration, 0),
            (WpfStrings.SettingsECLidLogo, 2),
            (WpfStrings.SettingsUSBHIDLogo, 1)
        };
        _logoChannelOptions = options;
        _logoChannelSyncing = true;
        try
        {
            LogoChannelCombo.Items.Clear();
            foreach ((string label, int value) in options)
            {
                LogoChannelCombo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }
            int index = Array.FindIndex(options, o => o.value == current);
            LogoChannelCombo.SelectedIndex = index < 0 ? 0 : index;
        }
        finally
        {
            _logoChannelSyncing = false;
        }
        RefreshLogoChannelHint();
    }

    private void RefreshLogoChannelHint()
    {
        int current = AppConfig.Get("logo_channel", 0);
        string hint = current switch
        {
            2 => WpfStrings.SettingsLogoEcHint,
            1 => WpfStrings.SettingsLogoHidHint,
            _ => WpfStrings.SettingsLogoAutoHint
        };
        LogoChannelHint.Text = hint;
    }

    private void LogoChannel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_logoChannelSyncing || LogoChannelCombo.SelectedItem is not ComboBoxItem item || item.Tag is not int value)
        {
            return;
        }
        AppConfig.Set("logo_channel", value);
        AppConfig.Flush();
        _owner.RefreshKeyboardTypeUi();
        _owner.ApplyUiVisibilityFromConfig();
        RefreshLogoChannelHint();
        Status(WpfStrings.SettingsLogoChannelPrefix + (item.Content?.ToString() ?? value.ToString()));
    }

    private void RefreshBackgroundPathText()
    {
        string path = AppConfig.GetString("ui_bg_image") ?? "";
        BackgroundPathText.Text = !System.IO.File.Exists(path)
            ? OriginalStyleWindow.DefaultMiniBackgroundFileName
            : System.IO.Path.GetFileName(path);
    }

    private void CardOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || CardOpacityText == null) return;
        int value = (int)Math.Round(e.NewValue);
        CardOpacityText.Text = value + "%";
        AppConfig.Set("ui_card_opacity", value);
        AppConfig.Flush();
        AppTheme.ApplyCardOpacity();
    }

    private void ButtonOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || ButtonOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        ButtonOpacityText.Text = value + "%";
        AppConfig.Set("ui_button_opacity", value);
        AppConfig.Flush();
        _owner.ApplyButtonOpacity();
    }

    private void DockOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || DockOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        DockOpacityText.Text = value + "%";
        AppConfig.Set("ui_dock_opacity", value);
        AppConfig.Flush();
        _owner.ApplyDockOpacity();
    }

    private void BackgroundOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundOpacityText.Text = value + "%";
        AppConfig.Set("ui_bg_opacity", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void BackgroundBlur_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundBlurText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundBlurText.Text = value.ToString();
        AppConfig.Set("ui_bg_blur", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void BackgroundScrim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundScrimText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundScrimText.Text = value + "%";
        AppConfig.Set("ui_bg_scrim", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void RefreshWideBackgroundPathText()
    {
        string path = AppConfig.GetString("wide_bg_image") ?? "";
        WideBackgroundPathText.Text = !System.IO.File.Exists(path)
            ? MainWindow.DefaultWideBackgroundFileName
            : System.IO.Path.GetFileName(path);
    }

    private void PickWideBackground_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Filter = WpfStrings.ImageFileFilter,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        AppConfig.Set("wide_bg_image", dialog.FileName);
        AppConfig.Set("wide_bg_enabled", 1);
        AppConfig.Flush();
        RefreshWideBackgroundPathText();
        _owner.RefreshWideBackground();
        Status(WpfStrings.WideBackgroundAppliedPrefix + System.IO.Path.GetFileName(dialog.FileName));
    }

    private void ClearWideBackground_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("wide_bg_image", "");
        AppConfig.Set("wide_bg_enabled", 0);
        AppConfig.Flush();
        RefreshWideBackgroundPathText();
        _owner.RefreshWideBackground();
        Status(WpfStrings.WideBackgroundCleared);
    }

    private void WideBackgroundOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || WideBackgroundOpacityText == null) return;
        int value = (int)Math.Round(e.NewValue);
        WideBackgroundOpacityText.Text = value + "%";
        AppConfig.Set("wide_bg_opacity", value);
        AppConfig.Flush();
        _owner.RefreshWideBackground();
    }

    private void WideBackgroundBlur_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || WideBackgroundBlurText == null) return;
        int value = (int)Math.Round(e.NewValue);
        WideBackgroundBlurText.Text = value.ToString();
        AppConfig.Set("wide_bg_blur", value);
        AppConfig.Flush();
        _owner.RefreshWideBackground();
    }

    private void WideBackgroundScrim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || WideBackgroundScrimText == null) return;
        int value = (int)Math.Round(e.NewValue);
        WideBackgroundScrimText.Text = value + "%";
        AppConfig.Set("wide_bg_scrim", value);
        _owner.RefreshWideBackgroundScrim();
    }

    private void ResetAppearanceSlider_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key })
        {
            return;
        }
        switch (key)
        {
            case "ui_mica_tint":
                MicaTintSlider.Value = WindowBackdrop.DefaultTint;
                break;
            case "ui_dock_opacity":
                DockOpacitySlider.Value = 40;
                break;
            case "ui_card_opacity":
                CardOpacitySlider.Value = 40;
                break;
            case "ui_button_opacity":
                ButtonOpacitySlider.Value = 60;
                break;
            case "ui_bg_opacity":
                BackgroundOpacitySlider.Value = 100;
                break;
            case "ui_bg_blur":
                BackgroundBlurSlider.Value = OriginalStyleWindow.DefaultBackgroundBlur;
                break;
            case "ui_bg_scrim":
                BackgroundScrimSlider.Value = 35;
                break;
            case "wide_bg_opacity":
                WideBackgroundOpacitySlider.Value = 100;
                break;
            case "wide_bg_blur":
                WideBackgroundBlurSlider.Value = OriginalStyleWindow.DefaultBackgroundBlur;
                break;
            case "wide_bg_scrim":
                WideBackgroundScrimSlider.Value = 35;
                break;
        }
        AppConfig.Flush();
        Status(WpfStrings.L("已恢复默认外观参数。", "Appearance setting reset to default."));
    }

    private void PickBackground_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Filter = WpfStrings.ImageFileFilter,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        AppConfig.Set("ui_bg_image", dialog.FileName);
        AppConfig.Flush();
        RefreshBackgroundPathText();
        _owner.ReloadBackgroundImage();
        _owner.SetBackgroundFromSettings(true);
        Status(WpfStrings.BackgroundAppliedPrefix + System.IO.Path.GetFileName(dialog.FileName));
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("ui_bg_image", "");
        AppConfig.Flush();
        RefreshBackgroundPathText();
        _owner.ReloadBackgroundImage();
        _owner.SetBackgroundFromSettings(false);
        Status(WpfStrings.BackgroundCleared);
    }

    private void RefreshOfficialConsole()
    {
        bool canDetect = OfficialConsoleIsolation.CanDetect;
        OfficialConsolePanel.Visibility = canDetect ? Visibility.Visible : Visibility.Collapsed;
        if (!canDetect) return;

        var status = OfficialConsoleIsolation.GetStatus();
        _isolated = status.Isolated;
        IsolationButton.Visibility = OfficialConsoleIsolation.Available ? Visibility.Visible : Visibility.Collapsed;
        IsolationButton.IsEnabled = status.GcuServicesInstalled;
        string uiStatus = WpfStrings.Get(!status.OfficialUiDetected ? "OfficialUiNotDetected"
            : status.OfficialUiIsolated ? "OfficialUiIsolated" : "OfficialUiNotIsolated");

        if (status.IsEcMode)
        {
            string gcuStatus = WpfStrings.Get(!status.GcuServicesInstalled ? "OfficialGcuNotDetected"
                : status.GcuServicesDisabled switch
                {
                    true => "OfficialGcuDisabled",
                    false => "OfficialGcuEnabled",
                    null => "OfficialGcuStatusUnavailable"
                });
            OfficialStatus.Text = string.Format(WpfStrings.Get("OfficialEcStatusFormat"), gcuStatus, uiStatus);
            IsolationButton.Content = _isolated ? WpfStrings.CancelIsolation
                : WpfStrings.Get("OfficialTakeover");
        }
        else
        {
            OfficialStatus.Text = uiStatus;
            IsolationButton.Content = _isolated ? WpfStrings.CancelIsolation : WpfStrings.IsolateOfficial;
        }
    }

    private async void Isolation_Click(object sender, RoutedEventArgs e)
    {
        if (!OfficialConsoleIsolation.CanIsolate) return;
        IsolationButton.IsEnabled = false;
        try
        {
            var result = await OfficialConsoleIsolation.SetIsolationAsync(!_isolated);
            Status(result.Message);
            RefreshOfficialConsole();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.IsolationFailed + ex.Message);
        }
        finally
        {
            IsolationButton.IsEnabled = OfficialConsoleIsolation.CanIsolate;
        }
    }

    private void OpenPawnWebsite_Click(object sender, RoutedEventArgs e) => OpenExternalUrl("https://pawnio.eu/");

    private void RefreshPawnIO()
    {
        (bool Installed, string Version) status = WpfBackend.PawnIoStatus();
        PawnStatus.Text = status.Installed
            ? WpfStrings.PawnDriverInstalled + (string.IsNullOrWhiteSpace(status.Version) ? "" : " (" + status.Version + ")")
            : WpfStrings.PawnDriverNotInstalled;
    }

    private async void ReinstallPawnIO_Click(object sender, RoutedEventArgs e)
    {
        ReinstallPawnButton.IsEnabled = false;
        try
        {
            int code = await WpfBackend.PawnIoInstallAsync();
            Status(code switch
            {
                0 => WpfStrings.PawnInstallDone,
                3010 => WpfStrings.SettingsPawnRestartRequired,
                _ => WpfStrings.PawnInstallFailed + WpfStrings.PawnInstallReturn + code
            });
            RefreshPawnIO();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.PawnInstallFailed + ex.Message);
        }
        finally
        {
            ReinstallPawnButton.IsEnabled = true;
        }
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new SaveFileDialog
        {
            Title = WpfStrings.SettingsWindow_xaml_Title,
            Filter = WpfStrings.ZipFileFilter,
            DefaultExt = "zip",
            FileName = SettingsBackup.BuildFileName(DateTime.Now),
            InitialDirectory = SettingsBackup.ResolveDefaultDirectory()
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        try
        {
            SettingsBackupExportResult result = SettingsBackup.Export(dialog.FileName, DateTime.Now);
            Status(WpfStrings.BackupExportedPrefix + result.Included.Count + WpfStrings.BackupExportedSuffix);
        }
        catch (Exception ex)
        {
            Status(WpfStrings.ExportFailedPrefix + ex.Message);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Title = WpfStrings.SettingsWindow_xaml_Title_2,
            Filter = WpfStrings.ZipFileFilter,
            InitialDirectory = SettingsBackup.ResolveDefaultDirectory()
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        if (ShowConfirm(WpfStrings.SettingsWindow_xaml_MessageBoxShowthis, "MROToolkit",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            SettingsBackup.Import(dialog.FileName, DateTime.Now);
            Status(WpfStrings.SettingsImported);
        }
        catch (Exception ex)
        {
            Status(WpfStrings.ImportFailedPrefix + ex.Message);
        }
    }

    private void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (MROToolkit.Desktop.Services.UpdatePolicy.TemporarilyHidden)
        {
            Status(WpfStrings.OnlineUpdateDisabled);
            return;
        }
        ShowOwnedDialog(new UpdateWindow());
    }

    private void TraySensorTooltip_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        _owner.WideSetTraySensorEnabled(TraySensorTooltipCheck.IsChecked == true);
        Status(TraySensorTooltipCheck.IsChecked == true
            ? WpfStrings.TraySensorOn
            : WpfStrings.TraySensorOff);
    }

    private void OpenRepository_Click(object sender, RoutedEventArgs e) => OpenExternalUrl(MROToolkit.Update.UpdateChecker.RepositoryUrl);

    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LinkOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowOwnedDialog(new FeedbackWindow(_owner));
        }
        catch (Exception ex)
        {
            Status(WpfStrings.FeedbackOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenIssues_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/LiangyuLu-lly/L-Mechrevo/issues")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LinkOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowOwnedDialog(new LicensesWindow());
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LicenseOpenFailedPrefix + ex.Message);
        }
    }

    private void RemoveMinMaxButtons()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        const int GWL_STYLE = -16;
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        long value = style.ToInt64();
        value &= ~(long)(WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        SetWindowLongPtr(hwnd, GWL_STYLE, new nint(value));
        SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, 0x0027);
    }

    private void PositionAdjacentToOwner()
    {
        // 宽屏设置窗统一居中显示，不再贴主窗右侧。
        Rect area = SystemParameters.WorkArea;
        double width = Width > 0 ? Width : ActualWidth;
        double height = Height > 0 ? Height : ActualHeight;
        Left = area.Left + Math.Max(0, (area.Width - width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - height) / 2);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void Status(string text)
    {
        StatusText.Text = AppVersion.Display + " · " + text;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ApplyDarkTitleBar()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        int enabled = _owner.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}

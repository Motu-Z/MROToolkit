using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class MainWindow
{
    private Pages.HomePageView? _homeView;
    private ScrollViewer HomePage = null!;
    private UniformGrid SensorBlocksGrid = null!;
    private UniformGrid TrendSensorGrid = null!;
    private ColumnDefinition HomePerfColumn = null!;
    private ColumnDefinition HomeMidColumn = null!;
    private ColumnDefinition HomeGpuColumn = null!;
    private Border HomePerfCard = null!;
    private TextBlock PerfCurrentText = null!;
    private PerformanceModeButton HomePerf静音 = null!;
    private PerformanceModeButton HomePerf平衡 = null!;
    private PerformanceModeButton? HomePerf静音狂暴;
    private ToggleButton? HomePerf极致;
    private PerformanceModeButton HomePerf狂暴 = null!;
    private ToggleButton HomePerf自定义 = null!;
    private Border HomeGpuCard = null!;
    private TextBlock GpuCurrentText = null!;
    private ToggleButton HomeGpu混合 = null!;
    private ToggleButton HomeGpu独显 = null!;
    private ToggleButton HomeGpu集显 = null!;
    private StackPanel HomeIgpuSavingPanel = null!;
    private ColumnDefinition HomeDisplayColumn = null!;
    private ColumnDefinition HomeDisplayGap = null!;
    private ColumnDefinition HomeBatteryColumn = null!;
    private Border HomeDisplayCard = null!;
    private Grid DisplayInfoRow = null!;
    private TextBlock DisplayInfoText = null!;
    private WrapPanel DisplayRefreshPanel = null!;
    private StackPanel DisplayDetailsPanel = null!;
    private ContentControl BatteryCardHost = null!;

    private Pages.ScreenPageView? _screenView;
    private ScrollViewer ScreenPage = null!;
    private Border ScreenCalibrationCard = null!;
    private CheckBox ScreenCalibrationToggle = null!;
    private ComboBox ScreenCalibrationOptionsCombo = null!;
    private CheckBox CalibrationStartupSwitch = null!;
    private ComboBox CalibrationIccCombo = null!;
    private Button ScreenPageEventControl1 = null!;
    private Border ScreenFeaturesCard = null!;
    private StackPanel ScreenFeaturesPanel = null!;
    private Border ScreenEffectCard = null!;
    private CheckBox ScreenEffectToggle = null!;
    private WrapPanel ScreenEffectOptionsPanel = null!;
    private StackPanel ScreenEffectEditorPanel = null!;
    private Button ScreenPageEventControl2 = null!;
    private StackPanel ScreenEffectSliderPanel = null!;
    private ComboBox DisplayResolutionCombo = null!;
    private ComboBox DisplayRefreshCombo = null!;
    private ComboBox DisplayDpiCombo = null!;
    private Button DisplayParametersApplyButton = null!;
    private TextBlock DisplayParametersHint = null!;

    private Pages.LightingPageView? _lightingView;
    private ScrollViewer LightingPage = null!;
    private Border LightingTypeBar = null!;
    private WrapPanel LightingTypePanel = null!;
    private ToggleButton LightingOffBatteryToggle = null!;
    private WrapPanel LightingIdlePanel = null!;
    private StackPanel LightingCardsGrid = null!;

    private Pages.CustomPageView? _customView;
    private Pages.FanPageView? _fanView;
    private SettingsWindow? _settingsWindow;
    private CpuTuningWindow? _tuningWindow;

    private void EnsureHomeView()
    {
        if (_homeView != null) return;
        _homeView = new Pages.HomePageView();
        HomePage = _homeView.HomePage;
        SensorBlocksGrid = _homeView.SensorBlocksGrid;
        TrendSensorGrid = _homeView.TrendSensorGrid;
        HomePerfColumn = _homeView.HomePerfColumn;
        HomeMidColumn = _homeView.HomeMidColumn;
        HomeGpuColumn = _homeView.HomeGpuColumn;
        HomePerfCard = _homeView.HomePerfCard;
        PerfCurrentText = _homeView.PerfCurrentText;
        HomePerf静音 = _homeView.HomePerf静音;
        HomePerf平衡 = _homeView.HomePerf平衡;
        HomePerf狂暴 = _homeView.HomePerf狂暴;
        HomePerf自定义 = _homeView.HomePerf自定义;
        HomeGpuCard = _homeView.HomeGpuCard;
        GpuCurrentText = _homeView.GpuCurrentText;
        HomeGpu混合 = _homeView.HomeGpu混合;
        HomeGpu独显 = _homeView.HomeGpu独显;
        HomeGpu集显 = _homeView.HomeGpu集显;
        HomeIgpuSavingPanel = _homeView.HomeIgpuSavingPanel;
        HomeDisplayColumn = _homeView.HomeDisplayColumn;
        HomeDisplayGap = _homeView.HomeDisplayGap;
        HomeBatteryColumn = _homeView.HomeBatteryColumn;
        HomeDisplayCard = _homeView.HomeDisplayCard;
        DisplayInfoRow = _homeView.DisplayInfoRow;
        DisplayInfoText = _homeView.DisplayInfoText;
        DisplayRefreshPanel = _homeView.DisplayRefreshPanel;
        DisplayDetailsPanel = _homeView.DisplayDetailsPanel;
        BatteryCardHost = _homeView.BatteryCardHost;
        HomeHost.Content = _homeView;
        WireHomeEvents();
    }

    private void EnsureScreenView()
    {
        if (_screenView != null) return;
        _screenView = new Pages.ScreenPageView();
        ScreenPage = _screenView.ScreenPage;
        ScreenCalibrationCard = _screenView.ScreenCalibrationCard;
        ScreenCalibrationToggle = _screenView.ScreenCalibrationToggle;
        ScreenCalibrationOptionsCombo = _screenView.ScreenCalibrationOptionsCombo;
        CalibrationStartupSwitch = _screenView.CalibrationStartupSwitch;
        CalibrationIccCombo = _screenView.CalibrationIccCombo;
        ScreenPageEventControl1 = _screenView.ScreenPageEventControl1;
        ScreenFeaturesCard = _screenView.ScreenFeaturesCard;
        ScreenFeaturesPanel = _screenView.ScreenFeaturesPanel;
        ScreenEffectCard = _screenView.ScreenEffectCard;
        ScreenEffectToggle = _screenView.ScreenEffectToggle;
        ScreenEffectOptionsPanel = _screenView.ScreenEffectOptionsPanel;
        ScreenEffectEditorPanel = _screenView.ScreenEffectEditorPanel;
        ScreenPageEventControl2 = _screenView.ScreenPageEventControl2;
        ScreenEffectSliderPanel = _screenView.ScreenEffectSliderPanel;
        DisplayResolutionCombo = _screenView.DisplayResolutionCombo;
        DisplayRefreshCombo = _screenView.DisplayRefreshCombo;
        DisplayDpiCombo = _screenView.DisplayDpiCombo;
        DisplayParametersApplyButton = _screenView.DisplayParametersApplyButton;
        DisplayParametersHint = _screenView.DisplayParametersHint;
        DisplayParametersApplyButton.Content = WpfStrings.ApplyButton_Content;
        _screenView.DisplayParametersTitle.Text = WpfStrings.L("屏幕参数", "Display settings");
        _screenView.DisplayResolutionLabel.Text = WpfStrings.L("分辨率", "Resolution");
        _screenView.DisplayRefreshLabel.Text = WpfStrings.L("刷新率", "Refresh rate");
        _screenView.DisplayDpiLabel.Text = WpfStrings.L("DPI 缩放", "DPI scaling");
        ScreenHost.Content = _screenView;
        BuildScreenControls();
        WireScreenEvents();
    }

    private void EnsureLightingView()
    {
        if (_lightingView != null) return;
        _lightingView = new Pages.LightingPageView();
        LightingPage = _lightingView.LightingPage;
        LightingTypeBar = _lightingView.LightingTypeBar;
        LightingTypePanel = _lightingView.LightingTypePanel;
        LightingOffBatteryToggle = _lightingView.LightingOffBatteryToggle;
        LightingIdlePanel = _lightingView.LightingIdlePanel;
        LightingCardsGrid = _lightingView.LightingCardsGrid;
        LightingHost.Content = _lightingView;
        AdoptWideTopLapRgbConsoleIfAvailable();
        BuildLightingCards();
        WireLightingEvents();
    }

    private void EnsureSettingsView()
    {
        if (_settingsWindow != null || _owner == null)
        {
            return;
        }
        _settingsWindow = new SettingsWindow(_owner, embedded: true);
        MountWindowContent(_settingsWindow, SettingsHost);
    }

    private void EnsureTuningView()
    {
        if (_tuningWindow != null)
        {
            return;
        }
        try
        {
            _tuningWindow = new CpuTuningWindow(intelPreview: false, embedded: true);
            _tuningWindow.PrepareWideInline(this);
            MountWindowContent(_tuningWindow, TuningHost);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[wide] 极客调教: " + ex.Message);
        }
    }

    private void EnsureCustomView(string? initialId = null, int? sharedVisualMode = null)
    {
        if (_customView != null) return;
        _customView = new Pages.CustomPageView();
        _customView.ModeRequested += OnCustomPageModeRequested;
        CustomHost.Content = _customView;
        try
        {
            var editor = new CustomModeWindow(initialId ?? ResolveWideConfiguration(), sharedVisualMode);
            _customModeInlineWindow = editor;
            editor.ActiveConfigChanged += RefreshInlineFanCurveMode;
            editor.PrepareWideInline();
            MountWindowContent(editor, _customView.CustomModeHost);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[wide] Custom editor: " + ex.Message);
        }
    }

    private bool ShowCustomPageModeSelection => _owner?.SharedModeProfilesAvailable == true;
    private int _customPageModeRequest;

    private void RefreshCustomPageModeSelection() =>
        _customView?.ShowModeSelection(ShowCustomPageModeSelection,
            _customModeInlineWindow?.SharedVisualMode ?? 3);

    private async void OnCustomPageModeRequested(int visualMode)
    {
        RefreshCustomPageModeSelection();
        if (visualMode == 3)
            OpenCustomPerformancePage(independent: true);
        else
            await OpenSharedModePageAsync(visualMode);
    }

    private async Task OpenSharedModePageAsync(int visualMode)
    {
        int request = ++_customPageModeRequest;
        if (_customModeInlineWindow?.SharedVisualMode == visualMode)
        {
            ApplyPage("custom");
            return;
        }
        string sourcePage = _activePage;
        if (_owner == null || await _owner.GetSharedModeEditorSelectionAsync(visualMode) is not { } id
            || request != _customPageModeRequest || sourcePage != _activePage)
            return;

        if (_customModeInlineWindow is { } editor)
        {
            if (!editor.CanChangeEditorContext()) return;
            editor.BindSharedCustomProfile(visualMode, id);
        }
        else
        {
            EnsureCustomView(id, visualMode);
        }

        ApplyPage("custom");
        _customView?.CustomPage.ScrollToTop();
    }

    private bool UseIndependentCustomEditor()
    {
        if (_customModeInlineWindow is not { EditingSharedProfile: true } editor) return true;
        if (!editor.CanChangeEditorContext()) return false;

        editor.ClearSharedCustomProfile();
        return true;
    }

    private async void OpenCustomPerformancePage(bool independent = false)
    {
        _customPageModeRequest++;
        if (!independent && ShowCustomPageModeSelection && _customModeInlineWindow == null
            && _owner?.WideCurrentMode is >= 0 and <= 2)
        {
            await OpenSharedModePageAsync(_owner.WideCurrentMode);
            return;
        }
        if (independent)
        {
            bool wasShared = _customModeInlineWindow?.EditingSharedProfile == true;
            if (!UseIndependentCustomEditor()) return;
            if (ShowCustomPageModeSelection || wasShared)
            {
                string id = ResolveIndependentCustomId();
                _wideConfigurationId = id;
                if (_customModeInlineWindow == null)
                    EnsureCustomView(id);
                else if (wasShared || _customModeInlineWindow.SelectedModeId != id)
                    _customModeInlineWindow.BindMode(id);
            }
        }
        ApplyPage("custom");
    }

    private string ResolveIndependentCustomId()
    {
        var modes = MROToolkit.Mode.ModeSettings.Modes;
        string? preferred = _owner?.WideCustomModeId;
        return modes.FirstOrDefault(mode => mode.IsCustom && mode.Id == preferred)?.Id
            ?? modes.First(mode => mode.IsCustom).Id;
    }

    private void WireHomeEvents()
    {
        HomePerf静音.Click += Mode_Click;
        HomePerf平衡.Click += Mode_Click;
        HomePerf狂暴.Click += Mode_Click;
        HomePerf静音.CustomConfigRequested += async (_, _) => await OpenSharedModePageAsync(2);
        HomePerf平衡.CustomConfigRequested += async (_, _) => await OpenSharedModePageAsync(0);
        HomePerf狂暴.CustomConfigRequested += async (_, _) => await OpenSharedModePageAsync(1);
        HomePerf狂暴.ChangeGpuOverclockAsync = ChangeWideGpuOverclockAsync;
        HomePerf自定义.Click += Mode_Click;
        _homeView!.HomeCustomSettingsButton.Click += (_, _) => OpenCustomPerformancePage(independent: true);
        HomeGpu混合.Click += Gpu_Click;
        HomeGpu独显.Click += Gpu_Click;
        HomeGpu集显.Click += Gpu_Click;
    }

    private void WireScreenEvents()
    {
        ScreenCalibrationToggle.Click += ScreenCalibrationToggle_Click;
        CalibrationStartupSwitch.Click += CalibrationStartupSwitch_Click;
        CalibrationIccCombo.SelectionChanged += CalibrationIccCombo_SelectionChanged;
        ScreenCalibrationOptionsCombo.SelectionChanged += CalibrationOptions_SelectionChanged;
        ScreenPageEventControl1.Click += CalibrationImportIcc_Click;
        _screenView!.CalibrationDeleteIccButton.Click += CalibrationDeleteIcc_Click;
        ScreenEffectToggle.Click += ScreenEffectToggle_Click;
        ScreenPageEventControl2.Click += ScreenEffectReset_Click;
        DisplayParametersApplyButton.Click += DisplayParametersApply_Click;
        DisplayResolutionCombo.SelectionChanged += DisplayResolution_Changed;
    }

    private void WireLightingEvents()
    {
        LightingOffBatteryToggle.Click += LightingOffBatteryToggle_Click;
        if (_lightingView != null)
            _lightingView.Ip3BacklightAlwaysSwitch.Click += LightingIp3BacklightAlwaysSwitch_Click;
    }

    private CustomModeWindow? _customModeInlineWindow;
    private FanCurveWindow? _cpuFanInlineWindow;
    private FanCurveWindow? _gpuFanInlineWindow;
    private string? _wideConfigurationId;
    private bool _syncingFanConfiguration;

    private string ResolveWideConfiguration(bool followOwner = false)
    {
        var modes = MROToolkit.Mode.ModeSettings.Modes;
        string? preferred = followOwner ? _owner?.WideCustomModeId ?? _wideConfigurationId
            : _wideConfigurationId ?? _owner?.WideCustomModeId;
        return modes.FirstOrDefault(mode => mode.Id == preferred)?.Id
            ?? modes.FirstOrDefault(mode => mode.IsCustom)?.Id
            ?? MROToolkit.Mode.ModeSettings.ActiveModeId
            ?? "custom1";
    }

    private void EnsureFanView()
    {
        if (_fanView != null) return;
        var view = new Pages.FanPageView();
        FanHost.Content = _fanView = view;
        view.ConfigCombo.SelectionChanged += FanConfigurationChanged;
        try
        {
            string modeId = ResolveWideConfiguration();
            bool softwareCurve = Services.FanCurveTarget.UsesSoftwareCurve;
            if (softwareCurve)
            {
                view.CpuCurveCardTitle.Text = WpfStrings.L("软件风扇曲线", "Software fan curves");
                view.CpuCurveCardHint.Visibility = Visibility.Collapsed;
            }
            _cpuFanInlineWindow = new FanCurveWindow(modeId, showCpu: true, showGpu: softwareCurve, wideInline: true);
            _cpuFanInlineWindow.PrepareInline();
            MountWindowContent(_cpuFanInlineWindow, view.CpuFanCurveHost);

            if (!softwareCurve && Services.FanCurveTarget.ShowGpuCurve && !Services.FanCurveTarget.IsWujieSmuApu)
            {
                _gpuFanInlineWindow = new FanCurveWindow(modeId, showCpu: false, showGpu: true, wideInline: true);
                _gpuFanInlineWindow.PrepareInline();
                _gpuFanInlineWindow.ApplyRespectiveState(_cpuFanInlineWindow.RespectiveOn);
                MountWindowContent(_gpuFanInlineWindow, view.GpuFanCurveHost);
            }
            else
            {
                view.CpuCurveCard.Margin = new Thickness(0, 0, 0, 2);
                view.GpuCurveCard.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[wide] Fan curve editors: " + ex.Message);
        }
    }

    private void RefreshInlineFanCurveMode(string modeId)
    {
        _wideConfigurationId = modeId;
        if (_fanView == null)
        {
            return;
        }
        _syncingFanConfiguration = true;
        try
        {
            _fanView.SetConfigurations(CustomModeWindow.ConfigurationsFor(modeId), modeId);
        }
        finally
        {
            _syncingFanConfiguration = false;
        }
        _cpuFanInlineWindow?.SetModeId(modeId);
        _gpuFanInlineWindow?.SetModeId(modeId);
    }

    private void FanConfigurationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFanConfiguration || _fanView?.ConfigCombo.SelectedValue is not string id
            || string.Equals(_wideConfigurationId, id, StringComparison.Ordinal))
        {
            return;
        }

        // 两页共用同一个编辑器处理未保存确认和配置激活。
        EnsureCustomView();
        bool wasShared = _customModeInlineWindow?.EditingSharedProfile == true;
        bool canSelect = UseIndependentCustomEditor();
        if (canSelect && wasShared) _customModeInlineWindow?.BindMode(ResolveIndependentCustomId());
        if (!canSelect || _customModeInlineWindow?.TrySelectConfiguration(id) != true)
        {
            Dispatcher.BeginInvoke(new Action(() => RefreshInlineFanCurveMode(ResolveWideConfiguration())),
                DispatcherPriority.Background);
        }
    }

    private static void MountWindowContent(Window window, ContentControl host)
    {
        if (window.Content is UIElement content)
        {
            window.Content = null;
            host.Content = content;
        }
    }

    private static void UnwrapInnerScrollViewer(DependencyObject root)
    {
        ScrollViewer? scroll = FindVisualChild<ScrollViewer>(root);
        if (scroll?.Parent is not Grid grid || scroll.Content is not UIElement inner)
        {
            return;
        }
        grid.Children.Remove(scroll);
        if (inner is FrameworkElement element)
        {
            Grid.SetRow(element, 1);
        }
        grid.Children.Add(inner);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }
            T? nested = FindVisualChild<T>(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private static int WidePageCacheSeconds()
    {
        int seconds = MROToolkit.AppConfig.Get("wide_page_cache_seconds", 300);
        string? env = Environment.GetEnvironmentVariable("LMECHREVO_PAGE_CACHE_SECONDS");
        if (int.TryParse(env, out int overrideSeconds))
        {
            return Math.Clamp(overrideSeconds, 2, 1800);
        }
        return Math.Clamp(seconds, 30, 1800);
    }

    private bool IsPageViewLoaded(string page) => page switch
    {
        "screen" => _screenView != null,
        "lighting" => _lightingView != null,
        "custom" => _customView != null,
        "fan" => _fanView != null,
        "tuning" => _tuningWindow != null,
        "switches" => _switchesView != null,
        "settings" => _settingsWindow != null,
        _ => false
    };

    internal bool HasPendingInlineFanEdits => _cpuFanInlineWindow?.HasRealUnsavedChanges() == true
        || _gpuFanInlineWindow?.HasRealUnsavedChanges() == true;

    private void EvictIdlePageViews()
    {
        long now = Environment.TickCount64;
        long ttl = WidePageCacheSeconds() * 1000L;
        foreach (string page in new[] { "screen", "lighting", "custom", "fan", "tuning", "switches", "settings" })
        {
            if (string.Equals(page, _activePage, StringComparison.Ordinal) || !IsPageViewLoaded(page))
            {
                continue;
            }
            if (now - _pageLastAccess.GetValueOrDefault(page, 0) < ttl)
            {
                continue;
            }
            if ((page == "fan" && HasPendingInlineFanEdits)
                || (page == "custom" && _activePage == "fan")
                || (page == "switches" && _switchesView?.HasPendingChanges == true))
            {
                continue;
            }
            Logger.WriteLine("[wide-mem] 页面超过 " + (ttl / 1000) + "s 未打开，释放视图：" + page);
            ReleasePageView(page);
        }
    }

    /// <summary>超过 TTL 未被打开的页面释放视觉树与字段；TTL 内保留以保住滚动/展开状态。首页常驻。</summary>
    private void ReleasePageView(string page)
    {
        switch (page)
        {
            case "screen":
                _effectCommitTimer?.Stop();
                _screenFeatures.Clear();
                _effectSliders.Clear();
                ScreenHost.Content = null;
                _screenView = null;
                _screenBackendConnected = null;
                ScreenPage = null!;
                ScreenCalibrationCard = null!;
                ScreenCalibrationToggle = null!;
                ScreenCalibrationOptionsCombo = null!;
                CalibrationStartupSwitch = null!;
                CalibrationIccCombo = null!;
                ScreenPageEventControl1 = null!;
                ScreenFeaturesCard = null!;
                ScreenFeaturesPanel = null!;
                ScreenEffectCard = null!;
                ScreenEffectToggle = null!;
                ScreenEffectOptionsPanel = null!;
                ScreenEffectEditorPanel = null!;
                ScreenPageEventControl2 = null!;
                ScreenEffectSliderPanel = null!;
                DisplayResolutionCombo = null!;
                DisplayRefreshCombo = null!;
                DisplayDpiCombo = null!;
                DisplayParametersApplyButton = null!;
                DisplayParametersHint = null!;
                _displayModeDevice = null;
                _displayModes.Clear();
                break;
            case "lighting":
                ReleaseLightingEditors();
                DisposeWideTopLapRgbEmbeddedWebView();
                _wideTopLapRgbPageHooked = false;
                LightingHost.Content = null;
                _lightingView = null;
                LightingPage = null!;
                LightingTypeBar = null!;
                LightingTypePanel = null!;
                _lightingCardsByTopic.Clear();
                _lightingTypeButtons.Clear();
                LightingOffBatteryToggle = null!;
                LightingIdlePanel = null!;
                LightingCardsGrid = null!;
                break;
            case "custom":
                _customPageModeRequest++;
                if (_customView != null) _customView.ModeRequested -= OnCustomPageModeRequested;
                if (_customModeInlineWindow != null)
                {
                    _customModeInlineWindow.ActiveConfigChanged -= RefreshInlineFanCurveMode;
                    _customModeInlineWindow.Close();
                    _customModeInlineWindow = null;
                }
                CustomHost.Content = null;
                _customView = null;
                break;
            case "fan":
                if (_fanView != null) _fanView.ConfigCombo.SelectionChanged -= FanConfigurationChanged;
                _cpuFanInlineWindow?.CloseInline();
                _gpuFanInlineWindow?.CloseInline();
                _cpuFanInlineWindow = null;
                _gpuFanInlineWindow = null;
                FanHost.Content = null;
                _fanView = null;
                break;
            case "tuning":
                _tuningWindow?.Close();
                _tuningWindow = null;
                TuningHost.Content = null;
                break;
            case "switches":
                SwitchesHost.Content = null;
                _switchesView = null;
                break;
            case "settings":
                _settingsWindow?.DisposeEmbedded();
                SettingsHost.Content = null;
                _settingsWindow = null;
                break;
        }
    }


}

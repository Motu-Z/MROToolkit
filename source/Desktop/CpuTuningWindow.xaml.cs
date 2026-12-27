using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Management;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using MROToolkit.Properties;
using MROToolkit.Gpu;
using PawnIO;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;
using MROToolkit.Desktop.Services;

public partial class CpuTuningWindow : Window
{
    internal static bool ConfirmTuningEntry(Window? owner, string? conflict, bool reread = false)
    {
        var skip = new CheckBox { Content = WpfStrings.L("不再提示", "Don't show again"), Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = WpfStrings.L("关闭", "Close"), IsCancel = true, MinWidth = 76 };
        var proceed = new Button
        {
            Content = reread ? WpfStrings.L("重新读取", "Read again") : WpfStrings.L("继续", "Continue"), IsDefault = true, MinWidth = 76,
            IsEnabled = reread || conflict == null, Margin = new Thickness(0, 0, 8, 0)
        };
        if (reread)
        {
            skip.Visibility = Visibility.Collapsed;
            close.Content = WpfStrings.L("取消", "Cancel");
        }
        var dialog = new Window
        {
            Title = reread ? WpfStrings.L("极客调教冲突", "Geek tuning conflict") : WpfStrings.L("极客调教", "Geek tuning"), Width = 380, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        if (owner != null) dialog.Owner = owner;
        dialog.SetResourceReference(BackgroundProperty, "WindowBgBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextBrush");
        close.SetResourceReference(StyleProperty, "FlatButton");
        proceed.SetResourceReference(StyleProperty, "FlatButton");
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        row.Children.Add(proceed);
        row.Children.Add(close);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock
                {
                    Text = conflict ?? WpfStrings.L("超频和降压调节可能损坏硬件，请关闭 ThrottleStop、Intel XTU 等其他降压调节软件后再继续。", "Overclocking and voltage tuning can damage hardware. Close ThrottleStop, Intel XTU, and other voltage tuning software before continuing."),
                    TextWrapping = TextWrapping.Wrap
                },
                skip,
                row
            }
        };
        proceed.Click += (_, _) => dialog.DialogResult = true;
        bool confirmed = dialog.ShowDialog() == true;
        if (skip.IsChecked == true) CpuTuningService.RememberSkipConflictNotice();
        return confirmed;
    }

    private readonly List<(CpuTuningOption Option, Slider Slider, TextBlock Value)> _rows = new();
    private TextBox? _fmaxBox;
    private Slider? _fmaxSlider;
    private int _fmaxValue;
    private int _fmaxInitialValue;
    private bool _syncingFMax;
    private CpuCurrentLimitsProbe? _currentLimits;
    private Slider? _tdcSlider;
    private TextBox? _tdcBox;
    private int _tdcValue;
    private int _tdcInitialValue;
    private Slider? _edcSlider;
    private TextBox? _edcBox;
    private int _edcValue;
    private int _edcInitialValue;
    private Slider? _allCoreCoSlider;
    private TextBox? _allCoreCoBox;
    private StackPanel? _allCorePanel;
    private StackPanel? _perCcdPanel;
    private StackPanel? _perCorePanel;
    private ToggleButton? _scopeAllButton;
    private ToggleButton? _scopePerCcdButton;
    private ToggleButton? _scopePerCoreButton;
    private readonly List<CcdMarginControl> _ccdControls = new();
    private int[] _coreMargins = Array.Empty<int>();
    private int _coMinimum;
    private int _coMaximum;
    private bool _coCanWrite;
    private bool _coPerCoreWrite;
    private int[] _coInitialValues = Array.Empty<int>();
    private bool _syncingMargins;
    private TextBox[] _perCoreInputs = Array.Empty<TextBox>();
    private readonly bool _embedded;
    private Window? _dialogOwner;
    private readonly Dictionary<TextBlock, DispatcherTimer> _statusTimers = new();

    private enum CoScope
    {
        AllCores,
        PerCcd,
        PerCore
    }

    private CoScope _coScope = CoScope.AllCores;

    private sealed record CcdMarginControl(int First, int Count, Slider Slider, TextBox Box);

    private enum TuningTab
    {
        Cpu,
        Gpu,
        PowerPlan,
        Ec
    }

    private TuningTab _activeTab = TuningTab.Cpu;
    private List<(string Guid, string Name)> _powerPlans = new();
    private string? _selectedPowerScheme;
    private PowerPolicyValues _policyAc = PowerPolicyValues.Empty;
    private PowerPolicyValues _policyDc = PowerPolicyValues.Empty;
    private bool _policyUseAc = true;
    private bool _policyHasBattery;
    private int? _powerOverlayAc;
    private int? _powerOverlayDc;
    private bool _policyLoading = true;
    private bool _powerPlanLoaded;
    private bool _gpuVfLoaded;
    private bool _gpuCurveAvailable;
    private bool _gpuVfSlotLoading;
    private bool _gpuVfApplying;
    private int _gpuVfLiveCurveSeq;
    private bool _gpuVfSelectedSlotIsCurve;
    private bool _gpuTuningLoading;
    private bool _gpuTuningTextSyncing;
    private bool _gpuTuningBusy;
    private bool _gpuTuningDraftLoaded;
    private int _gpuTuningDraftCoreMhz;
    private int _gpuTuningDraftMemoryMhz;
    private string? _gpuVfModeId;
    private string? _selectedBindModeId;
    private bool _bindingLoading = true;
    private bool _embeddedEntryConfirmed;

    public CpuTuningWindow() : this(intelPreview: false)
    {
    }

    internal CpuTuningWindow(bool intelPreview)
        : this(intelPreview, embedded: false)
    {
    }

    internal CpuTuningWindow(bool intelPreview, bool embedded)
    {
        _embedded = embedded;
        InitializeComponent();
        AppTheme.ThemeChanged += RefreshTuningTheme;
        MROToolkit.Mode.PerfModeService.Instance?.ModesChanged += OnPerfModesChanged;
        MROToolkit.Mode.PerfModeService.Instance?.ActiveChanged += OnPerfActiveModeChanged;
        Closed += (_, _) =>
        {
            foreach (DispatcherTimer timer in _statusTimers.Values)
            {
                timer.Stop();
            }
            _statusTimers.Clear();
            AppTheme.ThemeChanged -= RefreshTuningTheme;
            MROToolkit.Mode.PerfModeService.Instance?.ModesChanged -= OnPerfModesChanged;
            MROToolkit.Mode.PerfModeService.Instance?.ActiveChanged -= OnPerfActiveModeChanged;
        };
        Activated += (_, _) => RefreshModeBindCombos();
        InitializeTuningTabs();
        if (!intelPreview && !embedded && CpuTuningService.ConflictDetail != null)
            ContentRendered += async (_, _) => await HandleConflictAsync();
        if (intelPreview || CpuTuningService.IsIntel)
        {
            InitializeIntelVoltage(intelPreview);
            return;
        }
        AutoApplyCheck.IsChecked = CpuTuningService.PerCoreAutoApplyEnabled;
        if (!PawnIO.CpuInfo.IsAMD)
        {
            AutoApplyCheck.Visibility = Visibility.Collapsed;
            SaveSnapshotButton.Visibility = Visibility.Collapsed;
            LoadSnapshotButton.Visibility = Visibility.Collapsed;
            ResetButton.Visibility = Visibility.Collapsed;
        }
        if (!embedded)
        {
            LoadProbe();
        }
    }

    private void ShowLiveStatus(string summary, string? detail = null)
    {
        ShowTransientStatus(StatusText, summary, detail);
    }

    private void ShowTransientStatus(TextBlock target, string summary, string? detail = null)
    {
        if (string.IsNullOrWhiteSpace(summary))
        {
            return;
        }
        if (!_statusTimers.TryGetValue(target, out DispatcherTimer? timer))
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                target.Text = "";
                target.ToolTip = null;
                UpdateTransientStatusVisibility(target);
                _statusTimers.Remove(target);
            };
            _statusTimers[target] = timer;
        }
        timer.Stop();
        target.Text = summary;
        target.ToolTip = string.IsNullOrWhiteSpace(detail) || string.Equals(detail, summary, StringComparison.Ordinal)
            ? null
            : detail;
        UpdateTransientStatusVisibility(target);
        timer.Start();
    }

    private void ClearTransientStatus(TextBlock target)
    {
        if (_statusTimers.Remove(target, out DispatcherTimer? timer))
        {
            timer.Stop();
        }
        target.Text = "";
        target.ToolTip = null;
        UpdateTransientStatusVisibility(target);
    }

    private void UpdateTransientStatusVisibility(TextBlock target)
    {
        if (ReferenceEquals(target, GpuVfSlotStatus))
        {
            target.Visibility = string.IsNullOrWhiteSpace(target.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private static string CpuOutcomeSummary(string label, CpuTuningResult result)
    {
        if (result.Success)
        {
            return result.Verified
                ? string.Format(WpfStrings.L("{0}已应用。", "{0} applied."), label)
                : string.Format(WpfStrings.L("{0}已发送，未能确认结果。", "{0} sent; result could not be verified."), label);
        }
        return string.Format(WpfStrings.L("{0}未生效。", "{0} was not applied."), label);
    }

    private static string CpuOutcomeDetails(IReadOnlyList<(string Label, CpuTuningResult Result)> outcomes, string? successText = null)
    {
        if (outcomes.Count == 0)
        {
            return WpfStrings.L("没有需要应用的调节。", "No changes to apply.");
        }
        if (outcomes.All(item => item.Result.Success && item.Result.Verified))
        {
            return successText ?? WpfStrings.L("已保存并应用。", "Saved and applied.");
        }
        var parts = new List<string>();
        var applied = outcomes.Where(item => item.Result.Success && item.Result.Verified)
            .Select(item => item.Label).Distinct().ToList();
        var unverified = outcomes.Where(item => item.Result.Success && !item.Result.Verified)
            .Select(item => item.Label).Distinct().ToList();
        var failed = outcomes.Where(item => !item.Result.Success)
            .Select(item => item.Label).Distinct().ToList();
        if (failed.Count > 0)
        {
            parts.Add(string.Join(WpfStrings.L("、", ", "), failed) + WpfStrings.L("未生效", " not applied"));
        }
        if (unverified.Count > 0)
        {
            parts.Add(string.Join(WpfStrings.L("、", ", "), unverified) + WpfStrings.L("已发送，未能确认结果", " sent, result not verified"));
        }
        if (applied.Count > 0)
        {
            parts.Add(string.Join(WpfStrings.L("、", ", "), applied) + WpfStrings.L("已应用", " applied"));
        }
        return string.Join(WpfStrings.L("；", "; "), parts) + WpfStrings.L("。", ".");
    }

    /// <summary>宽屏内嵌：隐藏关闭按钮，对话框以宿主窗口为 Owner。</summary>
    internal void PrepareWideInline(Window host)
    {
        _dialogOwner = host;
        CloseButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>宽屏切到极客调教页时刷新一次数据。</summary>
    internal async Task OnEmbeddedActivatedAsync()
    {
        EcTabButton.Visibility = WpfBackend.EcConfigSupported ? Visibility.Visible : Visibility.Collapsed;
        if (!_embedded)
        {
            return;
        }
        RefreshModeBindCombos();
        if (CpuTuningService.ConflictDetail != null)
        {
            await HandleConflictAsync();
            if (CpuTuningService.ConflictDetail != null) return;
        }
        if (!_embeddedEntryConfirmed)
        {
            if (!CpuTuningService.SkipConflictNotice && !ConfirmTuningEntry(DialogOwner, null)) return;
            _embeddedEntryConfirmed = true;
        }
        if (_activeTab == TuningTab.PowerPlan)
        {
            LoadPowerPlanPage();
            return;
        }
        if (_activeTab == TuningTab.Gpu)
        {
            RefreshGpuCurveAvailability();
            SyncGpuPageWithActiveMode();
            return;
        }
        if (_activeTab == TuningTab.Ec)
        {
            if (!WpfBackend.EcConfigSupported) SelectTab(TuningTab.Cpu);
            return;
        }
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            if (_intelPreviewOffsets == null)
            {
                await UpdateIntelVoltageAsync();
            }
            return;
        }
        LoadProbe();
    }

    private void RefreshTuningTheme()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshTuningTheme);
            return;
        }
        GpuVfEditor.SetResourceReference(BackgroundProperty, "CardBrush");
        GpuVfEditor.SetResourceReference(ForegroundProperty, "AccentBrush");
        GpuVfEditor.SetResourceReference(BorderBrushProperty, "MutedBrush");
        GpuVfEditor.InvalidateVisual();
        InvalidateVisual();
    }

    /// <summary>独立窗口打开极客调教，供迷你窗入口使用。</summary>
    internal static void OpenStandalone(Window? owner, Action<string>? reportError = null)
    {
        try
        {
            string? conflict = CpuTuningService.ManualTuningBlockReason();
            if (!CpuTuningService.SkipConflictNotice && !ConfirmTuningEntry(owner, conflict))
            {
                return;
            }
            conflict = CpuTuningService.ManualTuningBlockReason();
            if (conflict != null)
            {
                reportError?.Invoke(conflict);
                return;
            }
            CpuTuningWindow tuningWindow = new();
            if (owner != null)
            {
                tuningWindow.Owner = owner;
            }
            tuningWindow.Show();
        }
        catch (Exception ex)
        {
            reportError?.Invoke(WpfStrings.L("打开极客调教失败：", "Failed to open geek tuning: ") + ex.Message);
        }
    }

    private Window? DialogOwner => _embedded ? _dialogOwner : this;

    private MessageBoxResult Confirm(string message, string caption, MessageBoxButton buttons, MessageBoxImage image)
    {
        Window? owner = DialogOwner;
        return owner != null
            ? MessageBox.Show(owner, message, caption, buttons, image)
            : MessageBox.Show(message, caption, buttons, image);
    }

    private static string Localized(string key)
    {
        try
        {
            return Strings.ResourceManager.GetString(key) ?? key;
        }
        catch
        {
            return key;
        }
    }

    private static string ShortStatus(string key)
    {
        return key switch
        {
            "CpuTuneSmuReady" => "可调",
            "CpuTuneSmuPartial" => "部分选项受硬件限制",
            "CpuTuneUnsupported" => "本机暂不支持",
            "CpuTuneDriverMissing" => "缺少 PawnIO 驱动",
            "CpuTuneThrottleStopInUse" => "请确认 ThrottleStop 已完全退出",
            _ => "检测完成"
        };
    }

    private bool _showingConflict;

    private async Task<bool> HandleConflictAsync()
    {
        if (CpuTuningService.ConflictDetail is not { } reason) return false;
        if (_showingConflict || (!_embedded && !IsVisible)) return true;
        _showingConflict = true;
        try
        {
            ShowLiveStatus(WpfStrings.L("检测到 CPU 调节参数冲突，已暂停调节。", "CPU tuning conflict detected; tuning paused."), reason);
            if (!ConfirmTuningEntry(DialogOwner, reason, reread: true)) return true;
            var probe = await Task.Run(CpuTuningService.RefreshAfterConflict);
            if (CpuTuningService.IsIntel)
                RenderIntelVoltage(probe, CpuTuningService.HasChanges, useCurrent: true);
            else
                LoadProbe(probe);
            ShowLiveStatus(WpfStrings.L("已重新读取。", "Reloaded."), CpuTuningService.ConflictDetail);
            return true;
        }
        finally { _showingConflict = false; }
    }

    private void LoadProbe(CpuTuningProbe? refreshed = null)
    {
        try
        {
            CpuTuningProbe probe = refreshed ?? CpuTuningService.Probe();
            // 只显示一句摘要；完整探针细节放进 ToolTip，不再铺满窗口。
            CpuText.Text = probe.Cpu;
            CpuText.ToolTip = string.IsNullOrWhiteSpace(probe.Detail) ? null : probe.Detail;
            ClearTransientStatus(StatusText);
            OptionsPanel.Children.Clear();
            _rows.Clear();
            _perCoreInputs = Array.Empty<TextBox>();
            _coreMargins = Array.Empty<int>();
            _ccdControls.Clear();
            _allCoreCoSlider = null;
            _allCoreCoBox = null;
            _allCorePanel = null;
            _perCcdPanel = null;
            _perCorePanel = null;
            _scopeAllButton = null;
            _scopePerCcdButton = null;
            _scopePerCoreButton = null;
            _fmaxBox = null;
            _fmaxSlider = null;
            _fmaxValue = 0;
            _fmaxInitialValue = 0;
            _currentLimits = null;
            _tdcSlider = null;
            _tdcBox = null;
            _tdcValue = 0;
            _tdcInitialValue = 0;
            _edcSlider = null;
            _edcBox = null;
            _edcValue = 0;
            _edcInitialValue = 0;
            _coInitialValues = Array.Empty<int>();
            bool hasFMaxRow = probe.FMax is { Capability: FMaxCapability.ReadOnly or FMaxCapability.ReadWrite or FMaxCapability.WriteNoReadback };
            bool hasCurrentLimitsRow = probe.CurrentLimits != null;
            if (probe.Options.Count == 0 && !hasFMaxRow && !hasCurrentLimitsRow)
            {
                OptionsPanel.Children.Add(new TextBlock
                {
                    Text = WpfStrings.CpuTuningWindow_xaml_Text,
                    Style = (Style)FindResource("MutedText")
                });
                return;
            }
            foreach (CpuTuningOption option in probe.Options)
            {
                // 判据：CPU 调节不再提供「固定全核频率」（amd-clock）。
                if (string.Equals(option.Id, "amd-clock", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (string.Equals(option.Id, "amd-co", StringComparison.OrdinalIgnoreCase))
                {
                    AddCoSection(option, refreshed != null);
                    continue;
                }
                AddOptionRow(option);
            }
            if (probe.FMax is { Capability: FMaxCapability.ReadOnly or FMaxCapability.ReadWrite or FMaxCapability.WriteNoReadback } fmax)
            {
                AddFMaxCard(fmax);
            }
            if (probe.CurrentLimits is { } currentLimits)
            {
                AddCurrentLimitsSection(currentLimits);
            }
            TrimLastCardBottomSpacing(OptionsPanel);
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("读取 CPU 调节信息失败。", "Failed to read CPU tuning information."), ex.Message);
        }
    }

    private static void TrimLastCardBottomSpacing(Panel panel)
    {
        for (int index = panel.Children.Count - 1; index >= 0; index--)
        {
            if (panel.Children[index] is not FrameworkElement child || child.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (child is Border border)
            {
                border.Margin = new Thickness(border.Margin.Left, border.Margin.Top, border.Margin.Right, 2);
            }
            else if (child is Panel nested)
            {
                TrimLastCardBottomSpacing(nested);
            }

            return;
        }
    }

    private void AddOptionRow(CpuTuningOption option)
    {
        Grid row = new() { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock label = new()
        {
            Text = Localized(option.LabelKey),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        row.Children.Add(label);

        double minimum = (double)option.Minimum;
        double maximum = (double)option.Maximum;
        double value = (double)(option.Current ?? option.Minimum);
        Slider slider = new()
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            IsEnabled = option.CanWrite,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("RoundSlider")
        };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);

        TextBlock valueText = new()
        {
            Text = slider.Value.ToString("0") + option.Unit,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(valueText, 2);
        row.Children.Add(valueText);
        slider.ValueChanged += (_, e) => valueText.Text = ((int)e.NewValue) + option.Unit;

        Button apply = new()
        {
            Content = WpfStrings.CpuTuningWindow_xaml_Content,
            IsEnabled = option.CanWrite,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("FlatButton")
        };
        Grid.SetColumn(apply, 3);
        apply.Click += async (_, _) => await ApplyOptionAsync(option, slider);
        row.Children.Add(apply);

        OptionsPanel.Children.Add(row);
        if (!string.IsNullOrWhiteSpace(option.Note))
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = option.Note,
                Style = (Style)FindResource("MutedText"),
                Margin = new Thickness(170, 2, 0, 6)
            });
        }
        _rows.Add((option, slider, valueText));
    }

    private void AddCoSection(CpuTuningOption option, bool useCurrent)
    {
        int coreCount = Math.Max(CpuTuningService.PerCoreCapacity, option.CoreReadback?.Count ?? 0);
        if (coreCount <= 0)
        {
            return;
        }
        (int coMin, int coMax) = CpuTuningService.CoRange();
        _coMinimum = coMin;
        _coMaximum = coMax;
        _coCanWrite = option.CanWrite;
        _coPerCoreWrite = option.CanWrite && option.PerCoreWrite;
        _coInitialValues = new int[coreCount];
        _coreMargins = new int[coreCount];
        IReadOnlyList<int?> saved = CpuTuningService.LoadSavedPerCore(coreCount);
        for (int core = 0; core < coreCount; core++)
        {
            int value;
            if (!useCurrent && saved.Count > core && saved[core].HasValue)
            {
                value = saved[core]!.Value;
            }
            else if (option.CoreReadback != null && core < option.CoreReadback.Count)
            {
                value = option.CoreReadback[core];
            }
            else if (option.Current.HasValue)
            {
                value = (int)option.Current.Value;
            }
            else
            {
                value = 0;
            }
            _coreMargins[core] = Math.Clamp(value, coMin, coMax);
            _coInitialValues[core] = _coreMargins[core];
        }

        _scopeAllButton = CreateScopeButton(WpfStrings.L("全核", "All cores"), CoScope.AllCores);
        _scopePerCcdButton = CreateScopeButton(WpfStrings.L("分 CCD", "Per CCD"), CoScope.PerCcd);
        _scopePerCoreButton = CreateScopeButton(WpfStrings.L("分核", "Per core"), CoScope.PerCore);
        _scopePerCoreButton.Margin = new Thickness(0);
        StackPanel scopeButtons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        scopeButtons.Children.Add(_scopeAllButton);
        scopeButtons.Children.Add(_scopePerCcdButton);
        scopeButtons.Children.Add(_scopePerCoreButton);

        Grid header = new() { Margin = new Thickness(0, 6, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(scopeButtons, 1);
        header.Children.Add(scopeButtons);
        OptionsPanel.Children.Add(header);
        OptionsPanel.Children.Add(new TextBlock
        {
            Text = WpfStrings.L($"范围 {coMin} ~ {coMax}（本机）：负值降压（超频），正值加压；改动后请自行确认稳定性",
                $"Range {coMin} ~ {coMax} (this CPU): negative undervolts, positive overvolts; verify stability yourself"),
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        _allCorePanel = new StackPanel();
        _allCorePanel.Children.Add(BuildMarginCard(
            WpfStrings.L("全部核心", "All cores"),
            option.CanWrite,
            coMin,
            coMax,
            () => _coreMargins.Length > 0 ? _coreMargins[0] : 0,
            SetAllCoreMargin,
            out _allCoreCoSlider,
            out _allCoreCoBox));

        _perCcdPanel = new StackPanel();
        // 每核参数按每 CCD 8 核编码（core / 8、core % 8），界面按同一分组展示。
        const int CoresPerCcd = 8;
        int ccdCount = (coreCount + CoresPerCcd - 1) / CoresPerCcd;
        for (int ccd = 0; ccd < ccdCount; ccd++)
        {
            int first = ccd * CoresPerCcd;
            int count = Math.Min(CoresPerCcd, coreCount - first);
            Border card = BuildMarginCard(
                "CCD " + ccd,
                _coPerCoreWrite,
                coMin,
                coMax,
                () => _coreMargins[first],
                value => SetCcdMargin(first, count, value),
                out Slider slider,
                out TextBox box);
            _ccdControls.Add(new CcdMarginControl(first, count, slider, box));
            _perCcdPanel.Children.Add(card);
        }

        _perCorePanel = new StackPanel();
        _perCoreInputs = new TextBox[coreCount];
        for (int ccd = 0; ccd < ccdCount; ccd++)
        {
            int first = ccd * CoresPerCcd;
            int count = Math.Min(CoresPerCcd, coreCount - first);
            _perCorePanel.Children.Add(BuildPerCoreCcdCard(ccd, first, count, _coPerCoreWrite));
        }

        Grid panels = new();
        panels.Children.Add(_allCorePanel);
        panels.Children.Add(_perCcdPanel);
        panels.Children.Add(_perCorePanel);
        OptionsPanel.Children.Add(panels);

        if (!string.IsNullOrWhiteSpace(option.Note))
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = option.Note,
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }
        else if (!option.CanWrite)
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = WpfStrings.L("当前 SKU 不支持电压调节功能，仅显示回读值。", "The current SKU does not support voltage tuning; readback only."),
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }
        else if (!option.PerCoreWrite)
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = WpfStrings.L("当前平台仅支持全核写入，分 CCD / 分核为只读回读。", "This platform supports all-core writes only; per-CCD and per-core are read-only."),
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
        }

        SetCoScope(_coScope);
        RefreshCoControls();
    }

    private ToggleButton CreateScopeButton(string text, CoScope scope)
    {
        ToggleButton button = new()
        {
            Content = text,
            Style = (Style)FindResource("SegmentButton"),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 12,
            MinWidth = 52
        };
        button.Click += (_, _) => SetCoScope(scope);
        return button;
    }

    private void SetCoScope(CoScope scope)
    {
        _coScope = scope;
        if (_scopeAllButton != null) _scopeAllButton.IsChecked = scope == CoScope.AllCores;
        if (_scopePerCcdButton != null) _scopePerCcdButton.IsChecked = scope == CoScope.PerCcd;
        if (_scopePerCoreButton != null) _scopePerCoreButton.IsChecked = scope == CoScope.PerCore;
        if (_allCorePanel != null) _allCorePanel.Visibility = scope == CoScope.AllCores ? Visibility.Visible : Visibility.Collapsed;
        if (_perCcdPanel != null) _perCcdPanel.Visibility = scope == CoScope.PerCcd ? Visibility.Visible : Visibility.Collapsed;
        if (_perCorePanel != null) _perCorePanel.Visibility = scope == CoScope.PerCore ? Visibility.Visible : Visibility.Collapsed;
    }

    private Border BuildMarginCard(
        string titleText,
        bool enabled,
        int minimum,
        int maximum,
        Func<int> getValue,
        Action<int> setValue,
        out Slider slider,
        out TextBox box,
        string unitText = "mV",
        int step = 1,
        string? hint = null)
    {
        Button minus = CreateSpinButton("−", enabled, WpfStrings.L($"降低 {step}", $"Decrease by {step}"));
        Button plus = CreateSpinButton("+", enabled, WpfStrings.L($"提高 {step}", $"Increase by {step}"));
        TextBox valueBox = CreateValueBox(getValue().ToString(), enabled);
        box = valueBox;
        box.Width = 64;
        box.Height = 28;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.TextAlignment = TextAlignment.Center;
        box.FontSize = 18;
        box.FontWeight = FontWeights.SemiBold;
        box.Margin = new Thickness(0);
        box.Padding = new Thickness(0);
        TextBlock unit = new()
        {
            Text = unitText,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        minus.Margin = new Thickness(0, 0, 6, 0);
        plus.Margin = new Thickness(6, 0, 0, 0);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(minus);
        actions.Children.Add(box);
        actions.Children.Add(plus);
        actions.Children.Add(unit);

        Grid header = new();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock title = new()
        {
            Text = titleText,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        FrameworkElement titleBlock = title;
        if (!string.IsNullOrEmpty(hint))
        {
            StackPanel titleStack = new()
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            titleStack.Children.Add(title);
            titleStack.Children.Add(new TextBlock
            {
                Text = hint,
                Style = (Style)FindResource("MutedText"),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            });
            titleBlock = titleStack;
        }
        Grid.SetColumn(actions, 1);
        header.Children.Add(titleBlock);
        header.Children.Add(actions);

        slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(getValue(), minimum, maximum),
            IsEnabled = enabled,
            Style = (Style)FindResource("RoundSlider"),
            Margin = new Thickness(0, 14, 0, 0),
            TickFrequency = 1,
            IsSnapToTickEnabled = true
        };
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingMargins) return;
            setValue(Math.Clamp((int)Math.Round(e.NewValue), minimum, maximum));
        };
        valueBox.TextChanged += (_, _) =>
        {
            if (_syncingMargins) return;
            if (!int.TryParse(valueBox.Text.Trim(), out int parsed)) return;
            setValue(Math.Clamp(parsed, minimum, maximum));
        };
        valueBox.LostFocus += (_, _) => SetMarginBoxText(valueBox, getValue());
        minus.Click += (_, _) => setValue(Math.Clamp(getValue() - step, minimum, maximum));
        plus.Click += (_, _) => setValue(Math.Clamp(getValue() + step, minimum, maximum));

        DockPanel range = new() { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
        TextBlock minLabel = new() { Text = minimum.ToString(), Style = (Style)FindResource("MutedText") };
        TextBlock maxLabel = new() { Text = maximum.ToString(), Style = (Style)FindResource("MutedText") };
        DockPanel.SetDock(maxLabel, Dock.Right);
        range.Children.Add(minLabel);
        range.Children.Add(maxLabel);

        StackPanel body = new();
        body.Children.Add(header);
        body.Children.Add(slider);
        body.Children.Add(range);
        return new Border
        {
            Style = (Style)FindResource("Card"),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 10),
            Child = body
        };
    }

    private void SetAllCoreMargin(int value)
    {
        if (!_coCanWrite) return;
        int clamped = Math.Clamp(value, _coMinimum, _coMaximum);
        for (int core = 0; core < _coreMargins.Length; core++)
        {
            _coreMargins[core] = clamped;
        }
        RefreshCoControls();
    }

    private void SetCcdMargin(int first, int count, int value)
    {
        if (!_coPerCoreWrite) return;
        int clamped = Math.Clamp(value, _coMinimum, _coMaximum);
        for (int core = first; core < first + count && core < _coreMargins.Length; core++)
        {
            _coreMargins[core] = clamped;
        }
        RefreshCoControls();
    }

    private void StepCoreMargin(int core, int delta)
    {
        if (!_coPerCoreWrite || core < 0 || core >= _coreMargins.Length) return;
        _coreMargins[core] = Math.Clamp(_coreMargins[core] + delta, _coMinimum, _coMaximum);
        RefreshCoControls();
    }

    private void AdjustCcd(int first, int count, int delta, bool reset)
    {
        if (!_coPerCoreWrite) return;
        for (int core = first; core < first + count && core < _coreMargins.Length; core++)
        {
            _coreMargins[core] = reset
                ? 0
                : Math.Clamp(_coreMargins[core] + delta, _coMinimum, _coMaximum);
        }
        RefreshCoControls();
    }

    private void OnPerCoreBoxChanged(int core, TextBox box)
    {
        if (_syncingMargins || !_coPerCoreWrite || core < 0 || core >= _coreMargins.Length) return;
        if (!int.TryParse(box.Text.Trim(), out int parsed)) return;
        int clamped = Math.Clamp(parsed, _coMinimum, _coMaximum);
        if (_coreMargins[core] == clamped) return;
        _coreMargins[core] = clamped;
        RefreshCoControls();
    }

    private void RefreshCoControls()
    {
        if (_coreMargins.Length == 0) return;
        bool previous = _syncingMargins;
        _syncingMargins = true;
        try
        {
            int allValue = _coreMargins[0];
            if (_allCoreCoSlider != null && Math.Abs(_allCoreCoSlider.Value - allValue) > 0.001)
            {
                _allCoreCoSlider.Value = Math.Clamp(allValue, (int)_allCoreCoSlider.Minimum, (int)_allCoreCoSlider.Maximum);
            }
            if (_allCoreCoBox != null && _allCoreCoBox.Text != allValue.ToString())
            {
                _allCoreCoBox.Text = allValue.ToString();
            }
            foreach (CcdMarginControl ccd in _ccdControls)
            {
                int value = _coreMargins[ccd.First];
                if (Math.Abs(ccd.Slider.Value - value) > 0.001)
                {
                    ccd.Slider.Value = Math.Clamp(value, (int)ccd.Slider.Minimum, (int)ccd.Slider.Maximum);
                }
                if (ccd.Box.Text != value.ToString())
                {
                    ccd.Box.Text = value.ToString();
                }
            }
            for (int core = 0; core < _perCoreInputs.Length && core < _coreMargins.Length; core++)
            {
                TextBox box = _perCoreInputs[core];
                string text = _coreMargins[core].ToString();
                if (box.Text != text)
                {
                    box.Text = text;
                }
            }
        }
        finally
        {
            _syncingMargins = previous;
        }
    }

    private void SetMarginBoxText(TextBox box, int value)
    {
        string text = value.ToString();
        if (box.Text == text) return;
        bool previous = _syncingMargins;
        _syncingMargins = true;
        try
        {
            box.Text = text;
        }
        finally
        {
            _syncingMargins = previous;
        }
    }

    private Border BuildPerCoreCcdCard(int ccd, int first, int count, bool editable)
    {
        UniformGrid grid = new() { Columns = 4 };
        for (int local = 0; local < count; local++)
        {
            int core = first + local;
            TextBox box = CreateValueBox(_coreMargins[core].ToString(), editable);
            box.Width = 46;
            box.Height = 28;
            box.HorizontalAlignment = HorizontalAlignment.Center;
            box.TextAlignment = TextAlignment.Center;
            box.FontSize = 15;
            box.FontWeight = FontWeights.SemiBold;
            box.Margin = new Thickness(0);
            box.TextChanged += (_, _) => OnPerCoreBoxChanged(core, box);
            box.LostFocus += (_, _) => SetMarginBoxText(box, core < _coreMargins.Length ? _coreMargins[core] : 0);
            _perCoreInputs[core] = box;
            grid.Children.Add(BuildPerCoreCell(core, box, editable));
        }
        TextBlock title = new()
        {
            Text = "CCD " + ccd,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Button minus = CreateCoreStepButton("−", editable, WpfStrings.L("本 CCD 全部降低 1", "Decrease all cores in this CCD by 1"));
        Button reset = CreateCoreStepButton("↺", editable, WpfStrings.L("本 CCD 重置为 0", "Reset this CCD to 0"));
        Button plus = CreateCoreStepButton("+", editable, WpfStrings.L("本 CCD 全部提高 1", "Increase all cores in this CCD by 1"));
        minus.Margin = new Thickness(0, 0, 6, 0);
        reset.Margin = new Thickness(0, 0, 6, 0);
        minus.Click += (_, _) => AdjustCcd(first, count, -1, reset: false);
        reset.Click += (_, _) => AdjustCcd(first, count, 0, reset: true);
        plus.Click += (_, _) => AdjustCcd(first, count, 1, reset: false);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(minus);
        actions.Children.Add(reset);
        actions.Children.Add(plus);
        Grid header = new() { Margin = new Thickness(12, 8, 12, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 0);
        Grid.SetColumn(actions, 1);
        header.Children.Add(title);
        header.Children.Add(actions);
        StackPanel body = new();
        body.Children.Add(header);
        body.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("CardBorderBrush") });
        body.Children.Add(grid);
        return new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            Background = (Brush)FindResource("CardBrush"),
            Margin = new Thickness(0, 0, 0, 10),
            Child = body
        };
    }

    private Border BuildPerCoreCell(int core, TextBox box, bool editable)
    {
        TextBlock label = new()
        {
            Text = "C" + core,
            Style = (Style)FindResource("MutedText"),
            HorizontalAlignment = HorizontalAlignment.Center,
            FontSize = 11
        };
        Button minus = CreateCoreStepButton("−", editable, WpfStrings.L("降低 1", "Decrease by 1"));
        Button plus = CreateCoreStepButton("+", editable, WpfStrings.L("提高 1", "Increase by 1"));
        minus.Click += (_, _) => StepCoreMargin(core, -1);
        plus.Click += (_, _) => StepCoreMargin(core, 1);
        Grid row = new() { Margin = new Thickness(0, 2, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(minus, 0);
        Grid.SetColumn(box, 1);
        Grid.SetColumn(plus, 2);
        row.Children.Add(minus);
        row.Children.Add(box);
        row.Children.Add(plus);
        StackPanel panel = new();
        panel.Children.Add(label);
        panel.Children.Add(row);
        return new Border
        {
            BorderBrush = (Brush)FindResource("CardBorderBrush"),
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(8),
            Child = panel
        };
    }

    private Button CreateSpinButton(string text, bool enabled, string toolTip)
    {
        Button button = CreateCoreStepButton(text, enabled, toolTip);
        button.Width = 28;
        button.Height = 28;
        button.FontSize = 16;
        return button;
    }

    private Button CreateCoreStepButton(string text, bool enabled, string toolTip)
    {
        return new Button
        {
            Content = text,
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            FontSize = 14,
            Style = (Style)FindResource("FlatButton"),
            IsEnabled = enabled,
            ToolTip = toolTip
        };
    }

    private TextBox CreateValueBox(string text, bool enabled)
    {
        TextBox box = new()
        {
            Text = text,
            Width = 74,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 2),
            TextAlignment = TextAlignment.Right,
            IsEnabled = enabled,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 0, 4, 0)
        };
        box.SetResourceReference(BackgroundProperty, "ControlBrush");
        box.SetResourceReference(ForegroundProperty, "TextBrush");
        box.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
        box.BorderThickness = new Thickness(1);
        return box;
    }

    private void AddFMaxCard(CpuFMaxProbe fmax)
    {
        int minimum = (int)CpuTuningService.FMaxMinimum;
        int maximum = (int)CpuTuningService.FMaxMaximum;
        bool writable = CpuTuningService.FMaxWritableCapability;
        decimal start = fmax.Current ?? CpuTuningService.LoadSavedFMax() ?? minimum;
        _fmaxValue = Math.Clamp((int)Math.Round(start), minimum, maximum);
        _fmaxInitialValue = _fmaxValue;

        Button minus = CreateSpinButton("−", writable, WpfStrings.L("降低 10", "Decrease by 10"));
        Button plus = CreateSpinButton("+", writable, WpfStrings.L("提高 10", "Increase by 10"));
        TextBox box = CreateValueBox(_fmaxValue.ToString(), writable);
        box.Width = 76;
        box.Height = 28;
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.TextAlignment = TextAlignment.Center;
        box.FontSize = 18;
        box.FontWeight = FontWeights.SemiBold;
        box.Margin = new Thickness(0);
        box.Padding = new Thickness(0);
        _fmaxBox = box;
        TextBlock unit = new()
        {
            Text = "MHz",
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        minus.Margin = new Thickness(0, 0, 6, 0);
        plus.Margin = new Thickness(6, 0, 0, 0);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(minus);
        actions.Children.Add(box);
        actions.Children.Add(plus);
        actions.Children.Add(unit);

        Grid header = new();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock title = new()
        {
            Text = WpfStrings.L("频率上限", "Frequency limit"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(actions, 1);
        header.Children.Add(title);
        header.Children.Add(actions);

        Slider slider = new()
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = _fmaxValue,
            IsEnabled = writable,
            Style = (Style)FindResource("RoundSlider"),
            Margin = new Thickness(0, 14, 0, 0),
            TickFrequency = 10,
            IsSnapToTickEnabled = true
        };
        _fmaxSlider = slider;
        slider.ValueChanged += (_, e) =>
        {
            if (_syncingFMax) return;
            _fmaxValue = Math.Clamp((int)Math.Round(e.NewValue), minimum, maximum);
            SyncFMaxControls();
        };
        box.TextChanged += (_, _) =>
        {
            if (_syncingFMax) return;
            if (!int.TryParse(box.Text.Trim(), out int parsed)) return;
            _fmaxValue = Math.Clamp(parsed, minimum, maximum);
            SyncFMaxControls(updateBox: false);
        };
        box.LostFocus += (_, _) => SyncFMaxControls();
        minus.Click += (_, _) =>
        {
            _fmaxValue = Math.Clamp(_fmaxValue - 10, minimum, maximum);
            SyncFMaxControls();
        };
        plus.Click += (_, _) =>
        {
            _fmaxValue = Math.Clamp(_fmaxValue + 10, minimum, maximum);
            SyncFMaxControls();
        };

        DockPanel range = new() { Margin = new Thickness(0, 4, 0, 0), LastChildFill = false };
        TextBlock minLabel = new() { Text = minimum.ToString(), Style = (Style)FindResource("MutedText") };
        TextBlock maxLabel = new() { Text = maximum.ToString(), Style = (Style)FindResource("MutedText") };
        DockPanel.SetDock(maxLabel, Dock.Right);
        range.Children.Add(minLabel);
        range.Children.Add(maxLabel);

        StackPanel body = new();
        body.Children.Add(header);
        body.Children.Add(slider);
        body.Children.Add(range);
        OptionsPanel.Children.Add(new Border
        {
            Style = (Style)FindResource("Card"),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 10),
            Child = body
        });
    }

    private void SyncFMaxControls(bool updateBox = true)
    {
        bool previous = _syncingFMax;
        _syncingFMax = true;
        try
        {
            if (_fmaxSlider != null && Math.Abs(_fmaxSlider.Value - _fmaxValue) > 0.001)
            {
                _fmaxSlider.Value = Math.Clamp(_fmaxValue, (int)_fmaxSlider.Minimum, (int)_fmaxSlider.Maximum);
            }
            if (updateBox && _fmaxBox != null && _fmaxBox.Text != _fmaxValue.ToString())
            {
                _fmaxBox.Text = _fmaxValue.ToString();
            }
        }
        finally
        {
            _syncingFMax = previous;
        }
    }

    private void AddCurrentLimitsSection(CpuCurrentLimitsProbe limits)
    {
        _currentLimits = limits;
        bool writable = limits.Supported && limits.Writable;
        int minimum = (int)limits.Minimum;
        int maximum = (int)limits.Maximum;
        int? readTdc = limits.TdcAmps.HasValue ? (int)limits.TdcAmps.Value : CpuTuningService.LoadSavedTdc();
        int? readEdc = limits.EdcAmps.HasValue ? (int)limits.EdcAmps.Value : CpuTuningService.LoadSavedEdc();
        if (readTdc is < 1 or > 500) readTdc = null;
        if (readEdc is < 1 or > 500) readEdc = null;
        _tdcValue = Math.Clamp(readTdc ?? minimum, minimum, maximum);
        int edc = readEdc.HasValue ? Math.Clamp(readEdc.Value, minimum, maximum) : _tdcValue;
        if (edc < _tdcValue)
        {
            Logger.WriteLine($"[cpu-current] EDC {edc} A is below TDC {_tdcValue} A; EDC normalized to {_tdcValue} A");
            edc = _tdcValue;
        }
        _edcValue = edc;
        _tdcInitialValue = _tdcValue;
        _edcInitialValue = _edcValue;

        OptionsPanel.Children.Add(new TextBlock
        {
            Text = WpfStrings.L("CURRENT LIMIT / 电流限制", "CURRENT LIMIT / Current limits"),
            Style = (Style)FindResource("SectionTitle"),
            Margin = new Thickness(0, 10, 0, 8)
        });
        string unavailable = WpfStrings.L("不可用", "Unavailable");
        string unread = WpfStrings.L("未读到当前值", "Not read");
        string? tdcHint = !writable ? unavailable : (limits.TdcAmps.HasValue ? null : unread);
        string? edcHint = !writable ? unavailable : (limits.EdcAmps.HasValue ? null : unread);
        OptionsPanel.Children.Add(BuildMarginCard(
            WpfStrings.L("持续电流", "Sustained current"),
            writable,
            minimum,
            maximum,
            () => _tdcValue,
            value =>
            {
                int next = Math.Clamp(value, minimum, maximum);
                if (next > _edcValue)
                {
                    next = _edcValue;
                }
                _tdcValue = next;
                SyncCurrentLimitControls();
            },
            out _tdcSlider,
            out _tdcBox,
            "A",
            1,
            tdcHint));
        OptionsPanel.Children.Add(BuildMarginCard(
            WpfStrings.L("峰值电流", "Peak current"),
            writable,
            minimum,
            maximum,
            () => _edcValue,
            value =>
            {
                int next = Math.Clamp(value, minimum, maximum);
                if (next < _tdcValue)
                {
                    _tdcValue = next;
                }
                _edcValue = next;
                SyncCurrentLimitControls();
            },
            out _edcSlider,
            out _edcBox,
            "A",
            1,
            edcHint));
        if (!writable)
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = WpfStrings.L("当前平台没有可用的持续电流 / 峰值电流写入命令。",
                    "No TDC/EDC write command is available on this platform."),
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = string.IsNullOrWhiteSpace(limits.Detail) ? null : limits.Detail,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
        else if (!limits.TdcAmps.HasValue && !limits.EdcAmps.HasValue)
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = WpfStrings.L("当前 PM 表未提供电流上限回读，应用时只校验命令是否被接受。",
                    "The current PM table does not expose current-limit read-back; apply will only confirm the command was accepted."),
                Style = (Style)FindResource("MutedText"),
                TextWrapping = TextWrapping.Wrap,
                ToolTip = string.IsNullOrWhiteSpace(limits.Detail) ? null : limits.Detail,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
    }

    private void SyncCurrentLimitControls()
    {
        bool previous = _syncingMargins;
        _syncingMargins = true;
        try
        {
            if (_tdcSlider != null && Math.Abs(_tdcSlider.Value - _tdcValue) > 0.001)
            {
                _tdcSlider.Value = Math.Clamp(_tdcValue, (int)_tdcSlider.Minimum, (int)_tdcSlider.Maximum);
            }
            if (_tdcBox != null && _tdcBox.Text != _tdcValue.ToString())
            {
                _tdcBox.Text = _tdcValue.ToString();
            }
            if (_edcSlider != null && Math.Abs(_edcSlider.Value - _edcValue) > 0.001)
            {
                _edcSlider.Value = Math.Clamp(_edcValue, (int)_edcSlider.Minimum, (int)_edcSlider.Maximum);
            }
            if (_edcBox != null && _edcBox.Text != _edcValue.ToString())
            {
                _edcBox.Text = _edcValue.ToString();
            }
        }
        finally
        {
            _syncingMargins = previous;
        }
    }

    private async Task ApplyOptionAsync(CpuTuningOption option, Slider slider)
    {
        try
        {
            decimal value = (decimal)slider.Value;
            CpuTuningResult result = await Task.Run(() => CpuTuningService.Apply(option.Id, value));
            if (await HandleConflictAsync()) return;
            string label = option.Id == "amd-co"
                ? WpfStrings.L("CPU 负压", "CPU Curve Optimizer")
                : Localized(option.LabelKey);
            ShowLiveStatus(CpuOutcomeSummary(label, result), result.Detail);
            if (!result.Success)
            {
                return;
            }
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("调节失败。", "Tuning failed."), ex.ToString());
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            if (Confirm(WpfStrings.L("恢复本次修改前的电压偏移，并清除已保存的电压配置？", "Restore the original voltage offsets and clear the saved voltage settings?"),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                await UpdateIntelVoltageAsync(restore: true);
            }
            return;
        }
        if (Confirm(WpfStrings.CpuTuningWindow_xaml_MessageBoxShowthis, "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            CpuTuningResult result = await Task.Run(() => CpuTuningService.ResetAll());
            if (await HandleConflictAsync()) return;
            LoadProbe();
            ShowLiveStatus(
                result.Success ? WpfStrings.L("已恢复原值。", "Original values restored.") : WpfStrings.L("恢复原值失败。", "Restoring original values failed."),
                result.Detail);
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("恢复原值失败。", "Restoring original values failed."), ex.ToString());
        }
    }

    private async void SaveAndApply_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            SaveIntelVoltageSnapshot();
            return;
        }
        await SaveAndApplyAsync();
    }

    private async Task SaveAndApplyAsync()
    {
        int[]? coValues = null;
        if (_coCanWrite && _coreMargins.Length > 0
            && !_coreMargins.SequenceEqual(_coInitialValues))
        {
            coValues = (int[])_coreMargins.Clone();
        }
        int? fmaxValue = null;
        if (_fmaxBox != null && CpuTuningService.FMaxWritableCapability)
        {
            if (!int.TryParse(_fmaxBox.Text.Trim(), out int fmax))
            {
                ShowLiveStatus(WpfStrings.L("频率上限必须为整数。", "Frequency limit must be an integer."));
                return;
            }
            int parsed = Math.Clamp(fmax, (int)CpuTuningService.FMaxMinimum, (int)CpuTuningService.FMaxMaximum);
            _fmaxValue = parsed;
            SyncFMaxControls();
            if (parsed != _fmaxInitialValue)
            {
                fmaxValue = parsed;
            }
        }
        bool applyTdc = false;
        bool applyEdc = false;
        int tdcValue = _tdcValue;
        int edcValue = _edcValue;
        if (_currentLimits is { Writable: true })
        {
            if (_tdcBox != null)
            {
                if (!int.TryParse(_tdcBox.Text.Trim(), out int tdc))
                {
                    ShowLiveStatus(WpfStrings.L("电流上限必须为整数。", "Current limit must be an integer."));
                    return;
                }
                tdcValue = Math.Clamp(tdc, (int)CpuTuningService.CurrentLimitMinimum, (int)CpuTuningService.CurrentLimitMaximum);
                _tdcValue = tdcValue;
            }
            if (_edcBox != null)
            {
                if (!int.TryParse(_edcBox.Text.Trim(), out int edc))
                {
                    ShowLiveStatus(WpfStrings.L("电流上限必须为整数。", "Current limit must be an integer."));
                    return;
                }
                edcValue = Math.Clamp(edc, (int)CpuTuningService.CurrentLimitMinimum, (int)CpuTuningService.CurrentLimitMaximum);
                if (edcValue < tdcValue)
                {
                    _tdcValue = edcValue;
                    tdcValue = edcValue;
                }
                _edcValue = edcValue;
            }
            applyTdc = tdcValue != _tdcInitialValue;
            applyEdc = edcValue != _edcInitialValue;
            if (applyTdc || applyEdc)
            {
                SyncCurrentLimitControls();
            }
        }
        if (coValues == null && !fmaxValue.HasValue && !applyTdc && !applyEdc)
        {
            ShowLiveStatus(WpfStrings.L("没有需要保存的改动。", "No changes to save."));
            return;
        }
        try
        {
            List<string> details = new();
            List<(string Label, CpuTuningResult Result)> outcomes = new();
            if (coValues != null)
            {
                CpuTuningResult co;
                if (_coPerCoreWrite)
                {
                    co = await Task.Run(() => CpuTuningService.ApplyPerCore(coValues));
                }
                else
                {
                    coValues = Enumerable.Repeat(coValues[0], coValues.Length).ToArray();
                    co = await Task.Run(() => CpuTuningService.Apply("amd-co", coValues[0]));
                }
                if (await HandleConflictAsync()) return;
                details.Add(co.Detail);
                outcomes.Add((WpfStrings.L("CPU 负压", "CPU Curve Optimizer"), co));
                if (co.Success)
                {
                    int allCore = coValues.All(v => v == coValues[0])
                        ? coValues[0]
                        : (CpuTuningService.LoadSavedAllCore() ?? coValues[0]);
                    CpuTuningService.SaveSettings(coValues, allCore);
                }
            }
            if (fmaxValue.HasValue)
            {
                CpuTuningResult fmaxResult = await Task.Run(() => CpuTuningService.ApplyFMax(fmaxValue.Value));
                if (await HandleConflictAsync()) return;
                details.Add(fmaxResult.Detail);
                outcomes.Add((WpfStrings.L("频率上限", "Frequency limit"), fmaxResult));
                if (fmaxResult.Success)
                {
                    CpuTuningService.SaveFMax(fmaxValue.Value);
                }
            }
            if (applyTdc || applyEdc)
            {
                int? savedTdc = null;
                int? savedEdc = null;
                if (applyTdc && _tdcBox != null)
                {
                    CpuTuningResult tdcResult = await Task.Run(() => CpuTuningService.ApplyTdcLimit(tdcValue));
                    if (await HandleConflictAsync()) return;
                    details.Add(tdcResult.Detail);
                    outcomes.Add((WpfStrings.L("持续电流", "Sustained current"), tdcResult));
                    if (tdcResult.Success)
                    {
                        savedTdc = tdcValue;
                    }
                }
                if (applyEdc && _edcBox != null)
                {
                    CpuTuningResult edcResult = await Task.Run(() => CpuTuningService.ApplyEdcLimit(edcValue));
                    if (await HandleConflictAsync()) return;
                    details.Add(edcResult.Detail);
                    outcomes.Add((WpfStrings.L("峰值电流", "Peak current"), edcResult));
                    if (edcResult.Success)
                    {
                        savedEdc = edcValue;
                    }
                }
                if (savedTdc.HasValue || savedEdc.HasValue)
                {
                    CpuTuningService.SaveCurrentLimits(savedTdc, savedEdc);
                }
            }
            string detailText = string.Join(Environment.NewLine, details);
            if (outcomes.All(item => item.Result.Success))
            {
                LoadProbe();
            }
            ShowLiveStatus(CpuOutcomeDetails(outcomes), detailText);
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("保存并应用失败。", "Failed to save and apply."), ex.ToString());
        }
    }

    private async void LoadSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            await UpdateIntelVoltageAsync(applySaved: true);
            return;
        }
        try
        {
            int coreCount = CpuTuningService.PerCoreCapacity;
            IReadOnlyList<int?> saved = CpuTuningService.LoadSavedPerCore(coreCount);
            if (saved.Count == 0 || saved.All(v => !v.HasValue))
            {
                ShowLiveStatus(WpfStrings.L("没有可读取的每核负压存档。", "No saved per-core voltage profile is available."));
                return;
            }
            List<string> details = new();
            List<(string Label, CpuTuningResult Result)> outcomes = new();
            int[] values = saved.Select((v, i) => v ?? 0).ToArray();
            CpuTuningResult co = await Task.Run(() => CpuTuningService.ApplyPerCore(values));
            if (await HandleConflictAsync()) return;
            details.Add(co.Detail);
            outcomes.Add((WpfStrings.L("CPU 负压", "CPU Curve Optimizer"), co));
            int? fmax = CpuTuningService.LoadSavedFMax();
            if (fmax.HasValue && CpuTuningService.FMaxWritableCapability)
            {
                CpuTuningResult fr = await Task.Run(() => CpuTuningService.ApplyFMax(fmax.Value));
                if (await HandleConflictAsync()) return;
                details.Add(fr.Detail);
                outcomes.Add((WpfStrings.L("频率上限", "Frequency limit"), fr));
            }
            if (_currentLimits is { Writable: true })
            {
                int? tdc = CpuTuningService.LoadSavedTdc();
                if (tdc.HasValue)
                {
                    CpuTuningResult tr = await Task.Run(() => CpuTuningService.ApplyTdcLimit(tdc.Value));
                    if (await HandleConflictAsync()) return;
                    details.Add(tr.Detail);
                    outcomes.Add((WpfStrings.L("持续电流", "Sustained current"), tr));
                }
                int? edc = CpuTuningService.LoadSavedEdc();
                if (edc.HasValue)
                {
                    CpuTuningResult er = await Task.Run(() => CpuTuningService.ApplyEdcLimit(edc.Value));
                    if (await HandleConflictAsync()) return;
                    details.Add(er.Detail);
                    outcomes.Add((WpfStrings.L("峰值电流", "Peak current"), er));
                }
            }
            LoadProbe();
            ShowLiveStatus(
                CpuOutcomeDetails(outcomes, WpfStrings.L("已应用存档。", "Saved profile applied.")),
                string.Join(Environment.NewLine, details));
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("应用存档失败。", "Failed to apply the saved profile."), ex.ToString());
        }
    }

    private void AutoApply_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            SetIntelVoltageAutoApply();
            return;
        }
        bool enabled = AutoApplyCheck.IsChecked == true;
        if (enabled && Confirm(
                WpfStrings.CpuAutoApplyConfirm,
                "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            AutoApplyCheck.IsChecked = false;
            return;
        }
        CpuTuningService.SetAutoApply(enabled);
        ShowLiveStatus(enabled
            ? WpfStrings.L("已开启开机自动应用。", "Startup auto-apply enabled.")
            : WpfStrings.L("已关闭开机自动应用。", "Startup auto-apply disabled."));
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_embedded)
        {
            return;
        }
        Close();
    }

    // ==========================================================================================
    // 顶部分页：CPU 调节 / 显卡调节（占位）/ 电源计划调节
    // ==========================================================================================

    private void InitializeTuningTabs()
    {
        EcTabButton.Visibility = WpfBackend.EcConfigSupported ? Visibility.Visible : Visibility.Collapsed;
        CpuTabButton.Content = WpfStrings.L("CPU 调节", "CPU tuning");
        GpuTabButton.Content = WpfStrings.L("显卡调节", "GPU tuning");
        PowerPlanTabButton.Content = WpfStrings.L("电源计划调节", "Power plan");
        GpuVfTitle.Text = WpfStrings.L("显卡电压曲线", "GPU voltage-frequency curve");
        GpuVfModel.Text = ReadCachedGpuModel();
        GpuVfHint.Text = WpfStrings.Get("GpuVfEditorHint");
        GpuVfAutoApplyToggle.IsChecked = MROToolkit.AppConfig.Is("gpu_vf_curve_auto_apply");
        GpuVfEditor.Edited += (_, _) => UpdateGpuVfSelection();
        GpuVfEditor.SelectionChanged += (_, _) => UpdateGpuVfSelection();
        UpdateGpuVfSelection();
        GpuVfProbeButton.Content = WpfStrings.L("读取曲线", "Read curve");
        GpuVfApplyButton.Content = WpfStrings.L("应用曲线", "Apply curve");
        GpuVfResetButton.Content = WpfStrings.L("恢复原厂", "Restore stock");
        GpuVfSlotApplyButton.Content = WpfStrings.L("应用", "Apply");
        GpuVfSlotApplyButton.ToolTip = WpfStrings.L("将所选槽位应用到显卡", "Apply the selected slot to the GPU");
        GpuVfSlotRenameButton.Content = WpfStrings.L("重命名", "Rename");
        GpuVfSlotAddButton.Content = WpfStrings.L("新增槽位", "Add slot");
        GpuVfSlotSaveButton.Content = WpfStrings.L("保存槽位", "Save slot");
        GpuVfSlotDeleteButton.Content = WpfStrings.L("删除槽位", "Delete slot");
        GpuVfBindButton.Content = WpfStrings.L("绑定当前槽位", "Bind slot");
        GpuVfUnbindButton.Content = WpfStrings.L("解除绑定", "Unbind");
        LoadGpuVfSlots();
        RefreshGpuCurveAvailability();
        InitializeGpuTuningControls();

        PowerSchemeTitle.Text = WpfStrings.L("WINDOWS POWER SCHEME / 系统电源方案", "WINDOWS POWER SCHEME / System power scheme");
        PowerBindLabel.Text = WpfStrings.L("电源计划与性能模式绑定", "Power plan binding");
        PowerBindButton.Content = WpfStrings.L("绑定所选方案", "Bind selected");
        PowerUnbindButton.Content = WpfStrings.L("解除绑定", "Unbind");
        PowerOverlayLabel.Text = WpfStrings.L("电源模式", "Power mode");
        PowerOverlayAcLabel.Text = WpfStrings.L("插电", "AC");
        PowerOverlayDcLabel.Text = WpfStrings.L("离电", "Battery");
        PopulatePowerOverlayCombo(PowerOverlayAcCombo);
        PopulatePowerOverlayCombo(PowerOverlayDcCombo);

        ProcessorPolicyTitle.Text = WpfStrings.L("PROCESSOR POLICY / 处理器策略", "PROCESSOR POLICY / Processor policy");
        AcSupplyButton.Content = WpfStrings.L("交流电 (AC)", "AC power");
        DcSupplyButton.Content = WpfStrings.L("电池 (DC)", "Battery (DC)");
        EppLabel.Text = WpfStrings.L("处理器能效偏好", "Processor energy preference");
        MaxStateLabel.Text = WpfStrings.L("最大处理器状态", "Maximum processor state");
        MinStateLabel.Text = WpfStrings.L("最小处理器状态", "Minimum processor state");
        CoolingLabel.Text = WpfStrings.L("系统散热方式", "System cooling policy");
        CoolingPassiveButton.Content = WpfStrings.L("被动", "Passive");
        CoolingActiveButton.Content = WpfStrings.L("主动", "Active");
        CoreParkingLabel.Text = WpfStrings.L("最少可用核心", "Minimum active cores");
        BoostModeLabel.Text = WpfStrings.L("性能提升模式", "Performance boost mode");
        MaxFreqLabel.Text = WpfStrings.L("处理器最大频率", "Maximum processor frequency");
        MaxFreqHint.Text = WpfStrings.L("0 = 不限制", "0 = no limit");
        AspmLabel.Text = WpfStrings.L("PCIe 电源管理", "PCIe power management");
        AspmOffButton.Content = WpfStrings.L("关闭", "Off");
        AspmModerateButton.Content = WpfStrings.L("中等节能", "Moderate");
        AspmMaxButton.Content = WpfStrings.L("最大节能", "Maximum savings");
        IdleDisableLabel.Text = WpfStrings.L("空闲保持唤醒", "Idle keep awake");
        PowerPlanReadButton.Content = WpfStrings.L("读取", "Read");
        PowerPlanApplyButton.Content = WpfStrings.L("应用", "Apply");

        BoostModeCombo.Items.Clear();
        foreach ((string name, int value) in PowerPlanTuningService.BoostModes())
        {
            BoostModeCombo.Items.Add(new ComboBoxItem { Content = name, Tag = value.ToString() });
        }
        SelectTab(TuningTab.Cpu);
        _policyLoading = false;
        _bindingLoading = false;
    }

    private static void PopulatePowerOverlayCombo(ComboBox combo)
    {
        combo.Items.Clear();
        combo.Items.Add(new ComboBoxItem { Content = WpfStrings.L("能效优先", "Best efficiency"), Tag = "0" });
        combo.Items.Add(new ComboBoxItem { Content = WpfStrings.L("平衡", "Balanced"), Tag = "1" });
        combo.Items.Add(new ComboBoxItem { Content = WpfStrings.L("高性能", "Best performance"), Tag = "2" });
    }

    private void CpuTab_Click(object sender, RoutedEventArgs e) => SelectTab(TuningTab.Cpu);

    private void GpuTab_Click(object sender, RoutedEventArgs e) => SelectTab(TuningTab.Gpu);

    private void PowerPlanTab_Click(object sender, RoutedEventArgs e) => SelectTab(TuningTab.PowerPlan);

    private void EcTab_Click(object sender, RoutedEventArgs e)
    {
        if (WpfBackend.EcConfigSupported) SelectTab(TuningTab.Ec);
    }

    private void SelectTab(TuningTab tab)
    {
        TuningTab previousTab = _activeTab;
        if (_activeTab != tab)
        {
            ClearTransientStatus(StatusText);
        }
        _activeTab = tab;
        CpuTabButton.IsChecked = tab == TuningTab.Cpu;
        GpuTabButton.IsChecked = tab == TuningTab.Gpu;
        PowerPlanTabButton.IsChecked = tab == TuningTab.PowerPlan;
        EcTabButton.IsChecked = tab == TuningTab.Ec;
        EcPage.Visibility = tab == TuningTab.Ec ? Visibility.Visible : Visibility.Collapsed;
        CpuPage.Visibility = tab == TuningTab.Cpu ? Visibility.Visible : Visibility.Collapsed;
        GpuPage.Visibility = tab == TuningTab.Gpu ? Visibility.Visible : Visibility.Collapsed;
        PowerPlanPage.Visibility = tab == TuningTab.PowerPlan ? Visibility.Visible : Visibility.Collapsed;
        AutoApplyPanel.Visibility = tab == TuningTab.Cpu ? Visibility.Visible : Visibility.Collapsed;
        CpuActions.Visibility = tab == TuningTab.Cpu ? Visibility.Visible : Visibility.Collapsed;
        PowerPlanActions.Visibility = tab == TuningTab.PowerPlan ? Visibility.Visible : Visibility.Collapsed;
        if (tab == TuningTab.PowerPlan && !_powerPlanLoaded)
        {
            LoadPowerPlanPage();
        }
        if (tab == TuningTab.Gpu)
        {
            RefreshGpuCurveAvailability();
            if (_gpuCurveAvailable && previousTab != TuningTab.Gpu)
            {
                _gpuVfLoaded = true;
                EnterGpuLiveMode();
            }
        }
        if (tab == TuningTab.Ec && !_ecEntryLoaded)
        {
            _ = ReadEcPageAsync();
        }
    }

    private void LoadGpuVfPage()
    {
        RefreshGpuCurveAvailability();
        if (!_gpuCurveAvailable) return;
        _gpuVfLoaded = true;
        EnterGpuLiveMode();
    }

    /// <summary>进入显卡调节页时清空槽位选择并读取显卡当前的实时值。</summary>
    private void EnterGpuLiveMode()
    {
        ClearGpuVfSlotSelection();
        LoadGpuTuningValues();
        _ = RefreshGpuVfLiveCurveAsync();
    }

    private void ClearGpuVfSlotSelection()
    {
        if (GpuVfSlotCombo.Items.Count == 0) return;
        bool previous = _gpuVfSlotLoading;
        _gpuVfSlotLoading = true;
        try
        {
            GpuVfSlotCombo.SelectedIndex = 0;
        }
        finally
        {
            _gpuVfSlotLoading = previous;
        }
        RefreshGpuVfSlotAvailability();
        RefreshGpuVfBindingState();
    }

    private async Task RefreshGpuVfLiveCurveAsync()
    {
        if (!_gpuCurveAvailable || !string.IsNullOrEmpty(SelectedGpuVfSlot)) return;
        int seq = ++_gpuVfLiveCurveSeq;
        try
        {
            var probe = await Task.Run(() => (State: WpfBackend.ProbeGpuVfCurve(), Model: ReadGpuModel()));
            if (seq != _gpuVfLiveCurveSeq || !string.IsNullOrEmpty(SelectedGpuVfSlot)) return;
            GpuVfModel.Text = probe.Model;
            if (!probe.State.Available)
            {
                ShowTransientStatus(GpuVfStatus, WpfStrings.L("显卡曲线不可用。", "GPU curve is unavailable."), probe.State.Error);
                return;
            }
            GpuVfFullRangeToggle.IsChecked = false;
            GpuVfEditor.SetFullRange(false);
            GpuVfEditor.SetPoints(probe.State.Points);
            ShowTransientStatus(
                GpuVfStatus,
                WpfStrings.L("已读取实时显卡曲线。", "Live GPU curve loaded."),
                WpfStrings.L(
                    $"{probe.State.Points.Count} 个锚点 · 电压 {probe.State.MinimumVoltageMv}–{probe.State.MaximumVoltageMv} mV · 最高 {probe.State.MaximumFrequencyMhz} MHz",
                    $"{probe.State.Points.Count} anchors · voltage {probe.State.MinimumVoltageMv}-{probe.State.MaximumVoltageMv} mV · max {probe.State.MaximumFrequencyMhz} MHz"));
            GpuVfApplyButton.IsEnabled = GpuVfEditor.Points.Count > 0 && !IsGpuCoreOcActive();
            GpuVfResetButton.IsEnabled = GpuVfEditor.Points.Count > 0;
        }
        catch (Exception ex)
        {
            if (seq == _gpuVfLiveCurveSeq)
            ShowTransientStatus(GpuVfStatus, WpfStrings.L("显卡曲线读取失败。", "Failed to read the GPU curve."), ex.Message);
        }
    }


    private void RefreshGpuCurveAvailability()
    {
        bool available = WpfBackend.ShowDgpuRows;
        _gpuCurveAvailable = available;
        GpuPage.IsEnabled = available;
        GpuPage.Opacity = available ? 1.0 : 0.45;
        if (!available)
        {
            ShowTransientStatus(GpuVfStatus, WpfStrings.L("当前机型不具备独立显卡。", "This device has no discrete GPU."));
        }
        RefreshGpuTuningAvailability();
    }

    private void InitializeGpuTuningControls()
    {
        GpuOcTitle.Text = WpfStrings.L("显卡核心与显存超频", "GPU core and memory overclocking");
        GpuOcHint.Text = WpfStrings.L("显卡核心超频与显卡电压曲线互斥；显卡曲线生效时仅可调节显存超频。",
            "GPU core overclocking and the GPU voltage-frequency curve are mutually exclusive; only memory overclocking is available while the curve is active.");
        GpuCoreOffsetLabel.Text = WpfStrings.L("显卡核心偏移 (MHz)", "GPU core offset (MHz)");
        GpuMemoryOffsetLabel.Text = WpfStrings.L("显存偏移 (MHz)", "Memory offset (MHz)");
        GpuTuningApplyButton.Content = WpfStrings.L("应用", "Apply");
        GpuTuningResetButton.Content = WpfStrings.L("复位", "Reset");
        foreach (UIElement element in new UIElement[]
        {
            GpuVfEditor, GpuVfFullRangeToggle, GpuVfAutoApplyToggle, GpuVfApplyButton
        })
        {
            ToolTipService.SetShowOnDisabled(element, true);
        }
        LoadGpuTuningValues();
    }

    private void LoadGpuTuningValues()
    {
        _gpuTuningLoading = true;
        try
        {
            int coreMin = WpfBackend.GpuCoreOffsetUserMinimum;
            int coreMax = WpfBackend.GpuCoreOffsetUserMaximum;
            if (coreMin >= 0 && coreMax > coreMin)
            {
                GpuCoreOffsetSlider.Minimum = coreMin;
                GpuCoreOffsetSlider.Maximum = coreMax;
            }
            int memoryMin = WpfBackend.GpuMemoryOffsetUserMinimum;
            int memoryMax = WpfBackend.GpuMemoryOffsetUserMaximum;
            if (memoryMin >= 0 && memoryMax > memoryMin)
            {
                GpuMemoryOffsetSlider.Minimum = memoryMin;
                GpuMemoryOffsetSlider.Maximum = memoryMax;
            }
            else
            {
                // 读不到显存偏移范围时保底可调范围。
                GpuMemoryOffsetSlider.Minimum = -1000;
                GpuMemoryOffsetSlider.Maximum = 4000;
            }
            int core = _gpuTuningDraftLoaded ? _gpuTuningDraftCoreMhz : WpfBackend.GpuTuningCoreOffsetMhz;
            int memory = _gpuTuningDraftLoaded ? _gpuTuningDraftMemoryMhz : WpfBackend.GpuTuningMemoryOffsetMhz;
            if (string.IsNullOrEmpty(SelectedGpuVfSlot))
            {
                int liveCore = WpfBackend.EffectiveGpuCoreClockOffset;
                int liveMemory = WpfBackend.EffectiveGpuMemoryClockOffset;
                core = liveCore >= 0 ? liveCore : core;
                memory = liveMemory >= 0 ? liveMemory : memory;
            }
            GpuCoreOffsetSlider.Value = Math.Clamp(core, GpuCoreOffsetSlider.Minimum, GpuCoreOffsetSlider.Maximum);
            GpuMemoryOffsetSlider.Value = Math.Clamp(memory, GpuMemoryOffsetSlider.Minimum, GpuMemoryOffsetSlider.Maximum);
            _gpuTuningDraftCoreMhz = (int)Math.Round(GpuCoreOffsetSlider.Value);
            _gpuTuningDraftMemoryMhz = (int)Math.Round(GpuMemoryOffsetSlider.Value);
            _gpuTuningDraftLoaded = true;
        }
        finally
        {
            _gpuTuningLoading = false;
        }
        UpdateGpuTuningTexts();
        RefreshGpuTuningAvailability();
    }

    private void UpdateGpuTuningTexts()
    {
        _gpuTuningTextSyncing = true;
        try
        {
            if (GpuCoreOffsetText != null) GpuCoreOffsetText.Text = ((int)Math.Round(GpuCoreOffsetSlider.Value)).ToString(CultureInfo.InvariantCulture);
            if (GpuMemoryOffsetText != null) GpuMemoryOffsetText.Text = ((int)Math.Round(GpuMemoryOffsetSlider.Value)).ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _gpuTuningTextSyncing = false;
        }
    }

    private void GpuOffsetText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_gpuTuningLoading || _gpuTuningTextSyncing || sender is not TextBox textBox) return;
        Slider slider = ReferenceEquals(textBox, GpuCoreOffsetText) ? GpuCoreOffsetSlider : GpuMemoryOffsetSlider;
        if (!int.TryParse(textBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            || value < slider.Minimum || value > slider.Maximum) return;
        slider.Value = value;
    }

    private void GpuOffsetText_LostKeyboardFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox) return;
        Slider slider = ReferenceEquals(textBox, GpuCoreOffsetText) ? GpuCoreOffsetSlider : GpuMemoryOffsetSlider;
        if (int.TryParse(textBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            && value >= slider.Minimum && value <= slider.Maximum)
        {
            slider.Value = value;
            return;
        }
        UpdateGpuTuningTexts();
    }

    private void GpuOffsetText_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            GpuOffsetText_LostKeyboardFocus(sender, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void GpuTuningSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateGpuTuningTexts();
        if (!_gpuTuningLoading)
        {
            _gpuTuningDraftCoreMhz = (int)Math.Round(GpuCoreOffsetSlider.Value);
            _gpuTuningDraftMemoryMhz = (int)Math.Round(GpuMemoryOffsetSlider.Value);
            _gpuTuningDraftLoaded = true;
            RefreshGpuTuningAvailability();
        }
    }

    private void RefreshGpuTuningAvailability()
    {
        if (!_gpuCurveAvailable) return;
        bool curveActive = WpfBackend.GpuVfCurveActive;
        GpuCoreOffsetSlider.IsEnabled = !curveActive;
        GpuCoreOffsetText.IsEnabled = !curveActive;
        double coreOpacity = curveActive ? 0.45 : 1.0;
        GpuCoreOffsetLabel.Opacity = coreOpacity;
        GpuCoreOffsetSlider.Opacity = coreOpacity;
        GpuCoreOffsetText.Opacity = coreOpacity;
        string? coreTip = curveActive
            ? WpfStrings.L("显卡曲线启用时显卡核心超频不可用", "GPU core overclocking is unavailable while the GPU curve is enabled")
            : null;
        GpuCoreOffsetLabel.ToolTip = coreTip;
        GpuCoreOffsetSlider.ToolTip = coreTip;
        GpuCoreOffsetText.ToolTip = coreTip;

        ApplyGpuVfAvailability(IsGpuCoreOcActive());
        RefreshGpuVfSlotAvailability();
    }

    private bool IsGpuCoreOcActive() => WpfBackend.GpuTuningCoreOcActive
        || ((int)Math.Round(GpuCoreOffsetSlider.Value) != 0
            && string.IsNullOrEmpty(SelectedGpuVfSlot));

    /// <summary>核心超频开启时只禁用曲线编辑与应用；槽位保存、绑定与恢复原厂保持可用。</summary>
    private void ApplyGpuVfAvailability(bool coreOcActive)
    {
        bool editable = !coreOcActive && !_gpuVfApplying;
        GpuVfEditor.IsEnabled = editable;
        GpuVfEditor.Opacity = coreOcActive ? 0.45 : 1.0;
        GpuVfFullRangeToggle.IsEnabled = editable;
        GpuVfAutoApplyToggle.IsEnabled = editable;
        GpuVfProbeButton.IsEnabled = !_gpuVfApplying;
        GpuVfApplyButton.IsEnabled = editable && GpuVfEditor.Points.Count > 0;
        GpuVfResetButton.IsEnabled = !_gpuVfApplying && GpuVfEditor.Points.Count > 0;
        string? tip = coreOcActive
            ? WpfStrings.L("显卡核心超频开启时显卡电压曲线不可用", "GPU voltage-frequency tuning is unavailable while GPU core overclocking is active")
            : null;
        GpuVfEditor.ToolTip = tip;
        GpuVfApplyButton.ToolTip = tip;
        GpuVfFullRangeToggle.ToolTip = tip ?? WpfStrings.GpuVfFullRangeHint;
        GpuVfAutoApplyToggle.ToolTip = tip ?? WpfStrings.GpuVfAutoApplyHint;
        RefreshGpuVfSlotAvailability();
    }

    private void GpuTuningApply_Click(object sender, RoutedEventArgs e) => _ = ApplyGpuTuningAsync();

    private async Task ApplyGpuTuningAsync()
    {
        if (_gpuTuningBusy || !_gpuCurveAvailable) return;
        SetGpuTuningBusy(true);
        ShowTransientStatus(GpuTuningStatus, WpfStrings.L("正在应用显卡超频…", "Applying GPU overclocking…"));
        try
        {
            int core = (int)Math.Round(GpuCoreOffsetSlider.Value);
            int memory = (int)Math.Round(GpuMemoryOffsetSlider.Value);
            _gpuTuningDraftCoreMhz = core;
            _gpuTuningDraftMemoryMhz = memory;
            _gpuTuningDraftLoaded = true;
            bool curveActive = WpfBackend.GpuVfCurveActive;
            int applyCore = curveActive ? 0 : core;
            bool on = applyCore != 0 || memory != 0;
            bool ok = await WpfBackend.ApplyGpuTuningOffsetsAsync(on, applyCore, memory);
            if (!ok)
            {
                ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频应用失败。", "Failed to apply GPU overclocking."));
                return;
            }
            WpfBackend.SaveGpuTuningOffsets(applyCore, memory, on);
            ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频已应用。", "GPU overclocking applied."));
        }
        catch (Exception ex)
        {
            ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频应用失败。", "Failed to apply GPU overclocking."), ex.Message);
        }
        finally
        {
            SetGpuTuningBusy(false);
            RefreshGpuTuningAvailability();
        }
    }

    private async void GpuTuningReset_Click(object sender, RoutedEventArgs e)
    {
        if (_gpuTuningBusy || !_gpuCurveAvailable) return;
        SetGpuTuningBusy(true);
        ShowTransientStatus(GpuTuningStatus, WpfStrings.L("正在复位显卡超频…", "Resetting GPU overclocking…"));
        try
        {
            bool curveActive = WpfBackend.GpuVfCurveActive;
            bool ok = await WpfBackend.ApplyGpuTuningOffsetsAsync(false, 0, 0);
            if (!ok)
            {
                ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频复位失败。", "Failed to reset GPU overclocking."));
                return;
            }
            _gpuTuningLoading = true;
            try
            {
                GpuCoreOffsetSlider.Value = Math.Clamp(0, GpuCoreOffsetSlider.Minimum, GpuCoreOffsetSlider.Maximum);
                GpuMemoryOffsetSlider.Value = Math.Clamp(0, GpuMemoryOffsetSlider.Minimum, GpuMemoryOffsetSlider.Maximum);
            }
            finally
            {
                _gpuTuningLoading = false;
            }
            UpdateGpuTuningTexts();
            _gpuTuningDraftCoreMhz = 0;
            _gpuTuningDraftMemoryMhz = 0;
            _gpuTuningDraftLoaded = true;
            if (curveActive) WpfBackend.SaveGpuTuningCurveMemory(0);
            else
            {
                WpfBackend.SaveGpuTuningOffsets(0, 0, false);
                MROToolkit.Gpu.GpuTuningConfig.ClearStartupContent();
                GpuVfAutoApplyToggle.IsChecked = false;
                MROToolkit.AppConfig.Set("gpu_vf_curve_auto_apply", 0);
                MROToolkit.AppConfig.Flush();
            }
            if (GpuVfCurveBindings.TryGetSlot(SelectedGpuVfSlot, out GpuVfCurveSlot slot))
            {
                if (slot.IsOffset) GpuVfCurveBindings.SaveOffsetSlot(slot.Name, 0, 0);
                else GpuVfCurveBindings.SaveSlot(slot.Name, slot.Points, slot.FullRange, 0);
            }
            ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频已复位。", "GPU overclocking reset."));
        }
        catch (Exception ex)
        {
            ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频复位失败。", "Failed to reset GPU overclocking."), ex.Message);
        }
        finally
        {
            SetGpuTuningBusy(false);
            RefreshGpuTuningAvailability();
        }
    }

    private void SetGpuTuningBusy(bool busy)
    {
        _gpuTuningBusy = busy;
        GpuTuningApplyButton.IsEnabled = !busy;
        GpuTuningResetButton.IsEnabled = !busy;
    }

    private static string ReadCachedGpuModel()
    {
        try
        {
            return MROToolkit.AppConfig.GetString("gpu_name")
                ?? MROToolkit.AppConfig.GetString("display_gpu_name")
                ?? WpfStrings.L("未知显卡", "Unknown GPU");
        }
        catch { return WpfStrings.L("未知显卡", "Unknown GPU"); }
    }

    private static string ReadGpuModel()
    {
        try
        {
            using ManagementObjectSearcher searcher = new("SELECT Name, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject adapter in searcher.Get())
            {
                string name = adapter["Name"]?.ToString()?.Trim() ?? "";
                string deviceId = adapter["PNPDeviceID"]?.ToString() ?? "";
                if (name.Length > 0 && (deviceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
                    return name;
            }
        }
        catch { }
        return ReadCachedGpuModel();
    }

    private void LoadGpuVfSlots(string? selectSlot = null)
    {
        _gpuVfSlotLoading = true;
        GpuVfSlotCombo.Items.Clear();
        GpuVfSlotCombo.Items.Add(new ComboBoxItem { Content = "", Tag = "" });
        foreach (string name in GpuVfCurveBindings.SlotNames)
            GpuVfSlotCombo.Items.Add(new ComboBoxItem { Content = name, Tag = name });
        int selectIndex = 0;
        if (!string.IsNullOrEmpty(selectSlot))
        {
            for (int i = 0; i < GpuVfSlotCombo.Items.Count; i++)
            {
                if (string.Equals((GpuVfSlotCombo.Items[i] as ComboBoxItem)?.Tag as string, selectSlot,
                    StringComparison.OrdinalIgnoreCase))
                {
                    selectIndex = i;
                    break;
                }
            }
        }
        GpuVfSlotCombo.SelectedIndex = selectIndex;
        _gpuVfModeId = MROToolkit.Mode.ModeSettings.ActiveModeId;
        _gpuVfSlotLoading = false;
        RefreshGpuVfBindModes();
        RefreshGpuVfSlotAvailability();
        RefreshGpuVfBindingState();
    }

    private void OnPerfModesChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(OnPerfModesChanged));
            return;
        }
        RefreshModeBindCombos();
    }

    /// <summary>性能模式／配置切换后，显卡页读取新配置绑定的槽位并刷新界面。</summary>
    private void OnPerfActiveModeChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(OnPerfActiveModeChanged));
            return;
        }
        SyncGpuPageWithActiveMode();
    }

    private void SyncGpuPageWithActiveMode()
    {
        if (!_gpuVfLoaded) return;
        string? active = MROToolkit.Mode.ModeSettings.ActiveModeId;
        if (string.IsNullOrWhiteSpace(active)) return;
        _gpuVfModeId = active;
        if (!SelectGpuVfBindMode(active)) return;
        LoadSelectedGpuVfBindMode();
    }

    /// <summary>让“绑定性能模式／配置”下拉选中指定配置，不触发控件自身的刷新。</summary>
    private bool SelectGpuVfBindMode(string modeId)
    {
        bool previous = _gpuVfSlotLoading;
        _gpuVfSlotLoading = true;
        try
        {
            for (int i = 0; i < GpuVfBindModeCombo.Items.Count; i++)
            {
                if (GpuVfBindModeCombo.Items[i] is ComboBoxItem item
                    && string.Equals(item.Tag as string, modeId, StringComparison.Ordinal))
                {
                    GpuVfBindModeCombo.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }
        finally
        {
            _gpuVfSlotLoading = previous;
        }
    }

    /// <summary>读取所选配置绑定的槽位并刷新界面；未绑定时保留当前窗口中的偏移值。</summary>
    private void LoadSelectedGpuVfBindMode()
    {
        RefreshGpuVfBindingState();
        if (GpuVfCurveBindings.TryGetBoundSlot(SelectedGpuVfBindMode, out GpuVfCurveSlot slot))
        {
            SelectGpuVfSlot(slot.Name);
            return;
        }
        if (!_gpuTuningDraftLoaded) LoadGpuTuningValues();
        else
        {
            UpdateGpuTuningTexts();
            RefreshGpuTuningAvailability();
        }
    }

    private void SelectGpuVfSlot(string slotName)
    {
        for (int i = 0; i < GpuVfSlotCombo.Items.Count; i++)
        {
            if (GpuVfSlotCombo.Items[i] is ComboBoxItem item
                && string.Equals(item.Tag as string, slotName, StringComparison.OrdinalIgnoreCase))
            {
                if (GpuVfSlotCombo.SelectedIndex == i) LoadSelectedGpuVfSlot();
                else GpuVfSlotCombo.SelectedIndex = i;
                return;
            }
        }
    }

    /// <summary>自定义配置新增、删除或改名后刷新两处“绑定性能模式”下拉。</summary>
    private void RefreshModeBindCombos()
    {
        RefreshGpuVfBindModes();
        LoadPowerBindings();
    }

    private void RefreshGpuVfBindModes()
    {
        bool previous = _gpuVfSlotLoading;
        _gpuVfSlotLoading = true;
        try
        {
            string? retain = (GpuVfBindModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? _gpuVfModeId;
            GpuVfBindModeCombo.Items.Clear();
            foreach ((string id, string name) in PowerPlanTuningService.Modes())
                GpuVfBindModeCombo.Items.Add(new ComboBoxItem { Content = name, Tag = id });
            for (int i = 0; i < GpuVfBindModeCombo.Items.Count; i++)
            {
                if (!string.Equals((GpuVfBindModeCombo.Items[i] as ComboBoxItem)?.Tag as string, retain, StringComparison.Ordinal))
                    continue;
                GpuVfBindModeCombo.SelectedIndex = i;
                break;
            }
            if (GpuVfBindModeCombo.SelectedIndex < 0)
            {
                string active = MROToolkit.Mode.ModeSettings.ActiveModeId ?? "balanced";
                for (int i = 0; i < GpuVfBindModeCombo.Items.Count; i++)
                {
                    if (!string.Equals((GpuVfBindModeCombo.Items[i] as ComboBoxItem)?.Tag as string, active, StringComparison.Ordinal))
                        continue;
                    GpuVfBindModeCombo.SelectedIndex = i;
                    break;
                }
            }
            if (GpuVfBindModeCombo.SelectedIndex < 0 && GpuVfBindModeCombo.Items.Count > 0)
                GpuVfBindModeCombo.SelectedIndex = 0;
        }
        finally
        {
            _gpuVfSlotLoading = previous;
        }
        RefreshGpuVfBindingState();
    }

    private string SelectedGpuVfSlot
    {
        get
        {
            if (GpuVfSlotCombo.SelectedItem is ComboBoxItem item)
                return (item.Tag as string ?? "").Trim();
            return "";
        }
    }
    private string SelectedGpuVfBindMode => (GpuVfBindModeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? _gpuVfModeId ?? "balanced";

    private void GpuVfSlot_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_gpuVfSlotLoading) return;
        if (string.IsNullOrEmpty(SelectedGpuVfSlot))
        {
            _gpuVfSelectedSlotIsCurve = false;
            LoadGpuTuningValues();
            _ = RefreshGpuVfLiveCurveAsync();
        }
        else
        {
            LoadSelectedGpuVfSlot();
        }
        RefreshGpuVfSlotAvailability();
        RefreshGpuVfBindingState();
    }

    private void LoadSelectedGpuVfSlot()
    {
        string slotName = SelectedGpuVfSlot;
        if (slotName.Length == 0 || !GpuVfCurveBindings.TryGetSlot(slotName, out GpuVfCurveSlot slot)) return;
        _gpuVfSelectedSlotIsCurve = !slot.IsOffset;
        _gpuTuningLoading = true;
        try
        {
            if (slot.IsOffset)
            {
                GpuCoreOffsetSlider.Value = Math.Clamp(slot.CoreOffsetMhz,
                    GpuCoreOffsetSlider.Minimum, GpuCoreOffsetSlider.Maximum);
                GpuMemoryOffsetSlider.Value = Math.Clamp(slot.MemoryOffsetMhz,
                    GpuMemoryOffsetSlider.Minimum, GpuMemoryOffsetSlider.Maximum);
            }
            else
            {
                GpuCoreOffsetSlider.Value = Math.Clamp(0, GpuCoreOffsetSlider.Minimum, GpuCoreOffsetSlider.Maximum);
                GpuMemoryOffsetSlider.Value = Math.Clamp(slot.MemoryOffsetMhz,
                    GpuMemoryOffsetSlider.Minimum, GpuMemoryOffsetSlider.Maximum);
            }
        }
        finally
        {
            _gpuTuningLoading = false;
        }
        _gpuTuningDraftCoreMhz = (int)Math.Round(GpuCoreOffsetSlider.Value);
        _gpuTuningDraftMemoryMhz = (int)Math.Round(GpuMemoryOffsetSlider.Value);
        _gpuTuningDraftLoaded = true;
        UpdateGpuTuningTexts();
        RefreshGpuTuningAvailability();
        if (slot.IsOffset)
        {
            return;
        }
        GpuVfFullRangeToggle.IsChecked = slot.FullRange;
        GpuVfEditor.SetFullRange(slot.FullRange);
        GpuVfEditor.SetPoints(slot.Points);
    }

    private void RefreshGpuVfSlotAvailability()
    {
        bool hasSlot = !string.IsNullOrEmpty(SelectedGpuVfSlot);
        GpuVfSlotApplyButton.IsEnabled = hasSlot && !_gpuVfApplying && !_gpuTuningBusy;
        GpuVfSlotRenameButton.IsEnabled = hasSlot && !_gpuVfApplying;
        GpuVfSlotSaveButton.IsEnabled = hasSlot && !_gpuVfApplying;
        GpuVfSlotDeleteButton.IsEnabled = hasSlot && !_gpuVfApplying;
        GpuVfBindButton.IsEnabled = hasSlot && !_gpuVfApplying;
        GpuVfSlotCombo.IsEnabled = !_gpuVfApplying && !_gpuTuningBusy;
    }

    private async void GpuVfSlotApply_Click(object sender, RoutedEventArgs e)
    {
        string name = SelectedGpuVfSlot;
        if (name.Length == 0 || _gpuVfApplying || _gpuTuningBusy) return;
        if (!GpuVfCurveBindings.TryGetSlot(name, out GpuVfCurveSlot slot)) return;
        _gpuVfSelectedSlotIsCurve = !slot.IsOffset;
        var points = slot.IsOffset ? Array.Empty<MROToolkit.Gpu.NvapiVfPoint>() : GpuVfEditor.Points;
        bool fullRange = GpuVfEditor.FullRange;
        SetGpuVfBusy(true);
        SetGpuTuningBusy(true);
        ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L("正在应用显卡调节槽位…", "Applying GPU tuning slot…"));
        try
        {
            if (slot.IsOffset)
            {
                int core = (int)Math.Round(GpuCoreOffsetSlider.Value);
                int memory = (int)Math.Round(GpuMemoryOffsetSlider.Value);
                bool ok = await WpfBackend.ApplyGpuTuningOffsetsAsync(
                    core != 0 || memory != 0, core, memory);
                ShowTransientStatus(
                    GpuVfSlotStatus,
                    ok
                        ? WpfStrings.L("显卡调节槽位已应用。", "GPU tuning slot applied.")
                        : WpfStrings.L("显卡调节槽位应用失败。", "Failed to apply the GPU tuning slot."));
                if (ok)
                {
                    WpfBackend.SaveGpuTuningOffsets(core, memory, core != 0 || memory != 0);
                    _gpuTuningDraftCoreMhz = core;
                    _gpuTuningDraftMemoryMhz = memory;
                    _gpuTuningDraftLoaded = true;
                    ShowTransientStatus(GpuTuningStatus, WpfStrings.L("显卡超频已应用。", "GPU overclocking applied."));
                }
            }
            else
            {
                var result = await Task.Run(() =>
                {
                    bool ok = WpfBackend.ApplyGpuVfPoints(points, fullRange, out var applied, out string detail);
                    return (ok, applied, detail);
                });
                ShowTransientStatus(
                    GpuVfSlotStatus,
                    result.ok
                        ? WpfStrings.L("显卡调节槽位已应用。", "GPU tuning slot applied.")
                        : WpfStrings.L("显卡调节槽位应用失败。", "Failed to apply the GPU tuning slot."),
                    result.detail);
                if (result.ok)
                {
                    GpuVfEditor.SetPoints(result.applied);
                    WpfBackend.SaveGpuTuningCurveMemory((int)Math.Round(GpuMemoryOffsetSlider.Value));
                    _gpuTuningDraftCoreMhz = 0;
                    _gpuTuningDraftMemoryMhz = (int)Math.Round(GpuMemoryOffsetSlider.Value);
                    _gpuTuningDraftLoaded = true;
                }
            }
        }
        catch (Exception ex)
        {
            ShowTransientStatus(
                GpuVfSlotStatus,
                WpfStrings.L("显卡调节槽位应用失败。", "Failed to apply the GPU tuning slot."),
                ex.Message);
        }
        finally
        {
            SetGpuTuningBusy(false);
            SetGpuVfBusy(false);
            RefreshGpuTuningAvailability();
            RefreshGpuVfSlotAvailability();
        }
    }

    private void GpuVfSlotAdd_Click(object sender, RoutedEventArgs e)
    {
        string name = NextGpuVfSlotName();
        if (!TrySaveCurrentTuningToSlot(name)) return;
        LoadGpuVfSlots(name);
        ShowTransientStatus(GpuVfSlotStatus, string.Format(
            WpfStrings.L("已新增显卡调节槽位「{0}」。", "GPU tuning slot added: {0}."), name));
    }

    private void GpuVfSlotRename_Click(object sender, RoutedEventArgs e)
    {
        string oldName = SelectedGpuVfSlot;
        TextPromptWindow prompt = new(
            WpfStrings.L("重命名显卡调节保存", "Rename GPU tuning save"),
            WpfStrings.L("输入新的显卡调节保存名称：", "Enter a new GPU tuning save name:"),
            oldName)
        { Owner = DialogOwner };
        if (prompt.ShowDialog() != true) return;
        string newName = prompt.Value.Trim();
        if (newName.Length == 0)
        {
            ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L("名称不能为空。", "Name cannot be empty."));
            return;
        }
        if (!GpuVfCurveBindings.RenameSlot(oldName, newName))
        {
            ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L("重命名失败，名称可能已存在。", "Rename failed; the name may already exist."));
            return;
        }
        LoadGpuVfSlots(newName);
        ShowTransientStatus(GpuVfSlotStatus, string.Format(
            WpfStrings.L("已重命名为「{0}」。", "Renamed to {0}."), newName));
    }

    private static string NextGpuVfSlotName()
    {
        HashSet<string> names = new(GpuVfCurveBindings.SlotNames, StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++)
        {
            string candidate = "slot" + i;
            if (!names.Contains(candidate)) return candidate;
        }
    }

    private void GpuVfSlotSave_Click(object sender, RoutedEventArgs e)
    {
        string name = SelectedGpuVfSlot;
        if (!TrySaveCurrentTuningToSlot(name)) return;
        LoadGpuVfSlots(name);
        ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L("已保存显卡调节槽位。", "GPU tuning slot saved."));
    }

    /// <summary>
    /// 按当前激活的极客显卡调节类型保存槽位（两种类型互斥）：
    /// 曲线激活时保存曲线与显存偏移，未启用曲线时保存滑块上的核心偏移与显存偏移。
    /// </summary>
    private bool TrySaveCurrentTuningToSlot(string slotName)
    {
        int memory = (int)Math.Round(GpuMemoryOffsetSlider.Value);
        bool saveCurve = WpfBackend.GpuVfCurveActive
            || (_gpuVfSelectedSlotIsCurve && GpuVfEditor.Points.Count > 0);
        if (saveCurve)
        {
            if (GpuVfEditor.Points.Count == 0)
            {
                ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L("请先读取显卡曲线，再保存槽位。", "Read the GPU curve before saving a slot."));
                return false;
            }
            GpuVfCurveBindings.SaveSlot(slotName, GpuVfEditor.Points, GpuVfEditor.FullRange, memory);
            _gpuVfSelectedSlotIsCurve = true;
            Logger.WriteLine("[gpu-tuning] 保存槽位：" + slotName + " · 类型=曲线 · 显存偏移=" + memory + "MHz");
            return true;
        }
        int core = (int)Math.Round(GpuCoreOffsetSlider.Value);
        GpuVfCurveBindings.SaveOffsetSlot(slotName, core, memory);
        _gpuVfSelectedSlotIsCurve = false;
        Logger.WriteLine("[gpu-tuning] 保存槽位：" + slotName + " · 类型=偏移 · 核心偏移=" + core
            + "MHz · 显存偏移=" + memory + "MHz");
        return true;
    }

    private void GpuVfSlotDelete_Click(object sender, RoutedEventArgs e)
    {
        GpuVfCurveBindings.DeleteSlot(SelectedGpuVfSlot);
        LoadGpuVfSlots();
    }

    private void GpuVfBindMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_gpuVfSlotLoading) LoadSelectedGpuVfBindMode();
    }

    private void RefreshGpuVfBindingState()
    {
        GpuVfUnbindButton.IsEnabled = GpuVfCurveBindings.TryGetBoundSlotName(SelectedGpuVfBindMode, out string boundSlot)
            && string.Equals(boundSlot, SelectedGpuVfSlot, StringComparison.OrdinalIgnoreCase);
        RefreshGpuVfSlotAvailability();
    }

    private void GpuVfBind_Click(object sender, RoutedEventArgs e)
    {
        GpuVfCurveBindings.Bind(SelectedGpuVfBindMode, SelectedGpuVfSlot);
        ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L(
            "已绑定当前性能配置，切换时将自动应用该槽位。",
            "Slot bound to the current profile and will be applied when switching to it."));
        RefreshGpuVfBindingState();
    }

    private void GpuVfUnbind_Click(object sender, RoutedEventArgs e)
    {
        GpuVfCurveBindings.Unbind(SelectedGpuVfBindMode);
        ShowTransientStatus(GpuVfSlotStatus, WpfStrings.L(
            "已解除当前性能配置的槽位绑定。",
            "The tuning slot is no longer bound to the current profile."));
        RefreshGpuVfBindingState();
    }

    private async void GpuVfProbe_Click(object sender, RoutedEventArgs e)
    {
        if (!GpuVfProbeButton.IsEnabled) return;
        SetGpuVfBusy(true);
        GpuVfEditor.SetPoints(Array.Empty<MROToolkit.Gpu.NvapiVfPoint>());
        try
        {
            var probe = await Task.Run(() => (State: WpfBackend.ProbeGpuVfCurve(), Model: ReadGpuModel()));
            MROToolkit.Gpu.NvapiVfCurveState state = probe.State;
            GpuVfModel.Text = probe.Model;
            if (!state.Available)
            {
                ShowTransientStatus(
                    GpuVfStatus,
                    WpfStrings.L("当前设备不支持显卡电压曲线调节。", "GPU voltage-frequency tuning is unavailable on this device."),
                    state.Error);
                GpuVfApplyButton.IsEnabled = false;
                GpuVfResetButton.IsEnabled = false;
                return;
            }
            GpuVfEditor.SetPoints(state.Points);
            if (MROToolkit.Gpu.GpuVfCurveBindings.TryGetBoundSlot(SelectedGpuVfBindMode, out GpuVfCurveSlot boundSlot))
            {
                SelectGpuVfSlot(boundSlot.Name);
                if (!boundSlot.IsOffset)
                {
                    GpuVfFullRangeToggle.IsChecked = boundSlot.FullRange;
                    GpuVfEditor.SetFullRange(boundSlot.FullRange);
                    GpuVfEditor.SetPoints(boundSlot.Points);
                }
            }
            ShowTransientStatus(
                GpuVfStatus,
                WpfStrings.L("已读取显卡曲线。", "GPU curve loaded."),
                WpfStrings.L(
                    $"{state.Points.Count} 个锚点 · 电压 {state.MinimumVoltageMv}–{state.MaximumVoltageMv} mV · 最高 {state.MaximumFrequencyMhz} MHz",
                    $"{state.Points.Count} anchors · voltage {state.MinimumVoltageMv}-{state.MaximumVoltageMv} mV · max {state.MaximumFrequencyMhz} MHz"));
            GpuVfApplyButton.IsEnabled = true;
            GpuVfResetButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            ShowTransientStatus(GpuVfStatus, WpfStrings.L("显卡曲线读取失败。", "Failed to read the GPU curve."), ex.Message);
        }
        finally
        {
            SetGpuVfBusy(false);
        }
    }

    private void UpdateGpuVfSelection()
    {
        GpuVfSelection.Text = string.Format(WpfStrings.Get("GpuVfSelection"), GpuVfEditor.SelectedCount)
            + (GpuVfEditor.IsDirty ? WpfStrings.Get("GpuVfUnsaved") : "");
    }

    private void SetGpuVfBusy(bool busy)
    {
        _gpuVfApplying = busy;
        ApplyGpuVfAvailability(IsGpuCoreOcActive());
    }

    private async void GpuVfApply_Click(object sender, RoutedEventArgs e)
    {
        var points = GpuVfEditor.Points;
        bool fullRange = GpuVfEditor.FullRange;
        SetGpuVfBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                bool ok = WpfBackend.ApplyGpuVfPoints(points, fullRange, out var applied, out string detail);
                return (ok, applied, detail);
            });
            ShowTransientStatus(
                GpuVfStatus,
                result.ok
                    ? WpfStrings.L("显卡电压曲线已应用。", "GPU voltage curve applied.")
                    : WpfStrings.L("显卡电压曲线应用失败。", "Failed to apply the GPU voltage curve."),
                result.detail);
            if (result.ok)
            {
                GpuVfEditor.SetPoints(result.applied);
                WpfBackend.SaveGpuTuningCurveMemory(WpfBackend.GpuTuningMemoryOffsetMhz);
                RefreshGpuTuningAvailability();
            }
        }
        catch (Exception ex)
        {
            ShowTransientStatus(
                GpuVfStatus,
                WpfStrings.L("显卡电压曲线应用失败。", "Failed to apply the GPU voltage curve."),
                ex.Message);
        }
        finally { SetGpuVfBusy(false); }
    }

    private void GpuVfFullRange_Click(object sender, RoutedEventArgs e) =>
        GpuVfEditor.SetFullRange(GpuVfFullRangeToggle.IsChecked == true);

    private void GpuVfAutoApply_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = GpuVfAutoApplyToggle.IsChecked == true;
        bool hasSnapshot = MROToolkit.Gpu.GpuTuningConfig.HasOffsetStartupContent
            || (MROToolkit.Gpu.NvapiVfCurve.IsCurveActive
                && !string.IsNullOrWhiteSpace(MROToolkit.AppConfig.GetString("gpu_vf_curve_startup_points")));
        if (enabled && !hasSnapshot)
        {
            GpuVfAutoApplyToggle.IsChecked = false;
            ShowTransientStatus(GpuVfStatus, WpfStrings.L(
                "请先成功应用一次偏移或曲线，再开启开机自动应用。",
                "Apply an offset or curve successfully before enabling startup auto-apply."));
            return;
        }
        MROToolkit.AppConfig.Set("gpu_vf_curve_auto_apply", enabled ? 1 : 0);
        MROToolkit.AppConfig.Flush();
        ShowTransientStatus(
            GpuVfStatus,
            enabled
                ? WpfStrings.L("已开启开机自动应用。", "Startup auto-apply enabled.")
                : WpfStrings.L("已关闭开机自动应用。", "Startup auto-apply disabled."));
    }

    private async void GpuVfReset_Click(object sender, RoutedEventArgs e)
    {
        SetGpuVfBusy(true);
        bool reset = false;
        try
        {
            var result = await Task.Run(() =>
            {
                bool ok = WpfBackend.ResetGpuVfCurve(out string detail);
                return (ok, detail);
            });
            reset = result.ok;
            ShowTransientStatus(
                GpuVfStatus,
                result.ok
                    ? WpfStrings.L("显卡电压曲线已恢复原厂设置。", "GPU voltage curve reset to factory settings.")
                    : WpfStrings.L("显卡电压曲线恢复失败。", "Failed to reset the GPU voltage curve."),
                result.detail);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(
                GpuVfStatus,
                WpfStrings.L("显卡电压曲线恢复失败。", "Failed to reset the GPU voltage curve."),
                ex.Message);
        }
        finally { SetGpuVfBusy(false); }
        if (reset)
        {
            GpuVfAutoApplyToggle.IsChecked = false;
            MROToolkit.Gpu.GpuTuningConfig.ClearStartupContent();
            RefreshGpuTuningAvailability();
            GpuVfProbe_Click(sender, e);
        }
    }

    // ==========================================================================================
    // 电源计划调节
    // ==========================================================================================

    private void LoadPowerPlanPage()
    {
        try
        {
            _policyLoading = true;
            _powerPlans = PowerPlanTuningService.Schemes();
            string active = PowerPlanTuningService.ActiveScheme();
            if (string.IsNullOrEmpty(_selectedPowerScheme)
                || !_powerPlans.Any(p => string.Equals(p.Guid, _selectedPowerScheme, StringComparison.OrdinalIgnoreCase)))
            {
                _selectedPowerScheme = _powerPlans.Any(p => string.Equals(p.Guid, active, StringComparison.OrdinalIgnoreCase))
                    ? active
                    : _powerPlans.FirstOrDefault().Guid;
                if (string.IsNullOrEmpty(_selectedPowerScheme) && !string.IsNullOrEmpty(active))
                {
                    _selectedPowerScheme = active;
                }
            }
            _policyHasBattery = PowerPlanTuningService.HasBattery();
            if (!_policyHasBattery)
            {
                _policyUseAc = true;
            }
            else if (!_powerPlanLoaded)
            {
                _policyUseAc = PowerPlanTuningService.IsOnAc();
            }
            PowerSupplyPanel.Visibility = _policyHasBattery ? Visibility.Visible : Visibility.Collapsed;
            Visibility dcOverlayVisibility = _policyHasBattery ? Visibility.Visible : Visibility.Collapsed;
            PowerOverlayDcLabel.Visibility = dcOverlayVisibility;
            PowerOverlayDcCombo.Visibility = dcOverlayVisibility;
            RebuildSchemeButtons();
            LoadPolicyFromSystem();
            LoadPowerBindings();
            _powerPlanLoaded = true;
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("读取电源方案失败。", "Failed to read power schemes."), ex.Message);
        }
        finally
        {
            _policyLoading = false;
        }
    }

    private void RebuildSchemeButtons()
    {
        PowerSchemePanel.Children.Clear();
        foreach ((string guid, string name) in _powerPlans)
        {
            string schemeGuid = guid;
            ToggleButton button = new()
            {
                Content = name,
                Tag = schemeGuid,
                Style = (Style)FindResource("SegmentButton"),
                Padding = new Thickness(16, 7, 16, 7),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 8),
                MinWidth = 120
            };
            button.Click += (_, _) => OnSchemeButtonClick(schemeGuid);
            PowerSchemePanel.Children.Add(button);
        }
        UpdateSchemeButtonChecks();
    }

    private void UpdateSchemeButtonChecks()
    {
        foreach (ToggleButton button in PowerSchemePanel.Children.OfType<ToggleButton>())
        {
            button.IsChecked = string.Equals(button.Tag as string, _selectedPowerScheme, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void OnSchemeButtonClick(string guid)
    {
        if (_policyLoading)
        {
            return;
        }
        if (!string.Equals(_selectedPowerScheme, guid, StringComparison.OrdinalIgnoreCase))
        {
            _selectedPowerScheme = guid;
            LoadPolicyFromSystem();
        }
        UpdateSchemeButtonChecks();
        UpdatePowerBindUi();
    }

    private void LoadPowerBindings()
    {
        bool previous = _bindingLoading;
        _bindingLoading = true;
        try
        {
            string? retain = _selectedBindModeId ?? MROToolkit.Mode.ModeSettings.ActiveModeId;
            PowerBindModeCombo.Items.Clear();
            foreach ((string id, string name) in PowerPlanTuningService.Modes())
            {
                PowerBindModeCombo.Items.Add(new ComboBoxItem { Content = name, Tag = id });
            }
            int selectedIndex = -1;
            for (int i = 0; i < PowerBindModeCombo.Items.Count; i++)
            {
                if (PowerBindModeCombo.Items[i] is ComboBoxItem item
                    && string.Equals(item.Tag as string, retain, StringComparison.Ordinal))
                {
                    selectedIndex = i;
                    break;
                }
            }
            if (selectedIndex < 0 && PowerBindModeCombo.Items.Count > 0)
            {
                selectedIndex = 0;
            }
            PowerBindModeCombo.SelectedIndex = selectedIndex;
            _selectedBindModeId = (PowerBindModeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            UpdatePowerBindUi();
        }
        finally
        {
            _bindingLoading = previous;
        }
    }

    private void UpdatePowerBindUi()
    {
        string? modeId = _selectedBindModeId;
        string? boundGuid = string.IsNullOrEmpty(modeId) ? null : PowerPlanTuningService.BoundPlan(modeId);
        bool hasBound = !string.IsNullOrEmpty(boundGuid);
        string currentName = _powerPlans.FirstOrDefault(plan =>
            string.Equals(plan.Guid, _selectedPowerScheme, StringComparison.OrdinalIgnoreCase)).Name ?? "";
        if (string.IsNullOrEmpty(currentName))
        {
            currentName = string.IsNullOrEmpty(_selectedPowerScheme)
                ? WpfStrings.L("未选择", "none")
                : _selectedPowerScheme;
        }
        if (hasBound)
        {
            string boundName = _powerPlans.FirstOrDefault(plan =>
                string.Equals(plan.Guid, boundGuid, StringComparison.OrdinalIgnoreCase)).Name ?? "";
            if (string.IsNullOrEmpty(boundName))
            {
                boundName = WpfStrings.L("方案不可用", "unavailable");
            }
            PowerBindStatus.Text = string.Format(
                WpfStrings.L("所选方案：{0} · 已绑定：{1}", "Selected: {0} · Bound: {1}"),
                currentName, boundName);
        }
        else
        {
            PowerBindStatus.Text = string.Format(
                WpfStrings.L("所选方案：{0} · 未绑定电源计划", "Selected: {0} · No power plan bound"),
                currentName);
        }
        PowerBindButton.IsEnabled = !string.IsNullOrEmpty(modeId) && !string.IsNullOrEmpty(_selectedPowerScheme);
        PowerUnbindButton.IsEnabled = hasBound;
    }

    private void PowerBindMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_bindingLoading)
        {
            return;
        }
        _selectedBindModeId = (PowerBindModeCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        UpdatePowerBindUi();
    }

    private void PowerBind_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedBindModeId))
        {
            ShowLiveStatus(WpfStrings.L("请先选择性能模式或自定义配置。", "Select a performance mode or custom profile first."));
            return;
        }
        if (string.IsNullOrEmpty(_selectedPowerScheme))
        {
            ShowLiveStatus(WpfStrings.L("请先选择电源方案。", "Select a power scheme first."));
            return;
        }
        if (!PowerPlanTuningService.BindPlan(_selectedBindModeId, _selectedPowerScheme))
        {
            ShowLiveStatus(WpfStrings.L("电源计划绑定失败。", "Failed to bind the power plan."));
            return;
        }
        string modeName = (PowerBindModeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? _selectedBindModeId;
        string planName = _powerPlans.FirstOrDefault(plan =>
            string.Equals(plan.Guid, _selectedPowerScheme, StringComparison.OrdinalIgnoreCase)).Name ?? "";
        if (string.IsNullOrEmpty(planName))
        {
            planName = _selectedPowerScheme;
        }
        UpdatePowerBindUi();
        ShowLiveStatus(string.Format(
            WpfStrings.L("已将「{0}」绑定到电源计划「{1}」。", "Bound {0} to {1}."),
            modeName, planName));
    }

    private void PowerUnbind_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedBindModeId))
        {
            return;
        }
        string modeName = (PowerBindModeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? _selectedBindModeId;
        if (!PowerPlanTuningService.UnbindPlan(_selectedBindModeId))
        {
            ShowLiveStatus(WpfStrings.L("解除电源计划绑定失败。", "Failed to remove the power plan binding."));
            return;
        }
        UpdatePowerBindUi();
        ShowLiveStatus(string.Format(
            WpfStrings.L("已解除「{0}」的电源计划绑定。", "Removed the power plan binding for {0}."),
            modeName));
    }

    private void LoadPolicyFromSystem()
    {
        if (string.IsNullOrEmpty(_selectedPowerScheme))
        {
            return;
        }
        bool previous = _policyLoading;
        _policyLoading = true;
        try
        {
            _policyAc = PowerPlanTuningService.Read(_selectedPowerScheme, ac: true);
            _policyDc = _policyHasBattery ? PowerPlanTuningService.Read(_selectedPowerScheme, ac: false) : _policyAc;
            _powerOverlayAc = PowerPlanTuningService.ConfiguredOverlay(ac: true);
            _powerOverlayDc = _policyHasBattery
                ? PowerPlanTuningService.ConfiguredOverlay(ac: false)
                : null;
            ApplyPolicyToUi();
        }
        finally
        {
            _policyLoading = previous;
        }
    }

    private void ApplyPolicyToUi()
    {
        bool previous = _policyLoading;
        _policyLoading = true;
        try
        {
            AcSupplyButton.IsChecked = _policyUseAc;
            DcSupplyButton.IsChecked = !_policyUseAc;
            PowerPolicyValues values = _policyUseAc ? _policyAc : _policyDc;

            EppSlider.IsEnabled = values.Epp.HasValue;
            EppSlider.Value = values.Epp.HasValue ? Math.Clamp(values.Epp.Value, 0, 100) : 0;
            EppValueText.Text = values.Epp?.ToString() ?? "—";

            MaxStateSlider.IsEnabled = values.MaxProcessorState.HasValue;
            MaxStateSlider.Value = values.MaxProcessorState.HasValue ? Math.Clamp(values.MaxProcessorState.Value, 50, 100) : 100;
            MaxStateValueText.Text = values.MaxProcessorState.HasValue ? values.MaxProcessorState + "%" : "—";

            MinStateSlider.IsEnabled = values.MinProcessorState.HasValue;
            MinStateSlider.Value = values.MinProcessorState.HasValue ? Math.Clamp(values.MinProcessorState.Value, 0, 100) : 0;
            MinStateValueText.Text = values.MinProcessorState.HasValue ? values.MinProcessorState + "%" : "—";

            CoolingPassiveButton.IsEnabled = values.CoolingPolicy.HasValue;
            CoolingActiveButton.IsEnabled = values.CoolingPolicy.HasValue;
            CoolingPassiveButton.IsChecked = values.CoolingPolicy == 0;
            CoolingActiveButton.IsChecked = values.CoolingPolicy == 1;

            CoreParkingSlider.IsEnabled = values.CoreParkingMin.HasValue;
            CoreParkingSlider.Value = values.CoreParkingMin.HasValue ? Math.Clamp(values.CoreParkingMin.Value, 0, 100) : 100;
            CoreParkingValueText.Text = values.CoreParkingMin.HasValue ? values.CoreParkingMin + "%" : "—";

            BoostModeCombo.IsEnabled = values.BoostMode.HasValue;
            SelectComboByInt(BoostModeCombo, values.BoostMode);

            MaxFreqBox.IsEnabled = values.MaxProcessorFreqMhz.HasValue;
            MaxFreqBox.Text = values.MaxProcessorFreqMhz?.ToString() ?? "";

            AspmOffButton.IsEnabled = values.Aspm.HasValue;
            AspmModerateButton.IsEnabled = values.Aspm.HasValue;
            AspmMaxButton.IsEnabled = values.Aspm.HasValue;
            AspmOffButton.IsChecked = values.Aspm == 0;
            AspmModerateButton.IsChecked = values.Aspm == 1;
            AspmMaxButton.IsChecked = values.Aspm == 2;

            IdleDisableCheck.IsEnabled = values.IdleDisable.HasValue;
            IdleDisableCheck.IsChecked = values.IdleDisable == 1;

            PowerOverlayAcCombo.IsEnabled = _powerOverlayAc.HasValue;
            SelectComboByInt(PowerOverlayAcCombo, _powerOverlayAc);
            PowerOverlayDcCombo.IsEnabled = _policyHasBattery && _powerOverlayDc.HasValue;
            SelectComboByInt(PowerOverlayDcCombo, _powerOverlayDc);
        }
        finally
        {
            _policyLoading = previous;
        }
    }

    private static void SelectComboByInt(ComboBox combo, int? value)
    {
        combo.SelectedIndex = -1;
        if (!value.HasValue)
        {
            return;
        }
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item
                && int.TryParse(item.Tag as string, out int tag)
                && tag == value.Value)
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private void UpdatePolicyModel(Func<PowerPolicyValues, PowerPolicyValues> update)
    {
        if (_policyUseAc)
        {
            _policyAc = update(_policyAc);
        }
        else
        {
            _policyDc = update(_policyDc);
        }
    }

    private void PowerSupply_Click(object sender, RoutedEventArgs e)
    {
        bool useAc = sender == AcSupplyButton;
        if (_policyLoading || _policyUseAc == useAc)
        {
            AcSupplyButton.IsChecked = _policyUseAc;
            DcSupplyButton.IsChecked = !_policyUseAc;
            return;
        }
        _policyUseAc = useAc;
        ApplyPolicyToUi();
    }

    private void PowerPolicy_SliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_policyLoading)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        if (sender == EppSlider)
        {
            EppValueText.Text = value.ToString();
            UpdatePolicyModel(v => v with { Epp = value });
        }
        else if (sender == MaxStateSlider)
        {
            MaxStateValueText.Text = value + "%";
            UpdatePolicyModel(v => v with { MaxProcessorState = value });
        }
        else if (sender == MinStateSlider)
        {
            MinStateValueText.Text = value + "%";
            UpdatePolicyModel(v => v with { MinProcessorState = value });
        }
        else if (sender == CoreParkingSlider)
        {
            CoreParkingValueText.Text = value + "%";
            UpdatePolicyModel(v => v with { CoreParkingMin = value });
        }
    }

    private void PowerPolicy_ComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_policyLoading)
        {
            return;
        }
        if (sender == BoostModeCombo)
        {
            if (BoostModeCombo.SelectedItem is ComboBoxItem item
                && int.TryParse(item.Tag as string, out int boost))
            {
                UpdatePolicyModel(v => v with { BoostMode = boost });
            }
        }
        else if (sender == PowerOverlayAcCombo)
        {
            if (PowerOverlayAcCombo.SelectedItem is ComboBoxItem item
                && int.TryParse(item.Tag as string, out int overlay))
            {
                _powerOverlayAc = overlay;
            }
        }
        else if (sender == PowerOverlayDcCombo)
        {
            if (PowerOverlayDcCombo.SelectedItem is ComboBoxItem item
                && int.TryParse(item.Tag as string, out int overlay))
            {
                _powerOverlayDc = overlay;
            }
        }
    }

    private void PowerCooling_Click(object sender, RoutedEventArgs e)
    {
        if (_policyLoading)
        {
            return;
        }
        int value = sender == CoolingActiveButton ? 1 : 0;
        CoolingPassiveButton.IsChecked = value == 0;
        CoolingActiveButton.IsChecked = value == 1;
        UpdatePolicyModel(v => v with { CoolingPolicy = value });
    }

    private void PowerAspm_Click(object sender, RoutedEventArgs e)
    {
        if (_policyLoading)
        {
            return;
        }
        int value = sender == AspmModerateButton ? 1 : (sender == AspmMaxButton ? 2 : 0);
        AspmOffButton.IsChecked = value == 0;
        AspmModerateButton.IsChecked = value == 1;
        AspmMaxButton.IsChecked = value == 2;
        UpdatePolicyModel(v => v with { Aspm = value });
    }

    private void PowerPolicy_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_policyLoading)
        {
            return;
        }
        string text = MaxFreqBox.Text.Trim();
        if (text.Length == 0 || !int.TryParse(text, out int mhz) || mhz < 0)
        {
            return;
        }
        UpdatePolicyModel(v => v with { MaxProcessorFreqMhz = mhz });
    }

    private void PowerPolicy_ToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_policyLoading)
        {
            return;
        }
        UpdatePolicyModel(v => v with { IdleDisable = IdleDisableCheck.IsChecked == true ? 1 : 0 });
    }

    private void PowerPlanRead_Click(object sender, RoutedEventArgs e)
    {
        _selectedPowerScheme = null;
        LoadPowerPlanPage();
        ShowLiveStatus(WpfStrings.L("已读取当前电源方案。", "Power scheme reloaded."));
    }

    private async void PowerPlanApply_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedPowerScheme))
        {
            ShowLiveStatus(WpfStrings.L("请先选择电源方案。", "Select a power scheme first."));
            return;
        }
        int? maxFreq = null;
        if (MaxFreqBox.IsEnabled)
        {
            string text = MaxFreqBox.Text.Trim();
            if (text.Length == 0 || !int.TryParse(text, out int mhz) || mhz < 0)
            {
                ShowLiveStatus(
                    WpfStrings.L("处理器最大频率应为不小于 0 的整数。", "Maximum processor frequency must be a non-negative integer."),
                    WpfStrings.L("输入 0 表示不限制。", "Enter 0 for no limit."));
                return;
            }
            maxFreq = mhz;
        }
        PowerPolicyValues values = (_policyUseAc ? _policyAc : _policyDc) with { MaxProcessorFreqMhz = maxFreq };
        string schemeGuid = _selectedPowerScheme;
        bool useAc = _policyUseAc;
        bool hasBattery = _policyHasBattery;
        int? overlayAc = _powerOverlayAc;
        int? overlayDc = hasBattery ? _powerOverlayDc : null;
        PowerPlanApplyButton.IsEnabled = false;
        try
        {
            var outcome = await Task.Run(() =>
            {
                if (!PowerPlanTuningService.SetActiveScheme(schemeGuid))
                {
                    return (Ok: false, Error: WpfStrings.L("切换电源方案失败", "Failed to switch power scheme"),
                        Actual: "", OverlayError: "", Name: "");
                }
                string actual = PowerPlanTuningService.ActiveScheme();
                if (string.IsNullOrEmpty(actual))
                {
                    actual = schemeGuid;
                }
                bool ok = PowerPlanTuningService.Write(actual, useAc, values, out string error);
                string overlayError = "";
                if (ok)
                {
                    System.Collections.Generic.List<string> overlayFailures = new();
                    if (overlayAc.HasValue
                        && PowerPlanTuningService.ConfiguredOverlay(ac: true) != overlayAc.Value
                        && !PowerPlanTuningService.SetConfiguredOverlay(ac: true, overlayAc.Value))
                    {
                        overlayFailures.Add(WpfStrings.L("插电电源模式设置失败", "AC power mode could not be applied"));
                    }
                    if (overlayDc.HasValue
                        && PowerPlanTuningService.ConfiguredOverlay(ac: false) != overlayDc.Value
                        && !PowerPlanTuningService.SetConfiguredOverlay(ac: false, overlayDc.Value))
                    {
                        overlayFailures.Add(WpfStrings.L("离电电源模式设置失败", "Battery power mode could not be applied"));
                    }
                    overlayError = string.Join("；", overlayFailures);
                }
                string name = _powerPlans.FirstOrDefault(p => string.Equals(p.Guid, actual, StringComparison.OrdinalIgnoreCase)).Name ?? "";
                return (Ok: ok, Error: error, Actual: actual, OverlayError: overlayError, Name: name);
            });
            if (string.IsNullOrEmpty(outcome.Actual))
            {
                ShowLiveStatus(WpfStrings.L("电源计划应用失败。", "Failed to apply the power plan."), outcome.Error);
                return;
            }
            _selectedPowerScheme = outcome.Actual;
            LoadPowerPlanPage();
            _selectedPowerScheme = outcome.Actual;
            UpdateSchemeButtonChecks();
            UpdatePowerBindUi();
            string name = string.IsNullOrEmpty(outcome.Name) ? outcome.Actual : outcome.Name;
            string side = useAc ? WpfStrings.L("交流电", "AC") : WpfStrings.L("电池", "battery");
            string summary = outcome.Ok
                ? outcome.OverlayError.Length == 0
                    ? string.Format(
                        WpfStrings.L("已应用电源计划「{0}」（{1}）。", "Applied power plan {0} ({1})."),
                        name, side)
                    : WpfStrings.L("电源计划已应用，但电源模式设置失败。", "The power plan was applied, but the power mode could not be set.")
                : WpfStrings.L("电源计划部分设置未生效。", "Some power plan settings were not applied.");
            string detail = string.Join(Environment.NewLine, new[] { outcome.Error, outcome.OverlayError }
                .Where(text => !string.IsNullOrWhiteSpace(text)));
            ShowLiveStatus(summary, detail);
        }
        catch (Exception ex)
        {
            ShowLiveStatus(WpfStrings.L("电源计划应用失败。", "Failed to apply the power plan."), ex.ToString());
        }
        finally
        {
            PowerPlanApplyButton.IsEnabled = true;
        }
    }
}

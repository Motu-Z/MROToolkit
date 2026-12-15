using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using MROToolkit;
using MROToolkit.Gpu;
using MROToolkit.Properties;
using MROToolkit.Usage;

namespace MROToolkit.Desktop;

public partial class FirstRunGuideWindow : Window
{

    private const string ChoiceYes = "yes";
    private const string ChoiceNo = "no";
    private const string ChoiceUnknown = "unknown";

    private static bool ShowTelemetryGuideStep => AppConfig.Get("ui_show_privacy_feedback", 0) == 1;

    private readonly bool _igpuOnlyStepOnly;

    private readonly bool _skipIgpuOnlyStep;

    private string _igpuOnlyChoice = ChoiceUnknown;

    private ToggleButton? _igpuOnlyYesButton;
    private ToggleButton? _igpuOnlyNoButton;
    private ToggleButton? _igpuOnlyUnknownButton;

    private CheckBox? _telemetryCheck;
    private bool _telemetryInitial;

    /// <summary>防止 Closed 被重复处理（WPF 正常只触发一次，这里仍显式幂等）。</summary>
    private bool _persisted;

    public FirstRunGuideWindow()
        : this(igpuOnlyStepOnly: false)
    {
    }

    public FirstRunGuideWindow(bool igpuOnlyStepOnly)
    {
        InitializeComponent();
        _igpuOnlyStepOnly = igpuOnlyStepOnly;

        bool bdKnown = MROToolkit.Desktop.Services.WpfBackend.Hw?.UsesBaolongda ?? false;
        bool bdUnknown = MROToolkit.Desktop.Services.WpfBackend.Hw == null;
        _skipIgpuOnlyStep = !igpuOnlyStepOnly && (bdKnown || bdUnknown);
        Title = igpuOnlyStepOnly ? Strings.IgpuOnlyGuideTitle : Strings.FirstRun;
        BuildGuide();
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
        Closed += (_, _) => PersistAll();
    }

    private void BuildGuide()
    {
        if (_igpuOnlyStepOnly)
        {
            // 单问模式：窗口标题已是「核显模式显示设置」⇒ 去掉重复的大标题，只留一行极小辅助说明；

            HeaderTitle.Visibility = Visibility.Collapsed;
            HeaderIntro.Text = Strings.IgpuOnlyGuideIntro;
            Width = 460;
            SizeToContent = SizeToContent.Height;
            MinHeight = 0;
            MaxHeight = 460;
            BodyScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            AddStep("?", Strings.FirstRunStep4Title, Strings.FirstRunStep4BodyShort,
                warning: false, CreateIgpuOnlyChoiceRow(compact: true));
            OkButton.Content = Strings.Ok;
        }
        else
        {
            HeaderTitle.Text = Strings.FirstRunWelcome;
            HeaderIntro.Text = Strings.FirstRunIntro;
            AddStep("1", Strings.FirstRunStep1Title, Strings.FirstRunStep1Body);
            AddStep("2", Strings.FirstRunStep2Title, Strings.FirstRunStep2Body);
            AddStep("!", Strings.FirstRunStep3Title, Strings.FirstRunStep3Body, warning: true);

            if (!_skipIgpuOnlyStep)
            {
                AddStep("?", Strings.FirstRunStep4Title, Strings.FirstRunStep4Body,
                    warning: false, CreateIgpuOnlyChoiceRow(compact: false));
            }
            // 第 5 步：匿名统计说明（默认隐藏，ui_show_privacy_feedback=1 才出现；只加在完整引导里）。
            if (ShowTelemetryGuideStep)
            {
                AddStep("5", Strings.FirstRunStep5Title, Strings.FirstRunStep5Body,
                    warning: false, CreateTelemetryChoiceRow());
            }
            OkButton.Content = Strings.GoToSystemPage;
        }

        LaterButton.Content = Strings.Later;
        LaterButton.IsCancel = true;
        OkButton.IsDefault = true;
        AutomationProperties.SetName(LaterButton, Strings.Later);
        AutomationProperties.SetName(OkButton, OkButton.Content?.ToString() ?? string.Empty);
        ClampToWorkArea();
    }

    private void ClampToWorkArea()
    {
        double maxWidth = Math.Max(360, SystemParameters.WorkArea.Width - 32);
        double maxHeight = Math.Max(320, SystemParameters.WorkArea.Height - 32);
        MaxWidth = maxWidth;
        MaxHeight = _igpuOnlyStepOnly ? Math.Min(460, maxHeight) : maxHeight;
        if (Width > maxWidth)
        {
            Width = maxWidth;
        }
        if (!_igpuOnlyStepOnly)
        {
            Height = Math.Min(Height, maxHeight);
            MinWidth = Math.Min(MinWidth, maxWidth);
            MinHeight = Math.Min(MinHeight, maxHeight);
        }
    }

    private void AddStep(string marker, string title, string body, bool warning = false, FrameworkElement? extra = null)
    {
        Grid row = new Grid
        {
            Margin = new Thickness(0, 0, 0, 12)
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Border chip = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 0, 10, 0),
            Background = warning ? Brush("FirstRunWarnBgBrush") : Brush("AccentBrush"),
            Child = new TextBlock
            {
                Text = marker,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = warning ? Brush("FirstRunWarnBrush") : Brushes.White
            }
        };
        Grid.SetColumn(chip, 0);

        StackPanel content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Foreground = warning ? Brush("FirstRunWarnBrush") : Brush("TextBrush")
        });
        content.Children.Add(new TextBlock
        {
            Text = body,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 4, 0, 0),
            Foreground = Brush("MutedBrush")
        });
        if (extra != null)
        {
            content.Children.Add(extra);
        }
        Grid.SetColumn(content, 1);

        row.Children.Add(chip);
        row.Children.Add(content);
        StepsPanel.Children.Add(row);
    }

    private FrameworkElement CreateIgpuOnlyChoiceRow(bool compact)
    {
        Grid row = new Grid
        {
            Margin = new Thickness(0, compact ? 8 : 10, 0, 0)
        };
        for (int i = 0; i < 3; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        _igpuOnlyYesButton = CreateChoiceButton(Strings.FirstRunStep4Yes, ChoiceYes, 0);
        _igpuOnlyNoButton = CreateChoiceButton(Strings.FirstRunStep4No, ChoiceNo, 1);
        _igpuOnlyUnknownButton = CreateChoiceButton(Strings.FirstRunStep4Unknown, ChoiceUnknown, 2);

        SetIgpuOnlyChoice(ChoiceUnknown);
        if (_igpuOnlyYesButton != null) row.Children.Add(_igpuOnlyYesButton);
        if (_igpuOnlyNoButton != null) row.Children.Add(_igpuOnlyNoButton);
        if (_igpuOnlyUnknownButton != null) row.Children.Add(_igpuOnlyUnknownButton);
        return row;
    }

    private ToggleButton CreateChoiceButton(string text, string choice, int column)
    {
        ToggleButton button = new ToggleButton
        {
            Content = text,
            Style = FindStyle("FirstRunSegButton"),
            Margin = new Thickness(0, 0, column == 2 ? 0 : 8, 0),
            Tag = choice
        };
        AutomationProperties.SetName(button, text);

        button.Click += (_, _) => SetIgpuOnlyChoice(choice);
        Grid.SetColumn(button, column);
        return button;
    }

    private void SetIgpuOnlyChoice(string choice)
    {
        _igpuOnlyChoice = choice;
        if (_igpuOnlyYesButton != null)
        {
            _igpuOnlyYesButton.IsChecked = string.Equals(choice, ChoiceYes, StringComparison.Ordinal);
        }
        if (_igpuOnlyNoButton != null)
        {
            _igpuOnlyNoButton.IsChecked = string.Equals(choice, ChoiceNo, StringComparison.Ordinal);
        }
        if (_igpuOnlyUnknownButton != null)
        {
            _igpuOnlyUnknownButton.IsChecked = string.Equals(choice, ChoiceUnknown, StringComparison.Ordinal);
        }
    }

    private FrameworkElement CreateTelemetryChoiceRow()
    {
        _telemetryInitial = UsageTelemetry.Enabled;
        _telemetryCheck = new CheckBox
        {
            Content = Strings.UsageTelemetryToggle,
            Style = FindStyle("SwitchBox"),
            IsChecked = _telemetryInitial,
            Margin = new Thickness(0, 8, 0, 0),
            ToolTip = Strings.UsageTelemetryTip
        };
        AutomationProperties.SetName(_telemetryCheck, Strings.UsageTelemetryToggle);
        AutomationProperties.SetHelpText(_telemetryCheck, Strings.UsageTelemetryTip);
        return _telemetryCheck;
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void PersistAll()
    {
        if (_persisted)
        {
            return;
        }
        _persisted = true;
        PersistIgpuOnlyChoice();
        PersistTelemetryChoice();
    }

    private void PersistIgpuOnlyChoice()
    {

        if (_skipIgpuOnlyStep)
        {
            return;
        }

        if (MROToolkit.Desktop.Services.WpfBackend.UiAuditMode)
        {
            return;
        }
        // 三态取值必须走 IgpuOnlyUiMode.Set（它会同时置迁移标记，否则刚写的 show 会被当成老值按 auto 解读）。
        string ui = string.Equals(_igpuOnlyChoice, ChoiceNo, StringComparison.Ordinal)
            ? IgpuOnlyUiMode.Hide
            : (string.Equals(_igpuOnlyChoice, ChoiceYes, StringComparison.Ordinal) ? IgpuOnlyUiMode.Show : IgpuOnlyUiMode.Auto);
        IgpuOnlyUiMode.Set(ui);
        AppConfig.Set("igpu_only_asked", 1);
        if (string.Equals(_igpuOnlyChoice, ChoiceYes, StringComparison.Ordinal))
        {
            IgpuOnlyAttempt.RememberAnswer(show: true);
        }
        else if (string.Equals(_igpuOnlyChoice, ChoiceNo, StringComparison.Ordinal))
        {
            IgpuOnlyAttempt.RememberAnswer(show: false);
        }
        else
        {
            IgpuOnlyAttempt.RememberUnknownAnswer();
        }
        AppConfig.Flush();
        Logger.WriteLine($"iGPU-only UI guide answer={_igpuOnlyChoice} igpu_only_ui={ui} igpu_only_asked=1");
    }

    private void PersistTelemetryChoice()
    {

        if (MROToolkit.Desktop.Services.WpfBackend.UiAuditMode || _telemetryCheck == null)
        {
            return;
        }
        if (_telemetryCheck.IsChecked == _telemetryInitial)
        {
            return;
        }
        UsageTelemetry.SetEnabled(_telemetryCheck.IsChecked == true);
        AppConfig.Flush();
        Logger.WriteLine($"First-run guide usage telemetry choice: usage_telemetry={(_telemetryCheck.IsChecked == true ? 1 : 0)} (same key as the Settings switch)");
    }

    // 主题辅助

    private Brush Brush(string key)
    {
        return FindResource(key) as Brush ?? Brushes.Transparent;
    }

    private Style? FindStyle(string key)
    {
        return FindResource(key) as Style;
    }

    /// <summary>深色标题栏（与项目里其它 WPF 窗口同一手法）。</summary>
    private void ApplyDarkTitleBar()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }
            int enabled = 1;
            _ = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
        }
        catch
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}

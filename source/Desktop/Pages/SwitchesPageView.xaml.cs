using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop.Pages;

public partial class SwitchesPageView : UserControl
{
    private const double CardBottomSpacing = 14;
    private const double PageBottomSpacing = 2;
    private readonly Dictionary<string, CheckBox> _settings = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sleepKeys = new(StringComparer.OrdinalIgnoreCase);

    public SwitchesPageView()
    {
        InitializeComponent();
        SleepAc.Content = WpfStrings.L("插电时", "Plugged in");
        SleepDc.Content = WpfStrings.L("离电时", "On battery");
    }

    internal event Func<string, bool, Task<bool>>? SwitchRequested;
    internal event Action<bool>? SleepScopeChanged;

    internal bool HasPendingChanges => _pending.Count > 0;
    private bool HasPendingSleepChanges => _pending.Overlaps(_sleepKeys);

    internal void UpdateGroups((string Group, (string Key, string Label, bool On)[] Items)[] groups, bool scopeAc)
    {
        if (!HasPendingChanges && !_settings.Keys.SequenceEqual(groups.SelectMany(group => group.Items.Select(item => item.Key)), StringComparer.OrdinalIgnoreCase))
        {
            BuildGroups(groups);
        }

        SleepAc.IsChecked = scopeAc;
        SleepDc.IsChecked = !scopeAc;
        foreach (var group in groups)
        {
            foreach (var item in group.Items)
            {
                if (!_pending.Contains(item.Key) && _settings.TryGetValue(item.Key, out CheckBox? box))
                {
                    box.IsChecked = item.On;
                }
            }
        }
    }

    private void BuildGroups((string Group, (string Key, string Label, bool On)[] Items)[] groups)
    {
        SwitchGroups.Children.Clear();
        SleepSettings.Children.Clear();
        _settings.Clear();
        _sleepKeys.Clear();

        foreach (var (group, items) in groups)
        {
            if (items.Length == 0)
            {
                continue;
            }

            string title = QuickSwitchService.GroupTitle(group);
            bool sleep = title == WpfStrings.QuickGroupSleep;
            Panel panel = SleepSettings;
            if (!sleep)
            {
                StackPanel rows = new();
                rows.Children.Add(new TextBlock
                {
                    Text = title,
                    Style = (Style)FindResource("SectionTitle"),
                    Margin = new Thickness(0, 0, 0, 6)
                });
                SwitchGroups.Children.Add(new Border { Style = (Style)FindResource("SwitchGroupCard"), Child = rows });
                panel = rows;
            }

            foreach ((string key, string label, bool on) in items)
            {
                CheckBox box = CreateSwitch(key, QuickSwitchService.Label(key, label), on, sleep);
                if (sleep)
                {
                    _sleepKeys.Add(key);
                }
                _settings.Add(key, box);
                panel.Children.Add(box);
            }
        }

        SleepCard.Visibility = _sleepKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLastCardSpacing();
        UpdateSleepColumns(SleepSettings.ActualWidth);
    }

    private void UpdateLastCardSpacing()
    {
        Border? lastGroup = SwitchGroups.Children.OfType<Border>().LastOrDefault();
        if (lastGroup != null)
        {
            lastGroup.Margin = new Thickness(0, 0, 0, CardBottomSpacing);
        }

        SleepCard.Margin = new Thickness(0, 0, 0, CardBottomSpacing);
        if (SleepCard.Visibility == Visibility.Visible)
        {
            SleepCard.Margin = new Thickness(0, 0, 0, PageBottomSpacing);
        }
        else if (lastGroup != null)
        {
            lastGroup.Margin = new Thickness(0, 0, 0, PageBottomSpacing);
        }
    }

    private CheckBox CreateSwitch(string key, string label, bool on, bool sleep)
    {
        Grid content = new();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());

        (string glyph, string? description) = sleep ? SleepPresentation(key) : (OriginalStyleWindow.QuickGlyph(key), null);
        FrameworkElement icon = QuickIconFactory.Create(key, glyph);
        Border iconBackground = new()
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };
        iconBackground.SetResourceReference(Border.BackgroundProperty, "SegmentCheckedBackgroundBrush");
        content.Children.Add(iconBackground);

        StackPanel text = new() { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (description != null)
        {
            text.Children.Add(new TextBlock
            {
                Text = description,
                Style = (Style)FindResource("MutedText"),
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }
        Grid.SetColumn(text, 1);
        content.Children.Add(text);

        CheckBox box = new()
        {
            Content = content,
            Style = (Style)FindResource("SwitchSetting"),
            Tag = key,
            ToolTip = QuickSwitchService.Tooltip(key),
            IsChecked = on,
            MinHeight = sleep ? 68 : 46,
            Margin = sleep ? new Thickness(4) : new Thickness(0, 4, 0, 0)
        };
        AutomationProperties.SetName(box, label);
        if (description != null)
        {
            AutomationProperties.SetHelpText(box, description);
        }
        box.Click += Switch_Click;
        return box;
    }

    private async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box || box.Tag is not string key || SwitchRequested is not { } apply)
        {
            return;
        }

        bool target = box.IsChecked == true;
        _pending.Add(key);
        box.IsEnabled = false;
        SleepScope.IsEnabled = !HasPendingSleepChanges;
        try
        {
            box.IsChecked = await apply(key, target) ? target : !target;
        }
        finally
        {
            _pending.Remove(key);
            box.IsEnabled = true;
            SleepScope.IsEnabled = !HasPendingSleepChanges;
        }
    }

    private void SleepScope_Click(object sender, RoutedEventArgs e) => SleepScopeChanged?.Invoke(ReferenceEquals(sender, SleepAc));

    private void SleepSettings_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSleepColumns(e.NewSize.Width);

    private void UpdateSleepColumns(double width)
    {
        int columns = width >= 750 ? 3 : width >= 500 ? 2 : 1;
        SleepSettings.Columns = Math.Min(columns, Math.Max(1, _sleepKeys.Count));
    }

    private static (string Glyph, string? Description) SleepPresentation(string key) => key switch
    {
        "sleepnetoff" => ("\uE701", WpfStrings.L("待机期间断开网络连接", "Disconnects from the network during standby")),
        "sleepaway" => ("\uE711", WpfStrings.L("阻止应用用离开模式代替睡眠", "Prevents apps from using Away Mode in place of sleep")),
        "sleepsysreq" => ("\uE72E", WpfStrings.L("忽略应用阻止系统自动睡眠的请求", "Ignores requests from apps to prevent automatic sleep")),
        "sleeprtcwake" => ("\uE823", WpfStrings.L("阻止唤醒定时器唤醒电脑", "Prevents wake timers from waking the PC")),
        "sleepdeep" => ("\uE708", WpfStrings.L("允许平台进入更低功耗的睡眠状态", "Allows the platform to enter a lower-power sleep state")),
        "sleephibernate" => ("\uE916", WpfStrings.L("睡眠 30 分钟后自动转入休眠", "Automatically hibernates after 30 minutes of sleep")),
        _ => (OriginalStyleWindow.QuickGlyph(key), null)
    };
}

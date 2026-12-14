using System;
using System.Windows;
using System.Windows.Controls;

namespace MROToolkit.Desktop.Pages;

public partial class HomePageView : UserControl
{
    public HomePageView()
    {
        InitializeComponent();
        HomePerfButtonsPanel.SizeChanged += (_, _) => UpdateModeWidth();
        HomePage.SizeChanged += (_, _) => UpdateHomeContentHeight();
        Loaded += (_, _) => UpdateHomeContentHeight();
    }

    internal void SetBatterySummary(int percent, string source, string details)
    {
        BatteryPercent.Text = percent >= 0 ? $"{percent}%" : "—";
        BatteryLevel.Value = Math.Max(0, percent);
        BatteryLevel.Visibility = percent >= 0 ? Visibility.Visible : Visibility.Collapsed;
        BatterySource.Text = source;
        BatteryDetails.Text = details;
        BatteryDetails.Visibility = details.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UpdateModeLayout()
    {
        bool expanded = HomeGpuCard.Visibility == Visibility.Collapsed;
        PerfGauge.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        HomePerfButtonsPanel.ItemHeight = expanded ? 104 : 58;
        var style = (Style)FindResource(expanded ? "WideModeSegment" : "HomePerfSegment");
        foreach (var button in HomePerfButtonsPanel.Children.OfType<PerformanceModeButton>())
            button.Style = style;
        HomePerf自定义.Style = style;
        CustomSlot.Margin = expanded ? new Thickness(4, 0, 4, 0) : new Thickness(0, 0, 4, 0);
        UpdateModeWidth();
    }

    private void UpdateModeWidth()
    {
        double width = HomePerfButtonsPanel.ActualWidth;
        int count = HomePerfButtonsPanel.Children.OfType<UIElement>().Count(child => child.Visibility != Visibility.Collapsed);
        HomePerfButtonsPanel.ItemWidth = HomeGpuCard.Visibility == Visibility.Collapsed && count > 0 && width > 0
            ? Math.Floor(width / count) : double.NaN;
    }

    private void UpdateHomeContentHeight()
    {
        double viewport = HomePage.ViewportHeight;
        if (viewport > 0 && Math.Abs(HomeContentRoot.MinHeight - viewport) > 0.5)
        {
            HomeContentRoot.MinHeight = viewport;
        }
    }
}

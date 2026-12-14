using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MROToolkit.Desktop.Pages;

public partial class CustomPageView : UserControl
{
    public CustomPageView()
    {
        InitializeComponent();
        CustomPage.PreviewMouseWheel += ForwardMouseWheel;
    }

    internal event Action<int>? ModeRequested;

    internal void ShowModeSelection(bool visible, int? selectedMode)
    {
        ModeSelectionCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        foreach (PerformanceModeButton button in ModeSelectionButtons.Children)
        {
            button.IsChecked = button.Tag is string tag && int.TryParse(tag, out int mode) && mode == selectedMode;
        }
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is PerformanceModeButton { Tag: string tag } && int.TryParse(tag, out int mode))
            ModeRequested?.Invoke(mode);
    }

    internal static void ForwardMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer outer)
        {
            return;
        }
        DependencyObject? node = e.OriginalSource as DependencyObject;
        while (node != null && !ReferenceEquals(node, outer))
        {
            if (node is ComboBox combo && combo.IsDropDownOpen)
            {
                return;
            }
            if (node is ScrollViewer inner && !ReferenceEquals(inner, outer))
            {
                bool canScrollInner = e.Delta > 0
                    ? inner.VerticalOffset > 0
                    : inner.VerticalOffset < inner.ScrollableHeight;
                if (canScrollInner)
                {
                    return;
                }
            }
            node = VisualTreeHelper.GetParent(node);
        }
        outer.ScrollToVerticalOffset(outer.VerticalOffset - e.Delta);
        e.Handled = true;
    }
}

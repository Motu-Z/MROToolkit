using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MROToolkit.Desktop.Resources;
using MROToolkit.Helpers;

namespace MROToolkit.Desktop.Services;

internal static class EcTakeoverInteraction
{
    private static bool prompting;

    internal static void RefreshBadge(TextBlock badge)
    {
        badge.Visibility = OfficialConsoleIsolation.EcReadOnly ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static void AttachBadge(Window window, TextBlock badge)
    {
        badge.Text = WpfStrings.L("只读", "Read-only");
        badge.Cursor = Cursors.Hand;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(badge, true);
        badge.MouseLeftButtonUp += (_, e) => e.Handled = PromptIfReadOnly(window);
        void Refresh() => window.Dispatcher.InvokeAsync(() => RefreshBadge(badge));
        OfficialConsoleIsolation.EcTakeoverStateChanged += Refresh;
        window.Closed += (_, _) => OfficialConsoleIsolation.EcTakeoverStateChanged -= Refresh;
        window.Loaded += (_, _) => RefreshBadge(badge);
        window.Activated += (_, _) => RefreshBadge(badge);
    }

    internal static void Attach(UIElement controls)
    {
        controls.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && IsControl(e.OriginalSource)
                && OfficialConsoleIsolation.EcReadOnly && OfficialConsoleIsolation.Available)
                e.Handled = PromptIfReadOnly(Window.GetWindow(controls));
        };
        controls.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Tab or Key.Escape) && IsControl(e.OriginalSource)
                && OfficialConsoleIsolation.EcReadOnly && OfficialConsoleIsolation.Available)
                e.Handled = PromptIfReadOnly(Window.GetWindow(controls));
        };
        controls.PreviewMouseWheel += (_, e) =>
        {
            if (IsControl(e.OriginalSource, wheel: true) && OfficialConsoleIsolation.EcReadOnly
                && OfficialConsoleIsolation.Available)
                e.Handled = PromptIfReadOnly(Window.GetWindow(controls));
        };
    }

    private static bool IsControl(object source, bool wheel = false)
    {
        for (DependencyObject? node = source as DependencyObject; node != null;
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ScrollBar) return false;
            if (node is Button { IsCancel: true }) return false;
            if (node is ComboBox or Slider || (!wheel && node is (ButtonBase or TextBox or FanCurveCanvas))) return true;
        }
        return false;
    }

    internal static bool PromptIfReadOnly(Window? owner)
    {
        if (!OfficialConsoleIsolation.EcReadOnly) return false;
        if (!OfficialConsoleIsolation.Available) return true;
        var dispatcher = owner?.Dispatcher ?? Application.Current.Dispatcher;
        if (!dispatcher.CheckAccess())
        {
            _ = dispatcher.InvokeAsync(() => PromptIfReadOnly(owner));
            return true;
        }
        if (!prompting && !OfficialConsoleIsolation.EcTakeoverChanging)
        {
            prompting = true;
            _ = PromptAsync(owner);
        }
        return true;
    }

    private static async Task PromptAsync(Window? owner)
    {
        try
        {
            // Finish the input event before opening the modal dialog.
            await System.Windows.Threading.Dispatcher.Yield();
            string message = WpfStrings.L("EC 模式：官方控制台未接管，是否接管官方控制台？",
                "EC mode: Take over the official control center?");
            var answer = owner?.IsVisible == true
                ? MessageBox.Show(owner, message, "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                : MessageBox.Show(message, "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            var result = await OfficialConsoleIsolation.SetEcTakeoverAsync(true);
            if (!result.Success) ToastService.Show(result.Message, failure: true);
        }
        catch (Exception ex)
        {
            ToastService.Show(WpfStrings.IsolationFailed + ex.Message, failure: true);
        }
        finally { prompting = false; }
    }
}

using System.Windows;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop;

internal sealed class ChargeGatePinRow : StackPanel
{
    private const string SkipWarningKey = "charge_gate_pin_skip_warning";
    private readonly CheckBox _pin;
    private readonly ComboBox _slots;
    private readonly Action<string> _showStatus;
    private bool _available;
    private bool _syncing;
    private bool _busy;

    internal ChargeGatePinRow(Style switchStyle, Style comboStyle, Action<string> showStatus)
    {
        _showStatus = showStatus;
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 6, 0, 0);
        Visibility = Visibility.Collapsed;
        _pin = new CheckBox
        {
            Content = WpfStrings.L("钉住充电门控（实验）", "Pin charge gate (experimental)"),
            Style = switchStyle,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _slots = new ComboBox
        {
            Style = comboStyle,
            MinWidth = 88,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            ToolTip = WpfStrings.L("门控 1 为 0x7C3，门控 2 为 0x770。如果钉住后 Fn 键错乱，可以改用另一处门控。",
                "Gate 1 is 0x7C3. Gate 2 is 0x770. If the Fn keys behave incorrectly after pinning, try the other gate.")
        };
        _slots.Items.Add(WpfStrings.L("门控 1", "Gate 1"));
        _slots.Items.Add(WpfStrings.L("门控 2", "Gate 2"));
        _pin.Click += async (_, _) => await ChangeAsync(null);
        _slots.SelectionChanged += async (_, _) =>
        {
            if (!_syncing && _slots.SelectedIndex >= 0)
                await ChangeAsync(_slots.SelectedIndex + 1);
        };
        Children.Add(_pin);
        Children.Add(_slots);
        Loaded += async (_, _) => await RefreshSlotsAsync();
        IsVisibleChanged += async (_, _) =>
        {
            if (IsLoaded && IsVisible) await RefreshSlotsAsync();
        };
    }

    internal void Refresh(bool visible)
    {
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SyncControls();
    }

    private async Task ChangeAsync(int? slot)
    {
        if (_busy || WpfBackend.ChargeGateSwitching)
        {
            SyncControls();
            return;
        }
        bool enable = _pin.IsChecked == true;
        _busy = true;
        SyncControls();
        try
        {
            if (slot == null && enable && !WpfBackend.ChargeGateEnabled
                && !AppConfig.Is(SkipWarningKey) && !ConfirmEnable())
            {
                return;
            }

            bool ok = slot is int selected
                ? await WpfBackend.SelectChargeGateSlotAsync(selected)
                : await WpfBackend.SetChargeGateEnabledAsync(enable);
            if (!ok)
                _showStatus(WpfStrings.L("充电门控更改未确认", "Charge gate change could not be confirmed"));
            _available = WpfBackend.ChargeGateEnabled && await WpfBackend.CanSelectChargeGateSlotAsync();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[charge-gate] 更改失败：" + ex.Message);
            _showStatus(WpfStrings.L("充电门控更改失败", "Charge gate change failed"));
        }
        finally
        {
            _busy = false;
            SyncControls();
        }
    }

    private bool ConfirmEnable()
    {
        Window? owner = Window.GetWindow(this);
        var dialog = new Window
        {
            Owner = owner,
            Title = WpfStrings.L("钉住充电门控", "Pin charge gate"),
            Width = 400,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        dialog.SetResourceReference(BackgroundProperty, "WindowBgBrush");
        dialog.SetResourceReference(Window.ForegroundProperty, "TextBrush");

        var skip = new CheckBox
        {
            Content = WpfStrings.L("不再提示", "Don't show again"),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var enable = new Button
        {
            Content = WpfStrings.L("继续开启", "Enable"),
            MinWidth = 76,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var cancel = new Button
        {
            Content = WpfStrings.L("取消", "Cancel"),
            MinWidth = 76,
            IsDefault = true,
            IsCancel = true
        };
        enable.SetResourceReference(StyleProperty, "FlatButton");
        cancel.SetResourceReference(StyleProperty, "FlatButton");
        enable.Click += (_, _) => dialog.DialogResult = true;

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock
                {
                    Text = WpfStrings.L(
                        "钉住充电门控后，部分机型可能出现性能模式切换异常、Fn 快捷键失灵或功能错乱。",
                        "Pinning the charge gate may interfere with performance mode switching or cause Fn shortcuts to stop working or behave incorrectly on some models."),
                    TextWrapping = TextWrapping.Wrap
                },
                skip,
                new StackPanel
                {
                    Margin = new Thickness(0, 16, 0, 0),
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { enable, cancel }
                }
            }
        };
        bool confirmed = dialog.ShowDialog() == true;
        if (confirmed && skip.IsChecked == true)
        {
            AppConfig.Set(SkipWarningKey, 1);
            AppConfig.Flush();
        }
        return confirmed;
    }

    private async Task RefreshSlotsAsync()
    {
        if (_busy || !IsVisible) return;
        _available = WpfBackend.ChargeGateEnabled && await WpfBackend.CanSelectChargeGateSlotAsync();
        SyncControls();
    }

    private void SyncControls()
    {
        _syncing = true;
        _pin.IsChecked = WpfBackend.ChargeGateEnabled;
        _slots.SelectedIndex = WpfBackend.ChargeGateSlot - 1;
        _slots.Visibility = _pin.IsChecked == true && _available ? Visibility.Visible : Visibility.Collapsed;
        IsEnabled = !_busy && !WpfBackend.ChargeGateSwitching;
        _syncing = false;
    }
}

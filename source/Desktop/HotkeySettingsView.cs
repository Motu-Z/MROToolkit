using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop;

/// <summary>设置页内的全局热键配置区。</summary>
public sealed class HotkeySettingsView : UserControl
{
    private readonly CheckBox _enabled;
    private readonly TextBlock _status;
    private readonly Dictionary<int, TextBlock> _valueTexts = new();
    private int _capturingId;
    private Window? _hostWindow;

    public HotkeySettingsView()
    {
        StackPanel root = new();

        Grid enableRow = new() { Margin = new Thickness(0, 0, 0, 8) };
        enableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        enableRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock enableLabel = new()
        {
            Text = WpfStrings.HotkeySettingsWindow_Content,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _enabled = new CheckBox
        {
            IsChecked = AppConfig.Get("hotkey_enabled", 1) != 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _enabled.SetResourceReference(StyleProperty, "HeaderSwitch");
        AutomationProperties.SetName(_enabled, WpfStrings.HotkeySettingsWindow_Content);
        _enabled.Click += (_, _) => ToggleEnabled();
        enableRow.Children.Add(enableLabel);
        Grid.SetColumn(_enabled, 1);
        enableRow.Children.Add(_enabled);
        root.Children.Add(enableRow);

        _status = new TextBlock
        {
            Text = WpfStrings.HotkeySettingsWindow_Text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        };
        _status.SetResourceReference(StyleProperty, "Hint");
        root.Children.Add(_status);

        // 热键行与键位标签采用 Fluent/WinUI 风格，参考 iNKORE.UI.WPF.Modern。
        foreach (HotkeyService.HotkeyAction action in HotkeyService.Actions)
        {
            Grid row = new();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = action.Label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 12, 0)
            });

            TextBlock value = new()
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold
            };
            value.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Border chip = new()
            {
                Child = value,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            chip.SetResourceReference(StyleProperty, "HotkeyChip");
            Grid.SetColumn(chip, 1);
            row.Children.Add(chip);
            _valueTexts[action.Id] = value;

            Button record = new()
            {
                Content = WpfStrings.HotkeySettingsWindow_Content_2,
                Tag = action.Id,
                MinWidth = 72,
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0)
            };
            record.SetResourceReference(StyleProperty, "FlatButton");
            record.Click += (_, _) => BeginCapture(action.Id);
            Grid.SetColumn(record, 2);
            row.Children.Add(record);

            Border rowBorder = new() { Child = row };
            rowBorder.SetResourceReference(StyleProperty, "HotkeyRow");
            root.Children.Add(rowBorder);
        }

        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        Button reset = new() { Content = WpfStrings.HotkeySettingsWindow_Content_3 };
        reset.SetResourceReference(StyleProperty, "FlatButton");
        reset.Click += (_, _) =>
        {
            _capturingId = 0;
            HotkeyService.ResetGestures();
            _enabled.IsChecked = true;
            RefreshValues();
            _status.Text = WpfStrings.HotkeySettingsWindow_Text_2;
        };
        buttons.Children.Add(reset);
        root.Children.Add(buttons);

        Content = root;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        RefreshValues();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow != null)
        {
            _hostWindow.PreviewKeyDown -= OnPreviewKeyDown;
            _hostWindow.PreviewKeyDown += OnPreviewKeyDown;
        }
        if (HotkeyService.Current is { } service)
        {
            service.Capture = CaptureRegistered;
        }
        RefreshValues();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_hostWindow != null)
        {
            _hostWindow.PreviewKeyDown -= OnPreviewKeyDown;
        }
        _hostWindow = null;
        _capturingId = 0;
        if (HotkeyService.Current is { } service)
        {
            service.Capture = null;
        }
    }

    private void ToggleEnabled()
    {
        bool enabled = _enabled.IsChecked == true;
        AppConfig.Set("hotkey_enabled", enabled ? 1 : 0);
        AppConfig.Flush();
        HotkeyService.Current?.Reload();
        _capturingId = 0;
        RefreshValues();
        _status.Text = enabled ? WpfStrings.HotkeySettingsWindow_EnabledStatus : WpfStrings.HotkeySettingsWindow_DisabledStatus;
    }

    private bool CaptureRegistered(int id)
    {
        if (_hostWindow?.IsActive != true || _capturingId == 0)
        {
            return false;
        }
        HotkeyService.HotkeyAction bound = Array.Find(HotkeyService.Actions, action => action.Id == id);
        (uint modifiers, uint key) = HotkeyService.GetGesture(bound);
        SaveCapture(modifiers, key);
        return true;
    }

    private void BeginCapture(int id)
    {
        _capturingId = id;
        _status.Text = WpfStrings.HotkeySettingsWindow_Text_3;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingId == 0)
        {
            return;
        }
        if (e.Key == Key.Escape)
        {
            _capturingId = 0;
            _status.Text = WpfStrings.HotkeySettingsWindow_Text_4;
            e.Handled = true;
            return;
        }
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }
        uint modifiers = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) modifiers |= HotkeyService.ModControl;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) modifiers |= HotkeyService.ModAlt;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) modifiers |= HotkeyService.ModShift;
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) modifiers |= HotkeyService.ModWin;
        if (modifiers == 0)
        {
            _status.Text = WpfStrings.HotkeySettingsWindow_Text_5;
            e.Handled = true;
            return;
        }
        e.Handled = true;
        SaveCapture(modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
    }

    private void SaveCapture(uint modifiers, uint vk)
    {
        foreach (HotkeyService.HotkeyAction other in HotkeyService.Actions)
        {
            if (other.Id == _capturingId)
            {
                continue;
            }
            (uint otherMods, uint otherKey) = HotkeyService.GetGesture(other);
            if (otherMods == modifiers && otherKey == vk)
            {
                _status.Text = string.Format(WpfStrings.HotkeySettingsWindow_InUseFormat, other.Label);
                return;
            }
        }
        HotkeyService.HotkeyAction action = Array.Find(HotkeyService.Actions, a => a.Id == _capturingId);
        if (HotkeyService.Current?.TrySetGesture(action, modifiers, vk) != true)
        {
            _status.Text = string.Format(WpfStrings.HotkeySettingsWindow_UnavailableFormat, HotkeyService.Describe(modifiers, vk));
            RefreshValues();
            return;
        }
        RefreshValues();
        _status.Text = string.Format(WpfStrings.HotkeySettingsWindow_SetFormat, action.Label, HotkeyService.Describe(modifiers, vk));
        _capturingId = 0;
    }

    private void RefreshValues()
    {
        foreach (HotkeyService.HotkeyAction action in HotkeyService.Actions)
        {
            (uint mods, uint key) = HotkeyService.GetGesture(action);
            if (_valueTexts.TryGetValue(action.Id, out TextBlock? text))
            {
                text.Text = HotkeyService.Describe(mods, key);
                if (HotkeyService.Current?.Unavailable(action.Id) == true)
                {
                    text.Text += WpfStrings.HotkeySettingsWindow_UnavailableSuffix;
                }
            }
        }
    }
}

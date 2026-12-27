using System;
using System.Collections.Generic;
using System.Windows;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MROToolkit;
using MROToolkit.Desktop.Services;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class HidKeyboardWindow : Window
{
    private readonly MROToolkit.Desktop.Services.PerKeyRgbView _rgb;
    private OriginalStyleWindow? _powerOwner;
    private bool _powerEditPending;
    private bool _applying;
    private bool _applyPending;
    private bool _initializing = true;
    private int _syncDepth;
    private int _angleMode = -1;
    private readonly DispatcherTimer _applyTimer;
    private bool _closed;

    private readonly (string Category, LightingCatalog.HidEffectItem[] Items)[] _groups;
    private System.Drawing.Color _color = System.Drawing.Color.FromArgb(0, 120, 255);
    private InlineColorPicker? _colorPicker;
    private readonly HashSet<ScrollViewer> _wheelScrollViewers = new();

    public HidKeyboardWindow(MROToolkit.Desktop.Services.PerKeyRgbView rgb)
    {
        InitializeComponent();
        _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _applyTimer.Tick += async (_, _) =>
        {
            _applyTimer.Stop();
            await ApplyChangesAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _applyTimer.Stop();
        };
        MROToolkit.Desktop.Services.EcTakeoverInteraction.Attach(this);
        EnableComboWheel(CategoryCombo);
        EnableComboWheel(EffectCombo);
        EnableComboWheel(StyleCombo);
        EnableComboWheel(DirectionCombo);
        EnableComboWheel(InputSourceCombo);
        EnableComboWheel(FpsCombo);
        _colorPicker = new InlineColorPicker();
        _colorPicker.ColorChanged += (argb, _) =>
        {
            _color = System.Drawing.Color.FromArgb(argb);
            ScheduleApply();
        };
        ColorPickerHost.Children.Add(_colorPicker);
        _rgb = rgb;
        _groups = FilterFamilies(LightingCatalog.VisibleHidEffectFamilies(WpfBackend.HwOrProgram));
        PowerCheck.IsChecked = _rgb.KbPowerOn;
        PowerCheck.Click += (_, _) =>
        {
            _powerEditPending = true;
            ScheduleApply();
        };
        InputSourceCombo.SelectedIndex = _rgb.UseGlobalInput ? 0 : 1;
        BrightnessSlider.Value = Math.Clamp(_rgb.Brightness, 0, 100);
        BrightnessText.Text = ((int)BrightnessSlider.Value) + "%";
        BrightnessSlider.ValueChanged += (_, e) =>
        {
            BrightnessText.Text = ((int)e.NewValue) + "%";
            ScheduleApply();
        };
        FpsCombo.SelectionChanged += (_, _) => ScheduleApply();
        ExtraCheck.Click += (_, _) => ScheduleApply();
        int savedMode = _rgb.KbHidMode;
        _angleMode = savedMode;
        int selectedGroup = 0;
        int selectedEffect = 0;
        int selectedStyle = 0;
        for (int g = 0; g < _groups.Length; g++)
        {
            CategoryCombo.Items.Add(new ComboBoxItem { Content = _groups[g].Category, Tag = g });
            for (int e = 0; e < _groups[g].Items.Length; e++)
            {
                for (int s = 0; s < _groups[g].Items[e].Styles.Length; s++)
                {
                    if (_groups[g].Items[e].Styles[s].Mode != savedMode) continue;
                    selectedGroup = g;
                    selectedEffect = e;
                    selectedStyle = s;
                }
                if (savedMode == 8 && _groups[g].Items[e].Styles.Length > 1)
                {
                    selectedStyle = Math.Clamp(_rgb.MatrixStyle, 0, _groups[g].Items[e].Styles.Length - 1);
                }
            }
        }
        CategoryCombo.SelectedIndex = selectedGroup;
        if (EffectCombo.Items.Count > selectedEffect)
        {
            EffectCombo.SelectedIndex = selectedEffect;
        }
        if (StyleCombo.Items.Count > selectedStyle)
        {
            StyleCombo.SelectedIndex = selectedStyle;
        }
        int targetFps = _rgb.TargetFps;
        foreach (ComboBoxItem item in FpsCombo.Items)
        {
            if (item.Tag as string == targetFps.ToString())
            {
                FpsCombo.SelectedItem = item;
                break;
            }
        }
        RefreshParams();
        _initializing = false;
    }

    private void EnableComboWheel(ComboBox combo)
    {
        combo.PreviewMouseWheel += (_, e) =>
        {
            if (combo.IsDropDownOpen || combo.Items.Count < 2)
            {
                return;
            }
            // 未聚焦且没按 Ctrl 时让外层滚动页面，避免滚动页面时误改灯光参数。
            if (!combo.IsKeyboardFocusWithin && (Keyboard.Modifiers & ModifierKeys.Control) == 0)
            {
                return;
            }
            int selected = combo.SelectedIndex < 0 ? 0 : combo.SelectedIndex;
            combo.SelectedIndex = Math.Clamp(selected + (e.Delta < 0 ? 1 : -1), 0, combo.Items.Count - 1);
            e.Handled = true;
        };
        combo.DropDownOpened += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (combo.Template.FindName("PART_Popup", combo) is not Popup { Child: DependencyObject popupRoot }
                || FindScrollViewer(popupRoot) is not { } scrollViewer
                || !_wheelScrollViewers.Add(scrollViewer))
            {
                return;
            }
            scrollViewer.PreviewMouseWheel += (_, e) =>
            {
                double lines = SystemParameters.WheelScrollLines < 0 ? 3 : Math.Max(1, SystemParameters.WheelScrollLines);
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset
                    - Math.Sign(e.Delta) * lines * 16);
                e.Handled = true;
            };
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer scrollViewer)
        {
            return scrollViewer;
        }
        int childCount = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < childCount; index++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, index)) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private static (string Category, LightingCatalog.HidEffectItem[] Items)[] FilterFamilies(
        (string Category, LightingCatalog.HidEffectItem[] Items)[] families)
    {
        var list = new List<(string, LightingCatalog.HidEffectItem[])>();
        foreach ((string category, LightingCatalog.HidEffectItem[] items) in families)
        {
            var kept = items
                .Where(effect => !effect.Styles.Any(style => LightingCatalog.IsNewUserEffect(style.Mode)))
                .ToArray();
            if (kept.Length > 0) list.Add((category, kept));
        }
        return list.ToArray();
    }

    internal void PrepareWideInline()
    {
        if (Content is Grid root)
        {
            root.Margin = new Thickness(0);
            root.VerticalAlignment = VerticalAlignment.Top;
            root.RowDefinitions[5].Height = GridLength.Auto;
            if (root.Children.OfType<Grid>().FirstOrDefault(child => Grid.GetRow(child) == 6) is { } footer)
                footer.Visibility = Visibility.Collapsed;
        }
    }

    internal void ObservePowerFrom(OriginalStyleWindow? owner)
    {
        _powerOwner = owner;
        owner?.ObserveLightPower(LightingTopics.Keyboard, this, on =>
        {
            if (!_powerEditPending && !_applying)
            {
                PowerCheck.IsChecked = on;
            }
        });
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (CategoryCombo.SelectedItem is not ComboBoxItem { Tag: int group } || group < 0 || group >= _groups.Length)
        {
            return;
        }
        _syncDepth++;
        try
        {
            EffectCombo.Items.Clear();
            LightingCatalog.HidEffectItem[] effects = _groups[group].Items;
            for (int i = 0; i < effects.Length; i++)
            {
                EffectCombo.Items.Add(new ComboBoxItem { Content = effects[i].Name, Tag = i });
            }
            if (EffectCombo.Items.Count > 0)
            {
                EffectCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _syncDepth--;
        }
        ScheduleApply();
    }

    private void Effect_Changed(object sender, SelectionChangedEventArgs e)
    {
        LightingCatalog.HidEffectItem? effect = SelectedEffect;
        StyleCombo.Items.Clear();
        if (effect == null)
        {
            StyleRow.Visibility = Visibility.Collapsed;
            return;
        }
        _syncDepth++;
        try
        {
            foreach (LightingCatalog.HidStyleItem style in effect.Styles)
            {
                StyleCombo.Items.Add(new ComboBoxItem { Content = style.StyleName, Tag = style });
            }
            StyleRow.Visibility = effect.Styles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (StyleCombo.Items.Count > 0)
            {
                StyleCombo.SelectedIndex = 0;
            }
        }
        finally
        {
            _syncDepth--;
        }
        RefreshParams();
        ScheduleApply();
    }

    private void Style_Changed(object sender, SelectionChangedEventArgs e)
    {
        RefreshParams();
        ScheduleApply();
    }

    private LightingCatalog.HidEffectItem? SelectedEffect =>
        CategoryCombo.SelectedItem is ComboBoxItem { Tag: int group } && group >= 0 && group < _groups.Length
        && EffectCombo.SelectedItem is ComboBoxItem { Tag: int effect } && effect >= 0 && effect < _groups[group].Items.Length
            ? _groups[group].Items[effect]
            : null;

    private static bool IsNewLocal(int mode) => mode >= 24 && mode <= 52;


    private (double Min, double Max, int Value) ReadSpeed(int mode, bool firmware)
    {
        if (firmware) return (1, 10, _rgb.FirmwareSpeed);
        if (IsNewLocal(mode))
        {
            return mode switch
            {
                29 => (1, 20, _rgb.RainbowSpeed),
                30 => (1, 10, _rgb.TouchRippleSpeed),
                36 => (1, 10, _rgb.QuicksandSpeed),
                39 => (1, 10, _rgb.CurrentSpeed),
                42 => (1, 10, _rgb.TouchCurrentSpeed),
                52 => (1, 10, _rgb.TouchRippleSpeed),
                43 => (1, 10, 5),
                _ => (1, 20, _rgb.EffectSpeed)
            };
        }
        int speed = mode switch
        {
            0 => _rgb.BreathSpeed,
            1 => _rgb.WaveSpeed,
            2 => _rgb.SparkleSpeed,
            4 => _rgb.WheelSpeed,
            5 => _rgb.LightningSpeed,
            6 => _rgb.FlameSpeed,
            7 => _rgb.RainSpeed,
            8 => _rgb.MatrixSpeed,
            19 => _rgb.RippleOSpeed,
            18 or 20 or 21 or 23 => _rgb.WaveSpeed,
            _ => 5
        };
        (double min, double max) = mode switch
        {
            0 => (1, 30),
            3 => (5, 60),
            2 or 1 or 4 or 5 or 6 or 7 or 8 or 18 or 19 or 20 or 21 or 23 => (1, 20),
            _ => (1, 10)
        };
        return (min, max, speed);
    }

    private void RefreshParams()
    {
        _syncDepth++;
        try
        {
            RefreshParamsCore();
        }
        finally
        {
            _syncDepth--;
        }
    }

    private void RefreshParamsCore()
    {
        int mode = HidStreamerEffects.ToLocalModeFromSelection(SelectedMode);
        bool customFrame = LightingCatalog.IsCustomFrame(mode);
        CustomFrameEditButton.Visibility = customFrame ? Visibility.Visible : Visibility.Collapsed;
        CustomEffectEditButton.Visibility = LightingCatalog.IsUserEffectMode(mode) ? Visibility.Visible : Visibility.Collapsed;
        bool firmware = HidStreamerEffects.IsFirmware(mode);
        bool paletteOnly = mode is 36 or 39 or 42 || (firmware && HidStreamerEffects.IsPalette(mode));
        ColorRow.Visibility = HidStreamerEffects.HasColor(mode) && !paletteOnly ? Visibility.Visible : Visibility.Collapsed;
        SpeedRow.Visibility = HidStreamerEffects.HasSpeed(mode) ? Visibility.Visible : Visibility.Collapsed;
        FpsRow.Visibility = firmware ? Visibility.Collapsed : Visibility.Visible;
        InputSourceRow.Visibility = mode == 3 ? Visibility.Visible : Visibility.Collapsed;
        MROToolkit.Contracts.EffectDirectionKind directionKind = MROToolkit.Contracts.EffectRegistry.DirectionOf(mode);
        bool wave = directionKind is MROToolkit.Contracts.EffectDirectionKind.Angle or MROToolkit.Contracts.EffectDirectionKind.FourWay;
        DirectionRow.Visibility = wave ? Visibility.Visible : Visibility.Collapsed;
        AngleRow.Visibility = wave ? Visibility.Visible : Visibility.Collapsed;
        if (wave)
        {
            if (mode != _angleMode)
            {
                _angleMode = mode;
                _rgb.WaveAngle = MROToolkit.Contracts.EffectRegistry.DefaultAngle(mode);
            }
            int directionIndex = Math.Abs(_rgb.WaveAngle - 180) < 45 ? 1
                : Math.Abs(_rgb.WaveAngle - 90) < 45 ? 2
                : Math.Abs(_rgb.WaveAngle - 270) < 45 ? 3
                : 0;
            DirectionCombo.SelectedIndex = directionIndex;
        }
        RandomCheck.Visibility = Visibility.Collapsed;
        RandomCheck.IsChecked = false;
        if (ColorRow.Visibility == Visibility.Visible)
        {
            if (mode == 30)
            {
                _color = _rgb.RippleColor;
            }
            else if (IsNewLocal(mode))
            {
                _color = _rgb.EffectColor;
            }
            else
            {
                _color = mode switch
                {
                    0 => _rgb.BreathColor,
                    3 => _rgb.ReactiveColor,
                    5 or 6 => _rgb.EffectColor,
                    _ => _rgb.StaticColor
                };
            }
            SyncColorPicker();
        }
        (double speedMin, double speedMax, int speed) = ReadSpeed(mode, firmware);
        SpeedSlider.Minimum = speedMin;
        SpeedSlider.Maximum = speedMax;
        SpeedSlider.Value = Math.Clamp(speed, speedMin, speedMax);
        SpeedText.Text = ((int)SpeedSlider.Value).ToString();
        AngleSlider.Value = Math.Clamp(_rgb.WaveAngle, 0, 360);
        AngleText.Text = ((int)AngleSlider.Value) + "°";
        RefreshExtras(mode);
        if (firmware)
        {
            SpeedSlider.Value = _rgb.FirmwareSpeed;
            if (HidStreamerEffects.HasFirmwareDirection(mode))
            {
                switch (HidStreamerEffects.FirmwareDirectionKind(mode))
                {
                    case EffectDirectionKind.Wave4:
                        ExtraCheck.Content = "反向播放";
                        ExtraCheck.IsChecked = _rgb.FirmwareReverse;
                        ExtraCheck.Visibility = Visibility.Visible;
                        break;
                    case EffectDirectionKind.Binary:
                        ExtraCheck.Content = "随机触发";
                        ExtraCheck.IsChecked = _rgb.FirmwareReverse;
                        ExtraCheck.Visibility = Visibility.Visible;
                        break;
                }
            }
        }
    }

    private void ConfigureExtra(Slider slider, TextBlock label, TextBlock value, string text, double min, double max, double current)
    {
        label.Text = text;
        slider.Minimum = min;
        slider.Maximum = max;
        slider.Value = Math.Clamp(current, min, max);
        value.Text = ((int)slider.Value).ToString();
    }

    private void RefreshExtras(int mode)
    {
        Extra1Row.Visibility = Visibility.Collapsed;
        Extra2Row.Visibility = Visibility.Collapsed;
        Extra3Row.Visibility = Visibility.Collapsed;
        ExtraCheck.Visibility = Visibility.Collapsed;
        ExtraCheck.IsChecked = false;
        switch (mode)
        {
            case 0:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraSmooth, 2, 100, _rgb.BreathSmooth);
                break;
            case 2:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 20, _rgb.SparkleDensity);
                break;
            case 3:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDuration, 5, 60, _rgb.ReactiveDuration);
                ExtraCheck.Visibility = Visibility.Visible;
                ExtraCheck.Content = WpfStrings.HidKeyboardWindow_xaml_Content;
                ExtraCheck.IsChecked = _rgb.ReactiveRandom;
                break;
            case 4:
                ExtraCheck.Visibility = Visibility.Visible;
                ExtraCheck.Content = WpfStrings.HidKeyboardWindow_xaml_Content_2;
                ExtraCheck.IsChecked = _rgb.WheelReverse;
                break;
            case 5:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraWidth, 1, 4, _rgb.LightningWidth);
                Extra2Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra2Slider, Extra2Label, Extra2Text, WpfStrings.HidExtraConcurrent, 1, 4, _rgb.LightningConcurrent);
                Extra3Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra3Slider, Extra3Label, Extra3Text, WpfStrings.HidExtraSmooth, 1, 40, _rgb.LightningSmooth);
                break;
            case 6:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraSmooth, 1, 40, _rgb.FlameSmooth);
                break;
            case 7:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 5, _rgb.RainDensity);
                break;
            case 8:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 5, _rgb.MatrixDensity);
                break;
            case 9:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraLayout, 0, 1, _rgb.StaticLayout);
                break;
        }
        RefreshMultiColors(mode);
    }

    private void RefreshMultiColors(int mode)
    {
        ColorCountRow.Visibility = Visibility.Collapsed;
        MultiColorPanel.Visibility = Visibility.Collapsed;
        if (mode == 7)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 5;
            ColorCountSlider.Value = Math.Clamp(_rgb.RainColorCount, 1, 5);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_2;
            BuildMultiColors(_rgb.RainColors, 5);
        }
        else if (mode == 8)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_3;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 3;
            ColorCountSlider.Value = Math.Clamp(_rgb.MatrixColorCount, 1, 3);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_4;
            BuildMultiColors(_rgb.MatrixColors, 3);
        }
        else if (mode == 9)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_5;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 10;
            ColorCountSlider.Value = Math.Clamp(_rgb.StaticZones, 1, 10);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_6;
            BuildMultiColors(_rgb.StaticColors, 10);
        }
        else if (mode is 36 or 39 or 42)
        {
            MultiColorPanel.Visibility = Visibility.Visible;
            MultiColorLabel.Text = WpfStrings.L("颜色", "Colors");
            System.Drawing.Color[] colors = mode switch
            {
                36 => _rgb.QuicksandColors,
                39 => _rgb.CurrentColors,
                _ => _rgb.TouchCurrentColors
            };
            BuildMultiColors(colors, 3, 3);
        }
    }

    private void BuildMultiColors(System.Drawing.Color[] colors, int max, int? countOverride = null)
    {
        MultiColorGrid.Children.Clear();
        int count = countOverride ?? Math.Clamp((int)ColorCountSlider.Value, 1, max);
        for (int i = 0; i < count; i++)
        {
            int index = i;
            System.Drawing.Color c = colors[Math.Clamp(index, 0, colors.Length - 1)];
            Button button = new()
            {
                Height = 26,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Tag = index,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            };
            button.Click += MultiColor_Click;
            MultiColorGrid.Children.Add(button);
        }
    }

    private void ColorCount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ColorCountText != null)
        {
            ColorCountText.Text = ((int)e.NewValue).ToString();
        }
        if (MultiColorGrid != null)
        {
            int mode = SelectedMode;
            if (mode == 7)
            {
                BuildMultiColors(_rgb.RainColors, 5);
            }
            else if (mode == 8)
            {
                BuildMultiColors(_rgb.MatrixColors, 3);
            }
            else if (mode == 9)
            {
                BuildMultiColors(_rgb.StaticColors, 10);
            }
        }
        ScheduleApply();
    }

    private void MultiColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index } button)
        {
            return;
        }
        int mode = SelectedMode;
        System.Drawing.Color[] palette = mode switch
        {
            7 => _rgb.RainColors,
            8 => _rgb.MatrixColors,
            36 => _rgb.QuicksandColors,
            39 => _rgb.CurrentColors,
            42 => _rgb.TouchCurrentColors,
            _ => _rgb.StaticColors
        };
        int paletteIndex = Math.Clamp(index, 0, palette.Length - 1);
        System.Drawing.Color current = palette[paletteIndex];
        ColorPickerWindow picker = new(current) { Owner = this };
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color picked)
        {
            return;
        }
        palette[paletteIndex] = picked;
        button.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(picked.A, picked.R, picked.G, picked.B));
        ScheduleApply();
    }

    private void Extra1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra1Text != null)
        {
            Extra1Text.Text = ((int)e.NewValue).ToString();
        }
        ScheduleApply();
    }

    private void Extra2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra2Text != null)
        {
            Extra2Text.Text = ((int)e.NewValue).ToString();
        }
        ScheduleApply();
    }

    private void Extra3_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra3Text != null)
        {
            Extra3Text.Text = ((int)e.NewValue).ToString();
        }
        ScheduleApply();
    }

    private void SyncColorPicker()
    {
        _colorPicker?.SetColor(_color.ToArgb(), null);
    }

    private void WelcomeSettings_Click(object sender, RoutedEventArgs e) =>
        FirmwareArchiveWindow.Open((FrameworkElement)sender);

    private void Speed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedText != null)
        {
            SpeedText.Text = ((int)e.NewValue).ToString();
        }
        ScheduleApply();
    }

    private void Angle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AngleText != null)
        {
            AngleText.Text = ((int)e.NewValue) + "°";
        }
        ScheduleApply();
    }

    private void InputSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (InputSourceCombo.SelectedItem is ComboBoxItem item && item.Tag is string text && int.TryParse(text, out int global))
        {
            _rgb.UseGlobalInput = global != 0;
            ScheduleApply();
        }
    }

    private void Direction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DirectionCombo.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Tag as string, out int angle))
        {
            return;
        }
        AngleSlider.Value = angle;
        _rgb.WaveAngle = angle;
        ScheduleApply();
    }

    private void ApplyEffectParams(int mode)
    {
        int max = HidStreamerEffects.IsFirmware(mode) ? 10 : Math.Max(1, (int)SpeedSlider.Maximum);
        int speed = Math.Clamp((int)Math.Round(SpeedSlider.Value), 1, max);
        if (HidStreamerEffects.IsFirmware(mode))
        {
            if (HidStreamerEffects.HasColor(mode)) _rgb.StaticColor = _color;
            if (HidStreamerEffects.HasSpeed(mode)) _rgb.FirmwareSpeed = speed;
            if (HidStreamerEffects.FirmwareDirectionKind(mode) is EffectDirectionKind.Wave4 or EffectDirectionKind.Binary)
                _rgb.FirmwareReverse = ExtraCheck.IsChecked == true;
            return;
        }
        if (MROToolkit.Contracts.EffectRegistry.DirectionOf(mode) is MROToolkit.Contracts.EffectDirectionKind.Angle or MROToolkit.Contracts.EffectDirectionKind.FourWay)
        {
            _rgb.WaveAngle = Math.Clamp((int)Math.Round(AngleSlider.Value), 0, 360);
        }
        if (IsNewLocal(mode))
        {
            switch (mode)
            {
                case 29: _rgb.RainbowSpeed = speed; break;
                case 30:
                    _rgb.TouchRippleSpeed = speed;
                    _rgb.RippleColor = _color;
                    _rgb.RippleRandom = false;
                    break;
                case 36: _rgb.QuicksandSpeed = speed; break;
                case 39: _rgb.CurrentSpeed = speed; break;
                case 42: _rgb.TouchCurrentSpeed = speed; break;
                case 52: _rgb.TouchRippleSpeed = speed; break;
                default:
                    _rgb.EffectSpeed = speed;
                    break;
            }
            if (HidStreamerEffects.HasColor(mode) && mode is not (36 or 39 or 42))
            {
                _rgb.EffectColor = _color;
                _rgb.EffectRandom = false;
            }
            return;
        }
        switch (mode)
        {
            case 0:
                _rgb.BreathColor = _color;
                _rgb.BreathSpeed = speed;
                break;
            case 1:
                _rgb.WaveAngle = Math.Clamp((int)Math.Round(AngleSlider.Value), 0, 360);
                _rgb.WaveSpeed = speed;
                break;
            case 2:
                _rgb.SparkleSpeed = speed;
                break;
            case 3:
                _rgb.ReactiveColor = _color;
                _rgb.ReactiveDuration = Math.Clamp(speed * 4, 4, 100);
                break;
            case 4:
                _rgb.WheelSpeed = speed;
                break;
            case 5:
                _rgb.LightningSpeed = speed;
                break;
            case 6:
                _rgb.FlameSpeed = speed;
                break;
            case 7:
                _rgb.RainSpeed = speed;
                break;
            case 8:
                _rgb.MatrixSpeed = speed;
                break;
            case 9:
                _rgb.StaticColor = _color;
                break;
            case 12:
                _rgb.MixSpeed = speed;
                break;
            case 13:
                _rgb.StaticColor = _color;
                _rgb.RippleOSpeed = speed;
                break;
            case 14:
                _rgb.ThinkSpeed = speed;
                break;
            case 15:
            case 16:
            case 17:
            case 18:
            case 20:
            case 21:
                _rgb.WaveSpeed = speed;
                break;
            case 19:
                _rgb.RippleOSpeed = speed;
                break;
            case 23:
                _rgb.WaveSpeed = speed;
                break;
        }
        if (mode is 18 or 19 or 20)
        {
            _rgb.StaticColor = _color;
        }
        if (mode is 5 or 6)
        {
            _rgb.EffectColor = _color;
            _rgb.EffectRandom = false;
        }
        ApplyExtras(mode);
    }

    private void ApplyExtras(int mode)
    {
        int extra1 = (int)Math.Round(Extra1Slider.Value);
        int extra2 = (int)Math.Round(Extra2Slider.Value);
        bool check = ExtraCheck.IsChecked == true;
        switch (mode)
        {
            case 0: _rgb.BreathSmooth = extra1; break;
            case 2: _rgb.SparkleDensity = extra1; break;
            case 3:
                _rgb.ReactiveDuration = Math.Clamp(extra1, 4, 100);
                _rgb.ReactiveRandom = check;
                break;
            case 4: _rgb.WheelReverse = check; break;
            case 5:
                _rgb.LightningWidth = Math.Clamp(extra1, 1, 4);
                _rgb.LightningConcurrent = Math.Clamp(extra2, 1, 4);
                _rgb.LightningSmooth = Math.Clamp((int)Math.Round(Extra3Slider.Value), 1, 40);
                break;
            case 6: _rgb.FlameSmooth = extra1; break;
            case 7:
                _rgb.RainDensity = extra1;
                _rgb.RainColorCount = Math.Clamp((int)ColorCountSlider.Value, 1, 5);
                break;
            case 8:
                _rgb.MatrixDensity = extra1;
                _rgb.MatrixStyle = SelectedAspect;
                _rgb.MatrixColorCount = Math.Clamp((int)ColorCountSlider.Value, 1, 3);
                break;
            case 9:
                _rgb.StaticZones = Math.Clamp((int)ColorCountSlider.Value, 1, 10);
                _rgb.StaticLayout = Math.Clamp(extra1, 0, 1);
                break;
        }
    }

    private LightingCatalog.HidStyleItem? SelectedStyleItem =>
        StyleCombo.SelectedItem is ComboBoxItem { Tag: LightingCatalog.HidStyleItem style } ? style : null;

    private int SelectedAspect => SelectedStyleItem?.Aspect ?? 0;

    private int SelectedMode =>
        SelectedStyleItem?.Mode
            ?? SelectedEffect?.Styles[0].Mode ?? _groups[0].Items[0].Styles[0].Mode;

    private void ScheduleApply()
    {
        if (_closed || _initializing || _syncDepth > 0
            || TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected)
        {
            return;
        }
        _applyTimer.Stop();
        _applyTimer.Start();
    }

    private async Task ApplyChangesAsync()
    {
        if (_closed) return;
        if (TopLapRgbHostService.IsKeyboardLightingTopLapRgbSelected)
        {
            Logger.WriteErrorIfChanged("hid-toplaprgb-editor-skip",
                "[hid-fx] 键盘灯效来源=TopLapRGB ⇒ 跳过编辑器 HID 下发");
            return;
        }
        if (_applying)
        {
            _applyPending = true;
            return;
        }
        do
        {
            _applyPending = false;
            _applying = true;
            _powerEditPending = false;
            PowerCheck.IsEnabled = false;
            try
            {
                await ApplyCurrentAsync();
            }
            catch (Exception ex)
            {
                StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
            }
            finally
            {
                _applying = false;
                PowerCheck.IsEnabled = true;
                PowerCheck.IsChecked = _powerOwner?.DisplayedLightPower(LightingTopics.Keyboard) ?? _rgb.KbPowerOn;
            }
        } while (_applyPending && !_closed);
    }

    private async Task ApplyCurrentAsync()
    {
        bool power = PowerCheck.IsChecked == true;
        bool powerWasOn = _powerOwner?.DisplayedLightPower(LightingTopics.Keyboard) ?? _rgb.KbPowerOn;
        if (!_rgb.IsConnected && !await _rgb.EnsureHidReadyAsync() && !_rgb.Connect())
        {
            StatusText.Text = (power ? WpfStrings.HidKeyboardWindow_xaml_Text_9 : WpfStrings.HidKeyboardWindow_xaml_Text_7)
                + _rgb.LastError;
            return;
        }
        _rgb.KbPowerOn = power;
        if (!power)
        {
            await Task.Run(_rgb.StopCurrentEffect);
            _rgb.SaveConfig();
            PublishAppliedPower(power, powerWasOn);
            StatusText.Text = WpfStrings.HidKeyboardWindow_xaml_Text_8;
            return;
        }
        int brightness = Math.Clamp((int)Math.Round(BrightnessSlider.Value), 0, 100);
        _rgb.Brightness = brightness;
        int localMode = HidStreamerEffects.ToLocalModeFromSelection(SelectedMode);
        ApplyEffectParams(localMode);
        if (FpsCombo.SelectedItem is ComboBoxItem fpsItem
            && fpsItem.Tag is string fpsText
            && int.TryParse(fpsText, out int fps))
        {
            _rgb.TargetFps = Math.Clamp(fps, 15, 60);
        }
        if (HidStreamerEffects.IsFirmware(localMode))
        {
            if (LightingCatalog.IsCustomFrame(localMode))
            {
                await ApplyCustomFrameAsync();
                PublishAppliedPower(power, powerWasOn);
                return;
            }
            if (!await Task.Run(() => _rgb.ApplyMode(localMode, persist: true)))
            {
                StatusText.Text = "键盘未接受固件灯效";
                return;
            }
        }
        else
        {
            await Task.Run(() => _rgb.ApplyMode(localMode));
        }
        if (LightingCatalog.IsUserEffectMode(localMode)) _rgb.SelectUserEffectMode(localMode);
        _rgb.KbHidMode = localMode;
        _rgb.SaveConfig();
        //  （当前设备）：HID 键盘亮度是连续的 0..100 ⇒ 精确值也写进通道存档，
        //   开机重放才能还原到这个百分比（rgb.cfg 只是设备侧副本）。
        try
        {
            var savedChannel = MROToolkit.Desktop.Services.WpfBackend
                .LoadLightChannelSettings("Keyboard/Ctrl", "hid:" + localMode) with
            {
                Effect = "hid:" + localMode,
                BrightnessPct = brightness,
                Light = MROToolkit.Desktop.Services.WpfBackend.MapPercentToLevel(brightness)
            };
            MROToolkit.Desktop.Services.WpfBackend.SaveLightChannelSettings("Keyboard/Ctrl", savedChannel);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-cfg] 单键 RGB 亮度存档失败：" + ex.GetType().Name);
        }
        PublishAppliedPower(power, powerWasOn);
        StatusText.Text = WpfStrings.HidKeyboardWindow_xaml_Text_10;
    }

    private void PublishAppliedPower(bool power, bool powerWasOn)
    {
        if (power != powerWasOn)
        {
            WpfBackend.SaveLightChannelPower(LightingTopics.Keyboard, power, "HID 键盘灯光编辑器");
            _powerOwner?.ShowAppliedLightPower(LightingTopics.Keyboard, power);
        }
    }

    private async Task ApplyCustomFrameAsync()
    {
        if (!_rgb.HasSavedCustomFrame)
        {
            StatusText.Text = "还没有保存过自定义画面，已打开编辑窗口。";
            OpenCustomFrameEditor();
            return;
        }
        var colors = _rgb.LoadSavedCustomFrame(out string loadError);
        if (colors == null)
        {
            StatusText.Text = "自定义画面存档读取失败：" + loadError;
            return;
        }
        bool ok = await Task.Run(() => _rgb.PlayFirmwareCustomFrame(colors, persist: false));
        StatusText.Text = ok ? "已下发自定义画面（未写入键盘闪存）" : "键盘未接受自定义画面";
    }

    private void OpenCustomFrameEditor()
    {
        var editor = new CustomFrameWindow(_rgb) { Owner = this };
        editor.ShowDialog();
        if (_rgb.HasSavedCustomFrame)
        {
            StatusText.Text = "自定义画面已保存，将自动下发到键盘。";
            ScheduleApply();
        }
    }

    private void CustomFrameEdit_Click(object sender, RoutedEventArgs e) => OpenCustomFrameEditor();

    private void CustomEffectEdit_Click(object sender, RoutedEventArgs e)
    {
        var editor = new CustomEffectWindow(_rgb) { Owner = this };
        editor.ShowDialog();
        RefreshParams();
        StatusText.Text = "自定义灯效编辑窗口已关闭。";
        ScheduleApply();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

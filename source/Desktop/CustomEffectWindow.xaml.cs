using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MROToolkit.Desktop.Services;
using DrawingColor = System.Drawing.Color;

namespace MROToolkit.Desktop;

/// <summary>自定义灯效（本地多层合成 500–519）编辑窗口：1–3 层元件叠加，改动实时下发，单个「保存」写入配置。</summary>
public partial class CustomEffectWindow : Window
{
    private readonly PerKeyRgbView _rgb;
    private readonly LightingCatalog.LayerComponent[] _components;
    private readonly List<UserEffectView> _effects;
    private readonly HashSet<string> _savedIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _pushLock = new();
    private readonly System.Threading.SemaphoreSlim _sendGate = new(1, 1);
    private UserEffectView? _current;
    private UserEffectView? _pending;
    private bool _building = true;
    private bool _pushRequested;
    private bool _pushRunning;
    private bool _busy;
    private bool _closed;
    private bool _previewRan;

    public CustomEffectWindow(PerKeyRgbView rgb, bool startNew = false)
    {
        _rgb = rgb;
        InitializeComponent();
        _components = LightingCatalog.LayerComponents();
        _effects = new List<UserEffectView>(rgb.ListUserEffects());
        foreach (UserEffectView saved in _effects) _savedIds.Add(saved.Id);

        _building = true;
        try
        {
            if (startNew || _effects.Count == 0)
            {
                UserEffectView draft = UserEffectView.CreateDefault(NextDefaultName());
                _effects.Add(draft);
                _current = draft;
                RefreshEffectCombo(draft.Id);
            }
            else
            {
                string? selectedId = rgb.SelectedUserEffectId;
                UserEffectView selected = _effects.FirstOrDefault(effect => effect.Id == selectedId) ?? _effects[0];
                _current = selected;
                RefreshEffectCombo(selected.Id);
            }
        }
        finally
        {
            _building = false;
        }
        LoadCurrentIntoUi();
        StatusText.Text = rgb.CustomEffectsError != null
            ? "自定义效果加载：" + rgb.CustomEffectsError
            : "修改实时生效，点「保存」写入配置";
    }

    private string NextDefaultName()
    {
        for (int n = 1; n < 100; n++)
        {
            string candidate = "自定义 " + n;
            if (!_effects.Exists(effect => string.Equals(effect.Name, candidate, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }
        return "自定义";
    }

    private void RefreshEffectCombo(string? selectId)
    {
        bool previous = _building;
        _building = true;
        try
        {
            EffectCombo.Items.Clear();
            int selectIndex = 0;
            for (int i = 0; i < _effects.Count; i++)
            {
                string name = string.IsNullOrWhiteSpace(_effects[i].Name) ? "未命名" : _effects[i].Name;
                EffectCombo.Items.Add(new ComboBoxItem { Content = name, Tag = i });
                if (_effects[i].Id == selectId) selectIndex = i;
            }
            if (EffectCombo.Items.Count > 0) EffectCombo.SelectedIndex = selectIndex;
        }
        finally
        {
            _building = previous;
        }
    }

    private void UpdateComboName()
    {
        if (_current == null || EffectCombo.SelectedItem is not ComboBoxItem item) return;
        item.Content = string.IsNullOrWhiteSpace(_current.Name) ? "未命名" : _current.Name;
    }

    private void LoadCurrentIntoUi()
    {
        if (_current == null) return;
        bool previous = _building;
        _building = true;
        try
        {
            NameBox.Text = _current.Name;
            SelectComboByTag(FpsCombo, _current.Fps.ToString(CultureInfo.InvariantCulture));
            RebuildLayers();
            DeleteButton.IsEnabled = _savedIds.Contains(_current.Id) || _effects.Count > 1;
        }
        finally
        {
            _building = previous;
        }
    }

    private void RebuildLayers()
    {
        bool previous = _building;
        _building = true;
        try
        {
            LayersPanel.Children.Clear();
            if (_current == null)
            {
                AddLayerButton.Visibility = Visibility.Collapsed;
                return;
            }
            for (int i = 0; i < _current.Layers.Count; i++)
            {
                LayersPanel.Children.Add(BuildLayerCard(i, _current.Layers[i]));
            }
            AddLayerButton.Visibility = _current.Layers.Count < UserEffectView.MaxLayers
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            _building = previous;
        }
    }

    private LightingCatalog.LayerComponent? ComponentFor(int mode)
    {
        foreach (LightingCatalog.LayerComponent component in _components)
        {
            if (component.Mode == mode) return component;
        }
        return null;
    }

    private FrameworkElement BuildLayerCard(int index, UserLayerView layer)
    {
        LightingCatalog.LayerComponent? component = ComponentFor(layer.SourceMode);
        bool hasColor = component?.HasColor == true;
        bool palette = component?.Palette == true;
        bool allowsRandom = component?.AllowsRandom == true;
        bool hasDirection = component?.HasDirection == true;
        bool hasAngle = component?.HasAngle == true;
        if (hasColor && layer.Colors.Count == 0) layer.Colors.Add("#0078FF");

        var root = new StackPanel();
        var card = new Border
        {
            Background = ResourceBrush("CardBrush"),
            BorderBrush = ResourceBrush("CardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
            Child = root
        };

        // 头部：层号 / 启用 / 上移 / 下移 / 删除
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = "层 " + (index + 1), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(title);

        var enabled = new CheckBox
        {
            Content = "启用",
            IsChecked = layer.Enabled,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        enabled.SetResourceReference(FrameworkElement.StyleProperty, "SmallSwitch");
        enabled.Checked += (_, _) => { if (!_building) { layer.Enabled = true; OnEdited(); } };
        enabled.Unchecked += (_, _) => { if (!_building) { layer.Enabled = false; OnEdited(); } };
        Grid.SetColumn(enabled, 1);
        header.Children.Add(enabled);

        int layerIndex = index;
        Button up = MakeMiniButton("↑", "上移", layerIndex > 0, (_, _) => MoveLayer(layerIndex, -1));
        Grid.SetColumn(up, 2);
        header.Children.Add(up);
        Button down = MakeMiniButton("↓", "下移", layerIndex < _current!.Layers.Count - 1, (_, _) => MoveLayer(layerIndex, 1));
        down.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(down, 3);
        header.Children.Add(down);
        Button remove = MakeMiniButton("删除", "移除该层", _current.Layers.Count > 1, (_, _) => RemoveLayer(layerIndex));
        remove.Margin = new Thickness(4, 0, 0, 0);
        Grid.SetColumn(remove, 4);
        header.Children.Add(remove);
        root.Children.Add(header);

        // 元件 + 速度
        var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        var componentLabel = new TextBlock { Text = "元件", VerticalAlignment = VerticalAlignment.Center };
        componentLabel.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        row.Children.Add(componentLabel);

        ComboBox componentCombo = new() { Height = 28, Margin = new Thickness(0, 0, 8, 0) };
        componentCombo.SetResourceReference(FrameworkElement.StyleProperty, "RoundCombo");
        int componentIndex = -1;
        for (int c = 0; c < _components.Length; c++)
        {
            componentCombo.Items.Add(new ComboBoxItem { Content = _components[c].Name, Tag = _components[c].Mode });
            if (_components[c].Mode == layer.SourceMode) componentIndex = c;
        }
        if (componentIndex >= 0) componentCombo.SelectedIndex = componentIndex;
        componentCombo.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            if (componentCombo.SelectedItem is ComboBoxItem { Tag: int mode } && mode != layer.SourceMode)
            {
                layer.SourceMode = mode;
                LightingCatalog.LayerComponent? picked = ComponentFor(mode);
                if (picked?.HasColor == true && layer.Colors.Count == 0) layer.Colors.Add("#0078FF");
                if (picked?.Palette != true && layer.Colors.Count > 1)
                {
                    string first = layer.Colors[0];
                    layer.Colors.Clear();
                    layer.Colors.Add(first);
                }
                layer.ColorMode = "Single";
                layer.Direction = 0;
                layer.Angle = 30;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    RebuildLayers();
                    OnEdited();
                }));
            }
        };
        Grid.SetColumn(componentCombo, 1);
        row.Children.Add(componentCombo);

        var speedLabel = new TextBlock { Text = "速度", VerticalAlignment = VerticalAlignment.Center };
        speedLabel.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        Grid.SetColumn(speedLabel, 2);
        row.Children.Add(speedLabel);
        var speedSlider = new Slider
        {
            Minimum = 1,
            Maximum = 10,
            Value = Math.Clamp(layer.Speed, 1, 10),
            VerticalAlignment = VerticalAlignment.Center
        };
        speedSlider.SetResourceReference(FrameworkElement.StyleProperty, "RoundSlider");
        var speedText = new TextBlock
        {
            Text = Math.Clamp(layer.Speed, 1, 10).ToString(CultureInfo.InvariantCulture),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        speedText.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        speedSlider.ValueChanged += (_, e) =>
        {
            if (_building) return;
            int value = (int)Math.Round(e.NewValue);
            speedText.Text = value.ToString(CultureInfo.InvariantCulture);
            layer.Speed = Math.Clamp(value, 1, 10);
            OnEdited();
        };
        Grid.SetColumn(speedSlider, 3);
        row.Children.Add(speedSlider);
        Grid.SetColumn(speedText, 4);
        row.Children.Add(speedText);
        root.Children.Add(row);

        // 颜色
        if (hasColor)
        {
            var colorRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            colorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            colorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var colorLabel = new TextBlock { Text = "颜色", VerticalAlignment = VerticalAlignment.Center };
            colorLabel.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
            colorRow.Children.Add(colorLabel);
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            int colorCount = palette ? Math.Min(layer.Colors.Count, 7) : 1;
            for (int c = 0; c < colorCount; c++)
            {
                int colorIndex = c;
                Button swatch = MakeSwatch(layer.Colors[colorIndex]);
                swatch.Click += (_, _) => PickColor(layer, colorIndex, swatch);
                if (palette && layer.Colors.Count > 1)
                {
                    swatch.MouseRightButtonDown += (_, e) =>
                    {
                        layer.Colors.RemoveAt(colorIndex);
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            RebuildLayers();
                            OnEdited();
                        }));
                        e.Handled = true;
                    };
                }
                swatches.Children.Add(swatch);
            }
            if (palette && layer.Colors.Count < 7)
            {
                Button add = MakeMiniButton("+", "添加颜色", true, (_, _) =>
                {
                    string seed = layer.Colors.Count > 0 ? layer.Colors[0] : "#0078FF";
                    layer.Colors.Add(seed);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        RebuildLayers();
                        OnEdited();
                    }));
                });
                add.MinWidth = 24;
                add.Width = 24;
                add.Height = 22;
                add.Padding = new Thickness(0);
                add.Margin = new Thickness(0, 0, 8, 0);
                swatches.Children.Add(add);
            }
            if (allowsRandom)
            {
                ComboBox randomCombo = MakeCombo(("单色", "Single"), ("随机", "Random"));
                randomCombo.Width = 84;
                randomCombo.Height = 24;
                randomCombo.Margin = new Thickness(4, 0, 0, 0);
                SelectComboByTag(randomCombo, layer.ColorMode);
                randomCombo.SelectionChanged += (_, _) =>
                {
                    if (_building) return;
                    if (randomCombo.SelectedItem is ComboBoxItem { Tag: string tag } && tag != layer.ColorMode)
                    {
                        layer.ColorMode = tag;
                        OnEdited();
                    }
                };
                swatches.Children.Add(randomCombo);
            }
            Grid.SetColumn(swatches, 1);
            colorRow.Children.Add(swatches);
            root.Children.Add(colorRow);
        }

        // 更多：不透明度 / 混合 / 方向 / 角度
        var more = new StackPanel();
        more.Children.Add(SliderRow("不透明度", 0, 100, Math.Clamp(layer.Opacity, 0, 100), "%", value =>
        {
            layer.Opacity = Math.Clamp(value, 0, 100);
            OnEdited();
        }));
        ComboBox mixCombo = MakeCombo(("正常", "Normal"), ("叠加", "Add"), ("滤色", "Screen"), ("正片叠底", "Multiply"));
        SelectComboByTag(mixCombo, layer.MixMode);
        mixCombo.SelectionChanged += (_, _) =>
        {
            if (_building) return;
            if (mixCombo.SelectedItem is ComboBoxItem { Tag: string tag } && tag != layer.MixMode)
            {
                layer.MixMode = tag;
                OnEdited();
            }
        };
        more.Children.Add(ComboRow("混合", mixCombo));
        if (hasDirection)
        {
            ComboBox directionCombo = MakeCombo(("正向", "0"), ("反向", "1"));
            SelectComboByTag(directionCombo, layer.Direction != 0 ? "1" : "0");
            directionCombo.SelectionChanged += (_, _) =>
            {
                if (_building) return;
                int value = directionCombo.SelectedItem is ComboBoxItem { Tag: string tag } && tag == "1" ? 1 : 0;
                if (value != layer.Direction)
                {
                    layer.Direction = value;
                    OnEdited();
                }
            };
            more.Children.Add(ComboRow("方向", directionCombo));
        }
        if (hasAngle)
        {
            more.Children.Add(SliderRow("角度", 0, 360, Math.Clamp(layer.Angle, 0, 360), "°", value =>
            {
                layer.Angle = Math.Clamp(value, 0, 360);
                OnEdited();
            }));
        }
        var expander = new Expander
        {
            Header = "更多",
            IsExpanded = false,
            Margin = new Thickness(0, 6, 0, 0),
            Content = more
        };
        expander.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        root.Children.Add(expander);

        return card;
    }

    private FrameworkElement SliderRow(string label, double min, double max, double value, string suffix, Action<int> onChanged)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.SetResourceReference(FrameworkElement.StyleProperty, "RoundSlider");
        var valueText = new TextBlock
        {
            Text = ((int)Math.Round(value)).ToString(CultureInfo.InvariantCulture) + suffix,
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        valueText.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        slider.ValueChanged += (_, e) =>
        {
            if (_building) return;
            int current = (int)Math.Round(e.NewValue);
            valueText.Text = current.ToString(CultureInfo.InvariantCulture) + suffix;
            onChanged(current);
        };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(valueText, 2);
        grid.Children.Add(caption);
        grid.Children.Add(slider);
        grid.Children.Add(valueText);
        return grid;
    }

    private FrameworkElement ComboRow(string label, ComboBox combo)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        caption.SetResourceReference(FrameworkElement.StyleProperty, "MutedText");
        combo.Width = 150;
        combo.Height = 28;
        combo.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(combo, 1);
        grid.Children.Add(caption);
        grid.Children.Add(combo);
        return grid;
    }

    private static ComboBox MakeCombo(params (string Label, string Tag)[] items)
    {
        ComboBox combo = new();
        combo.SetResourceReference(FrameworkElement.StyleProperty, "RoundCombo");
        foreach ((string label, string tag) in items)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        }
        return combo;
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
    }

    private Button MakeMiniButton(string content, string tooltip, bool enabled, RoutedEventHandler click)
    {
        Button button = new() { Content = content, ToolTip = tooltip, IsEnabled = enabled, MinWidth = 28, Padding = new Thickness(8, 2, 8, 2) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "MiniButton");
        button.Click += click;
        return button;
    }

    private Button MakeSwatch(string hex)
    {
        Button button = new()
        {
            Width = 22,
            Height = 22,
            Margin = new Thickness(0, 0, 6, 0),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = hex
        };
        if (TryParseHex(hex, out DrawingColor color))
        {
            button.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        }
        button.BorderThickness = new Thickness(1);
        button.SetResourceReference(Control.BorderBrushProperty, "CardBorderBrush");
        return button;
    }

    private void PickColor(UserLayerView layer, int colorIndex, Button swatch)
    {
        string current = colorIndex < layer.Colors.Count ? layer.Colors[colorIndex] : "#0078FF";
        if (!TryParseHex(current, out DrawingColor initial)) initial = DrawingColor.FromArgb(255, 0, 120, 255);
        ColorPickerWindow picker = new(initial) { Owner = this };
        if (picker.ShowDialog() == true && picker.Result is DrawingColor picked)
        {
            string hex = $"#{picked.R:X2}{picked.G:X2}{picked.B:X2}";
            if (colorIndex < layer.Colors.Count) layer.Colors[colorIndex] = hex;
            swatch.Background = new SolidColorBrush(Color.FromRgb(picked.R, picked.G, picked.B));
            swatch.ToolTip = hex;
            OnEdited();
        }
    }

    private static bool TryParseHex(string? text, out DrawingColor color)
    {
        color = DrawingColor.Black;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim();
        if (value.StartsWith('#')) value = value.Substring(1);
        if (value.Length != 6) return false;
        if (!int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return false;
        color = DrawingColor.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        return true;
    }

    private static Brush ResourceBrush(string key) =>
        Application.Current.TryFindResource(key) as Brush ?? Brushes.Transparent;

    private void MoveLayer(int index, int delta)
    {
        if (_current == null) return;
        int target = index + delta;
        if (target < 0 || target >= _current.Layers.Count) return;
        (_current.Layers[index], _current.Layers[target]) = (_current.Layers[target], _current.Layers[index]);
        RebuildLayers();
        OnEdited();
    }

    private void RemoveLayer(int index)
    {
        if (_current == null || _current.Layers.Count <= 1) return;
        _current.Layers.RemoveAt(index);
        RebuildLayers();
        OnEdited();
    }

    private void AddLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || _current.Layers.Count >= UserEffectView.MaxLayers) return;
        _current.Layers.Add(new UserLayerView
        {
            SourceMode = 18,
            Style = "",
            ColorMode = "Single",
            Colors = new List<string> { "#0078FF" },
            Speed = 5
        });
        RebuildLayers();
        OnEdited();
    }

    private void EffectCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_building || _current == null) return;
        if (EffectCombo.SelectedItem is not ComboBoxItem { Tag: int index } || index < 0 || index >= _effects.Count) return;
        if (ReferenceEquals(_effects[index], _current)) return;
        _current = _effects[index];
        LoadCurrentIntoUi();
        StatusText.Text = "修改实时生效 · 未保存";
        RequestPreview();
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        UserEffectView draft = UserEffectView.CreateDefault(NextDefaultName());
        _effects.Add(draft);
        _current = draft;
        RefreshEffectCombo(draft.Id);
        LoadCurrentIntoUi();
        StatusText.Text = "新建效果：修改实时生效，点「保存」写入配置";
        RequestPreview();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        if (_savedIds.Contains(_current.Id))
        {
            if (!_rgb.DeleteUserEffect(_current.Id, out string error))
            {
                StatusText.Text = "删除失败：" + error;
                return;
            }
            _savedIds.Remove(_current.Id);
        }
        _effects.Remove(_current);
        if (_effects.Count == 0)
        {
            UserEffectView draft = UserEffectView.CreateDefault(NextDefaultName());
            _effects.Add(draft);
            _current = draft;
        }
        else
        {
            _current = _effects[0];
        }
        RefreshEffectCombo(_current.Id);
        LoadCurrentIntoUi();
        _rgb.ReloadUserEffects();
        StatusText.Text = "已删除";
        RequestPreview();
    }

    private void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (_building || _current == null) return;
        string name = NameBox.Text ?? "";
        if (name == _current.Name) return;
        _current.Name = name;
        UpdateComboName();
        OnEdited();
    }

    private void Fps_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_building || _current == null) return;
        if (FpsCombo.SelectedItem is ComboBoxItem { Tag: string text }
            && int.TryParse(text, out int fps)
            && fps != _current.Fps)
        {
            _current.Fps = fps;
            OnEdited();
        }
    }

    private void OnEdited()
    {
        if (_building || _current == null) return;
        StatusText.Text = "修改实时生效 · 未保存";
        RequestPreview();
    }

    private void RequestPreview()
    {
        if (_current == null) return;
        UserEffectView snapshot = _current.Clone();
        lock (_pushLock)
        {
            _pending = snapshot;
            _pushRequested = true;
            if (_pushRunning) return;
            _pushRunning = true;
        }
        _ = Task.Run(PreviewLoopAsync);
    }

    private async Task PreviewLoopAsync()
    {
        while (true)
        {
            UserEffectView effect;
            lock (_pushLock)
            {
                if (_closed || !_pushRequested || _pending == null)
                {
                    _pushRunning = false;
                    return;
                }
                effect = _pending;
                _pending = null;
                _pushRequested = false;
            }
            try
            {
                await _sendGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_closed) return;
                    if (!await EnsureReadyCoreAsync().ConfigureAwait(false))
                    {
                        PostStatus("键盘未连接：" + _rgb.LastError);
                        continue;
                    }
                    int mode = _rgb.PreviewUserEffect(effect, out string error);
                    if (mode < 0)
                    {
                        PostStatus("无法预览：" + error);
                        continue;
                    }
                    _previewRan = true;
                    bool ok = await Task.Run(() =>
                    {
                        _rgb.ReInitCustomMode();
                        return _rgb.RestartMode(mode);
                    }).ConfigureAwait(false);
                    PostStatus(ok ? $"已实时下发到键盘（{effect.Layers.Count} 层 · 未保存）" : "键盘未接受自定义灯效");
                }
                finally
                {
                    _sendGate.Release();
                }
            }
            catch (Exception ex)
            {
                PostStatus("下发失败：" + ex.Message);
            }
            await Task.Delay(150).ConfigureAwait(false);
        }
    }

    private void PostStatus(string text)
    {
        if (_closed) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed || _busy) return;
                StatusText.Text = text;
            }));
        }
        catch
        {
            // 窗口已关闭
        }
    }

    private async Task<bool> EnsureReadyCoreAsync()
    {
        if (_rgb.IsConnected) return true;
        if (await _rgb.EnsureHidReadyAsync().ConfigureAwait(false)) return true;
        return _rgb.Connect();
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_busy || _current == null) return;
        _busy = true;
        SaveButton.IsEnabled = false;
        try
        {
            if (string.IsNullOrWhiteSpace(_current.Name))
            {
                _current.Name = NextDefaultName();
                bool previous = _building;
                _building = true;
                try
                {
                    NameBox.Text = _current.Name;
                }
                finally
                {
                    _building = previous;
                }
                UpdateComboName();
            }
            lock (_pushLock)
            {
                _pushRequested = false;
                _pending = null;
            }
            await _sendGate.WaitAsync();
            try
            {
                if (!_rgb.SaveAndSelectUserEffect(_current, out int mode, out string error))
                {
                    StatusText.Text = "保存失败：" + error;
                    return;
                }
                _savedIds.Add(_current.Id);
                DeleteButton.IsEnabled = true;
                bool ready = await EnsureReadyCoreAsync();
                bool ok = false;
                if (ready)
                {
                    ok = await Task.Run(() =>
                    {
                        _rgb.ReInitCustomMode();
                        return _rgb.RestartMode(mode);
                    });
                }
                StatusText.Text = ok ? "已保存并实时生效" : "已保存（键盘未连接或未接受）";
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
        }
        finally
        {
            _busy = false;
            SaveButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
        _ = RestoreAfterCloseAsync();
    }

    /// <summary>关闭时丢弃未保存的预览：重新读盘并按当前保存的选中项恢复画面。</summary>
    private async Task RestoreAfterCloseAsync()
    {
        try
        {
            await _sendGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _rgb.ReloadUserEffects();
                if (!_previewRan) return;
                int restore = _rgb.KbHidMode;
                if (restore < 0 || LightingCatalog.IsCustomFrame(restore)) return;
                await Task.Run(() =>
                {
                    if (restore < 1000) _rgb.ReInitCustomMode();
                    _rgb.RestartMode(restore);
                }).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch
        {
        }
    }
}

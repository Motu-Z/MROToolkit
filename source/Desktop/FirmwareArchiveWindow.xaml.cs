using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MROToolkit.Contracts;
using MROToolkit.Desktop.Services;
using MROToolkit.Hardware;
using DrawingColor = System.Drawing.Color;

namespace MROToolkit.Desktop;

public partial class FirmwareArchiveWindow : Window
{
    private readonly DrawingColor[] _colors = (DrawingColor[])FirmwareArchive.DefaultColors.Clone();
    private PerKeyRgbView? _rgb;
    private bool _busy;
    private bool _loading;
    private int _direction;
    private EffectDirectionKind _directionKind;

    public FirmwareArchiveWindow()
    {
        InitializeComponent();
        foreach ((int mode, string name) in LightingCatalog.VisibleFirmwareEffects())
            EffectChoice.Items.Add(new ComboBoxItem { Content = name, Tag = mode });
        SpeedChoice.ItemsSource = Enumerable.Range(1, 10).Select(level => level.ToString()).ToArray();
        SpeedChoice.SelectedIndex = 4;
        EffectChoice.SelectionChanged += (_, _) =>
        {
            if (!_loading) _direction = HidStreamerEffects.DefaultDirection(SelectedMode);
            UpdateControls();
        };
        DirectionChoice.SelectionChanged += (_, _) =>
        {
            if (!_loading && DirectionChoice.SelectedItem is ComboBoxItem { Tag: int value }) _direction = value;
        };
        Loaded += async (_, _) => await InitAsync();
        Closing += (_, e) => e.Cancel = _busy;
        UpdateControls();
    }

    internal static void Open(FrameworkElement source)
    {
        var window = new FirmwareArchiveWindow();
        if (GetWindow(source) is { IsVisible: true } owner)
            window.Owner = owner;
        window.ShowDialog();
    }

    private int SelectedMode => EffectChoice.SelectedItem is ComboBoxItem { Tag: int mode } ? mode : 0;

    private void SyncDirectionChoice(int mode)
    {
        EffectDirectionKind kind = HidStreamerEffects.FirmwareDirectionKind(mode);
        if (kind != _directionKind || DirectionChoice.Items.Count == 0)
        {
            _directionKind = kind;
            _loading = true;
            DirectionChoice.Items.Clear();
            if (kind == EffectDirectionKind.Wave4)
            {
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "向右", Tag = 1 });
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "向左", Tag = 2 });
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "向上", Tag = 3 });
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "向下", Tag = 4 });
            }
            else if (kind == EffectDirectionKind.Binary)
            {
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "随机", Tag = 0 });
                DirectionChoice.Items.Add(new ComboBoxItem { Content = "按键", Tag = 1 });
            }
            _loading = false;
        }
        _direction = HidStreamerEffects.NormalizeDirection(mode, _direction);
        _loading = true;
        int index = DirectionChoice.Items.Count > 0 ? 0 : -1;
        for (int i = 0; i < DirectionChoice.Items.Count; i++)
            if (DirectionChoice.Items[i] is ComboBoxItem { Tag: int value } && value == _direction) { index = i; break; }
        DirectionChoice.SelectedIndex = index;
        _loading = false;
    }

    private void UpdateControls()
    {
        bool ready = !_busy && _rgb is { IsConnected: true };
        int mode = SelectedMode;
        bool hasEffect = mode > 0;
        SpeedChoice.IsEnabled = ready && hasEffect;
        LightSlider.IsEnabled = ready && hasEffect;
        SyncDirectionChoice(mode);
        DirectionChoice.IsEnabled = ready && hasEffect && HidStreamerEffects.HasFirmwareDirection(mode);
        SaveButton.IsEnabled = ready && hasEffect;
        PreviewButton.IsEnabled = ready && hasEffect;
        ReadButton.IsEnabled = !_busy && _rgb != null;
        ClearButton.IsEnabled = !_busy && _rgb != null;

        ColorRow.Children.Clear();
        if (!hasEffect) return;
        int count = HidStreamerEffects.IsPalette(mode) ? 7 : HidStreamerEffects.HasColor(mode) ? 1 : 0;
        if (count == 0)
        {
            ColorRow.Children.Add(new TextBlock { Text = "内置配色", VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        for (int i = 0; i < count; i++)
        {
            int index = i;
            DrawingColor color = _colors[index];
            Button swatch = new()
            {
                Width = 26, Height = 24, Margin = new Thickness(0, 0, 5, 0),
                Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                ToolTip = $"编辑颜色 {i + 1} · #{color.R:X2}{color.G:X2}{color.B:X2}"
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"编辑颜色 {i + 1}");
            swatch.Click += (_, _) =>
            {
                ColorPickerWindow picker = new(_colors[index]) { Owner = this };
                if (picker.ShowDialog() == true && picker.Result is DrawingColor picked)
                {
                    _colors[index] = picked;
                    UpdateControls();
                }
            };
            ColorRow.Children.Add(swatch);
        }
    }

    private FirmwareArchive CurrentArchive() => new()
    {
        Mode = SelectedMode,
        Speed = Math.Clamp(SpeedChoice.SelectedIndex + 1, 1, 10),
        Brightness = (int)Math.Round(LightSlider.Value),
        Direction = HidStreamerEffects.NormalizeDirection(SelectedMode, _direction),
        Colors = (DrawingColor[])_colors.Clone()
    };

    private void Display(FirmwareArchive archive)
    {
        _loading = true;
        for (int i = 0; i < EffectChoice.Items.Count; i++)
        {
            if (EffectChoice.Items[i] is ComboBoxItem { Tag: int mode } && mode == archive.Mode)
            {
                EffectChoice.SelectedIndex = i;
                break;
            }
        }
        _direction = archive.Direction;
        _loading = false;
        SpeedChoice.SelectedIndex = Math.Clamp(archive.Speed, 1, 10) - 1;
        LightSlider.Value = Math.Clamp(archive.Brightness, 1, 100);
        Array.Copy(archive.Colors, _colors, Math.Min(archive.Colors.Length, _colors.Length));
    }

    private async Task InitAsync()
    {
        _rgb = PerKeyRgbView.Attach();
        if (_rgb == null)
        {
            ArchiveStatus.Text = "未检测到逐键 RGB 键盘。";
            UpdateControls();
            return;
        }
        if (_rgb.Archive is { } archive) Display(archive);
        else if (EffectChoice.Items.Count > 0) EffectChoice.SelectedIndex = 0;
        UpdateControls();
        await ReadAsync();
    }

    private void Light_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LightText != null)
            LightText.Text = ((int)Math.Round(e.NewValue)).ToString();
    }

    private async void Read_Click(object sender, RoutedEventArgs e) => await ReadAsync();

    private async Task ReadAsync()
    {
        if (_busy || _rgb == null) return;
        _busy = true;
        UpdateControls();
        try
        {
            var stored = await Task.Run(() => _rgb.ReadStoredFirmware());
            ArchiveStatus.Text = stored is { } value
                ? $"键盘里现在存的是：{LightingCatalog.FirmwareName(value.Effect)} · 速度 {value.Speed} · 亮度 {value.Brightness}"
                : "键盘没有返回已保存的固件灯效。";
        }
        catch (Exception ex) { ArchiveStatus.Text = $"读取失败。{ex.Message}"; }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _rgb == null || SelectedMode <= 0) return;
        FirmwareArchive archive = CurrentArchive();
        _busy = true;
        UpdateControls();
        try
        {
            bool ok = await Task.Run(() => _rgb.PreviewArchive(archive));
            ArchiveStatus.Text = ok ? "已试播 3 秒。" : "预览失败，键盘没有接受这组参数。";
        }
        catch (Exception ex) { ArchiveStatus.Text = $"预览失败。{ex.Message}"; }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _rgb == null || SelectedMode <= 0) return;
        FirmwareArchive archive = CurrentArchive();
        _busy = true;
        UpdateControls();
        try
        {
            bool ok = await Task.Run(() => _rgb.SaveArchive(archive));
            ArchiveStatus.Text = ok ? "已存档到键盘，开机后生效。" : "存档失败，键盘没有接受这组参数。";
        }
        catch (Exception ex) { ArchiveStatus.Text = $"存档失败。{ex.Message}"; }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _rgb == null) return;
        _rgb.ClearArchive();
        ArchiveStatus.Text = "已清除本机存档记录。";
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MROToolkit.Properties;
using PawnIO;

using MROToolkit.Desktop.Resources;namespace MROToolkit.Desktop;
using MROToolkit.Desktop.Services;

public partial class CpuTuningWindow : Window
{
    internal static bool ConfirmTuningEntry(Window? owner, string? conflict, bool reread = false)
    {
        var skip = new CheckBox { Content = WpfStrings.L("不再提示", "Don't show again"), Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = WpfStrings.L("关闭", "Close"), IsCancel = true, MinWidth = 76 };
        var proceed = new Button
        {
            Content = reread ? WpfStrings.L("重新读取", "Read again") : WpfStrings.L("继续", "Continue"), IsDefault = true, MinWidth = 76,
            IsEnabled = reread || conflict == null, Margin = new Thickness(0, 0, 8, 0)
        };
        if (reread)
        {
            skip.Visibility = Visibility.Collapsed;
            close.Content = WpfStrings.L("取消", "Cancel");
        }
        var dialog = new Window
        {
            Title = reread ? WpfStrings.L("CPU 调节冲突", "CPU tuning conflict") : WpfStrings.L("CPU 调节", "CPU tuning"), Width = 380, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner
        };
        if (owner != null) dialog.Owner = owner;
        dialog.SetResourceReference(BackgroundProperty, "WindowBgBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextBrush");
        close.SetResourceReference(StyleProperty, "FlatButton");
        proceed.SetResourceReference(StyleProperty, "FlatButton");
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        row.Children.Add(proceed);
        row.Children.Add(close);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock
                {
                    Text = conflict ?? WpfStrings.L("请关闭 ThrottleStop、Intel XTU 等其他降压调节软件后再继续。", "Close ThrottleStop, Intel XTU, and other voltage tuning software before continuing."),
                    TextWrapping = TextWrapping.Wrap
                },
                skip,
                row
            }
        };
        proceed.Click += (_, _) => dialog.DialogResult = true;
        bool confirmed = dialog.ShowDialog() == true;
        if (skip.IsChecked == true) CpuTuningService.RememberSkipConflictNotice();
        return confirmed;
    }

    private readonly List<(CpuTuningOption Option, Slider Slider, TextBlock Value)> _rows = new();
    private TextBox? _fmaxBox;
    private Slider? _allCoreCoSlider;
    private bool _syncingPerCore;
    private TextBox[] _perCoreInputs = Array.Empty<TextBox>();

    public CpuTuningWindow() : this(intelPreview: false)
    {
    }

    internal CpuTuningWindow(bool intelPreview)
    {
        InitializeComponent();
        if (!intelPreview && CpuTuningService.ConflictDetail != null)
            ContentRendered += async (_, _) => await HandleConflictAsync();
        if (intelPreview || CpuTuningService.IsIntel)
        {
            InitializeIntelVoltage(intelPreview);
            return;
        }
        AutoApplyCheck.IsChecked = CpuTuningService.PerCoreAutoApplyEnabled;
        if (!PawnIO.CpuInfo.IsAMD)
        {
            AutoApplyCheck.Visibility = Visibility.Collapsed;
            SaveSnapshotButton.Visibility = Visibility.Collapsed;
            LoadSnapshotButton.Visibility = Visibility.Collapsed;
            ResetButton.Visibility = Visibility.Collapsed;
        }
        LoadProbe();
    }

    private static string Localized(string key)
    {
        try
        {
            return Strings.ResourceManager.GetString(key) ?? key;
        }
        catch
        {
            return key;
        }
    }

    private static string ShortStatus(string key)
    {
        return key switch
        {
            "CpuTuneSmuReady" => "可调",
            "CpuTuneSmuPartial" => "部分选项受硬件限制",
            "CpuTuneUnsupported" => "本机暂不支持",
            "CpuTuneDriverMissing" => "缺少 PawnIO 驱动",
            "CpuTuneThrottleStopInUse" => "请确认 ThrottleStop 已完全退出",
            _ => "检测完成"
        };
    }

    private bool _showingConflict;

    private async Task<bool> HandleConflictAsync()
    {
        if (CpuTuningService.ConflictDetail is not { } reason) return false;
        if (_showingConflict || !IsVisible) return true;
        _showingConflict = true;
        try
        {
            StatusText.Text = reason;
            if (!ConfirmTuningEntry(this, reason, reread: true)) return true;
            var probe = await Task.Run(CpuTuningService.RefreshAfterConflict);
            if (CpuTuningService.IsIntel)
                RenderIntelVoltage(probe, CpuTuningService.HasChanges, useCurrent: true);
            else
                LoadProbe(probe);
            StatusText.Text = CpuTuningService.ConflictDetail ?? WpfStrings.L("已重新读取，请核对当前参数。", "Values refreshed. Review current settings.");
            return true;
        }
        finally { _showingConflict = false; }
    }

    private void LoadProbe(CpuTuningProbe? refreshed = null)
    {
        try
        {
            CpuTuningProbe probe = refreshed ?? CpuTuningService.Probe();
            // 只显示一句摘要；完整探针细节放进 ToolTip，不再铺满窗口。
            CpuText.Text = probe.Cpu + " · " + ShortStatus(probe.StatusKey);
            CpuText.ToolTip = string.IsNullOrWhiteSpace(probe.Detail) ? null : probe.Detail;
            StatusText.Text = "";
            OptionsPanel.Children.Clear();
            _rows.Clear();
            _perCoreInputs = Array.Empty<TextBox>();
            _fmaxBox = null;
            if (probe.Options.Count == 0)
            {
                OptionsPanel.Children.Add(new TextBlock
                {
                    Text = WpfStrings.CpuTuningWindow_xaml_Text,
                    Style = (Style)FindResource("MutedText")
                });
                return;
            }
            foreach (CpuTuningOption option in probe.Options)
            {
                // 判据：CPU 调节不再提供「固定全核频率」（amd-clock）。
                if (string.Equals(option.Id, "amd-clock", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                AddOptionRow(option);
            }
            if (probe.FMax is { Capability: FMaxCapability.ReadOnly or FMaxCapability.ReadWrite or FMaxCapability.WriteNoReadback } fmax)
            {
                AddFMaxRow(fmax);
            }
            AddPerCoreSection(probe, refreshed != null);
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_2 + ex.Message;
        }
    }

    private void AddOptionRow(CpuTuningOption option)
    {
        Grid row = new() { Margin = new Thickness(0, 0, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock label = new()
        {
            Text = Localized(option.LabelKey),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        row.Children.Add(label);

        double minimum = (double)option.Minimum;
        double maximum = (double)option.Maximum;
        double value = (double)(option.Current ?? option.Minimum);
        Slider slider = new()
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            IsEnabled = option.CanWrite,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("RoundSlider")
        };
        Grid.SetColumn(slider, 1);
        row.Children.Add(slider);
        if (string.Equals(option.Id, "amd-co", StringComparison.OrdinalIgnoreCase))
        {
            _allCoreCoSlider = slider;
        }

        TextBlock valueText = new()
        {
            Text = slider.Value.ToString("0") + option.Unit,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(valueText, 2);
        row.Children.Add(valueText);
        slider.ValueChanged += (_, e) => valueText.Text = ((int)e.NewValue) + option.Unit;

        Button apply = new()
        {
            Content = WpfStrings.CpuTuningWindow_xaml_Content,
            IsEnabled = option.CanWrite,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("FlatButton")
        };
        Grid.SetColumn(apply, 3);
        apply.Click += async (_, _) => await ApplyOptionAsync(option, slider);
        row.Children.Add(apply);

        OptionsPanel.Children.Add(row);
        if (!string.IsNullOrWhiteSpace(option.Note))
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = option.Note,
                Style = (Style)FindResource("MutedText"),
                Margin = new Thickness(170, 2, 0, 6)
            });
        }
        _rows.Add((option, slider, valueText));
    }

    private void AddPerCoreSection(CpuTuningProbe probe, bool useCurrent)
    {
        // 即使当前设备 SKU 锁了 CO 写入，也把每核输入框铺出来（置灰但可见）；
        // 不再用 PerCoreWrite 作为“是否显示”的唯一条件。
        CpuTuningOption? option = probe.Options.FirstOrDefault(o => o.Id == "amd-co")
            ?? probe.Options.FirstOrDefault(o => o.PerCoreWrite);
        if (option == null)
        {
            return;
        }
        int coreCount = Math.Max(CpuTuningService.PerCoreCapacity,
            option.CoreReadback?.Count ?? 0);
        if (coreCount <= 0)
        {
            return;
        }
        bool editable = option.CanWrite && option.PerCoreWrite;
        (int coMin, int coMax) = CpuTuningService.CoRange();
        OptionsPanel.Children.Add(new TextBlock
        {
            Text = WpfStrings.CpuTuningWindow_xaml_Text_3,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 12, 0, 6)
        });
        OptionsPanel.Children.Add(new TextBlock
        {
            Text = WpfStrings.L($"范围 {coMin} ~ {coMax}（本机）：负值降压（超频），正值加压；改动后请自行确认稳定性",
                $"Range {coMin} ~ {coMax} (this CPU): negative undervolts, positive overvolts; verify stability yourself"),
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        IReadOnlyList<int?> saved = CpuTuningService.LoadSavedPerCore(coreCount);
        // 两列布局按行创建控件，控件顺序是 0,8,1,9…；按核号存放，保存与下发都保持 0..N-1 顺序。
        TextBox[] boxes = new TextBox[coreCount];
        _perCoreInputs = boxes;
        Grid grid = new();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        int rows = Math.Max(1, (coreCount + 1) / 2);
        for (int rowIndex = 0; rowIndex < rows; rowIndex++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int side = 0; side < 2; side++)
            {
                int core = rowIndex + side * rows;
                if (core >= coreCount)
                {
                    continue;
                }
                decimal start = !useCurrent && saved.Count > core && saved[core].HasValue
                    ? saved[core]!.Value
                    : (option.CoreReadback != null && option.CoreReadback.Count > core ? option.CoreReadback[core] : 0);
                TextBlock label = new()
                {
                    Text = "Core " + core,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(side == 0 ? 0 : 12, 2, 6, 2)
                };
                TextBox box = CreateValueBox(start.ToString("0"), editable);
                box.TextChanged += (_, _) =>
                {
                    if (_syncingPerCore || _allCoreCoSlider == null)
                    {
                        return;
                    }
                    int[] parsed = boxes.Select(b => int.TryParse(b.Text, out int v) ? v : int.MinValue).ToArray();
                    if (parsed.Length > 0 && parsed.All(v => v == parsed[0]) && parsed[0] != int.MinValue)
                    {
                        _syncingPerCore = true;
                        try { _allCoreCoSlider.Value = Math.Clamp(parsed[0], (int)_allCoreCoSlider.Minimum, (int)_allCoreCoSlider.Maximum); }
                        finally { _syncingPerCore = false; }
                    }
                };
                boxes[core] = box;
                Grid.SetRow(label, rowIndex);
                Grid.SetColumn(label, side == 0 ? 0 : 3);
                Grid.SetRow(box, rowIndex);
                Grid.SetColumn(box, side == 0 ? 1 : 4);
                grid.Children.Add(label);
                grid.Children.Add(box);
            }
        }
        OptionsPanel.Children.Add(grid);
        if (_allCoreCoSlider != null)
        {
            _allCoreCoSlider.ValueChanged += (_, e) =>
            {
                if (_syncingPerCore) return;
                _syncingPerCore = true;
                try
                {
                    string value = ((int)Math.Round(e.NewValue)).ToString();
                    foreach (TextBox box in boxes) box.Text = value;
                }
                finally
                {
                    _syncingPerCore = false;
                }
            };
        }
        if (!editable)
        {
            OptionsPanel.Children.Add(new TextBlock
            {
                Text = WpfStrings.L("当前 SKU 不支持电压调节功能，仅显示回读值。", "The current SKU does not support voltage tuning; readback only."),
                Style = (Style)FindResource("MutedText"),
                Margin = new Thickness(0, 4, 0, 4)
            });
        }
        Button apply = new()
        {
            Content = WpfStrings.CpuTuningWindow_xaml_Content_2,
            IsEnabled = editable,
            Style = (Style)FindResource("FlatButton"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 10)
        };
        apply.Click += async (_, _) =>
        {
            int[] values = boxes.Select(b => int.TryParse(b.Text, out int v) ? v : 0).ToArray();
            try
            {
                CpuTuningResult result = await Task.Run(() => CpuTuningService.ApplyPerCore(values));
                if (await HandleConflictAsync()) return;
                StatusText.Text = result.Detail;
                if (result.Success)
                {
                    int allCore = CpuTuningService.LoadSavedAllCore() ?? values.FirstOrDefault();
                    CpuTuningService.SaveSettings(values, allCore);
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_4 + ex.Message;
            }
        };
        OptionsPanel.Children.Add(apply);
    }

    private TextBox CreateValueBox(string text, bool enabled)
    {
        TextBox box = new()
        {
            Text = text,
            Width = 74,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 2),
            TextAlignment = TextAlignment.Right,
            IsEnabled = enabled,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(4, 0, 4, 0)
        };
        try
        {
            box.Background = (Brush)FindResource("ControlBrush");
            box.Foreground = (Brush)FindResource("TextBrush");
            box.BorderBrush = (Brush)FindResource("CardBorderBrush");
            box.BorderThickness = new Thickness(1);
        }
        catch
        {
        }
        return box;
    }

    private void AddFMaxRow(CpuFMaxProbe fmax)
    {
        Grid row = new() { Margin = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = "FMax (MHz)",
            VerticalAlignment = VerticalAlignment.Center
        });
        decimal start = fmax.Current ?? CpuTuningService.LoadSavedFMax() ?? 0m;
        TextBox box = CreateValueBox(((int)start).ToString(), CpuTuningService.FMaxWritableCapability);
        box.Width = 110;
        box.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);
        _fmaxBox = box;
        Button apply = new()
        {
            Content = WpfStrings.CpuTuningWindow_xaml_Content,
            IsEnabled = CpuTuningService.FMaxWritableCapability,
            Margin = new Thickness(8, 0, 0, 0),
            Style = (Style)FindResource("FlatButton")
        };
        Grid.SetColumn(apply, 3);
        apply.Click += async (_, _) =>
        {
            if (!int.TryParse(box.Text, out int mhz))
            {
                StatusText.Text = WpfStrings.L("FMax 必须是整数 MHz", "FMax must be an integer MHz");
                return;
            }
            mhz = Math.Clamp(mhz, (int)CpuTuningService.FMaxMinimum, (int)CpuTuningService.FMaxMaximum);
            box.Text = mhz.ToString();
            try
            {
                CpuTuningResult result = await Task.Run(() => CpuTuningService.ApplyFMax(mhz));
                if (await HandleConflictAsync()) return;
                StatusText.Text = result.Detail;
            }
            catch (Exception ex)
            {
                StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_5 + ex.Message;
            }
        };
        row.Children.Add(apply);
        OptionsPanel.Children.Add(row);
    }

    private async Task ApplyOptionAsync(CpuTuningOption option, Slider slider)
    {
        try
        {
            decimal value = (decimal)slider.Value;
            CpuTuningResult result = await Task.Run(() => CpuTuningService.Apply(option.Id, value));
            if (await HandleConflictAsync()) return;
            StatusText.Text = result.Detail;
            if (!result.Success)
            {
                return;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            if (MessageBox.Show(this, WpfStrings.L("恢复本次修改前的电压偏移，并清除已保存的电压配置？", "Restore the original voltage offsets and clear the saved voltage settings?"),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                await UpdateIntelVoltageAsync(restore: true);
            }
            return;
        }
        if (MessageBox.Show(this, WpfStrings.CpuTuningWindow_xaml_MessageBoxShowthis, "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            CpuTuningResult result = await Task.Run(() => CpuTuningService.ResetAll());
            if (await HandleConflictAsync()) return;
            LoadProbe();
            StatusText.Text = result.Detail;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_7 + ex.Message;
        }
    }

    private async void SaveSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            SaveIntelVoltageSnapshot();
            return;
        }
        try
        {
            if (_perCoreInputs.Length > 0)
            {
                int[] values = _perCoreInputs.Select(b => int.TryParse(b.Text, out int v) ? v : 0).ToArray();
                int allCore = CpuTuningService.LoadSavedAllCore() ?? values.FirstOrDefault();
                CpuTuningService.SaveSettings(values, allCore);
            }
            if (_fmaxBox != null && CpuTuningService.FMaxWritableCapability
                && int.TryParse(_fmaxBox.Text, out int fmaxValue))
            {
                CpuTuningService.SaveFMax(fmaxValue);
            }
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_8;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_9 + ex.Message;
        }
        await Task.CompletedTask;
    }

    private async void LoadSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            await UpdateIntelVoltageAsync(applySaved: true);
            return;
        }
        try
        {
            int coreCount = CpuTuningService.PerCoreCapacity;
            IReadOnlyList<int?> saved = CpuTuningService.LoadSavedPerCore(coreCount);
            if (saved.Count == 0 || saved.All(v => !v.HasValue))
            {
                StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_10;
                return;
            }
            int[] values = saved.Select((v, i) => v ?? 0).ToArray();
            CpuTuningResult co = await Task.Run(() => CpuTuningService.ApplyPerCore(values));
            if (await HandleConflictAsync()) return;
            string detail = co.Detail;
            int? fmax = CpuTuningService.LoadSavedFMax();
            if (fmax.HasValue && CpuTuningService.FMaxWritableCapability)
            {
                CpuTuningResult fr = await Task.Run(() => CpuTuningService.ApplyFMax(fmax.Value));
                if (await HandleConflictAsync()) return;
                detail += WpfStrings.CpuFmaxPrefix + fr.Detail;
            }
            LoadProbe();
            StatusText.Text = detail;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_11 + ex.Message;
        }
    }

    private void AutoApply_Click(object sender, RoutedEventArgs e)
    {
        if (IntelVoltagePanel.Visibility == Visibility.Visible)
        {
            SetIntelVoltageAutoApply();
            return;
        }
        bool enabled = AutoApplyCheck.IsChecked == true;
        if (enabled && MessageBox.Show(this,
                WpfStrings.CpuAutoApplyConfirm,
                "MROToolkit", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            AutoApplyCheck.IsChecked = false;
            return;
        }
        CpuTuningService.SetAutoApply(enabled);
        StatusText.Text = enabled ? WpfStrings.CpuAutoApplyOn : WpfStrings.CpuAutoApplyOff;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}

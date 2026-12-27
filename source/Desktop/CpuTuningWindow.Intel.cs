using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop;

public partial class CpuTuningWindow
{
    private static readonly CpuTuningOption[] IntelVoltageFields =
    [
        new("intel-core", "CpuTuneCore", CpuTuningService.IntelVoltageMinMv, CpuTuningService.IntelVoltageMaxMv, "mV", null, false),
        new("intel-cache", "CpuTuneCache", CpuTuningService.IntelVoltageMinMv, CpuTuningService.IntelVoltageMaxMv, "mV", null, false)
    ];

    private static readonly decimal[] PreviewOriginalOffsets = [-40m, -25m];
    private decimal[]? _intelPreviewOffsets;
    private readonly Dictionary<string, int> _intelPreviewSaved = new();
    private bool _intelPreviewAutoApply;
    private IntelVoltageRow[] _intelRows = [];
    private bool _intelVoltageBusy;
    private bool _intelXtuBlocked;
    private bool _intelHasChanges;

    private IReadOnlyDictionary<string, int> IntelSavedOffsets => _intelPreviewOffsets != null
        ? _intelPreviewSaved : CpuTuningService.LoadSavedIntelVoltage();

    private void InitializeIntelVoltage(bool preview)
    {
        Width = 600;
        Height = 545;
        MinWidth = 535;
        MinHeight = 380;
        OptionsPanel.Visibility = Visibility.Collapsed;
        Grid.SetRow(TuningActions, 2);
        TuningActions.Margin = new Thickness(0, 8, 0, 0);
        SaveSnapshotButton.Content = WpfStrings.L("保存", "Save");
        LoadSnapshotButton.Content = WpfStrings.L("应用存档", "Apply saved");
        SaveSnapshotButton.IsEnabled = false;
        LoadSnapshotButton.IsEnabled = false;
        AutoApplyCheck.IsEnabled = false;
        IntelVoltagePanel.Visibility = Visibility.Visible;
        IntelVoltageRefreshButton.Visibility = Visibility.Visible;
        IntelVoltageRefreshButton.Content = WpfStrings.L("刷新", "Refresh");
        ResetButton.Content = WpfStrings.L("恢复原值", "Restore original");
        ResetButton.IsEnabled = false;
        IntelVoltageHeading.Text = WpfStrings.L("Intel 电压偏移", "Intel voltage offsets");
        IntelVoltageHint.Text = WpfStrings.L(
            "负值降低电压，0 mV 表示无偏移。应用后生效，保存后可用于开机自动应用。",
            "Negative offsets lower voltage. 0 mV leaves voltage unchanged. Save offsets to use them at startup.");
        if (preview)
        {
            Title += WpfStrings.L(" · Intel 界面预览", " · Intel UI preview");
            IntelPreviewText.Text = WpfStrings.L("界面预览 · 电压和存档均为模拟数据", "UI preview · Offsets and saved settings are simulated");
            IntelPreviewBanner.Visibility = Visibility.Visible;
            _intelPreviewOffsets = (decimal[])PreviewOriginalOffsets.Clone();
            RenderIntelPreview();
            return;
        }
        if (!_embedded)
        {
            Loaded += async (_, _) => await UpdateIntelVoltageAsync();
        }
    }

    private async void IntelVoltageApply_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: IntelVoltageRow row } && row.CanApply)
        {
            await UpdateIntelVoltageAsync(row);
        }
    }

    private async void IntelVoltageRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_intelPreviewOffsets != null || !await HandleConflictAsync()) await UpdateIntelVoltageAsync();
    }

    private async Task UpdateIntelVoltageAsync(IntelVoltageRow? row = null, bool restore = false, bool applySaved = false)
    {
        if (_intelVoltageBusy)
        {
            return;
        }
        IntelVoltageRow? otherRow = row == null ? null : _intelRows.FirstOrDefault(candidate => candidate.Id != row.Id);
        if (_intelPreviewOffsets is { } preview)
        {
            if (restore)
            {
                PreviewOriginalOffsets.CopyTo(preview, 0);
                _intelPreviewSaved.Clear();
            }
            else if (applySaved)
            {
                for (int i = 0; i < IntelVoltageFields.Length; i++)
                {
                    if (_intelPreviewSaved.TryGetValue(IntelVoltageFields[i].Id, out int offset))
                    {
                        preview[i] = offset;
                    }
                }
            }
            else if (row is { CanApply: true })
            {
                int index = row.Id == "intel-core" ? 0 : 1;
                preview[index] = row.SliderValue;
                _intelPreviewSaved[row.Id] = row.SliderValue;
            }
            RenderIntelPreview(otherRow);
            if (restore)
            {
                ShowLiveStatus(WpfStrings.L("已恢复原值并清除存档（预览）。", "Original offsets restored and settings cleared (preview)."));
            }
            else if (applySaved)
            {
                ShowLiveStatus(WpfStrings.L("已应用存档（预览）。", "Saved offsets applied (preview)."));
            }
            else if (row != null)
            {
                ShowLiveStatus(WpfStrings.L("已应用并保存电压偏移（预览）。", "Offset applied and saved (preview)."));
            }
            else
            {
                ClearTransientStatus(StatusText);
            }
            return;
        }

        _intelVoltageBusy = true;
        IntelVoltagePanel.IsEnabled = false;
        IntelVoltageRefreshButton.IsEnabled = false;
        ResetButton.IsEnabled = false;
        SaveSnapshotButton.IsEnabled = false;
        LoadSnapshotButton.IsEnabled = false;
        AutoApplyCheck.IsEnabled = false;
        ShowLiveStatus(WpfStrings.L("正在读取 Intel 电压偏移…", "Reading Intel voltage offsets…"));
        try
        {
            string? id = row?.Id;
            int offset = row?.SliderValue ?? 0;
            var (probe, changed, result) = await Task.Run(() =>
            {
                CpuTuningResult? change = restore ? CpuTuningService.ResetAll()
                    : applySaved ? CpuTuningService.ApplySavedIntelVoltage()
                    : id != null ? CpuTuningService.ApplyAndSaveIntelVoltage(id, offset) : null;
                return (CpuTuningService.ProbeIntelVoltage(), CpuTuningService.HasChanges, change);
            });
            RenderIntelVoltage(probe, changed, otherRow);
            if (result != null && await HandleConflictAsync()) return;
            if (result is not null && !IsIntelXtuBlocked(probe.StatusKey))
            {
                string summary = !result.Verified
                    ? WpfStrings.L("电压调节未完成。", "The voltage operation did not complete.")
                    : !result.Success
                        ? WpfStrings.L("电压已写入，但存档更新失败。", "Voltage was applied, but saved settings could not be updated.")
                        : restore
                            ? WpfStrings.L("已恢复原值并清除存档。", "Original offsets restored and saved settings cleared.")
                            : applySaved
                                ? WpfStrings.L("已应用存档并确认。", "Saved offsets applied and verified.")
                                : WpfStrings.L("已应用并保存电压偏移。", "Voltage offset applied and saved.");
                ShowLiveStatus(summary, result.Detail);
            }
        }
        catch (Exception ex)
        {
            RenderIntelVoltage(new CpuTuningProbe("Intel", "CpuTuneProbeFailed", ex.Message, []), changed: false);
        }
        finally
        {
            IntelVoltagePanel.IsEnabled = true;
            IntelVoltageRefreshButton.IsEnabled = true;
            _intelVoltageBusy = false;
        }
    }

    private void SaveIntelVoltageSnapshot()
    {
        if (_intelVoltageBusy || _intelXtuBlocked)
        {
            return;
        }
        var offsets = new Dictionary<string, int>();
        foreach (IntelVoltageRow row in _intelRows.Where(row => row.CanWrite))
        {
            if (!row.TryGetOffset(out int mv))
            {
                ShowLiveStatus(WpfStrings.L("请输入 −150 至 0 mV 的整数。", "Enter an integer between −150 and 0 mV."));
                return;
            }
            offsets.Add(row.Id, mv);
        }
        if (offsets.Count == 0)
        {
            return;
        }
        if (_intelPreviewOffsets != null)
        {
            foreach (var (id, offset) in offsets)
            {
                _intelPreviewSaved[id] = offset;
            }
        }
        else if (!CpuTuningService.SaveIntelVoltage(offsets))
        {
            ShowLiveStatus(WpfStrings.L("电压配置保存失败。", "Failed to save voltage settings."));
            return;
        }
        UpdateIntelSettingsControls(IntelSavedOffsets);
        ShowLiveStatus(_intelPreviewOffsets != null
            ? WpfStrings.L("已保存电压配置（预览）。", "Voltage settings saved (preview).")
            : WpfStrings.L("已保存电压配置。", "Voltage settings saved."));
    }

    private void SetIntelVoltageAutoApply()
    {
        bool enabled = AutoApplyCheck.IsChecked == true;
        if (enabled && _intelPreviewOffsets == null && Confirm(WpfStrings.L(
                "开启后，MRT 将在启动时应用已保存的电压偏移。请确认这些设置已通过稳定性测试。是否继续？",
                "MRT will apply the saved voltage offsets at startup. Confirm that these settings are stable before continuing."),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            AutoApplyCheck.IsChecked = false;
            return;
        }
        if (_intelPreviewOffsets != null)
        {
            _intelPreviewAutoApply = enabled;
        }
        else if (!CpuTuningService.SetIntelVoltageAutoApply(enabled))
        {
            ShowLiveStatus(WpfStrings.L("开机自动应用设置保存失败。", "Failed to save the startup auto-apply setting."));
            return;
        }
        UpdateIntelSettingsControls(IntelSavedOffsets);
        if (!_intelXtuBlocked)
        {
            ShowLiveStatus(enabled
                ? WpfStrings.L("已开启开机自动应用。", "Startup auto-apply enabled.")
                : WpfStrings.L("已关闭开机自动应用。", "Startup auto-apply disabled."));
        }
    }

    private void UpdateIntelSettingsControls(IReadOnlyDictionary<string, int> saved)
    {
        bool canApplySaved = !_intelXtuBlocked && saved.Count > 0
            && saved.Keys.All(id => _intelRows.Any(row => row.Id == id && row.CanWrite));
        SaveSnapshotButton.IsEnabled = !_intelXtuBlocked && _intelRows.Any(row => row.CanWrite);
        LoadSnapshotButton.IsEnabled = canApplySaved;
        AutoApplyCheck.IsChecked = _intelPreviewOffsets != null ? _intelPreviewAutoApply : CpuTuningService.IntelVoltageAutoApplyEnabled;
        AutoApplyCheck.IsEnabled = !_intelXtuBlocked && (canApplySaved || AutoApplyCheck.IsChecked == true);
        ResetButton.IsEnabled = !_intelXtuBlocked && (_intelHasChanges || saved.Count > 0);
    }

    private void RenderIntelPreview(IntelVoltageRow? otherRow = null)
    {
        decimal[] offsets = _intelPreviewOffsets!;
        CpuTuningOption[] options = IntelVoltageFields.Select((option, i) => option with { Current = offsets[i], CanWrite = true }).ToArray();
        RenderIntelVoltage(new CpuTuningProbe("Intel® Core™ i9-14900HX", "CpuTuneIntelReady", string.Empty, options),
            !offsets.SequenceEqual(PreviewOriginalOffsets), otherRow);
    }

    private static bool IsIntelXtuBlocked(string statusKey) =>
        statusKey is "CpuTuneIntelInUse" or "CpuTuneIntelXtuUnknown" or "CpuTuneThrottleStopInUse";

    private void RenderIntelVoltage(CpuTuningProbe probe, bool changed, IntelVoltageRow? otherRow = null, bool useCurrent = false)
    {
        _intelXtuBlocked = IsIntelXtuBlocked(probe.StatusKey);
        _intelHasChanges = changed;
        var saved = IntelSavedOffsets;
        CpuText.Text = probe.Cpu;
        CpuText.ToolTip = string.IsNullOrEmpty(probe.Detail) ? null : probe.Detail;
        _intelRows = IntelVoltageFields.Select(field =>
        {
            var option = _intelXtuBlocked ? field : probe.Options.FirstOrDefault(option => option.Id == field.Id) ?? field;
            var voltageRow = new IntelVoltageRow(option);
            if (voltageRow.CanWrite)
            {
                if (otherRow?.Id == voltageRow.Id)
                {
                    voltageRow.Entry = otherRow.Entry;
                }
                else if (!useCurrent && saved.TryGetValue(field.Id, out int offset))
                {
                    voltageRow.SliderValue = offset;
                }
            }
            return voltageRow;
        }).ToArray();
        IntelVoltageRows.ItemsSource = _intelRows;
        IntelVoltageRows.Margin = _intelRows.Length > 0
            ? new Thickness(0, 0, 0, -8)
            : new Thickness(0);
        UpdateIntelSettingsControls(saved);
        string summary = probe.StatusKey switch
        {
            "CpuTuneIntelReady" => "",
            "CpuTuneIntelPartial" => WpfStrings.L("部分电压域不可调。", "Some voltage domains cannot be adjusted."),
            "CpuTuneDriverMissing" => WpfStrings.L("需要 PawnIO 驱动。安装后点击刷新。", "PawnIO is required. Select Refresh after installing it."),
            "CpuTuneAdminRequired" => WpfStrings.L("需要以管理员身份运行。", "Run MROToolkit as administrator."),
            "CpuTuneIntelInUse" => WpfStrings.L("XTU 正在运行，MRT 电压调节不可用。", "XTU is running. MRT voltage tuning is unavailable."),
            "CpuTuneThrottleStopInUse" => WpfStrings.L("请确认 ThrottleStop 已完全退出。", "Make sure ThrottleStop has exited."),
            "CpuTuneIntelXtuUnknown" => WpfStrings.L("无法确认 XTU 运行状态，MRT 电压调节暂不可用。", "MRT voltage tuning is unavailable because the XTU status could not be verified."),
            "CpuTuneUnsupported" => WpfStrings.L("当前处理器或固件限制了电压调节。", "Voltage control is restricted by this processor or its firmware."),
            _ => WpfStrings.L("读取电压偏移失败。", "Failed to read voltage offsets.")
        };
        if (summary.Length == 0)
        {
            ClearTransientStatus(StatusText);
        }
        else
        {
            ShowLiveStatus(summary, probe.Detail);
        }
    }

    private sealed class IntelVoltageRow : INotifyPropertyChanged
    {
        private readonly CpuTuningOption _option;
        private string _entry;
        private int _sliderValue;

        public IntelVoltageRow(CpuTuningOption option)
        {
            _option = option;
            _sliderValue = (int)Math.Clamp(decimal.Round(option.Current ?? option.Maximum), Minimum, Maximum);
            _entry = option.Current.HasValue ? _sliderValue.ToString(CultureInfo.CurrentCulture) : string.Empty;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Id => _option.Id;
        public string Name => Localized(_option.LabelKey);
        public bool CanWrite => _option.CanWrite;
        public decimal Minimum => _option.Minimum;
        public decimal Maximum => _option.Maximum;
        public string MinimumLabel => Minimum + " mV";
        public string MaximumLabel => Maximum + " mV";
        public string CurrentLabel => WpfStrings.L("当前 ", "Current ") +
            (_option.Current is decimal offset ? offset.ToString("0.##", CultureInfo.CurrentCulture) + " mV" : "—");
        public bool CanApply => CanWrite && TryParseEntry(_entry, out int offset)
            && (_option.Current is not decimal current || offset != decimal.Round(current));

        public int SliderValue
        {
            get => _sliderValue;
            set => Entry = value.ToString(CultureInfo.CurrentCulture);
        }

        public string Entry
        {
            get => _entry;
            set
            {
                if (value == _entry)
                {
                    return;
                }
                _entry = value;
                if (TryParseEntry(value, out int offset) && offset != _sliderValue)
                {
                    _sliderValue = offset;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SliderValue)));
                }
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Entry)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanApply)));
            }
        }

        public bool TryGetOffset(out int value) => TryParseEntry(_entry, out value);

        private bool TryParseEntry(string text, out int value) =>
            int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value)
            && value >= Minimum && value <= Maximum;
    }
}

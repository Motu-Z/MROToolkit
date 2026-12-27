using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop;

public partial class CpuTuningWindow
{
    private EcConfigSnapshot? _ecSnapshot;
    private bool _ecBusy;
    private bool _ecRendering;
    private bool _ecEntryLoaded;
    private readonly List<EcInput> _ecInputs = new();
    private sealed record EcInput(EcConfigField Field, string Original, Func<string> Read, Action<string> Set);

    private static string EcText(string key) => WpfStrings.Get("EcConfig" + key);
    private static string EcFieldName(EcConfigField field) => EcText("Field" + field.Key);

    private void SetEcBusy(bool busy)
    {
        _ecBusy = busy;
        EcCommandPanel.IsEnabled = !busy;
        EcFieldsPanel.IsEnabled = !busy;
        EcExportButton.IsEnabled = _ecSnapshot != null;
        EcImportButton.IsEnabled = _ecSnapshot != null;
        RefreshEcPreview();
    }

    private async void EcRead_Click(object sender, RoutedEventArgs e)
        => await ReadEcPageAsync();

    private async Task ReadEcPageAsync()
    {
        if (_ecBusy || !WpfBackend.EcConfigSupported) return;
        if (EcChanges().Count > 0 && Confirm(EcText("DiscardPrompt"), EcText("Tab"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SetEcBusy(true);
        ShowTransientStatus(EcStatus, EcText("Reading"));
        try
        {
            EcConfigResult result = await Task.Run(WpfBackend.ReadEcConfigForEntry);
            _ecEntryLoaded = result.Success;
            if (result.Success) RenderEcFields(result.Snapshot!);
            else RenderEcFields(null);
            ShowEcResult(result);
        }
        catch (Exception ex)
        {
            _ecEntryLoaded = false;
            RenderEcFields(null);
            ShowTransientStatus(EcStatus, EcText("ReadFailed"), ex.Message);
        }
        finally { SetEcBusy(false); }
    }

    private void RenderEcFields(EcConfigSnapshot? snapshot)
    {
        _ecRendering = true;
        try
        {
            _ecSnapshot = snapshot;
            _ecInputs.Clear();
            EcFieldsPanel.Children.Clear();
            if (snapshot == null) return;
            foreach (var group in WpfBackend.EcConfigFields.GroupBy(field => field.Group))
            {
                StackPanel rows = new();
                rows.Children.Add(new TextBlock
                {
                    Text = EcText("Group" + group.Key), Style = (Style)FindResource("SectionTitle"),
                    Margin = new Thickness(0, 0, 0, 8)
                });
                foreach (EcConfigField field in group)
                {
                    string original = WpfBackend.EcConfigValue(field, snapshot);
                    Grid row = new() { Margin = new Thickness(0, 4, 0, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
                    StackPanel label = new();
                    label.Children.Add(new TextBlock { Text = EcFieldName(field), TextWrapping = TextWrapping.Wrap });
                    TextBlock address = new()
                    {
                        Text = $"0x{field.Address:X3}" + (field.Kind == "bit" ? $" · bit {field.Bit}" : ""),
                        Style = (Style)FindResource("MutedText"), FontSize = 10
                    };
                    label.Children.Add(address);
                    string hint = EcText("Hint" + field.Key);
                    if (!hint.StartsWith("EcConfigHint", StringComparison.Ordinal)) label.ToolTip = hint;
                    row.Children.Add(label);
                    FrameworkElement input;
                    if (field.Kind == "rom")
                    {
                        input = new TextBox { Text = original, IsReadOnly = true, Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
                        input.SetResourceReference(ForegroundProperty, "MutedBrush");
                    }
                    else if (field.Kind == "bit")
                    {
                        CheckBox toggle = new() { IsChecked = original == "1", Style = (Style)FindResource("HeaderSwitch") };
                        toggle.Click += (_, _) => RefreshEcPreview();
                        _ecInputs.Add(new(field, original, () => toggle.IsChecked == true ? "1" : "0",
                            value => toggle.IsChecked = value == "1"));
                        input = toggle;
                        if (field.Options != null) toggle.ToolTip = string.Join(" / ", field.Options.Select(item => $"{item.Key} = {item.Value}"));
                    }
                    else if (field.Options != null)
                    {
                        ComboBox combo = new() { IsEditable = true, Style = (Style)FindResource("RoundEditableCombo") };
                        foreach (var option in field.Options)
                        {
                            string name = EcText("Option" + option.Value);
                            if (name.StartsWith("EcConfigOption", StringComparison.Ordinal)) name = option.Value;
                            combo.Items.Add(new ComboBoxItem { Content = $"{option.Key} · {name}", Tag = option.Key.ToString(CultureInfo.InvariantCulture) });
                        }
                        Action<string> set = value =>
                        {
                            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == value);
                            if (combo.SelectedItem == null) combo.Text = value;
                        };
                        set(original);
                        string ReadCombo()
                        {
                            if (combo.SelectedItem is ComboBoxItem item && combo.Text == item.Content?.ToString()) return (string)item.Tag;
                            return combo.Text.Trim();
                        }
                        combo.SelectionChanged += (_, _) => RefreshEcPreview();
                        combo.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => RefreshEcPreview()));
                        _ecInputs.Add(new(field, original, ReadCombo, set));
                        input = combo;
                    }
                    else
                    {
                        TextBox box = new() { Text = original, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(7, 4, 7, 4) };
                        box.SetResourceReference(BackgroundProperty, "ControlBrush");
                        box.SetResourceReference(ForegroundProperty, "TextBrush");
                        box.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                        box.TextChanged += (_, _) => RefreshEcPreview();
                        _ecInputs.Add(new(field, original, () => box.Text.Trim(), value => box.Text = value));
                        input = box;
                    }
                    input.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(input, 1);
                    row.Children.Add(input);
                    rows.Children.Add(row);
                }
                EcFieldsPanel.Children.Add(new Border { Style = (Style)FindResource("Card"), Child = rows, Margin = new Thickness(0, 0, 0, 10) });
            }
            TrimLastCardBottomSpacing(EcFieldsPanel);
        }
        finally { _ecRendering = false; RefreshEcPreview(); }
    }

    private List<EcConfigChange> EcChanges() => _ecInputs
        .Where(input => input.Read() != input.Original)
        .Select(input => new EcConfigChange(input.Field.Key, input.Read())).ToList();

    private void RefreshEcPreview()
    {
        if (_ecRendering) return;
        var changed = _ecInputs.Where(input => input.Read() != input.Original).ToArray();
        EcApplyButton.IsEnabled = !_ecBusy && changed.Length > 0 && _ecSnapshot != null;
        EcPreview.Text = string.Join(Environment.NewLine, changed.Select(input =>
            $"{EcFieldName(input.Field)} · {input.Original} → {input.Read()}"));
    }

    private void ShowEcResult(EcConfigResult result)
    {
        List<string> details = new();
        if (result.Address.HasValue)
        {
            details.Add(WpfStrings.L($"地址：0x{result.Address:X3}", $"Address: 0x{result.Address:X3}"));
        }
        if (result.BackupPath != null)
        {
            string label = EcText(result.Code.StartsWith("InitialBackup", StringComparison.Ordinal)
                ? "InitialBackupPath" : "BackupPath");
            details.Add(label + " " + result.BackupPath);
        }
        ShowTransientStatus(EcStatus, EcText(result.Code), string.Join(Environment.NewLine, details));
    }

    private async void EcApply_Click(object sender, RoutedEventArgs e)
    {
        if (_ecBusy || _ecSnapshot == null) return;
        var changes = EcChanges();
        if (changes.Count == 0) return;
        if (Confirm(EcText("ApplyPrompt") + Environment.NewLine + Environment.NewLine + EcPreview.Text,
                EcText("Tab"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var snapshot = _ecSnapshot;
        SetEcBusy(true);
        ShowTransientStatus(EcStatus, EcText("Applying"));
        try
        {
            EcConfigResult result = await Task.Run(() => WpfBackend.ApplyEcConfig(snapshot, changes));
            if (result.Success && result.Snapshot != null) RenderEcFields(result.Snapshot);
            else if (result.Code is "WriteFailed" or "VerifyFailed" or "RestoreIncomplete" or "Conflict" or "ReadFailed" or "WrongMachine")
                RenderEcFields(null);
            ShowEcResult(result);
        }
        catch (Exception ex) { ShowTransientStatus(EcStatus, EcText("WriteFailed"), ex.Message); }
        finally { SetEcBusy(false); }
    }

    private async void EcBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_ecBusy) return;
        SetEcBusy(true);
        ShowTransientStatus(EcStatus, EcText("BackingUp"));
        try
        {
            EcConfigResult result = await Task.Run(WpfBackend.CreateEcConfigBackup);
            ShowEcResult(result);
        }
        catch (Exception ex)
        {
            ShowTransientStatus(EcStatus, EcText("BackupFailed"), ex.Message);
        }
        finally { SetEcBusy(false); }
    }

    private void EcExport_Click(object sender, RoutedEventArgs e)
    {
        if (_ecBusy || _ecSnapshot == null) return;
        Microsoft.Win32.SaveFileDialog dialog = new() { Filter = "JSON (*.json)|*.json", FileName = "MRT-EC-config.json" };
        if (dialog.ShowDialog(DialogOwner) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, WpfBackend.ExportEcConfig(_ecSnapshot));
            ShowTransientStatus(EcStatus, EcText("Exported"));
        }
        catch (Exception ex) { ShowTransientStatus(EcStatus, EcText("BackupFailed"), ex.Message); }
    }

    private void EcImport_Click(object sender, RoutedEventArgs e)
    {
        if (_ecBusy || _ecSnapshot == null) return;
        Microsoft.Win32.OpenFileDialog dialog = new() { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(DialogOwner) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 64 * 1024) throw new FormatException();
            var changes = WpfBackend.ImportEcConfig(File.ReadAllText(dialog.FileName), _ecSnapshot);
            _ecRendering = true;
            foreach (var change in changes) _ecInputs.First(input => input.Field.Key == change.Key).Set(change.Value);
            ShowTransientStatus(EcStatus, EcText("Imported"));
        }
        catch (Exception ex) { ShowTransientStatus(EcStatus, EcText("ImportFailed"), ex.Message); }
        finally { _ecRendering = false; RefreshEcPreview(); }
    }
}

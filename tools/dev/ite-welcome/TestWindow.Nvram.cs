using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace WelcomeTest;

public partial class TestWindow
{
    private readonly string baselinePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MRT-WelcomeTest", "welcome-baseline.txt");
    private WelcomeSnapshot? currentNv;
    private WelcomeSnapshot? baselineNv;

    private void LoadNvBaseline()
    {
        if (!File.Exists(baselinePath)) return;
        try
        {
            baselineNv = WelcomeSnapshot.Load(baselinePath);
            ShowNvBaseline();
        }
        catch (Exception ex) { NvBaseline.Text = $"基线加载失败，可重新读取并设置基线。{ex.Message}"; }
    }

    private void ShowNvBaseline() => NvBaseline.Text = $"基线采集时间  {baselineNv!.Captured:yyyy-MM-dd HH:mm:ss zzz}";

    private async void ReadNv_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        ClearNv();
        Record($"NVRAM 开始读取 · {FirmwareReader.VendorGuid}");
        NvStatus.Text = "正在读取 UEFI 变量…";
        SetBusy(true);
        try
        {
            DisplayNv(await Task.Run(() => FirmwareReader.Read(Record)));
            await Task.Run(() => KeyboardCache.LogEffects(Record));
        }
        catch (Win32Exception ex)
        {
            NvStatus.Text = ex.NativeErrorCode is 5 or 1300 or 1314
                ? $"请关闭工具并右键以管理员身份运行，再点击读取。Win32 {ex.NativeErrorCode}"
                : $"读取失败，{ex.Message} (Win32 {ex.NativeErrorCode})";
        }
        catch (Exception ex) { NvStatus.Text = $"读取失败，{ex.Message}"; }
        finally
        {
            Record($"NVRAM 读取 · {NvStatus.Text}");
            SetBusy(false);
        }
    }

    private void ClearNv()
    {
        currentNv = null;
        NvReport.Clear();
        WriteMode.SelectedIndex = 0;
        NvEnabled.IsChecked = false;
        NvLight.SelectedIndex = -1;
    }

    private void DisplayNv(WelcomeSnapshot snapshot)
    {
        currentNv = snapshot;
        NvReport.Text = snapshot.Describe(baselineNv);
        NvReport.ScrollToHome();
        var target = snapshot.Target;
        if (target == null)
        {
            NvStatus.Text = "仅可读取。" + snapshot.ReadOnlyReason;
            return;
        }
        NvEnabled.IsChecked = target.Enabled;
        EffectChoice.SelectedIndex = Array.IndexOf(KeyboardWelcomeProtocol.SelectableEffects, target.Effect);
        Speed.SelectedIndex = Array.IndexOf(KeyboardWelcomeProtocol.Speeds, target.Speed);
        NvLight.SelectedItem = target.Light;
        Direction.SelectedIndex = target.Direction;
        ShowPendingNv();
    }

    private WelcomeVariable.Change CurrentChange(WelcomeVariable target) =>
        new(target, NvEnabled.IsChecked == true, SelectedEffect, SelectedSpeed,
            (byte)NvLight.SelectedItem, (byte)Direction.SelectedIndex, WelcomeColorIndex, keyboardFirmware);

    private WelcomeMode SelectedWriteMode => (WelcomeMode)WriteMode.SelectedIndex;

    private void NvSelectionChanged(object sender, RoutedEventArgs e)
    {
        if (!busy) ShowPendingNv();
    }

    private void ShowPendingNv()
    {
        var target = currentNv?.Target;
        if (target == null || NvLight.SelectedItem == null || EffectChoice.SelectedIndex < 0
            || Speed.SelectedIndex < 0 || Direction.SelectedIndex < 0) return;
        if (NvEnabled.IsChecked != true)
        {
            NvStatus.Text = target.Enabled
                ? "待写入 · 关闭迎宾，保留原有效果。勾选启用可修改灯效。"
                : "迎宾已关闭。勾选后可修改效果，直接写入可同步关闭状态。";
            return;
        }
        var change = CurrentChange(target);
        if (SelectedWriteMode == WelcomeMode.ColdBoot)
        {
            NvStatus.Text = change.Light == 0
                ? "冷启动对照需要可见亮度，请选择大于 0 的开机亮度。"
                : $"冷启动对照 · {EffectSummary()} · 先临时回读，再保存";
            return;
        }
        if (SelectedWriteMode == WelcomeMode.Initialization)
        {
            NvStatus.Text = $"初始化测试 · {EffectSummary()} · 保存后约 2 秒恢复日常参数";
            return;
        }
        if (!change.HasChanges)
        {
            NvStatus.Text = $"当前迎宾 · {EffectChoice.SelectedItem}。写入迎宾将校验并同步缓存和 HID。";
            return;
        }
        NvStatus.Text = target.Empty
            ? $"首次初始化 · {EffectSummary()}"
            : $"待写入 · {EffectSummary()} · 亮度 {NvLight.SelectedItem}";
    }

    private async void WriteNv_Click(object sender, RoutedEventArgs e)
    {
        var target = currentNv?.Target;
        if (busy || target == null) return;
        SetBusy(true);
        WelcomeWrite? operation = null;
        bool started = false;
        try
        {
            if (devicePath == null)
            {
                try { await DetectKeyboard(); }
                catch (Exception ex) { ReportDeviceError(ex); return; }
            }
            string path = devicePath ?? throw new InvalidOperationException("请重新检测键盘。");
            var change = CurrentChange(target);
            var cache = change.Enabled ? await Task.Run(() => KeyboardCache.Find(keyboardFirmware, Record)) : null;
            operation = new WelcomeWrite(change, ColorIndex, colors.Select(c => System.Drawing.Color.FromArgb(c.R, c.G, c.B)).ToArray(), SelectedWriteMode,
                keyboardFirmware, cache);
            string settings = change.Enabled
                ? $"启用 · {EffectSummary()} · 亮度原始值 {NvLight.SelectedItem}"
                : "关闭键盘迎宾，保留效果参数";
            string details = change.HasChanges
                ? $"备份并提交整份变量，变化的绝对偏移如下\n{change.Preview.TrimEnd()}"
                : "NVRAM 参数相同，复核变量并继续同步。";
            string prompt = $"{Device.Text}\n{settings}\n{operation.Summary}\n\n" +
                $"{change.VariableName}  ·  180 B  ·  属性 0x07\n{FirmwareReader.VendorGuid}\n{details}\n\n" +
                "完成后尝试恢复日常灯效参数。确认写入迎宾？";
            Record($"迎宾待写入 · {change.VariableName} · {settings}\n{operation.Summary}\n{details}");
            if (MessageBox.Show(this, prompt, "核对迎宾设置", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                Record("已取消迎宾写入");
                return;
            }

            string folder = Path.Combine(Path.GetDirectoryName(baselinePath)!, "backups");
            if (change.HasChanges || cache != null) Directory.CreateDirectory(folder);
            string backup = Path.Combine(folder, $"{change.VariableName}-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.bin");
            started = true;
            ClearNv();
            NvStatus.Text = operation.IsColdBoot
                ? "正在唤醒键盘并核对临时灯效，匹配后保存并恢复日常参数…"
                : "正在同步迎宾配色、开机参数和计时…";
            var verified = await Task.Run(() => operation.Run(path, backup, beforePreview, lastPreview, Record));
            DisplayNv(verified);
            beforePreview = null;
            lastPreview = null;
            NvStatus.Text = operation.EffectStatus + "NVRAM 复核通过。请冷启动验证迎宾效果。";
            Record(NvStatus.Text);
        }
        catch (Exception ex)
        {
            string error = ex is Win32Exception native ? $"{ex.Message} (Win32 {native.NativeErrorCode})" : ex.Message;
            Record($"迎宾未完成 · {ex.GetType().Name} · {error}");
            NvStatus.Text = started ? $"{error} 请重新读取并核对日志。" : error;
        }
        finally
        {
            if (operation != null && operation.LightingStatus.Length > 0) Status.Text = operation.LightingStatus;
            SetBusy(false);
        }
    }

    private void Baseline_Click(object sender, RoutedEventArgs e)
    {
        if (busy || currentNv?.HasData != true) return;
        try
        {
            currentNv.Save(baselinePath);
            baselineNv = currentNv;
            ShowNvBaseline();
            NvReport.Text = currentNv.Describe(baselineNv);
            NvStatus.Text = "已保存基线，可在修改灯效或重新开机后读取对比。";
        }
        catch (Exception ex) { NvStatus.Text = $"基线保存失败，{ex.Message}"; }
    }

    private void ExportNv_Click(object sender, RoutedEventArgs e)
    {
        if (busy || currentNv == null) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出 NVRAM 迎宾对比",
            Filter = "文本文件 (*.txt)|*.txt",
            FileName = $"MRT-迎宾对比-{currentNv.Captured:yyyyMMdd-HHmmss}.txt"
        };
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            File.WriteAllText(dialog.FileName, currentNv.Export(baselineNv), Encoding.UTF8);
            NvStatus.Text = $"已导出到 {dialog.FileName}";
        }
        catch (Exception ex) { NvStatus.Text = $"导出失败，{ex.Message}"; }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Drawing;
using MROToolkit.Hardware;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal enum WelcomeMode
{
    Regular,
    Initialization,
    ColdBoot
}

internal sealed class WelcomeWrite
{
    private readonly WelcomeVariable.Change change;
    private readonly Color[] palette;
    private readonly int colorCount;
    private readonly byte[]? initialization;
    private readonly byte? firmware;
    private readonly KeyboardCache? cache;
    internal bool IsColdBoot { get; }
    internal string Summary { get; }
    internal string EffectStatus { get; private set; } = "HID 计时已发送。";
    internal string LightingStatus { get; private set; } = "";

    internal WelcomeWrite(WelcomeVariable.Change change, byte colorIndex, Color[] colors,
        WelcomeMode mode = WelcomeMode.Regular, byte? firmware = null, KeyboardCache? cache = null)
    {
        this.change = change;
        this.firmware = firmware;
        this.cache = cache;
        if (colors.Length != 7 || colorIndex is not (1 or 8)) throw new ArgumentException("欢迎模式配色无效。");
        if (!Enum.IsDefined(typeof(WelcomeMode), mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        IsColdBoot = change.Enabled && mode == WelcomeMode.ColdBoot;
        if (IsColdBoot && change.Light == 0) throw new ArgumentException("冷启动对照需要大于 0 的开机亮度。");
        colorCount = change.Enabled ? KeyboardWelcomeProtocol.ColorCount(change.Effect, colorIndex, welcome: true) : 0;
        if (IsColdBoot && !KeyboardWelcomeProtocol.HasPalette(change.Effect))
        {
            colors = new[] { Color.Red, Color.Orange, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Purple };
            colorCount = colors.Length;
        }
        palette = colorCount switch
        {
            0 => Array.Empty<Color>(),
            1 => Enumerable.Repeat(colors[0], 7).ToArray(),
            _ => (Color[])colors.Clone()
        };
        if (!change.Enabled)
        {
            Summary = "关闭欢迎模式计时，保留灯效及配色。";
            return;
        }

        string colorInfo = colorCount == 0 ? "内置配色" : string.Join(" ",
            colors.Take(colorCount).Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}"));
        Summary = cache == null ? "无唯一匹配的欢迎模式缓存，跳过注册表同步。" : $"备份并同步欢迎模式缓存 {cache.Label}";
        if (firmware == 0x12 && change.Effect == 1) Summary += "\n此键盘使用同色波浪表示常亮。";
        if (mode != WelcomeMode.Regular)
        {
            initialization = KeyboardWelcomeProtocol.LightingFrame(change.Effect, change.Speed, change.Light,
                change.Direction, colorCount, true, welcome: true);
            if (IsColdBoot)
            {
                Summary += "\n冷启动对照 · 停止灯效 → 唤醒键盘 → 同步配色 → 临时回读";
                Summary += "\n临时参数匹配后提交欢迎模式设置，发送计时与保存帧，约 2 秒后恢复日常。";
                Summary += "\n同步欢迎模式色槽 9 至 15。";
            }
            else Summary += "\n初始化 · 计时 → 保存所选灯效 → 等待 2 秒 → 恢复日常";
            Summary += $"\n{colorInfo}";
            Summary += $"\n保存帧 {BitConverter.ToString(initialization)}";
            if (colorCount > 0) Summary += $"\n将同步日常色槽 1 至 {colorCount}。";
            Summary += "\n可能改变键盘默认灯效和配色。";
        }
        else
        {
            Summary += $"\n常规 · 欢迎模式配色 → 欢迎模式参数 → 计时 → 重发日常灯效\n{colorInfo}";
            Summary += "\n按可用的日常缓存恢复配色，并请求保存日常灯效。";
        }
    }

    internal WelcomeSnapshot Run(string expectedPath, string backupPath, byte[]? beforePreview,
        byte[]? lastPreview, Action<string> log)
    {
        using var keyboard = KeyboardWelcomeProtocol.OpenKeyboard(expectedPath, firmware, log);
        return Apply(keyboard, () => FirmwareReader.Read(log), () => FirmwareReader.Apply(change, backupPath, log),
            beforePreview, lastPreview, log, backupPath);
    }

    internal WelcomeSnapshot Apply(HidDeviceWin keyboard, Func<WelcomeSnapshot> read, Func<WelcomeSnapshot> commit,
        byte[]? beforePreview, byte[]? lastPreview, Action<string> log, string? backupPath = null)
    {
        log("欢迎模式写入前复核设备和变量");
        change.VerifyOriginal(read());
        var daily = KeyboardWelcomeProtocol.ReadLighting(keyboard, log);
        bool previewActive = daily != null && lastPreview != null && daily.SequenceEqual(lastPreview);
        if (previewActive) daily = beforePreview;
        if (initialization != null && daily == null)
            throw new IOException("无法取得可恢复的日常灯效，初始化测试已停止。请退出其他灯控程序并重新检测。");
        Color[] dailyColors = daily == null ? Array.Empty<Color>() : cache?.DailyColors(daily, log) ?? Array.Empty<Color>();
        bool regular = change.Enabled && initialization == null;
        bool saveDaily = regular && daily != null && daily[2] == 2 && daily[6] <= 8
            && KeyboardWelcomeProtocol.CanPlayDirectly(daily[3]);
        bool restoreDaily = daily != null && (daily[2] == 1 || daily[2] == 2 && KeyboardWelcomeProtocol.CanPlayDirectly(daily[3]));
        bool saveDailyColors = dailyColors.Length > 0;
        if ((initialization != null || IsColdBoot) && colorCount > 0 && dailyColors.Length < colorCount)
            throw new IOException($"缺少可匹配的原日常配色缓存（需要 {colorCount} 色，找到 {dailyColors.Length} 色），为避免覆盖日常配色已停止。");
        log($"日常参数来源 · {(previewActive ? "临时试灯快照" : "键盘回读")} · 缓存配色 {dailyColors.Length} · 保存日常 {saveDaily}");
        bool touched = false;
        bool commitStarted = false;
        bool verified = false;
        bool completed = false;
        string? savedCache = null;
        try
        {
            if (IsColdBoot)
            {
                touched = true;
                CheckColdBootEffect(keyboard, initialization!, log);
                change.VerifyOriginal(read());
            }
            if (cache != null && change.Enabled)
                savedCache = cache.Save(change, palette.Select(c => KeyboardWelcomeProtocol.DeviceColor(c, firmware)).ToArray(),
                    colorCount == 7, backupPath!, log);
            if (!IsColdBoot && palette.Length > 0)
            {
                touched = true;
                KeyboardWelcomeProtocol.SendReport(keyboard, new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 }, "清 08H 通道", log);
                SendColors(keyboard, palette, 9, palette.Length, false, "欢迎模式", log);
            }
            if (change.HasChanges)
            {
                commitStarted = true;
                change.VerifyResult(commit());
            }
            else
            {
                change.VerifyOriginal(read());
                log("NVRAM 参数一致，已复核原值，继续同步 HID");
            }
            verified = true;
            touched = true;
            if (!IsColdBoot && change.Enabled && initialization == null)
                SendWelcomeStore(keyboard, log);
            if (saveDaily)
            {
                if (dailyColors.Length > 0)
                    SendDaily(keyboard, daily!, dailyColors, true, "日常效果存储", log);
                else
                {
                    SendReportFrame(keyboard, daily!, true, "日常效果存储", log);
                    log("日常配色未缓存，保留已有色槽内容。");
                }
                byte[]? dailyResult = KeyboardWelcomeProtocol.ReadLighting(keyboard, log, "日常效果保存");
                EffectStatus = dailyResult != null && dailyResult.Take(8).SequenceEqual(daily!.Take(8))
                    ? "日常灯效参数已恢复。" : "日常灯效保存后回读有差异。";
                log(EffectStatus);
            }
            byte enable = change.Enabled ? (byte)1 : (byte)0;
            byte timeout = change.Enabled ? (byte)4 : (byte)0;
            KeyboardWelcomeProtocol.SendReport(keyboard, new byte[] { 0, 0x1A, 0, enable, timeout, 0, 0, 0, 1 }, "欢迎模式计时", log);
            if (initialization != null) ApplyInitialization(keyboard, initialization, log);
            completed = true;
        }
        catch (Exception ex)
        {
            if (!verified && savedCache != null)
            {
                try
                {
                    if (commitStarted) change.VerifyOriginal(read());
                    cache!.Restore(savedCache, log);
                }
                catch (Exception restoreError) { log($"原值无法复核，缓存恢复中止 · {restoreError.Message}"); }
            }
            if (touched) log("欢迎模式流程中断，部分操作可能已生效。请重新读取再同步。");
            if (verified) throw new IOException("NVRAM 已核对，键盘同步未完成。" + ex.Message, ex);
            throw;
        }
        finally
        {
            if (touched && (!completed || restoreDaily && !saveDaily))
                RestoreLighting(keyboard, daily, dailyColors, false, saveDailyColors, log);
        }
        log("HID 同步后复核 NVRAM");
        var final = read();
        change.VerifyResult(final);
        log("最终回读通过，180 字节及属性一致");
        return final;
    }

    private void CheckColdBootEffect(HidDeviceWin keyboard, byte[] frame, Action<string> log)
    {
        KeyboardWelcomeProtocol.SendReport(keyboard, new byte[] { 0, 8, 1, 0, 0, 0, 0, 0, 0 }, "暂停当前灯效", log);
        KeyboardWelcomeProtocol.SendReport(keyboard, new byte[] { 0, 8, 2, 0, 0, change.Light, 0, 0, 0 }, "唤醒灯效通道", log);
        for (int i = 0; i < 7; i++)
        {
            Color color = palette.Length == 1 ? palette[0] : palette[i];
            if (i < colorCount) SendColor(keyboard, color, i + 1, "临时日常", log);
            SendColor(keyboard, color, i + 9, "临时欢迎模式", log);
        }

        var temporary = (byte[])frame.Clone();
        temporary[8] = 0;
        KeyboardWelcomeProtocol.SendReport(keyboard, temporary, "保存前临时应用", log);
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Thread.Sleep(100);
            var active = KeyboardWelcomeProtocol.ReadLighting(keyboard, log, $"保存前运行参数 {attempt}/3");
            if (active == null || !active.SequenceEqual(temporary)) continue;
            log("保存前运行参数匹配，准备提交欢迎模式设置。");
            return;
        }
        throw new IOException("键盘未确认临时参数，已在提交 NVRAM 和发送保存帧之前停止。");
    }

    // 厂商 Set_Welcome_Effect：色槽 9–15 → {8,3,效果,速度,亮度,8,方向,1}，随后再存日常与计时。
    private void SendWelcomeStore(HidDeviceWin keyboard, Action<string> log)
    {
        (byte effect, byte direction) = KeyboardWelcomeProtocol.ResolveExtendedEffect(change.StoredEffect, change.Direction);
        byte[] frame = { 0, 8, 3, effect, change.Speed, change.Light, 8, direction, 1 };
        KeyboardWelcomeProtocol.SendReport(keyboard, frame, "欢迎模式存储", log);
    }

    private void SendColor(HidDeviceWin keyboard, Color color, int slot, string stage, Action<string> log)    {
        var c = KeyboardWelcomeProtocol.DeviceColor(color, firmware);
        var report = new byte[] { 0, 0x14, 0, (byte)slot, c.R, c.G, c.B, 0, 0 };
        KeyboardWelcomeProtocol.SendReport(keyboard, report, $"{stage}色槽 {slot}", log);
    }

    private void SendColors(HidDeviceWin keyboard, Color[] colors, int first, int count, bool reverse,
        string stage, Action<string> log)
    {
        for (int i = 0; i < count; i++)
        {
            int index = reverse ? count - 1 - i : i;
            Color color = colors.Length == 1 ? colors[0] : colors[index];
            SendColor(keyboard, color, first + index, stage, log);
        }
    }

    private void ApplyInitialization(HidDeviceWin keyboard, byte[] frame, Action<string> log)
    {
        if (!IsColdBoot) SendColors(keyboard, palette, 1, colorCount, false, "初始化", log);
        KeyboardWelcomeProtocol.SendReport(keyboard, frame, "键盘初始化保存", log);
        Thread.Sleep(2000);
        var active = KeyboardWelcomeProtocol.ReadLighting(keyboard, log, "欢迎模式临时效果");
        if (active == null || !active.Take(8).SequenceEqual(frame.Take(8)))
            throw new IOException("初始化保存帧已发送，但运行灯效回读不匹配。");
        EffectStatus = "初始化运行参数匹配，已发送键盘保存帧。";
        log(EffectStatus);
        if (KeyboardWelcomeProtocol.ReadLighting(keyboard, log, "保存后运行灯效") is null)
            throw new IOException("初始化保存后运行参数无法回读。");
    }

    private void SendDaily(HidDeviceWin keyboard, byte[] daily, Color[] colors, bool save, string stage, Action<string> log)
    {
        if (colors.Length > 0) SendColors(keyboard, colors, 1, colors.Length, save, stage, log);
        SendReportFrame(keyboard, daily, save, stage, log);
    }

    private static void SendReportFrame(HidDeviceWin keyboard, byte[] daily, bool save, string stage, Action<string> log)
    {
        byte[] frame = (byte[])daily.Clone();
        frame[8] = (byte)(save ? 1 : 0);
        KeyboardWelcomeProtocol.SendReport(keyboard, frame, stage, log);
    }

    private void RestoreLighting(HidDeviceWin keyboard, byte[]? daily, Color[] colors, bool save, bool persistColors, Action<string> log)
    {
        if (daily == null)
        {
            LightingStatus = "日常灯效回读无效，请在 MRT 重新应用。";
        }
        else
        {
            try
            {
                bool missingPalette = daily[6] != 0 && colors.Length == 0;
                if (missingPalette) log("缺少匹配的日常配色，仅恢复可回读的参数。");
                SendDaily(keyboard, daily, persistColors ? colors : Array.Empty<Color>(), save, "恢复日常灯效", log);
                byte[]? actual = KeyboardWelcomeProtocol.ReadLighting(keyboard, log);
                LightingStatus = actual != null && actual.SequenceEqual(daily)
                    ? "日常灯效参数回读一致。" : "日常灯效恢复待确认。";
                if (missingPalette && initialization != null && colorCount > 0)
                    LightingStatus += "原配色缺少缓存，可在 MRT 重新应用。";
            }
            catch (Exception ex) { LightingStatus = $"日常灯效恢复失败。{ex.Message}"; }
        }
        log(LightingStatus);
    }
}

#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using MROToolkit.Hardware;
using MROToolkit.Hardware.KeyboardWelcome;
using Xunit;
using Xunit.Abstractions;

namespace MROToolkit.Tests;

public class FxProbe(ITestOutputHelper output)
{
    private static readonly byte[] Codes =
    {
        1, 2, 3, 4, 5, 6, 7, 9, 10, 13, 14, 17, 18, 19, 21, 22, 33, 52, 163, 164, 165
    };

    [Fact]
    public void ProbeFirmwareEffects()
    {
        if (Environment.GetEnvironmentVariable("MROTOOLKIT_HID_PROBE") != "1")
        {
            output.WriteLine("SKIP 设置 MROTOOLKIT_HID_PROBE=1 后运行可探测实机固件效果");
            return;
        }
        var log = new List<string>();
        HidDeviceWin keyboard;
        try
        {
            keyboard = KeyboardWelcomeProtocol.FindKeyboard(log.Add);
        }
        catch (Exception ex)
        {
            output.WriteLine("SKIP 无键盘：" + ex.Message);
            return;
        }

        byte? firmware = KeyboardWelcomeProtocol.OpenAndVerify(keyboard, log.Add);
        output.WriteLine($"firmware=0x{firmware:X2} " + string.Join(" | ", log));
        byte[]? before = KeyboardWelcomeProtocol.ReadLighting(keyboard, log.Add, "探针前");
        output.WriteLine("before=" + (before == null ? "无效" : BitConverter.ToString(before)));
        try
        {
            foreach (byte code in Codes)
            {
                output.WriteLine($"{code,3} -> {Apply(keyboard, code, 0, 1, log)}");
            }
            foreach (byte direction in new byte[] { 0x10, 0x11, 0x13, 0x20, 0x21 })
            {
                output.WriteLine($"  3+0x{direction:X2} -> {Apply(keyboard, 3, direction, 1, log)}");
            }
            foreach (byte colorIndex in new byte[] { 0, 8 })
            {
                output.WriteLine($" 14/index{colorIndex} -> {Apply(keyboard, 14, 0, colorIndex, log)}");
            }
        }
        finally
        {
            if (before != null)
            {
                keyboard.SetFeature(before);
                output.WriteLine("restored");
            }
        }
    }

    private static string Apply(HidDeviceWin keyboard, byte effect, byte direction, byte colorIndex, List<string> log)
    {
        keyboard.SetFeature(new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 });
        if (colorIndex == 8)
        {
            for (byte slot = 1; slot <= 7; slot++)
            {
                keyboard.SetFeature(new byte[] { 0, 0x14, 0, slot, 255, (byte)(slot * 36), 0, 0, 0 });
            }
        }
        keyboard.SetFeature(new byte[] { 0, 8, 2, effect, 5, 36, colorIndex, direction, 0 });
        Thread.Sleep(180);
        log.Clear();
        byte[]? reading = KeyboardWelcomeProtocol.ReadLighting(keyboard, log.Add, $"探针 {effect}");
        if (reading == null) return "回读无效 · " + string.Join(" | ", log);
        return $"echo={reading[3],3} dir=0x{reading[7]:X2} idx={reading[6]} speed={reading[4]} light={reading[5]}";
    }
}

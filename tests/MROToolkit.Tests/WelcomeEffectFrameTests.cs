using MROToolkit.Contracts;
using MROToolkit.Hardware.KeyboardWelcome;
using System.Drawing;
using System.Linq;
using Xunit;

namespace MROToolkit.Tests;

public class WelcomeEffectFrameTests
{
    [Fact]
    public void LightingFrame_WelcomeIndexByColorCount()
    {
        Assert.Equal(new byte[] { 0, 8, 2, 3, 5, 36, 0, 1, 1 },
            KeyboardWelcomeProtocol.LightingFrame(3, 5, 36, 1, 0, true, welcome: true));
        Assert.Equal(new byte[] { 0, 8, 2, 3, 5, 36, 9, 1, 1 },
            KeyboardWelcomeProtocol.LightingFrame(3, 5, 36, 1, 1, true, welcome: true));
        Assert.Equal(new byte[] { 0, 8, 2, 3, 5, 36, 8, 1, 1 },
            KeyboardWelcomeProtocol.LightingFrame(3, 5, 36, 1, 7, true, welcome: true));
    }

    [Theory]
    [InlineData(0xA4, 1, 0x13)]
    [InlineData(0xA4, 2, 0x13)]
    [InlineData(0xA5, 1, 0x21)]
    [InlineData(0xA5, 2, 0x20)]
    public void LightingFrame_ExtendedEffectsUseWaveCommand(byte effect, byte direction, byte directionByte)
    {
        byte[] frame = KeyboardWelcomeProtocol.LightingFrame(effect, 5, 36, direction, 7, false, welcome: true);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal(directionByte, frame[7]);
    }

    [Fact]
    public void BuildPreview_SevenSlotsThenEffectFrame()
    {
        Color[] colors = Enumerable.Range(0, 7).Select(i => Color.FromArgb(255, i, i, i)).ToArray();

        var reports = KeyboardWelcomeProtocol.BuildPreview(3, 5, 36, 1, 8, colors);

        Assert.Equal(8, reports.Count);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 0, 0, 0, 0, 0 }, reports[0]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 7, 6, 6, 6, 0, 0 }, reports[6]);
        Assert.Equal(new byte[] { 0, 8, 2, 3, 5, 36, 8, 1, 0 }, reports[7]);
    }
}

public class FirmwareFrameTests
{
    private static int Mode(int code) => HidStreamerEffects.FirmwareBase + code;

    // 方向字节以 50GCUService LM_ITE_RGB.cs 为基准：163/165 随方向，164 固定。
    [Theory]
    [InlineData(163, false, 0x10)]
    [InlineData(163, true, 0x11)]
    [InlineData(164, false, 0x13)]
    [InlineData(164, true, 0x13)]
    [InlineData(165, false, 0x21)]
    [InlineData(165, true, 0x20)]
    [InlineData(3, false, 1)]
    [InlineData(3, true, 2)]
    public void DirectionBytesMatchOfficial(int code, bool reverse, int directionByte)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, reverse);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)directionByte, frame[7]);
    }

    [Fact]
    public void BrightnessIsPassthroughZeroToHundred()
    {
        // B4 未定：MRO 侧 0–100 直传，官方与 Linux 的 0–50 只是调用方量程。
        Assert.Equal((byte)50, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, 50, 5, false)[5]);
        Assert.Equal((byte)100, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, 100, 5, false)[5]);
        Assert.Equal((byte)100, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, 150, 5, false)[5]);
        Assert.Equal((byte)0, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, -5, 5, false)[5]);
    }

    [Theory]
    [InlineData(1, 10)]
    [InlineData(5, 6)]
    [InlineData(10, 1)]
    [InlineData(0, 10)]
    [InlineData(11, 1)]
    public void SpeedIsInvertedAndClamped(int speed, int expected)
    {
        Assert.Equal((byte)expected, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, 100, speed, false)[4]);
    }

    [Fact]
    public void ColorfulWaveNeedsFirmware20()
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(52), 0x20, 100, 5, false);

        Assert.Equal((byte)34, frame[3]);
        Assert.Equal((byte)7, frame[6]);
        Assert.Throws<System.InvalidOperationException>(
            () => HidStreamerEffects.FirmwareFrame(Mode(52), 0x12, 100, 5, false));
    }
}

using MROToolkit.Contracts;
using Xunit;

namespace MROToolkit.Tests;

public class FirmwareFrameTests
{
    private static int Mode(int code) => HidStreamerEffects.FirmwareBase + code;

    [Theory]
    [InlineData(163, false, 0x10)]
    [InlineData(163, true, 0x11)]
    [InlineData(164, false, 0x13)]
    [InlineData(164, true, 0x13)]
    [InlineData(165, false, 0x21)]
    [InlineData(165, true, 0x20)]
    [InlineData(3, false, 1)]
    [InlineData(3, true, 2)]
    public void FirmwareDirectionBytesMatchEffect(int code, bool reverse, int directionByte)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, reverse, supportsExtendedWaves: true);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)directionByte, frame[7]);
    }

    [Theory]
    [InlineData(163)]
    [InlineData(164)]
    [InlineData(165)]
    public void UnsupportedExtendedWaveFallsBackToWave(int code)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, true, supportsExtendedWaves: false);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)2, frame[7]);
    }

    [Fact]
    public void BrightnessIsPassthroughZeroToHundred()
    {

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

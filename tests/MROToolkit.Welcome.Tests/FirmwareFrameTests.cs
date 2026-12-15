using MROToolkit.Contracts;
using Xunit;

namespace MROToolkit.Tests;

public class FirmwareFrameTests
{
    private static int Mode(int code) => HidStreamerEffects.FirmwareBase + code;

    [Theory]
    [InlineData(163, 1, 0x10)]
    [InlineData(163, 2, 0x11)]
    [InlineData(164, 1, 0x13)]
    [InlineData(164, 2, 0x13)]
    [InlineData(165, 1, 0x21)]
    [InlineData(165, 2, 0x20)]
    [InlineData(3, 1, 1)]
    [InlineData(3, 2, 2)]
    [InlineData(3, 3, 3)]
    [InlineData(3, 4, 4)]
    public void DirectionBytesMatchEffect(int code, int direction, int directionByte)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, direction, supportsExtendedWaves: true);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)directionByte, frame[7]);
    }

    [Theory]
    [InlineData(4, 0, 0)]
    [InlineData(4, 1, 1)]
    [InlineData(6, 0, 0)]
    [InlineData(6, 1, 1)]
    [InlineData(17, 0, 0)]
    [InlineData(17, 1, 1)]
    public void EventDirectionStaysBinary(int code, int direction, int expected)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, direction);

        Assert.Equal((byte)expected, frame[7]);
    }

    [Theory]
    [InlineData(163)]
    [InlineData(164)]
    [InlineData(165)]
    public void UnsupportedExtendedWaveFallsBackToWave(int code)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 100, 5, 2, supportsExtendedWaves: false);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)2, frame[7]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(50, 25)]
    [InlineData(99, 50)]
    [InlineData(100, 50)]
    [InlineData(150, 50)]
    [InlineData(-5, 0)]
    public void BrightnessMapsToFiftyScale(int brightness, int expected)
    {
        Assert.Equal((byte)expected, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, brightness, 5, 1)[5]);
    }

    [Theory]
    [InlineData(0, 7)]
    [InlineData(1, 7)]
    [InlineData(3, 7)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    [InlineData(7, 3)]
    [InlineData(9, 3)]
    [InlineData(10, 1)]
    [InlineData(11, 1)]
    public void SpeedMapsToFourLevels(int speed, int expected)
    {
        Assert.Equal((byte)expected, HidStreamerEffects.FirmwareFrame(Mode(3), 0x20, 50, speed, 1)[4]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(21)]
    public void ColorIndexIsAlwaysEight(int code)
    {
        Assert.Equal((byte)8, HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 50, 5, 1)[6]);
    }

    [Fact]
    public void SpeedAndBrightnessRoundTripFavorsDefaults()
    {
        Assert.Equal(5, HidStreamerEffects.SpeedFromByte(HidStreamerEffects.SpeedByte(5)));
        Assert.Equal(10, HidStreamerEffects.SpeedFromByte(HidStreamerEffects.SpeedByte(10)));
        Assert.Equal(100, HidStreamerEffects.BrightnessFromByte(HidStreamerEffects.BrightnessByte(100)));
        Assert.Equal(50, HidStreamerEffects.BrightnessFromByte(HidStreamerEffects.BrightnessByte(50)));
    }

    [Fact]
    public void ColorfulWaveNeedsFirmware20()
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(52), 0x20, 100, 5, 0);

        Assert.Equal((byte)34, frame[3]);
        Assert.Equal((byte)7, frame[6]);
        Assert.Throws<System.InvalidOperationException>(
            () => HidStreamerEffects.FirmwareFrame(Mode(52), 0x12, 100, 5, 0));
    }
}

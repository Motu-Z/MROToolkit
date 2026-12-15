using System;
using System.Linq;
using MROToolkit.Contracts;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

public class FirmwareFrameTests
{
    private static int Mode(int code) => HidStreamerEffects.FirmwareBase + code;

    [Theory]
    [InlineData(3, 1, 1)]
    [InlineData(3, 2, 2)]
    [InlineData(3, 3, 3)]
    [InlineData(3, 4, 4)]
    [InlineData(9, 1, 1)]
    [InlineData(9, 4, 4)]
    public void DirectionBytesMatchEffect(int code, int direction, int directionByte)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 100, 5, direction);

        Assert.Equal((byte)code, frame[3]);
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
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 100, 5, direction);

        Assert.Equal((byte)expected, frame[7]);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(22)]
    [InlineData(33)]
    [InlineData(52)]
    [InlineData(163)]
    [InlineData(164)]
    [InlineData(165)]
    public void RetiredCodeFallsBackToWave(int code)
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(Mode(code), 100, 5, 2);

        Assert.Equal((byte)3, frame[3]);
        Assert.Equal((byte)8, frame[6]);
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
        Assert.Equal((byte)expected, HidStreamerEffects.FirmwareFrame(Mode(3), brightness, 5, 1)[5]);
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
        Assert.Equal((byte)expected, HidStreamerEffects.FirmwareFrame(Mode(3), 50, speed, 1)[4]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(21)]
    public void ColorIndexIsAlwaysEight(int code)
    {
        Assert.Equal((byte)8, HidStreamerEffects.FirmwareFrame(Mode(code), 50, 5, 1)[6]);
    }

    [Fact]
    public void SpeedAndBrightnessRoundTripFavorsDefaults()
    {
        Assert.Equal(5, HidStreamerEffects.SpeedFromByte(HidStreamerEffects.SpeedByte(5)));
        Assert.Equal(10, HidStreamerEffects.SpeedFromByte(HidStreamerEffects.SpeedByte(10)));
        Assert.Equal(100, HidStreamerEffects.BrightnessFromByte(HidStreamerEffects.BrightnessByte(100)));
        Assert.Equal(50, HidStreamerEffects.BrightnessFromByte(HidStreamerEffects.BrightnessByte(50)));
    }

    // 自定义逐键画面（eff=51）：sp=0、idx=0、dir=0，亮度 0..50，保存位可选。
    [Fact]
    public void CustomFrameUsesZeroSpeedAndIndex()
    {
        byte[] frame = HidStreamerEffects.FirmwareFrame(FirmwareProtocol.CustomFrameMode, 80, 7, 3);
        Assert.Equal(new byte[] { 0, 8, 2, 51, 0, 40, 0, 0, 0 }, frame);

        byte[] saved = HidStreamerEffects.FirmwareFrame(FirmwareProtocol.CustomFrameMode, 100, 1, 0, persist: true);
        Assert.Equal(new byte[] { 0, 8, 2, 51, 0, 50, 0, 0, 1 }, saved);
    }

    // 写序：初始化（Feature + 64B 零 OUT）→ 启用帧 → 帧特征 → 8×64B 帧分块。
    [Fact]
    public void CustomFrameSetWritesInitEnableFeatureAndEightChunks()
    {
        var frame = new byte[512];
        frame[21] = 0xAA;
        frame[22] = 0xBB;
        frame[23] = 0xCC;
        frame[511] = 0x7F;

        FirmwareFrameSet set = FirmwareFrameSet.BuildCustom(frame, 100, persist: true);

        Assert.Equal(12, set.Writes.Count);
        Assert.False(set.Writes[0].Output);
        Assert.Equal(new byte[] { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 }, set.Writes[0].Data);
        Assert.True(set.Writes[1].Output);
        Assert.Equal(65, set.Writes[1].Data.Length);
        Assert.All(set.Writes[1].Data, b => Assert.Equal(0, b));
        Assert.Equal(new byte[] { 0, 8, 2, 51, 0, 50, 0, 0, 1 }, set.Writes[2].Data);
        Assert.Equal(new byte[] { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 }, set.Writes[3].Data);
        Assert.All(set.Writes.Skip(4), write =>
        {
            Assert.True(write.Output);
            Assert.Equal(65, write.Data.Length);
            Assert.Equal(0, write.Data[0]);
        });
        Assert.Equal((byte)0xAA, set.Writes[4].Data[22]);
        Assert.Equal((byte)0xBB, set.Writes[4].Data[23]);
        Assert.Equal((byte)0xCC, set.Writes[4].Data[24]);
        Assert.Equal((byte)0x7F, set.Writes[11].Data[64]);
        Assert.Equal(set.Writes[2].Data, set.EffectFrame);
        Assert.Equal(FirmwareProtocol.CustomFrameMode, set.Mode);

        FirmwareFrameSet preview = FirmwareFrameSet.BuildCustom(frame, 100, persist: false);
        Assert.Equal(0, preview.Writes[2].Data[8]);
        Assert.Throws<ArgumentException>(() => FirmwareFrameSet.BuildCustom(new byte[511], 100, false));
        Assert.Throws<ArgumentException>(() => FirmwareFrameSet.Build(Mode(51), 0x20, 100, 5, 0, null, false));
    }
}

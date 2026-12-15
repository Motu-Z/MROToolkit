using System;
using System.Drawing;
using System.Linq;
using MROToolkit.Contracts;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

public class FirmwareArchiveTests
{
    private static FirmwareArchive Archive(int code, params Color[] colors) => new()
    {
        Mode = 1000 + code,
        Speed = 5,
        Brightness = 50,
        Colors = colors.Length == 0 ? FirmwareArchive.DefaultColors : colors
    };

    // 写序：初始化（Feature + 64B 零 OUT）→ 色槽 7→1 → 效果帧。
    [Fact]
    public void PaletteArchive_WritesInitSlotsAndStoreFrame()
    {
        FirmwareFrameSet set = FirmwareFrameSet.FromArchive(Archive(14), 0x20, persist: true);

        Assert.Equal(10, set.Writes.Count);
        Assert.False(set.Writes[0].Output);
        Assert.Equal(new byte[] { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 }, set.Writes[0].Data);
        Assert.True(set.Writes[1].Output);
        Assert.Equal(65, set.Writes[1].Data.Length);
        Assert.All(set.Writes[1].Data, b => Assert.Equal(0, b));
        Assert.Equal(new byte[] { 0, 0x14, 0, 7, 255, 0, 255, 0, 1 }, set.Writes[2].Data);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 255, 0, 0, 0, 1 }, set.Writes[8].Data);
        Assert.Equal(new byte[] { 0, 8, 2, 14, 5, 25, 8, 0, 1 }, set.Writes[9].Data);
    }

    [Fact]
    public void SingleColorArchive_FillsSevenSameColorSlots()
    {
        FirmwareFrameSet set = FirmwareFrameSet.FromArchive(Archive(1, Color.FromArgb(0, 255, 0)), null, persist: true);

        Assert.Equal(10, set.Writes.Count);
        Assert.Equal(new byte[] { 0, 0x14, 0, 7, 0, 255, 0, 0, 1 }, set.Writes[2].Data);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 0, 255, 0, 0, 1 }, set.Writes[8].Data);
        Assert.Equal(new byte[] { 0, 8, 2, 1, 5, 25, 8, 0, 1 }, set.Writes[9].Data);
    }

    [Fact]
    public void NoColorArchive_WritesInitAndEffectFrameOnly()
    {
        FirmwareFrameSet set = FirmwareFrameSet.FromArchive(Archive(5), null, persist: true);

        Assert.Equal(3, set.Writes.Count);
        Assert.Equal(new byte[] { 0, 8, 2, 5, 5, 25, 8, 0, 1 }, set.Writes[2].Data);
    }

    // 预览与退出交还不能写闪存：保存位恒为 0。
    [Fact]
    public void PreviewArchive_NeverSetsSaveByte()
    {
        FirmwareFrameSet set = FirmwareFrameSet.FromArchive(Archive(14), null, persist: false);

        Assert.All(set.Writes, write => Assert.Equal(0, write.Data[^1]));
    }

    [Fact]
    public void WaveDirectionRoundTripsThroughSlots()
    {
        var archive = new FirmwareArchive { Mode = 1003, Direction = 4, Speed = 7, Brightness = 80 };
        FirmwareFrameSet set = FirmwareFrameSet.FromArchive(archive, 0x20, persist: false);

        Assert.Equal((byte)4, set.EffectFrame[7]);
        Assert.Equal((byte)3, set.EffectFrame[4]);
        Assert.Equal((byte)40, set.EffectFrame[5]);
    }

    [Theory]
    [InlineData(1007)]
    [InlineData(1018)]
    [InlineData(1051)]
    [InlineData(5)]
    [InlineData(0)]
    public void RetiredCustomOrLocalModeIsRejected(int mode)
    {
        var archive = new FirmwareArchive { Mode = mode };

        Assert.Null(FirmwareArchive.Resolve(archive));
        Assert.Throws<ArgumentException>(() => FirmwareFrameSet.FromArchive(archive, 0x20, persist: true));
        Assert.Equal(1003, HidStreamerEffects.ResolveArchiveMode(mode, perKeyHid: true));
    }

    [Fact]
    public void ResolveNormalizesDirectionColorsAndClamps()
    {
        var archive = new FirmwareArchive
        {
            Mode = 1003,
            Direction = 9,
            Speed = 99,
            Brightness = 200,
            Colors = new[] { Color.FromArgb(10, 20, 30) }
        };

        FirmwareArchive valid = FirmwareArchive.Resolve(archive);

        Assert.NotNull(valid);
        Assert.Equal(1, valid.Direction);
        Assert.Equal(10, valid.Speed);
        Assert.Equal(100, valid.Brightness);
        Assert.Equal(7, valid.Colors.Length);
        Assert.Equal(Color.FromArgb(10, 20, 30).ToArgb(), valid.Colors[0].ToArgb());
        Assert.Equal(FirmwareArchive.DefaultColors[1].ToArgb(), valid.Colors[1].ToArgb());
    }

    [Fact]
    public void VisibleFirmwareListOnlyContainsVerifiedCodes()
    {
        var visible = new[] { 1, 2, 3, 4, 5, 6, 7, 9, 10, 14, 17, 18, 19, 21, 22, 33, 51, 52, 163, 164, 165 }
            .Where(code => HidStreamerEffects.IsFirmwareAllowed(1000 + code, perKeyHid: true))
            .ToArray();

        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 9, 10, 14, 17, 21, 51 }, visible);

        var singleZone = new[] { 1, 2, 3, 51 }
            .Where(code => HidStreamerEffects.IsFirmwareAllowed(1000 + code, perKeyHid: false))
            .ToArray();
        Assert.Equal(new[] { 1, 2, 3 }, singleZone);
    }
}

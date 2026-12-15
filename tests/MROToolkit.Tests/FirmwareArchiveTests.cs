using System.Drawing;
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

    // 存档帧序：清 08H → 色槽（保存位 1）→ 效果帧（保存位 1）。
    [Fact]
    public void PaletteArchive_WritesSevenSlotsAndStoreFrame()
    {
        byte[][] frames = FirmwareArchive.BuildFrames(Archive(14), 0x20, persist: true);

        Assert.Equal(9, frames.Length);
        Assert.Equal(new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 }, frames[0]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 255, 0, 0, 0, 1 }, frames[1]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 7, 255, 0, 255, 0, 1 }, frames[7]);
        Assert.Equal(new byte[] { 0, 8, 2, 14, 6, 50, 8, 0, 1 }, frames[8]);
    }

    [Fact]
    public void SingleColorArchive_WritesOneSlot()
    {
        byte[][] frames = FirmwareArchive.BuildFrames(Archive(1, Color.FromArgb(0, 255, 0)), null, persist: true);

        Assert.Equal(3, frames.Length);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 0, 255, 0, 0, 1 }, frames[1]);
        Assert.Equal(new byte[] { 0, 8, 2, 1, 6, 50, 1, 0, 1 }, frames[2]);
    }

    [Fact]
    public void NoColorArchive_WritesEffectFrameOnly()
    {
        byte[][] frames = FirmwareArchive.BuildFrames(Archive(5), null, persist: true);

        Assert.Equal(2, frames.Length);
        Assert.Equal(new byte[] { 0, 8, 2, 5, 6, 50, 0, 0, 1 }, frames[1]);
    }

    // 预览与退出交还不能写闪存：保存位恒为 0。
    [Fact]
    public void PreviewArchive_NeverSetsSaveByte()
    {
        byte[][] frames = FirmwareArchive.BuildFrames(Archive(14), null, persist: false);

        Assert.All(frames, frame => Assert.Equal(0, frame[8]));
    }
}

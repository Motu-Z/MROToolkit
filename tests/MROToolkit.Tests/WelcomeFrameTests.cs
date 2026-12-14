using MROToolkit.Hardware.KeyboardWelcome;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MROToolkit.Tests;

public class WelcomeFrameTests
{
    // 对应 linux/keyboardd/usb/welcome_test.go 的 WelcomeEffect{3,5,36,1,[{0,255,0},{1,2,3}]}。
    private static readonly (byte R, byte G, byte B)[] LinuxSlots = { (0, 255, 0), (1, 2, 3) };

    [Fact]
    public void FirmwareWelcomeFrames_MatchLinuxSequence()
    {
        byte[][] frames = KeyboardWelcomeProtocol.FirmwareWelcomeFrames(3, 5, 36, 1, LinuxSlots);

        Assert.Equal(4, frames.Length);
        Assert.Equal(new byte[] { 0, 0x14, 0, 1, 0, 255, 0, 0, 1 }, frames[0]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 2, 1, 2, 3, 0, 1 }, frames[1]);
        Assert.Equal(new byte[] { 0, 8, 3, 3, 5, 36, 1, 1, 1 }, frames[2]);
        Assert.Equal(new byte[] { 0, 0x1A, 0, 1, 4, 0, 0, 0, 1 }, frames[3]);
    }

    [Fact]
    public void FirmwareWelcomeFrames_CapSlotsAtSeven()
    {
        byte[][] frames = KeyboardWelcomeProtocol.FirmwareWelcomeFrames(3, 5, 36, 1, new (byte, byte, byte)[9]);

        Assert.Equal(9, frames.Length);
        Assert.Equal((byte)7, frames[6][3]);
        Assert.Equal((byte)3, frames[7][2]);
        Assert.Equal((byte)0x1A, frames[8][1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void WriteFrames_StopsAtFirstFailure(int failAt)
    {
        byte[][] frames = KeyboardWelcomeProtocol.FirmwareWelcomeFrames(3, 5, 36, 1, LinuxSlots);
        var sent = new List<byte[]>();
        var logs = new List<string>();

        int written = KeyboardWelcomeProtocol.WriteFrames(frames, frame =>
        {
            if (sent.Count == failAt) return false;
            sent.Add(frame);
            return true;
        }, logs.Add);

        Assert.Equal(failAt, written);
        Assert.Equal(frames.Take(failAt).ToArray(), sent.ToArray());
        Assert.Equal(failAt < frames.Length ? 1 : 0, logs.Count);
    }

    // 厂商 ILM_RGBKB_SetEffectALL(Welcome) → Set_Welcome_Effect：清 08H、色槽 9-15、索引 8、保存位 1。
    [Fact]
    public void WelcomeStoreFrames_MatchVendorSequence()
    {
        var slots = new (byte R, byte G, byte B)[7];
        for (int i = 0; i < 7; i++) slots[i] = ((byte)(i + 1), 0, 0);

        byte[][] frames = KeyboardWelcomeProtocol.WelcomeStoreFrames(9, 5, 36, 1, slots);

        Assert.Equal(10, frames.Length);
        Assert.Equal(new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 }, frames[0]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 9, 1, 0, 0, 0, 0 }, frames[1]);
        Assert.Equal(new byte[] { 0, 0x14, 0, 15, 7, 0, 0, 0, 0 }, frames[7]);
        Assert.Equal(new byte[] { 0, 8, 3, 9, 5, 36, 8, 1, 1 }, frames[8]);
        Assert.Equal(new byte[] { 0, 0x1A, 0, 1, 4, 0, 0, 0, 1 }, frames[9]);
    }
}

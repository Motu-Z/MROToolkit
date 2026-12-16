using System.Linq;
using MROToolkit.Contracts;
using Xunit;

namespace MROToolkit.Tests;

public class PersistFrameTests
{
    private static byte[] Frame(bool persist) => HidStreamerEffects.FirmwareFrame(1000 + 3, 80, 5, 2, persist: persist);

    [Fact]
    public void FirmwareFrameSaveByteFollowsPersistAndKeepsProtocolBytes()
    {
        Assert.Equal(0, Frame(false)[8]);
        Assert.Equal(1, Frame(true)[8]);
        Assert.Equal(Frame(false).Take(8), Frame(true).Take(8));
    }
}

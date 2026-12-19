using MROToolkit.Hardware.KeyboardWelcome;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MROToolkit.Tests;

public class WriteFramesTests
{
    private static readonly byte[][] Frames =
    {
        new byte[] { 0, 0x14, 0, 1, 0, 255, 0, 0, 1 },
        new byte[] { 0, 0x14, 0, 2, 1, 2, 3, 0, 1 },
        new byte[] { 0, 8, 3, 3, 5, 36, 1, 1, 1 },
        new byte[] { 0, 0x1A, 0, 1, 4, 0, 0, 0, 1 }
    };

    [Fact]
    public void WriteFrames_StopsAtFirstFailure()
    {
        TestTable.Run("WriteFrames", new[] { 0, 1, 2, 3, 4 }, failAt =>
        {
            var sent = new List<byte[]>();
            var logs = new List<string>();

            int written = KeyboardWelcomeProtocol.WriteFrames(Frames, frame =>
            {
                if (sent.Count == failAt) return false;
                sent.Add(frame);
                return true;
            }, logs.Add);

            Assert.Equal(failAt, written);
            Assert.Equal(Frames.Take(failAt).ToArray(), sent.ToArray());
            Assert.Equal(failAt < Frames.Length ? 1 : 0, logs.Count);
        });
    }
}

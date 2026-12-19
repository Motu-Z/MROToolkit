using System;
using System.Collections.Generic;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

/// <summary>
/// 直接调用生产代码的 <see cref="EmdoorEwmiProtocol" />，不复制实现。
/// </summary>
public class EmdoorEwmiProtocolTests
{
    [Fact]
    public void BuildRequestPlacesGroupCommandArgumentAndZeroFills()
    {
        byte[] request = EmdoorEwmiProtocol.BuildRequest(
            EmdoorEwmiGroup.Sensor, EmdoorEwmiCommand.SensorGetFanRpm, 1);

        Assert.Equal(EmdoorEwmi.RequestSize, request.Length);
        Assert.Equal((byte)EmdoorEwmiGroup.Sensor, request[0]);
        Assert.Equal((byte)EmdoorEwmiCommand.SensorGetFanRpm, request[1]);
        Assert.Equal(1, request[2]);
        for (int index = 3; index < request.Length; index++)
        {
            Assert.Equal(0, request[index]);
        }
    }

    [Fact]
    public void BuildRequestDoesNotShareBufferBetweenCalls()
    {
        byte[] first = EmdoorEwmiProtocol.BuildRequest(
            EmdoorEwmiGroup.Control, EmdoorEwmiCommand.ControlGetWinKey, 0);
        byte[] second = EmdoorEwmiProtocol.BuildRequest(
            EmdoorEwmiGroup.Control, EmdoorEwmiCommand.ControlGetFnKey, 1);

        Assert.NotSame(first, second);
        Assert.Equal((byte)EmdoorEwmiCommand.ControlGetWinKey, first[1]);
        Assert.Equal((byte)EmdoorEwmiCommand.ControlGetFnKey, second[1]);
    }

    [Fact]
    public void ParseReplyRejectsNullAndEmptyOutput()
    {
        Assert.False(EmdoorEwmiProtocol.TryParseReply(null, out _, out EmdoorEwmiParseOutcome nullOutcome, out _));
        Assert.Equal(EmdoorEwmiParseOutcome.Empty, nullOutcome);

        Assert.False(EmdoorEwmiProtocol.TryParseReply(Array.Empty<byte>(), out _, out EmdoorEwmiParseOutcome emptyOutcome, out _));
        Assert.Equal(EmdoorEwmiParseOutcome.Empty, emptyOutcome);
    }

    [Fact]
    public void ParseReplyRejectsTruncatedOutput()
    {
        Assert.False(EmdoorEwmiProtocol.TryParseReply(new byte[] { 0 }, out _, out EmdoorEwmiParseOutcome outcome, out string detail));
        Assert.Equal(EmdoorEwmiParseOutcome.Truncated, outcome);
        Assert.NotEqual("", detail);
    }

    [Fact]
    public void ParseReplyRejectsNonZeroStatus()
    {
        byte[] output = { 1, 0x2A };
        Assert.False(EmdoorEwmiProtocol.TryParseReply(output, out EmdoorEwmiReply reply,
            out EmdoorEwmiParseOutcome outcome, out _));
        Assert.Equal(EmdoorEwmiParseOutcome.FirmwareStatus, outcome);
        Assert.Equal(1, reply.Status);
        Assert.False(reply.Ok);
    }

    [Fact]
    public void ParseReplySplitsStatusFromPayload()
    {
        byte[] output = { 0, 0x11, 0x22, 0x33 };
        Assert.True(EmdoorEwmiProtocol.TryParseReply(output, out EmdoorEwmiReply reply,
            out EmdoorEwmiParseOutcome outcome, out _));
        Assert.Equal(EmdoorEwmiParseOutcome.Ok, outcome);
        Assert.True(reply.Ok);
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, reply.Data);
    }

    [Fact]
    public void ParseReplyAcceptsFullLengthContract()
    {
        byte[] output = new byte[256];
        output[0] = 0;
        output[1] = 0x07;
        Assert.True(EmdoorEwmiProtocol.TryParseReply(output, out EmdoorEwmiReply reply, out _, out _));
        Assert.Equal(255, reply.Data.Length);
        Assert.Equal(7, reply.Byte(0));
    }

    [Fact]
    public void ReadByteRejectsStatusOnlyOutput()
    {
        Assert.False(EmdoorEwmiProtocol.TryReadByte(new byte[] { 0 }, out _, out _));
    }

    [Fact]
    public void ReadByteReturnsFirstPayloadByte()
    {
        Assert.True(EmdoorEwmiProtocol.TryReadByte(new byte[] { 0, 2 }, out byte value, out _));
        Assert.Equal(2, value);
    }

    [Fact]
    public void ReadUInt16DecodesLittleEndianRpm()
    {
        Assert.True(EmdoorEwmiProtocol.TryReadUInt16(new byte[] { 0, 0x60, 0x09 }, out ushort rpm, out _));
        Assert.Equal(0x0960, rpm);
    }

    [Fact]
    public void ReadUInt16RejectsTruncatedPayload()
    {
        Assert.False(EmdoorEwmiProtocol.TryReadUInt16(new byte[] { 0, 0x60 }, out _, out string detail));
        Assert.NotEqual("", detail);
    }

    [Fact]
    public void ReadUInt16RejectsNonZeroStatus()
    {
        Assert.False(EmdoorEwmiProtocol.TryReadUInt16(new byte[] { 1, 0x60, 0x09 }, out _, out _));
    }

    [Fact]
    public void NormalizeFanRpmRejectsUnknownSentinelButKeepsZero()
    {
        Assert.True(EmdoorEwmiProtocol.TryNormalizeFanRpm(0, out int stopped, out _));
        Assert.Equal(0, stopped);
        Assert.True(EmdoorEwmiProtocol.TryNormalizeFanRpm(2400, out int running, out _));
        Assert.Equal(2400, running);
        Assert.False(EmdoorEwmiProtocol.TryNormalizeFanRpm(0xFFFF, out int unknown, out string detail));
        Assert.Equal(-1, unknown);
        Assert.NotEqual("", detail);
    }

    [Fact]
    public void ReadVersionAcceptsExpectedProtocolVersion()
    {
        Assert.True(EmdoorEwmiProtocol.TryReadVersion(new byte[] { 0, 1, 0, 1, 0 }, out string version, out _));
        Assert.Equal("1.0.1.0", version);
    }

    [Fact]
    public void ReadVersionFormatsBytesAsDottedNumbers()
    {
        Assert.True(EmdoorEwmiProtocol.TryReadVersion(new byte[] { 0, 1, 0, 1, 0 }, out string version, out _));
        Assert.DoesNotContain("Byte", version);
        Assert.Equal(new[] { "1", "0", "1", "0" }, version.Split('.'));
    }

    [Theory]
    [InlineData(new byte[] { 0, 2, 0, 1, 0 })]
    [InlineData(new byte[] { 0, 1, 0, 1, 1 })]
    [InlineData(new byte[] { 0, 1, 1, 1, 0 })]
    public void ReadVersionRejectsMismatchedProtocolVersion(byte[] output)
    {
        Assert.False(EmdoorEwmiProtocol.TryReadVersion(output, out string version, out string detail));
        Assert.Equal("", version);
        Assert.Contains("版本", detail);
    }

    [Fact]
    public void ReadVersionRejectsTruncatedPayload()
    {
        Assert.False(EmdoorEwmiProtocol.TryReadVersion(new byte[] { 0, 1, 0 }, out _, out _));
    }

    [Fact]
    public void ReadVersionRejectsNonZeroStatus()
    {
        Assert.False(EmdoorEwmiProtocol.TryReadVersion(new byte[] { 1, 1, 0, 1, 0 }, out _, out _));
    }

    [Theory]
    [InlineData(1, (byte)EmdoorEwmiPerformanceMode.Balanced)]
    [InlineData(2, (byte)EmdoorEwmiPerformanceMode.Performance)]
    public void ParsePerformanceModeAcceptsTwoTiers(byte raw, byte expected)
    {
        Assert.True(EmdoorEwmiProtocol.TryParsePerformanceMode(raw, out EmdoorEwmiPerformanceMode mode, out _));
        Assert.Equal(expected, (byte)mode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(255)]
    public void ParsePerformanceModeRejectsUnknownRawValues(byte raw)
    {
        Assert.False(EmdoorEwmiProtocol.TryParsePerformanceMode(raw, out EmdoorEwmiPerformanceMode mode, out string detail));
        Assert.Equal(EmdoorEwmiPerformanceMode.Unknown, mode);
        Assert.NotEqual("", detail);
    }

    [Fact]
    public void BinarySwitchSampleDecodesZeroAndOne()
    {
        Assert.Equal(true, new EmdoorEwmiSwitchSample(EmdoorEwmiSwitch.WinKey, 1, "").AsBoolean);
        Assert.Equal(false, new EmdoorEwmiSwitchSample(EmdoorEwmiSwitch.WinKey, 0, "").AsBoolean);
    }

    [Fact]
    public void CopilotSampleKeepsRawValueWithoutBoolean()
    {
        EmdoorEwmiSwitchSample sample = new(EmdoorEwmiSwitch.CopilotKey, 4, "");
        Assert.Null(sample.AsBoolean);
        Assert.Equal(4, sample.Raw);
    }

    [Fact]
    public void FailedSwitchSampleHasNoBoolean()
    {
        Assert.Null(new EmdoorEwmiSwitchSample(EmdoorEwmiSwitch.FnKey, 0, "读取失败").AsBoolean);
    }

    [Fact]
    public void SnapshotReportsMissingItemsWithoutThrowing()
    {
        EmdoorEwmiSnapshot snapshot = new(
            0,
            "1.0.1.0",
            "OemWMIMethod.InstanceName='ACPI\\PNP0C14\\HWMI_0'",
            EmdoorEwmiPerformanceMode.Unknown,
            "未知性能档原始值 9",
            new List<EmdoorEwmiFanReading>
            {
                new(0, 2400, ""),
                new(1, -1, "无应答")
            },
            new List<EmdoorEwmiSwitchSample>
            {
                new(EmdoorEwmiSwitch.WinKey, 1, ""),
                new(EmdoorEwmiSwitch.FnKey, 0, "无应答"),
                new(EmdoorEwmiSwitch.CopilotKey, 4, "")
            },
            true,
            false,
            86,
            "");

        Assert.False(snapshot.HasPerformanceMode);
        Assert.True(snapshot.TryGetFan(0, out int fan0));
        Assert.Equal(2400, fan0);
        Assert.False(snapshot.TryGetFan(1, out int fan1));
        Assert.Equal(-1, fan1);
        Assert.True(snapshot.TryGetSwitchRaw(EmdoorEwmiSwitch.WinKey, out byte win));
        Assert.Equal(1, win);
        Assert.False(snapshot.TryGetSwitchRaw(EmdoorEwmiSwitch.FnKey, out _));
        Assert.True(snapshot.TryGetSwitchRaw(EmdoorEwmiSwitch.CopilotKey, out byte copilot));
        Assert.Equal(4, copilot);
    }
}

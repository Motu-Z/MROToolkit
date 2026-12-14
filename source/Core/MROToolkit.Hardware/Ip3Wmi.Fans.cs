namespace MROToolkit.Hardware;

internal sealed partial class Ip3Wmi
{
    private const int MainFanCounter = 0x181E;
    private const int SecondaryFanCounter = 0x1820;
    private const string FanReadChannel = "ip3-lpc-fan-rpm";

    internal bool TryReadFanSpeeds(out int mainRpm, out int secondaryRpm)
    {
        mainRpm = secondaryRpm = -1;
        if (!_fanTelemetry || _disposed || ReadFailureBackoff.ShouldSkip(FanReadChannel))
            return false;

        mainRpm = ReadFanCounter(MainFanCounter);
        secondaryRpm = ReadFanCounter(SecondaryFanCounter);
        if (mainRpm < 0 && secondaryRpm < 0)
        {
            ReadFailureBackoff.NoteFailure(FanReadChannel);
            Logger.WriteLineIfChanged(FanReadChannel, "[ip3] 风扇转速不可读：" + EcLpcIo.LastReadFailure);
            return false;
        }

        ReadFailureBackoff.NoteSuccess(FanReadChannel);
        Logger.WriteLineIfChanged(FanReadChannel, "[ip3] 风扇转速通道：PawnIO LPC");
        return true;
    }

    private static int ReadFanCounter(int address)
    {
        if (!EcLpcIo.TryReadByte(address + 1, out int high)
            || !EcLpcIo.TryReadByte(address, out int low)
            || !EcLpcIo.TryReadByte(address + 1, out int confirmedHigh)
            || high != confirmedHigh)
            return -1;

        return DecodeFanCounter(high, low);
    }

    internal static int DecodeFanCounter(int high, int low)
    {
        int count = (high << 8) | low;
        if (count == 0xFFFF || count is > 0 and < 0x80)
            return -1;
        return count == 0 || count >= 0x4000 ? 0 : 2156250 / count;
    }
}

namespace MROToolkit.Hardware;

/// <summary>
/// 无界 16 Pro 的风扇转速只读通道（PawnIO LpcIO，端口 0x4E/0x4F，子寄存器 0x10/0x11/0x12）。
/// <para>只读 0x181E / 0x1820 的双扇计数，不写任何 EC 寄存器。</para>
/// </summary>
internal static class Wujie16ProFan
{
	private const int MainFanCounter = 0x181E;
	private const int SecondaryFanCounter = 0x1820;
	private const string ReadChannel = "wujie16pro-fan-rpm";

	/// <summary>读双扇转速（RPM）。读不到返回 false，读不到的槽位为 -1。</summary>
	internal static bool TryReadSpeeds(out int mainRpm, out int secondaryRpm)
	{
		mainRpm = -1;
		secondaryRpm = -1;
		if (ReadFailureBackoff.ShouldSkip(ReadChannel))
		{
			return false;
		}

		mainRpm = ReadFanCounter(MainFanCounter);
		secondaryRpm = ReadFanCounter(SecondaryFanCounter);
		if (mainRpm < 0 && secondaryRpm < 0)
		{
			ReadFailureBackoff.NoteFailure(ReadChannel);
			Logger.WriteLineIfChanged(ReadChannel, "[wujie16pro] 风扇转速不可读：" + EcLpcIo.LastReadFailure);
			return false;
		}

		ReadFailureBackoff.NoteSuccess(ReadChannel);
		Logger.WriteLineIfChanged(ReadChannel, "[wujie16pro] 风扇转速通道：PawnIO LPC");
		return true;
	}

	private static int ReadFanCounter(int address)
	{
		if (!EcLpcIo.TryReadByte(address + 1, out int high)
			|| !EcLpcIo.TryReadByte(address, out int low)
			|| !EcLpcIo.TryReadByte(address + 1, out int confirmedHigh)
			|| high != confirmedHigh)
		{
			return -1;
		}

		return Ip3Wmi.DecodeFanCounter(high, low);
	}
}

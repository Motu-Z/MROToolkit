using System;
using PawnIO;

namespace MROToolkit.Hardware;

internal static partial class XingyaoPmc2
{
	internal static bool CanControlFans => XingyaoFanProfile.Current != null;

	internal sealed class FanConnection : IDisposable
	{
		private const byte FanQuery = 0xD5;
		private readonly XingyaoFanProfile _profile;
		private readonly PawnIOWrapper? _pawn;
		private readonly XingyaoInpOut? _inpOut;

		internal string Channel => _pawn != null ? "PawnIO" : "InpOutx64";

		private FanConnection(PawnIOWrapper? pawn, XingyaoInpOut? inpOut, XingyaoFanProfile profile)
		{
			_pawn = pawn;
			_inpOut = inpOut;
			_profile = profile;
		}

		internal static FanConnection Open(bool downloadIfMissing)
		{
			XingyaoFanProfile profile = XingyaoFanProfile.Current
				?? throw new NotSupportedException("当前机型与固件没有可用的星耀风扇曲线配置");
			PawnIOWrapper? pawn = TryOpenPawnIo(out _);
			return pawn != null
				? new FanConnection(pawn, null, profile)
				: new FanConnection(null, XingyaoInpOut.GetOrLoad(downloadIfMissing), profile);
		}

		internal bool TryReadRpm(out int main, out int secondary, out string detail)
		{
			int first = 0;
			int second = 0;
			bool ok = WithPmcLock((out string note) =>
			{
				if (_inpOut is { } inpOut)
					return TryReadRpm(inpOut, 0x19, 0x18, out first, out note)
						&& TryReadRpm(inpOut, 0x17, 0x16, out second, out note);

				ulong[] response = new ulong[2];
				if (!ExecutePawn(_pawn!, "ioctl_fan_read_rpm", null, response, out note))
					return false;
				if (response[0] > 16000 || response[1] > 16000)
				{
					note = "星耀风扇转速读数越界";
					return false;
				}
				first = (int)response[0];
				second = (int)response[1];
				return true;
			}, out detail);
			main = first;
			secondary = second;
			return ok;
		}

		internal bool TrySetRpm(int main, int secondary, out string detail) =>
			WithPmcLock((out string note) =>
			{
				if (Helpers.OfficialConsoleIsolation.EcReadOnly)
				{
					note = "官方控制台未接管，当前只读";
					return false;
				}
				if (main < _profile.MainMinRpm || main > _profile.MainMaxRpm || main % XingyaoFanProfile.RpmStep != 0
					|| secondary < _profile.SecondaryMinRpm || secondary > _profile.SecondaryMaxRpm
					|| secondary % XingyaoFanProfile.RpmStep != 0)
				{
					note = "星耀风扇目标转速越界";
					return false;
				}
				if (_inpOut is not { } inpOut)
					return ExecutePawn(_pawn!, "ioctl_fan_set_rpm", new ulong[] { (ulong)main, (ulong)secondary }, null, out note);
				if (!Get(inpOut, 0xE7, 0x11, out byte mode, out note))
					return false;
				if (mode < 1 || mode > 3)
				{
					note = "星耀风扇当前固件模式不支持软件接管";
					return false;
				}
				return Send(inpOut, 0xD7, (byte)(main / XingyaoFanProfile.RpmStep), out note)
					&& Send(inpOut, 0xD8, (byte)(secondary / XingyaoFanProfile.RpmStep), out note);
			}, out detail);

		internal bool TryRestoreAuto(out string detail) =>
			WithPmcLock((out string note) => _inpOut is { } inpOut
				? Send(inpOut, FanQuery, 0x10, out note)
				: ExecutePawn(_pawn!, "ioctl_fan_restore_auto", null, null, out note), out detail);

		private static bool TryReadRpm(XingyaoInpOut inpOut, byte highSelector, byte lowSelector, out int rpm, out string detail)
		{
			rpm = 0;
			for (int attempt = 0; attempt < 3; attempt++)
			{
				if (!Get(inpOut, FanQuery, highSelector, out byte high, out detail)
					|| !Get(inpOut, FanQuery, lowSelector, out byte low, out detail)
					|| !Get(inpOut, FanQuery, highSelector, out byte confirm, out detail))
					return false;
				if (high == confirm)
				{
					rpm = (high << 8) | low;
					if (rpm <= 16000)
						return true;
					break;
				}
			}
			detail = "星耀风扇转速读数无效";
			return false;
		}

		public void Dispose() => _pawn?.Dispose();
	}
}

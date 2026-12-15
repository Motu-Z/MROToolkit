using System;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

internal sealed record XingyaoFanProfile(
	int MainMinRpm, int MainMaxRpm, int SecondaryMinRpm, int SecondaryMaxRpm, int StartRpm,
	int StallRpm, int StallSamples, int IntervalMs, int RefreshMs, int TemperatureMaxAgeMs,
	int CriticalTempC, int ResumeTempC, byte[] Temperatures, int[] Percentages)
{
	internal const int RpmStep = 100;
	private const int ProtocolMaxRpm = 7500;
	private const string ManifestId = "xingyao-14-p916f";
	private static readonly Lazy<XingyaoFanProfile?> CurrentProfile = new Lazy<XingyaoFanProfile?>(LoadCurrent);

	internal static XingyaoFanProfile? Current => CurrentProfile.Value;

	private static XingyaoFanProfile? LoadCurrent()
	{
		try
		{
			using RegistryKey? identity = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
			string? board = identity?.GetValue("BaseBoardProduct") as string;
			if (string.IsNullOrEmpty(board) || !board.Contains("P916F", StringComparison.OrdinalIgnoreCase))
				return null;
			string? manufacturer = identity?.GetValue("SystemManufacturer") as string;
			string? bios = identity?.GetValue("BIOSVersion") as string;
			MachineManifest? manifest = ModelRegistryData.Load().MatchManifest(board, "", "", out _);
			return FromManifest(manifest, board, manufacturer, bios);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[xingyao-fan] 机型配置读取失败 · " + ex.Message);
			return null;
		}
	}

	internal static XingyaoFanProfile? FromManifest(MachineManifest? manifest, string? board, string? manufacturer, string? bios)
	{
		if (manifest?.Id != ManifestId || !manifest.TryGetChannel("fanCurve", out ChannelBinding binding)
			|| binding.Channel != "pmc2" || !Matches(binding.Param("board"), board)
			|| !Matches(binding.Param("manufacturer"), manufacturer) || !Matches(binding.Param("bios"), bios))
			return null;

		try
		{
			int Number(string name) => int.Parse(binding.Param(name) ?? "", CultureInfo.InvariantCulture);
			string[] List(string name) => (binding.Param(name) ?? "").Split(',');
			var profile = new XingyaoFanProfile(
				Number("mainMinRpm"), Number("mainMaxRpm"), Number("secondaryMinRpm"), Number("secondaryMaxRpm"),
				Number("startRpm"), Number("stallRpm"), Number("stallSamples"), Number("intervalMs"),
				Number("refreshMs"), Number("temperatureMaxAgeMs"), Number("criticalTempC"), Number("resumeTempC"),
				List("temperatures").Select(value => byte.Parse(value, CultureInfo.InvariantCulture)).ToArray(),
				List("percentages").Select(value => int.Parse(value, CultureInfo.InvariantCulture)).ToArray());
			return profile.IsValid() ? profile : null;
		}
		catch (Exception ex) when (ex is FormatException or OverflowException)
		{
			return null;
		}
	}

	private bool IsValid() =>
		MainMinRpm > 0 && SecondaryMinRpm > 0
		&& StartRpm >= Math.Max(MainMinRpm, SecondaryMinRpm) && StartRpm <= Math.Min(MainMaxRpm, SecondaryMaxRpm)
		&& MainMaxRpm <= ProtocolMaxRpm && SecondaryMaxRpm <= ProtocolMaxRpm
		&& MainMinRpm % RpmStep == 0 && MainMaxRpm % RpmStep == 0
		&& SecondaryMinRpm % RpmStep == 0 && SecondaryMaxRpm % RpmStep == 0 && StartRpm % RpmStep == 0
		&& StallRpm > 0 && StallRpm < Math.Min(MainMinRpm, SecondaryMinRpm) && StallSamples > 0
		&& IntervalMs >= 1000 && RefreshMs >= IntervalMs && TemperatureMaxAgeMs >= IntervalMs
		&& ResumeTempC > 0 && CriticalTempC > ResumeTempC && CriticalTempC <= 100
		&& ValidPoints(Temperatures, Percentages);

	internal static bool ValidPoints(byte[]? temps, int[]? percent) =>
		temps is { Length: >= 2 and <= 16 } && percent != null && temps.Length == percent.Length
		&& temps.All(t => t is >= 20 and <= 110)
		&& temps.Zip(temps.Skip(1), (left, right) => left < right).All(increasing => increasing)
		&& percent.All(value => value is >= 0 and <= 100);

	private static bool Matches(string? expected, string? actual) =>
		!string.IsNullOrEmpty(expected) && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
}

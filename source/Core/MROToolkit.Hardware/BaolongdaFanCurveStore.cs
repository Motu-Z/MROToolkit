// 宝龙达风扇曲线存档：只保存曲线与开关状态，实际下发由闭环步骤负责。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MROToolkit.Hardware;

internal sealed class BaolongdaFanCurveSettings
{
	/// <summary>CPU 通道点数：16 点（与 16 槽温度轴一致）。</summary>
	internal const int CpuPointCount = 16;

	/// <summary>GPU 通道点数：13 点（与固件可写槽位一致）。</summary>
	internal const int GpuPointCount = 13;

	/// <summary>旧 10 点存档的点数（仅用于迁移识别）。</summary>
	internal const int Legacy10PointCount = 10;

	internal const int CurrentFormatVersion = 4;

	internal const int LegacyDutyFormatVersion = 1;

	internal const int DefaultIntervalMs = 1000;

	internal const int DefaultMinRpm = 1200;

	internal const int DefaultTemperatureStartC = 40;

	internal const int DefaultTemperatureEndC = 100;

	internal const int FullRpm40Series = 6000;

	internal const int FullRpm30Series = 4900;

	internal const int DefaultFullRpm = FullRpm40Series;

	internal const int DefaultMaxRpm = DefaultFullRpm;

	/// <summary>软件闭环是否启用（默认 false：曲线只记录，不参与下发）。</summary>
	internal bool Enabled { get; init; }

	internal bool SyncEnabled { get; init; } = true;

	internal int FormatVersion { get; init; } = CurrentFormatVersion;

	internal int HysteresisC { get; init; } = FanCurveEngine.DefaultHysteresisC;

	internal int IntervalMs { get; init; } = DefaultIntervalMs;

	internal int MinRpm { get; init; } = DefaultMinRpm;

	/// <summary>下发用的最低转速：配成 0 时按固件怠速下限兜底，避免下发 0 档。</summary>
	internal int EffectiveMinRpm => MinRpm < 800 ? DefaultMinRpm : MinRpm;

	internal int MaxRpm { get; init; } = DefaultMaxRpm;

	internal int[] Channel0Temperatures { get; init; } = DefaultGpuTemperatures();

	internal int[] Channel0Rpms { get; init; } = DefaultGpuRpms();

	internal int[] Channel1Temperatures { get; init; } = DefaultCpuTemperatures();

	internal int[] Channel1Rpms { get; init; } = DefaultCpuRpms();

	internal bool IsUnreadableArchive { get; init; }

	internal string StatusNote { get; init; } = string.Empty;

	internal static int[] DefaultCpuTemperatures()
	{
		return new[] { 30, 40, 45, 50, 55, 60, 64, 68, 72, 75, 78, 81, 85, 90, 95, 100 };
	}

	internal static int[] DefaultGpuTemperatures()
	{
		return new[] { 30, 40, 45, 50, 54, 58, 62, 66, 70, 74, 78, 82, 87 };
	}

	internal const int LegacyPointCount = 16;

	internal static int[] DefaultGpuRpms()
	{
		return DefaultRpms(DefaultFullRpm, DefaultGpuTemperatures());
	}

	internal static int[] DefaultCpuRpms()
	{
		return DefaultRpms(DefaultFullRpm, DefaultCpuTemperatures());
	}

	internal static int[] DefaultRpms(int fullRpm, int[] temperatures)
	{
		int full = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] array = new int[temperatures.Length];
		for (int i = 0; i < temperatures.Length; i++)
		{
			double percent = DefaultRpmPercent(temperatures[i]);
			int rpm = (int)Math.Round(full * percent / 100.0, MidpointRounding.AwayFromZero);
			array[i] = Math.Clamp(rpm, 0, full);
		}
		return array;
	}

	internal static double DefaultRpmPercent(int tempC)
	{
		if (tempC <= DefaultTemperatureStartC)
		{
			return 30.0;
		}
		if (tempC >= DefaultTemperatureEndC)
		{
			return 100.0;
		}
		if (tempC <= 70)
		{
			return 30.0 + (tempC - 40) * (58.0 - 30.0) / (70 - 40);
		}
		if (tempC <= 90)
		{
			return 58.0 + (tempC - 70) * (73.0 - 58.0) / (90 - 70);
		}
		return 73.0 + (tempC - 90) * (100.0 - 73.0) / (DefaultTemperatureEndC - 90);
	}

	internal static BaolongdaFanCurveSettings FromLegacyDuties(int[] cpuDuties, int[] gpuDuties, int fullRpm, bool enabled)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] cpuTemps = DefaultCpuTemperatures();
		int[] gpuTemps = DefaultGpuTemperatures();
		return new BaolongdaFanCurveSettings
		{
			Enabled = enabled,
			FormatVersion = CurrentFormatVersion,
			SyncEnabled = true,
			HysteresisC = FanCurveEngine.DefaultHysteresisC,
			IntervalMs = DefaultIntervalMs,
			MinRpm = DefaultMinRpm,
			MaxRpm = bandMax,
			Channel0Temperatures = gpuTemps,
			Channel0Rpms = DutiesToRpms(gpuDuties, bandMax, GpuPointCount),
			Channel1Temperatures = cpuTemps,
			Channel1Rpms = DutiesToRpms(cpuDuties, bandMax, CpuPointCount)
		};
	}

	private static int[] DutiesToRpms(int[] duties, int fullRpm, int count)
	{
		int[] result = new int[count];
		for (int i = 0; i < count; i++)
		{
			int duty = (duties != null && i < duties.Length) ? Math.Clamp(duties[i], 0, 100) : 0;
			result[i] = Math.Clamp((int)Math.Round(fullRpm * duty / 100.0, MidpointRounding.AwayFromZero), 0, fullRpm);
		}
		return result;
	}

	internal static BaolongdaFanCurveSettings CreateDefault(int fullRpm)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] gpuTemperatures = DefaultGpuTemperatures();
		int[] cpuTemperatures = DefaultCpuTemperatures();
		return new BaolongdaFanCurveSettings
		{
			Enabled = false,
			FormatVersion = CurrentFormatVersion,
			SyncEnabled = true,
			HysteresisC = FanCurveEngine.DefaultHysteresisC,
			IntervalMs = DefaultIntervalMs,
			MinRpm = DefaultMinRpm,
			MaxRpm = bandMax,
			Channel0Temperatures = gpuTemperatures,
			Channel0Rpms = DefaultRpms(bandMax, gpuTemperatures),
			Channel1Temperatures = cpuTemperatures,
			Channel1Rpms = DefaultRpms(bandMax, cpuTemperatures)
		};
	}

	internal BaolongdaFanCurveSettings Clone(bool? enabledOverride = null)
	{
		return new BaolongdaFanCurveSettings
		{
			Enabled = enabledOverride ?? Enabled,
			FormatVersion = FormatVersion,
			SyncEnabled = SyncEnabled,
			HysteresisC = HysteresisC,
			IntervalMs = IntervalMs,
			MinRpm = MinRpm,
			MaxRpm = MaxRpm,
			Channel0Temperatures = (int[])Channel0Temperatures.Clone(),
			Channel0Rpms = (int[])Channel0Rpms.Clone(),
			Channel1Temperatures = (int[])Channel1Temperatures.Clone(),
			Channel1Rpms = (int[])Channel1Rpms.Clone(),
			IsUnreadableArchive = IsUnreadableArchive,
			StatusNote = StatusNote
		};
	}

	internal BaolongdaFanCurveSettings WithEnabled(bool enabled)
	{
		return Clone(enabled);
	}

	internal BaolongdaFanCurveSettings WithSyncEnabled(bool syncEnabled)
	{
		return new BaolongdaFanCurveSettings
		{
			Enabled = Enabled,
			FormatVersion = FormatVersion,
			SyncEnabled = syncEnabled,
			HysteresisC = HysteresisC,
			IntervalMs = IntervalMs,
			MinRpm = MinRpm,
			MaxRpm = MaxRpm,
			Channel0Temperatures = (int[])Channel0Temperatures.Clone(),
			Channel0Rpms = (int[])Channel0Rpms.Clone(),
			Channel1Temperatures = (int[])Channel1Temperatures.Clone(),
			Channel1Rpms = (int[])Channel1Rpms.Clone(),
			IsUnreadableArchive = IsUnreadableArchive,
			StatusNote = StatusNote
		};
	}
}

internal static class BaolongdaFanCurveStore
{

	internal const string ConfigDirectoryOverrideVariable = "LMECHREVO_LIGHT_CFG_DIR";

	private const string FileName = "fan_curve_bd.cfg";

	private const string ModeFileNamePrefix = "baolongda_fancurve_";

	[ThreadStatic]
	private static string _pathOverride;

	internal static bool IsDefaultModeId(string modeId)
	{
		return string.IsNullOrWhiteSpace(modeId) || string.Equals(modeId, "default", StringComparison.OrdinalIgnoreCase);
	}

	internal static string SanitizeModeId(string modeId)
	{
		if (IsDefaultModeId(modeId))
		{
			return "default";
		}
		StringBuilder sb = new StringBuilder(modeId.Length);
		foreach (char c in modeId)
		{
			sb.Append((char.IsLetterOrDigit(c) || c == '_' || c == '-') ? c : '_');
		}
		return sb.Length == 0 ? "default" : sb.ToString();
	}

	internal static string GetModePath(string modeId)
	{
		if (IsDefaultModeId(modeId))
		{
			return GetPath();
		}
		return Path.Combine(GetConfigDirectory(), ModeFileNamePrefix + SanitizeModeId(modeId) + ".cfg");
	}

	internal static BaolongdaFanCurveSettings LoadForMode(string modeId, int fullRpm, out bool fromModeFile)
	{
		fromModeFile = false;
		if (IsDefaultModeId(modeId))
		{
			return Load(fullRpm);
		}
		string path = GetModePath(modeId);
		if (!File.Exists(path))
		{

			return Load(fullRpm);
		}
		_pathOverride = path;
		try
		{
			BaolongdaFanCurveSettings settings = Load(fullRpm);
			fromModeFile = true;
			return settings;
		}
		finally
		{
			_pathOverride = null;
		}
	}

	internal static bool SaveForMode(string modeId, BaolongdaFanCurveSettings settings, out string path)
	{
		if (IsDefaultModeId(modeId))
		{
			path = GetPath();
			return Save(settings);
		}
		path = GetModePath(modeId);
		_pathOverride = path;
		try
		{
			return Save(settings);
		}
		finally
		{
			_pathOverride = null;
		}
	}

	/// <summary>指定档位是否已有独立的曲线文件（不含全局兜底）。</summary>
	internal static bool ExistsForMode(string modeId)
	{
		try
		{
			return File.Exists(GetModePath(modeId));
		}
		catch
		{
			return false;
		}
	}

	internal static BaolongdaFanCurveSettings Load(int fullRpm = 0)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : BaolongdaFanCurveSettings.DefaultFullRpm;
		try
		{
			string path = GetPath();
			if (!File.Exists(path))
			{
				return BaolongdaFanCurveSettings.CreateDefault(bandMax);
			}
			Dictionary<string, string> map = ReadMap(path);

			bool hasFormat = map.TryGetValue("format", out string formatRaw);
			int version = BaolongdaFanCurveSettings.LegacyDutyFormatVersion;
			if (hasFormat
				&& !int.TryParse(formatRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out version))
			{
				return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion, $"format=「{formatRaw}」不是整数", bandMax);
			}
			if (!hasFormat)
			{
				return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion,
					"文件里没有 format 版本号 ⇒ 判定为旧的占空比格式（占空比无法换算成 RPM）", bandMax);
			}
			if (version != BaolongdaFanCurveSettings.CurrentFormatVersion && version != 3 && version != 2)
			{
				return Unreadable(version, $"format={version}（本程序只认 2/3/4）", bandMax);
			}

			// v4 = CPU 16 / GPU 13；v3 = 10 点；v2 = 旧 16 点，读取后按温度重采样迁移。
			int expectedCpu = version == 2 ? BaolongdaFanCurveSettings.LegacyPointCount
				: (version == 3 ? BaolongdaFanCurveSettings.Legacy10PointCount : BaolongdaFanCurveSettings.CpuPointCount);
			int expectedGpu = version == 2 ? BaolongdaFanCurveSettings.LegacyPointCount
				: (version == 3 ? BaolongdaFanCurveSettings.Legacy10PointCount : BaolongdaFanCurveSettings.GpuPointCount);
			List<string> problems = new List<string>();
			if (!TryParseInt(map, "hysteresis", FanCurveEngine.DefaultHysteresisC, out int hysteresis, out string e1)) { problems.Add(e1); }
			if (!TryParseInt(map, "intervalms", BaolongdaFanCurveSettings.DefaultIntervalMs, out int interval, out string e2)) { problems.Add(e2); }
			if (!TryParseInt(map, "minrpm", BaolongdaFanCurveSettings.DefaultMinRpm, out int minRpm, out string e3)) { problems.Add(e3); }
			if (!TryParseInt(map, "maxrpm", bandMax, out int maxRpm, out string e4)) { problems.Add(e4); }

			if (!TryParseInt(map, "syncenabled", 1, out int syncEnabled, out string e0)) { problems.Add(e0); }
			if (!TryParseCurve(map, "ch0temp", expectedGpu, out int[] ch0Temp, out string e5)) { problems.Add(e5); }
			if (!TryParseCurve(map, "ch0rpm", expectedGpu, out int[] ch0Rpm, out string e6)) { problems.Add(e6); }
			if (!TryParseCurve(map, "ch1temp", expectedCpu, out int[] ch1Temp, out string e7)) { problems.Add(e7); }
			if (!TryParseCurve(map, "ch1rpm", expectedCpu, out int[] ch1Rpm, out string e8)) { problems.Add(e8); }
			if (problems.Count > 0)
			{
				return Unreadable(version, string.Join("；", problems), bandMax);
			}
			if (version != BaolongdaFanCurveSettings.CurrentFormatVersion)
			{
				// 旧档点位数不同：温度轴换成当前轴，转速按温度插值重采样，曲线形状不丢。
				int[] newGpuTemps = BaolongdaFanCurveSettings.DefaultGpuTemperatures();
				int[] newCpuTemps = BaolongdaFanCurveSettings.DefaultCpuTemperatures();
				ch0Rpm = ResampleToAxis(ch0Temp, ch0Rpm, newGpuTemps);
				ch1Rpm = ResampleToAxis(ch1Temp, ch1Rpm, newCpuTemps);
				ch0Temp = newGpuTemps;
				ch1Temp = newCpuTemps;
			}

			return new BaolongdaFanCurveSettings
			{

				Enabled = map.TryGetValue("enabled", out string e) && e == "1",
				FormatVersion = BaolongdaFanCurveSettings.CurrentFormatVersion,
				SyncEnabled = syncEnabled != 0,
				HysteresisC = hysteresis,
				IntervalMs = interval,
				MinRpm = minRpm,
				MaxRpm = maxRpm,
				Channel0Temperatures = ch0Temp,
				Channel0Rpms = ch0Rpm,
				Channel1Temperatures = ch1Temp,
				Channel1Rpms = ch1Rpm
			};
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：读取异常 ⇒ 按读不懂处理：" + ex.Message);
			return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion, "读取异常：" + ex.Message, bandMax);
		}
	}

	internal static bool Save(BaolongdaFanCurveSettings settings)
	{
		if (settings == null)
		{
			return false;
		}
		string? temp = null;
		try
		{
			string path = GetPath();
			string directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("# 宝龙达软件风扇曲线（⭐ 由 MROToolkit 自动生成，⭐ 手改请谨慎 ✅）");
			sb.AppendLine("# ⚠️ 数值是**我们软件记的**（⭐ 机器读不回来）—— 见 docs\\notes 里第 4 步说明 ✅");
			sb.AppendLine("# 单位是 RPM；通道 0 跟 GPU 温度（FanType 0）、通道 1 跟 CPU 温度（FanType 1）");
			sb.AppendLine("# syncenabled=1 ⇒ 双风扇 0.85 联动（共用热管）；旧版本存档没有该键 ⇒ 按 1 处理 ✅");
			sb.Append("format=").Append(BaolongdaFanCurveSettings.CurrentFormatVersion).AppendLine();
			sb.Append("enabled=").Append(settings.Enabled ? "1" : "0").AppendLine();
			sb.Append("syncenabled=").Append(settings.SyncEnabled ? "1" : "0").AppendLine();
			sb.Append("hysteresis=").Append(settings.HysteresisC).AppendLine();
			sb.Append("intervalms=").Append(settings.IntervalMs).AppendLine();
			sb.Append("minrpm=").Append(settings.MinRpm).AppendLine();
			sb.Append("maxrpm=").Append(settings.MaxRpm).AppendLine();
			sb.Append("ch0temp=").AppendLine(Join(settings.Channel0Temperatures));
			sb.Append("ch0rpm=").AppendLine(Join(settings.Channel0Rpms));
			sb.Append("ch1temp=").AppendLine(Join(settings.Channel1Temperatures));
			sb.Append("ch1rpm=").AppendLine(Join(settings.Channel1Rpms));
			string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			temp = tempPath;
			using (FileStream stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				using StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
				writer.Write(sb.ToString());
				writer.Flush();
				stream.Flush(flushToDisk: true);
			}
			File.Move(tempPath, path, overwrite: true);
			Logger.WriteLine($"宝龙达风扇曲线：⭐ 已保存（⭐ format={BaolongdaFanCurveSettings.CurrentFormatVersion} · ⭐ enabled={settings.Enabled}"
				+ $" · ⭐ 双风扇联动={settings.SyncEnabled} · ⭐ ch0={Join(settings.Channel0Rpms)} · ⭐ ch1={Join(settings.Channel1Rpms)}）");
			return true;
		}
		catch (Exception ex)
		{
			if (temp != null)
			{
				try
				{
					File.Delete(temp);
				}
				catch
				{
				}
			}
			Logger.WriteLine("宝龙达风扇曲线：⭐ 保存失败：" + ex.Message);
			return false;
		}
	}

	internal static void Clear()
	{
		try
		{
			string path = GetPath();
			if (File.Exists(path))
			{
				File.Delete(path);
				Logger.WriteLine("宝龙达风扇曲线：⭐ 已清除本地配置 ✅");
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：⭐ 清除失败：" + ex.Message);
		}
	}

	/// <summary>删除指定档位的曲线文件（删除自定义档时调用）。</summary>
	internal static bool DeleteForMode(string modeId)
	{
		try
		{
			string path = GetModePath(modeId);
			if (File.Exists(path))
			{
				File.Delete(path);
				Logger.WriteLine("宝龙达风扇曲线：已删除档位 " + modeId + " 的曲线文件");
			}
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：删除档位曲线失败：" + ex.Message);
			return false;
		}
	}

	internal static bool Exists()
	{
		try
		{
			return File.Exists(GetPath());
		}
		catch
		{
			return false;
		}
	}

	private static BaolongdaFanCurveSettings Unreadable(int detectedVersion, string reason, int fullRpm)
	{
		try
		{
			string message = "宝龙达风扇曲线：⚠️ 本地存档【无法解释】⇒ ⭐ 按「不启用」处理"
				+ "（⛔ 不猜、⛔ 不静默迁移）：" + reason
				+ "；⭐ 曲线停在关闭状态，⛔ 不会下发任何转速 ✅（⭐ 要启用请重新设一次曲线 ✅）";
			if (Logger.TryMarkChanged("baolongda-fancurve-archive-unreadable", message))
			{
				Logger.WriteError(message);
			}
		}
		catch
		{
		}

		BaolongdaFanCurveSettings fallback = BaolongdaFanCurveSettings.CreateDefault(fullRpm);
		return new BaolongdaFanCurveSettings
		{
			Enabled = false,
			FormatVersion = detectedVersion,
			SyncEnabled = fallback.SyncEnabled,
			HysteresisC = fallback.HysteresisC,
			IntervalMs = fallback.IntervalMs,
			MinRpm = fallback.MinRpm,
			MaxRpm = fallback.MaxRpm,
			Channel0Temperatures = fallback.Channel0Temperatures,
			Channel0Rpms = fallback.Channel0Rpms,
			Channel1Temperatures = fallback.Channel1Temperatures,
			Channel1Rpms = fallback.Channel1Rpms,
			IsUnreadableArchive = true,
			StatusNote = reason
		};
	}

	private static Dictionary<string, string> ReadMap(string path)
	{
		Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string line in File.ReadAllLines(path))
		{
			if (line.Length == 0 || line[0] == '#')
			{
				continue;
			}
			int eq = line.IndexOf('=');
			if (eq > 0)
			{
				map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
			}
		}
		return map;
	}

	private static bool TryParseInt(Dictionary<string, string> map, string key, int fallback, out int value, out string error)
	{
		value = fallback;
		error = null;
		if (!map.TryGetValue(key, out string raw) || string.IsNullOrWhiteSpace(raw))
		{
			return true;
		}
		if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
		{
			value = fallback;
			error = $"{key}=「{raw}」不是整数";
			return false;
		}
		return true;
	}

	private static bool TryParseCurve(Dictionary<string, string> map, string key, int expectedPoints, out int[] values, out string error)
	{
		values = null;
		error = null;
		if (!map.TryGetValue(key, out string raw) || string.IsNullOrWhiteSpace(raw))
		{
			error = $"缺少 {key}（或为空）";
			return false;
		}
		string[] parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length != expectedPoints)
		{
			error = $"{key} 点数={parts.Length}（应为 {expectedPoints}）";
			return false;
		}
		int[] array = new int[parts.Length];
		for (int i = 0; i < parts.Length; i++)
		{
			if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out array[i]))
			{
				error = $"{key} 第 {i} 项「{parts[i]}」不是整数";
				return false;
			}
		}
		values = array;
		return true;
	}

	/// <summary>把旧轴上的转速按温度插值重采样到新轴。</summary>
	private static int[] ResampleToAxis(int[] temps, int[] values, int[] axis)
	{
		int[] result = new int[axis.Length];
		if (temps == null || values == null || temps.Length == 0 || values.Length == 0)
		{
			return result;
		}
		int count = Math.Min(temps.Length, values.Length);
		for (int i = 0; i < axis.Length; i++)
		{
			int temp = axis[i];
			if (temp <= temps[0])
			{
				result[i] = values[0];
				continue;
			}
			int value = values[count - 1];
			for (int j = 1; j < count; j++)
			{
				if (temp <= temps[j])
				{
					int span = temps[j] - temps[j - 1];
					value = span <= 0
						? values[j]
						: values[j - 1] + (int)Math.Round((values[j] - values[j - 1]) * (double)(temp - temps[j - 1]) / span);
					break;
				}
			}
			result[i] = value;
		}
		return result;
	}

	private static string Join(int[] values)
	{
		if (values == null || values.Length == 0)
		{
			return string.Empty;
		}
		string[] parts = new string[values.Length];
		for (int i = 0; i < values.Length; i++)
		{
			parts[i] = values[i].ToString(CultureInfo.InvariantCulture);
		}
		return string.Join(",", parts);
	}

	private static string GetPath()
	{
		return _pathOverride ?? Path.Combine(GetConfigDirectory(), FileName);
	}

	private static string GetConfigDirectory()
	{
		try
		{
			string environmentVariable = Environment.GetEnvironmentVariable(ConfigDirectoryOverrideVariable);
			if (!string.IsNullOrWhiteSpace(environmentVariable))
			{
				return environmentVariable;
			}
		}
		catch
		{
		}
		return SettingsBackup.RoamingDirectory;
	}
}

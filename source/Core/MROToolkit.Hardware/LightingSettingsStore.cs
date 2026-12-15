using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MROToolkit.Hardware;

internal static class LightingSettingsStore
{
	internal const string ConfigDirectoryOverrideVariable = "LMECHREVO_LIGHT_CFG_DIR";

	// 安装程序会删掉整个 %APPDATA%\MechrevoLite（含键盘/灯带/Logo 三个 .cfg），卸载期也默认删；

	// （键盘 SetPower + 灯带/Logo/Hinge/Sync 的 SetPower/SetEffectALL），单分区机上就表现成

	private const string UserIntentMarkerFileName = "lighting.user-configured";

	private static volatile bool _userLightingIntent;

	internal static bool HasUserLightingIntent()
	{
		if (_userLightingIntent)
		{
			return true;
		}
		string markerPath = GetUserIntentMarkerPath();
		try
		{
			if (File.Exists(markerPath))
			{
				_userLightingIntent = true;
				return true;
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("灯效用户意图标记读取失败: " + ex.Message);
		}
		if (HasLegacySavedChannelConfig())
		{
			MarkUserLightingIntent("旧版本遗留的灯效配置文件（迁移）");
			return true;
		}
		return false;
	}

	internal static void MarkUserLightingIntent(string reason)
	{
		if (_userLightingIntent)
		{
			return;
		}
		try
		{
			string markerPath = GetUserIntentMarkerPath();
			Directory.CreateDirectory(Path.GetDirectoryName(markerPath));
			File.WriteAllText(markerPath, "configured=1" + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

			_userLightingIntent = true;
			Logger.WriteLine("灯效用户意图标记已写入（" + reason + "）：后续启动/唤醒恢复灯效");
		}
		catch (Exception ex)
		{
			Logger.WriteError("[light-cfg] 灯效用户意图标记写入失败（" + reason + " · path=" + GetUserIntentMarkerPath()
				+ "）：" + ex.GetType().Name + " " + ex.Message);
		}
	}

	internal static bool HasPersistedLightingIntent()
	{
		try
		{
			if (File.Exists(GetUserIntentMarkerPath()))
			{
				return true;
			}
			return HasLegacySavedChannelConfig();
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[light-cfg] 判定磁盘灯光配置失败：" + ex.GetType().Name);
			return false;
		}
	}

	private static bool HasLegacySavedChannelConfig()
	{

		string directory = GetConfigDirectory();
		return File.Exists(Path.Combine(directory, "keyboard.cfg"))
			|| File.Exists(Path.Combine(directory, "lightbar.cfg"))
			|| File.Exists(Path.Combine(directory, "logolight.cfg"));
	}

	internal static bool TryLoad(string topic, out LightChannelSettings settings)
	{
		settings = default;
		string path = GetPath(topic);
		if (!File.Exists(path))
		{
			return false;
		}
		try
		{
			settings = ParseLines(File.ReadLines(path), DefaultEffect(topic));
			if (topic == "Keyboard/Ctrl")
			{
				string effect = Contracts.KeyboardFirmwareEffects.ResolveSavedEffect(settings.Effect);
				if (effect != settings.Effect) settings = settings with { Effect = effect };
			}
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Lighting settings read failed (" + topic + "): " + ex.Message);
			return false;
		}
	}

	internal static LightChannelSettings Load(string topic, string defaultEffect)
	{
		if (!TryLoad(topic, out var settings))
		{
			return new LightChannelSettings(defaultEffect, 4, 1, Color.White.ToArgb(), PowerOn: false);
		}
		return settings;
	}

	internal static string DescribeForDiagnostics()
	{
		(string Topic, string Label)[] channels = new (string, string)[5]
		{
			("Keyboard/Ctrl", "键盘"),
			("HidLightbar/Ctrl", "灯带"),
			("HidLightbar_Logo/Ctrl", "Logo"),
			("HidLightbar_Hinge/Ctrl", "铰链"),
			("HidLightbar_Sync/Ctrl", "同步")
		};
		StringBuilder sb = new StringBuilder();

		bool intentFile = false;
		try
		{
			intentFile = File.Exists(GetUserIntentMarkerPath());
		}
		catch (Exception)
		{
		}
		sb.Append("用户意图标记=").Append(intentFile
			? "有(文件)"
			: (HasUserLightingIntent() ? "有(仅内存·未落盘)" : "无"));
		foreach ((string topic, string label) in channels)
		{
			if (!TryLoad(topic, out LightChannelSettings settings))
			{
				sb.Append(" · ").Append(label).Append("=无配置(文件缺失)");
				continue;
			}
			sb.Append(" · ").Append(label)
				.Append("={效果:").Append(string.IsNullOrEmpty(settings.Effect) ? "?" : settings.Effect)
				.Append(" 亮度:").Append(settings.Light)
				.Append(settings.BrightnessPct >= 0 ? "(" + settings.BrightnessPct + "%)" : "(档位)")
				.Append(" 电源:").Append(settings.PowerOn ? "on" : "off")
				.Append(settings.PowerExplicit ? "(显式)" : "(默认)")
				.Append('}');
		}
		return sb.ToString();
	}

	internal static void Save(string topic, LightChannelSettings settings)
	{
		string path = GetPath(topic);
		string text = path + ".tmp";
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(text, Serialize(settings), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			File.Move(text, path, overwrite: true);

			Logger.WriteLine("[light-cfg] 已保存 " + topic + " ⇒ " + path + "（效果=" + settings.Effect
				+ " 亮度=" + settings.Light + (settings.BrightnessPct >= 0 ? "(" + settings.BrightnessPct + "%)" : "")
				+ " 电源=" + (settings.PowerOn ? "on" : "off")
				+ (settings.PowerExplicit ? " 显式" : " 默认") + "）");

			MarkUserLightingIntent("Save " + topic);
		}
		catch (Exception ex)
		{
			Logger.WriteError("[light-cfg] 保存失败 " + topic + " ⇒ " + path + "：" + ex.GetType().Name + " " + ex.Message);
		}
	}

	internal static void SavePower(string topic, bool powerOn, string trigger)
	{
		LightChannelSettings current = Load(topic, DefaultEffect(topic));
		LightChannelSettings next = current with
		{
			PowerOn = powerOn,
			PowerExplicit = true
		};
		if (!WriteSettingsFile(topic, next))
		{
			return;
		}

		string tag = (topic == MqttTopics.LogoLightCtrl) ? "[logo]" : "[light]";
		Logger.WriteError(tag + $" PowerExplicit 置 1（触发={trigger} · topic={topic} · powerOn={(powerOn ? 1 : 0)}）");
		MarkUserLightingIntent("SavePower " + topic);
	}

	internal const string LogoPowerExplicitMigratedKey = "logo_explicit_migrated";

	internal static void MigrateLogoPowerExplicitOnce()
	{
		try
		{
			if (AppConfig.Get(LogoPowerExplicitMigratedKey, 0) == 1)
			{
				return;
			}
			if (!TryLoad(MqttTopics.LogoLightCtrl, out LightChannelSettings settings))
			{
				Logger.WriteLine("[logo] PowerExplicit 迁移：无 logolight.cfg ⇒ 无需清理");
			}
			else if (!settings.PowerExplicit)
			{
				Logger.WriteLine("[logo] PowerExplicit 迁移：powerexplicit 已是 0 ⇒ 无需清理");
			}
			else
			{
				LightChannelSettings cleared = settings with
				{
					PowerExplicit = false
				};
				if (!WriteSettingsFile(MqttTopics.LogoLightCtrl, cleared))
				{

					Logger.WriteError("[logo] PowerExplicit 迁移：写回失败 ⇒ 本次不落标记，下次启动重试");
					return;
				}
				Logger.WriteError($"[logo] PowerExplicit 迁移：清掉旧的自动置位（logolight.cfg · PowerOn={(settings.PowerOn ? 1 : 0)} · powerexplicit=1 ⇒ 0；启动将不再自动点亮）");
			}
			AppConfig.Set(LogoPowerExplicitMigratedKey, 1);
			AppConfig.Flush();
			Logger.WriteLine("[logo] PowerExplicit 迁移完成（一次性标记 logo_explicit_migrated=1）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[logo] PowerExplicit 迁移失败（已吞掉，不挡启动）：" + ex.Message);
		}
	}

	private static bool WriteSettingsFile(string topic, LightChannelSettings settings)
	{
		string path = GetPath(topic);
		string text = path + ".tmp";
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(text, Serialize(settings), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			File.Move(text, path, overwrite: true);
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[light-cfg] 内部写回失败 " + topic + " ⇒ " + path + "：" + ex.GetType().Name + " " + ex.Message);
			return false;
		}
	}

	internal static LightChannelSettings ParseLines(IEnumerable<string> lines, string defaultEffect)
	{
		string effect = defaultEffect;
		int light = 4;
		int speed = 1;
		int colorArgb = Color.White.ToArgb();
		bool powerOn = false;
		bool explicitPower = false;
		int[]? manualIndexes = null;
		int[] mixColors = null;
		int breathingIndex = 1;
		int monoIndex = 4;
		bool usePreset = false;
		int brightnessPct = -1;
		foreach (string line in lines)
		{
			int num = line.IndexOf('=');
			if (num <= 0)
			{
				continue;
			}
			string text = line.Substring(0, num);
			string text2 = line.Substring(num + 1);
			switch (text)
			{
			case "effect":
				if (!string.IsNullOrWhiteSpace(text2))
				{
					effect = text2;
				}
				break;
			case "light":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result3))
				{
					light = Math.Clamp(result3, 0, 4);
				}
				break;
			}
			case "speed":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result4))
				{
					speed = Math.Clamp(result4, 0, 10);
				}
				break;
			}
			case "color":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result2))
				{
					colorArgb = result2;
				}
				break;
			}
			case "power":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					powerOn = result != 0;
				}
				break;
			}
			case "powerexplicit":
			{
				// ⇒ 启动恢复**不点灯**（ 不再因为 power=1 就无条件点亮）
				explicitPower = int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ef) && ef != 0;
				break;
			}
			case "manualindexes":
			{
				if (!string.IsNullOrWhiteSpace(text2))
				{
					string[] parts = text2.Split(',');
					if (parts.Length >= 6)
					{
						int[] arr = new int[6];
						bool ok = true;
						for (int i = 0; i < 6; i++)
						{
							if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out arr[i]))
							{
								ok = false;
								break;
							}
						}
						if (ok)
						{
							manualIndexes = arr;
						}
					}
				}
				break;
			}
			case "breathingindex":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var breathingResult))
				{
					breathingIndex = Math.Clamp(breathingResult, 1, 4);
				}
				break;
			}
			case "mixcolors":
			{
				if (!string.IsNullOrWhiteSpace(text2))
				{
					string[] mixParts = text2.Split(',');
					if (mixParts.Length >= 7)
					{
						int[] mixArr = new int[7];
						bool mixOk = true;
						for (int i = 0; i < 7; i++)
						{
							if (!int.TryParse(mixParts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out mixArr[i]))
							{
								mixOk = false;
								break;
							}
						}
						if (mixOk)
						{
							mixColors = mixArr;
						}
					}
				}
				break;
			}
			case "usepreset":
			{
				usePreset = (text2 == "1");
				break;
			}
			case "monoindex":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var monoResult))
				{
					monoIndex = Math.Clamp(monoResult, 1, 29);
				}
				break;
			}
			case "brightness_pct":
			{
				if (int.TryParse(text2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pctResult))
				{

					brightnessPct = pctResult < 0 ? -1 : Math.Clamp(pctResult, 0, 100);
				}
				break;
			}
		}
		}
		return new LightChannelSettings(effect, light, speed, colorArgb, powerOn && explicitPower, manualIndexes, breathingIndex, monoIndex, usePreset, explicitPower, mixColors, brightnessPct);
	}

	private static string Serialize(LightChannelSettings settings)
	{
		StringBuilder stringBuilder = new StringBuilder("manualindexes=");
		int[] colors = settings.ManualIndexes ?? LightChannelSettings.DefaultManualIndexes;
		for (int i = 0; i < 6; i++)
		{
			if (i > 0)
			{
				stringBuilder.Append(',');
			}
			stringBuilder.Append(colors[i].ToString(CultureInfo.InvariantCulture));
		}
		return string.Join('\n', new string[13]
		{
			"effect=" + settings.Effect,
			"light=" + settings.Light.ToString(CultureInfo.InvariantCulture),

			"brightness_pct=" + settings.BrightnessPct.ToString(CultureInfo.InvariantCulture),
			"speed=" + settings.Speed.ToString(CultureInfo.InvariantCulture),
			"color=" + settings.ColorArgb.ToString(CultureInfo.InvariantCulture),
			"power=" + (settings.PowerOn ? "1" : "0"),
			"powerexplicit=" + (settings.PowerExplicit ? "1" : "0"),
			"breathingindex=" + settings.BreathingIndex.ToString(CultureInfo.InvariantCulture),
			"monoindex=" + settings.MonochromeIndex.ToString(CultureInfo.InvariantCulture),
			"usepreset=" + (settings.UsePresetColor ? "1" : "0"),
			"mixcolors=" + string.Join(",", (settings.MixColors ?? LightChannelSettings.DefaultMixColors).Select(c => c.ToString(CultureInfo.InvariantCulture))),
			stringBuilder.ToString(),
			string.Empty
		});
	}

	private static string DefaultEffect(string topic)
	{
		if (!topic.Contains("Logo", StringComparison.OrdinalIgnoreCase))
		{
			return "Single";
		}
		return "Single";
	}

	private static string GetPath(string topic)
	{
		string path;
		if (topic.Contains("Logo", StringComparison.OrdinalIgnoreCase))
		{
			path = "logolight.cfg";
		}
		else
		{
			path = (topic.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) ? "keyboard.cfg" : "lightbar.cfg");
		}
		return Path.Combine(GetConfigDirectory(), path);
	}

	private static string GetConfigDirectory()
	{
		string environmentVariable = Environment.GetEnvironmentVariable("LMECHREVO_LIGHT_CFG_DIR");
		return string.IsNullOrWhiteSpace(environmentVariable) ? SettingsBackup.RoamingDirectory : environmentVariable;
	}

	private static string GetUserIntentMarkerPath()
	{
		return Path.Combine(GetConfigDirectory(), UserIntentMarkerFileName);
	}
}

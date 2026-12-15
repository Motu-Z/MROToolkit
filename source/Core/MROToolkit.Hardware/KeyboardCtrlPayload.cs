using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace MROToolkit.Hardware;

internal static class KeyboardCtrlPayload
{
	/// <summary>键盘灯主题（与 <see cref="MqttTopics.KeyboardCtrl"/> 同值，这里单列一份是为了本文件零依赖、可单独编译自测）。</summary>
	internal const string Topic = "Keyboard/Ctrl";

	/// <summary>欢迎模式帧的 RGBKB_Mode：SetEffectALL + mode="Welcome"。</summary>
	internal const string EffectModeWelcome = "Welcome";

	internal const int KeyboardColorBlocks = 7;

	/// <summary>实验注入用的"单分区 1 段"值（<c>LMECHREVO_KB_BLOCKS=1</c> 时才用；默认不用）。</summary>
	internal const int SingleZoneExperimentalColorBlocks = 1;

	/// <summary>自定义色（颜色走 ColorBuffer）时 GCU 认的色板索引，沿用老路径 0.291.x 的取值。</summary>
	internal const int CustomColorMonochromeIndex = 33;

	internal static readonly int[] DefaultManualIndexes = new int[6] { 1, 5, 9, 13, 21, 25 };

	private const int DefaultColorArgb = unchecked((int)0xFFFF0000);

	internal static Dictionary<string, object> BuildColor(int[] colorBufferArgb, int colorBlocks)
	{
		if (colorBlocks <= 0)
		{
			colorBlocks = KeyboardColorBlocks;
		}
		object[] buffer = new object[colorBlocks];
		for (int i = 0; i < colorBlocks; i++)
		{
			int argb = (colorBufferArgb != null && i < colorBufferArgb.Length) ? colorBufferArgb[i] : DefaultColorArgb;
			buffer[i] = new Dictionary<string, object>
			{
				["ID"] = i,
				["R"] = (argb >> 16) & 255,
				["G"] = (argb >> 8) & 255,
				["B"] = argb & 255
			};
		}
		return new Dictionary<string, object>
		{
			["isCircular"] = true,
			["ColorBlocks"] = colorBlocks,
			["ColorBuffer"] = buffer
		};
	}

	internal static Dictionary<string, object> BuildSetEffectAll(
		string effect,
		int light,
		int speed,
		int powerstatus = 0,
		int monochromeIndex = CustomColorMonochromeIndex,
		int[] manualIndexes = null,
		int manualInterval = 6,
		int breathingIndex = 1,
		int[] colorBufferArgb = null,
		int colorBlocks = KeyboardColorBlocks)
	{
		int[] indexes = (manualIndexes != null && manualIndexes.Length >= 6) ? manualIndexes : DefaultManualIndexes;
		return new Dictionary<string, object>
		{
			["MqttID"] = null,
			["function"] = "SetEffectALL",
			["mode"] = "Lighting",
			["effect"] = effect,
			["light"] = light.ToString(CultureInfo.InvariantCulture),
			["speed"] = speed.ToString(CultureInfo.InvariantCulture),
			["direction"] = null,
			["nv_save"] = null,
			["color"] = BuildColor(colorBufferArgb, colorBlocks),
			["backgroundcolor"] = 0,
			["alphabet"] = null,
			["solution"] = 0,
			["level"] = 0,
			["powerstatus"] = powerstatus,
			["type"] = 0,
			["MonochromeIndex"] = monochromeIndex.ToString(CultureInfo.InvariantCulture),
			["ManualIndex1"] = M(0),
			["ManualIndex2"] = M(1),
			["ManualIndex3"] = M(2),
			["ManualIndex4"] = M(3),
			["ManualIndex5"] = M(4),
			["ManualIndex6"] = M(5),
			["ManualInterval"] = manualInterval.ToString(CultureInfo.InvariantCulture),
			["BreathingIndex"] = breathingIndex.ToString(CultureInfo.InvariantCulture),
			["DefaultData"] = "",
			["AuroraSwitch"] = false
		};

		object M(int i)
		{
			return (colorBlocks > 1) ? indexes[i].ToString(CultureInfo.InvariantCulture) : null;
		}
	}

	/// <summary>欢迎模式帧：与 SetEffectALL 同构，只把 mode 改为 Welcome。</summary>
	internal static Dictionary<string, object> BuildSetWelcome(
		string effect,
		int light,
		int speed,
		int monochromeIndex = CustomColorMonochromeIndex,
		int[] manualIndexes = null,
		int manualInterval = 10,
		int breathingIndex = 1,
		int[] colorBufferArgb = null,
		int colorBlocks = KeyboardColorBlocks)
	{
		Dictionary<string, object> payload = BuildSetEffectAll(
			effect, light, speed, powerstatus: 0,
			monochromeIndex: monochromeIndex,
			manualIndexes: manualIndexes,
			manualInterval: manualInterval,
			breathingIndex: breathingIndex,
			colorBufferArgb: colorBufferArgb,
			colorBlocks: colorBlocks);
		payload["mode"] = EffectModeWelcome;
		payload["nv_save"] = null;
		return payload;
	}

	internal static Dictionary<string, object> BuildSetPower(bool on)
	{
		return new Dictionary<string, object>
		{
			["function"] = "SetPower",
			["powerstatus"] = (on ? 1 : 0)
		};
	}

	internal static Dictionary<string, object> BuildSetEffectLight(int light)
	{
		return new Dictionary<string, object>
		{
			["function"] = "SetEffectLight",
			["mode"] = "Lighting",
			["light"] = light.ToString(CultureInfo.InvariantCulture)
		};
	}

	internal static Dictionary<string, object> BuildSetLightingLevel(
		string effect,
		int light,
		int speed,
		int monochromeIndex = CustomColorMonochromeIndex,
		int[] manualIndexes = null,
		int manualInterval = 6,
		int breathingIndex = 1,
		int[] colorBufferArgb = null,
		int colorBlocks = KeyboardColorBlocks)
	{
		int[] indexes = (manualIndexes != null && manualIndexes.Length >= 6) ? manualIndexes : DefaultManualIndexes;
		return new Dictionary<string, object>
		{
			["function"] = "SetLightingLevel",
			["mode"] = "Lighting",
			["effect"] = effect,
			["light"] = light.ToString(CultureInfo.InvariantCulture),
			["speed"] = speed.ToString(CultureInfo.InvariantCulture),
			["direction"] = "None",
			["nv_save"] = "SAVE",
			["color"] = BuildColor(colorBufferArgb, colorBlocks),
			["MqttID"] = null,
			["backgroundcolor"] = 0,
			["alphabet"] = null,
			["solution"] = 0,
			["level"] = 0,
			["powerstatus"] = 0,
			["type"] = 0,
			["MonochromeIndex"] = monochromeIndex.ToString(CultureInfo.InvariantCulture),
			["ManualIndex1"] = M(0),
			["ManualIndex2"] = M(1),
			["ManualIndex3"] = M(2),
			["ManualIndex4"] = M(3),
			["ManualIndex5"] = M(4),
			["ManualIndex6"] = M(5),
			["ManualInterval"] = manualInterval.ToString(CultureInfo.InvariantCulture),
			["BreathingIndex"] = breathingIndex.ToString(CultureInfo.InvariantCulture),
			["DefaultData"] = "",
			["AuroraSwitch"] = false
		};

		object M(int i)
		{
			return (colorBlocks > 1) ? indexes[i].ToString(CultureInfo.InvariantCulture) : null;
		}
	}

	/// <summary>日志/自测用：与其它灯效日志同判据（<c>System.Text.Json</c>），字段顺序即插入顺序。</summary>
	internal static string Serialize(object payload)
	{
		try
		{
			return JsonSerializer.Serialize(payload);
		}
		catch (Exception ex)
		{
			return "<serialize failed: " + ex.Message + ">";
		}
	}

	internal static int[] SingleColorBuffer(int firstColorArgb, int colorBlocks)
	{
		int count = (colorBlocks > 0) ? colorBlocks : KeyboardColorBlocks;
		int[] buffer = new int[count];
		for (int i = 0; i < count; i++)
		{
			buffer[i] = (i == 0) ? firstColorArgb : DefaultColorArgb;
		}
		return buffer;
	}
}

// 而是**打开键盘灯设置时探测一次**，结果缓存全进程复用。
//

//   彩虹已改为**软件刷色**（见 `MechrevoHw.StartKeyboardRainbow`），与固件模式无关，

//

//   「最大亮度不能用」—— 40 系曾被判成 0~4，UI 能拖到 4，但固件只认 0~3

//

//   ② 真正探测（写 WMI / 回读 / try-finally 恢复）在
//      `MechrevoHw.ProbeKeyboardLightingCapabilities()`；

//

using System;

namespace MROToolkit.Hardware;

internal sealed class KeyboardLightingCalibration
{
	private KeyboardLightingCalibration(bool brightnessProbed, int brightnessMax, string detail)
	{
		BrightnessProbed = brightnessProbed;
		BrightnessMax = brightnessMax;
		Detail = detail;
	}

	internal bool BrightnessProbed { get; }

	internal int BrightnessMax { get; }

	internal string Detail { get; }

	internal static KeyboardLightingCalibration Conservative(int declaredBrightnessMax, string reason)
	{
		int brightnessMax = Math.Max(1, declaredBrightnessMax);
		return new KeyboardLightingCalibration(
			brightnessProbed: false,
			brightnessMax: brightnessMax,
			detail: "保守回退（" + reason + "）：亮度上限=" + brightnessMax + "（声明值）");
	}

	internal static KeyboardLightingCalibration FromProbe(int declaredBrightnessMax, int probedBrightnessMax, string detail)
	{
		int declared = Math.Max(1, declaredBrightnessMax);
		bool brightnessProbed = probedBrightnessMax >= 1;
		int brightnessMax = brightnessProbed ? Math.Clamp(probedBrightnessMax, 1, declared) : declared;
		return new KeyboardLightingCalibration(brightnessProbed, brightnessMax, detail);
	}
}

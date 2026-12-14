//   摄像头**不是无线电**（不能走 Windows.Devices.Radios）⇒ 用 Windows 的**摄像头隐私授权**：
//     HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam
//   其中 `Value`（打包应用）与 `NonPackaged\Value`（桌面应用）取值 `Allow` / `Deny`。
//

//     设置 → 隐私和安全性 → 摄像头 →「让应用使用摄像头 / 让桌面应用使用摄像头」。
//     · 立即生效（不需要重启）
//     · 但**不是** EC/固件级断电：个别绕过系统相机栈的旧程序**可能**不受影响

using System;
using Microsoft.Win32;

namespace MROToolkit.Helpers;

internal static class CameraPrivacy
{
	private const string KeyRoot =
		@"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

	private const string ValueName = "Value";

	private const string Allow = "Allow";

	private const string Deny = "Deny";

	internal static bool Available
	{
		get
		{
			try
			{
				using RegistryKey key = Registry.LocalMachine.OpenSubKey(KeyRoot, writable: true);
				return key != null;
			}
			catch
			{
				return false;
			}
		}
	}

	internal static bool TryGetDenied(out bool denied, out string note)
	{
		denied = false;
		note = string.Empty;
		try
		{
			using RegistryKey root = Registry.LocalMachine.OpenSubKey(KeyRoot, writable: false);
			if (root == null)
			{
				note = "读不到摄像头隐私键";
				return false;
			}
			string nonPackaged = ReadValue(root, "NonPackaged");
			string packaged = ReadValue(root, string.Empty);
			string effective = (nonPackaged.Length > 0) ? nonPackaged : packaged;
			if (effective.Length == 0)
			{
				note = "两项都读不到（当作未知）";
				return false;
			}
			denied = string.Equals(effective, Deny, StringComparison.OrdinalIgnoreCase);
			note = $"桌面应用={(nonPackaged.Length > 0 ? nonPackaged : "读不到")} · 打包应用={(packaged.Length > 0 ? packaged : "读不到")}";
			return true;
		}
		catch (Exception ex)
		{
			note = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	internal static bool TrySetDenied(bool deny, out string note)
	{
		note = string.Empty;
		string want = deny ? Deny : Allow;
		try
		{
			using (RegistryKey root = Registry.LocalMachine.OpenSubKey(KeyRoot, writable: true))
			{
				if (root == null)
				{
					note = "没有写权限或键不存在";
					return false;
				}
				root.SetValue(ValueName, want, RegistryValueKind.String);

				using (RegistryKey nonPackaged = root.CreateSubKey("NonPackaged", writable: true))
				{
					if (nonPackaged == null)
					{
						note = "建不了 NonPackaged 子键";
						return false;
					}
					nonPackaged.SetValue(ValueName, want, RegistryValueKind.String);
				}
			}

			if (!TryGetDenied(out bool nowDenied, out string readNote))
			{
				note = "写后回读失败：" + readNote;
				return false;
			}
			if (nowDenied != deny)
			{
				note = $"写后回读不一致（期望 {(deny ? Deny : Allow)}，实际 {(nowDenied ? Deny : Allow)}）";
				return false;
			}
			note = $"已写 {want} 并回读确认（{readNote}）";
			return true;
		}
		catch (Exception ex)
		{
			note = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	private static string ReadValue(RegistryKey root, string subKey)
	{
		try
		{
			if (subKey.Length == 0)
			{
				return root.GetValue(ValueName) as string ?? string.Empty;
			}
			using RegistryKey child = root.OpenSubKey(subKey, writable: false);
			return child?.GetValue(ValueName) as string ?? string.Empty;
		}
		catch
		{
			return string.Empty;
		}
	}
}

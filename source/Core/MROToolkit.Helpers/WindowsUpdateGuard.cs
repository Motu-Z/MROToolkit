using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Win32;

namespace MROToolkit.Helpers;

internal static class WindowsUpdateGuard
{
	private const string WuPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
	private const string WuPolicyAuKey = WuPolicyKey + @"\AU";
	private const string WaaSMedicKey = @"SYSTEM\CurrentControlSet\Services\WaaSMedicSvc";
	private const string WuauservKey = @"SYSTEM\CurrentControlSet\Services\wuauserv";

	private static readonly string[] UpdateTasks =
	{
		@"Microsoft\Windows\WindowsUpdate\Scheduled Start",
		@"Microsoft\Windows\WindowsUpdate\sih",
		@"Microsoft\Windows\WindowsUpdate\sihboot"
	};

	internal sealed class Result
	{
		private readonly List<string> _failed = new List<string>();
		private readonly List<string> _skipped = new List<string>();
		private readonly List<string> _done = new List<string>();

		/// <summary>必需项是否全部生效（<see cref="Failed" /> 为空）。</summary>
		public bool Ok => _failed.Count == 0;

		/// <summary>失败的必需项（"动作：原因"）。</summary>
		public IReadOnlyList<string> Failed => _failed;

		/// <summary>被跳过的可选项（"动作：原因"），不影响 <see cref="Ok" />。</summary>
		public IReadOnlyList<string> Skipped => _skipped;

		/// <summary>已生效的必需项。</summary>
		public IReadOnlyList<string> Done => _done;

		/// <summary>记录一项必需动作的结果。</summary>
		public void Add(string step, bool ok, string detail)
		{
			if (ok)
			{
				_done.Add(step);
				return;
			}
			_failed.Add(step + "：" + detail);
		}

		/// <summary>记录一项可选动作被跳过（不计入失败）。</summary>
		public void Skip(string step, string why)
		{
			_skipped.Add(step + "：" + why);
		}

		/// <summary>写日志用的一行摘要（成功项数 / 失败项 / 跳过项）。</summary>
		public string Summary()
		{
			string text = $"ok={_done.Count} failed={((_failed.Count == 0) ? "无" : string.Join("；", _failed))}";
			if (_skipped.Count > 0)
			{
				text = text + " skipped=" + string.Join("；", _skipped);
			}
			return text;
		}

		public string UserDetail()
		{
			string text = $"成功 {_done.Count} 项必需动作";
			if (_failed.Count > 0)
			{
				text = text + "；失败：" + string.Join("；", _failed);
			}
			if (_skipped.Count > 0)
			{
				text = text + "；跳过（可选项）：" + string.Join("；", _skipped);
			}
			return text;
		}

		public override string ToString()
		{
			return "Ok=" + Ok + " " + Summary();
		}
	}

	/// <summary>当前是否处于「禁用 Windows 自动更新」状态：任一信号命中即视为禁用中。</summary>
	public static bool? IsDisabled()
	{
		try
		{
			using RegistryKey? au = Registry.LocalMachine.OpenSubKey(WuPolicyAuKey);
			if (au?.GetValue("NoAutoUpdate") is int noAuto && noAuto == 1)
			{
				return true;
			}
			using RegistryKey? wu = Registry.LocalMachine.OpenSubKey(WuPolicyKey);
			if (wu?.GetValue("DisableWindowsUpdateAccess") is int noAccess && noAccess == 1)
			{
				return true;
			}
			if (GetServiceStart(WuauservKey) == 4 || GetServiceStart(WaaSMedicKey) == 4)
			{
				return true;
			}
			return false;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Windows update state read failed: " + ex.Message);
			return null;
		}
	}

	public static Result SetDisabled(bool disable)
	{
		Result result = new Result();
		try
		{
			foreach ((string Label, Action<Result> Step) step in CollectSteps(disable))
			{
				try
				{
					step.Step(result);
				}
				catch (Exception ex)
				{
					// 单项异常只记这一项失败，后续项照常执行（对齐 .bat 的「忽略失败、继续下一条」）。
					result.Add(step.Label, ok: false, ex.Message);
					Logger.WriteLine($"Windows update step {step.Label} threw: " + ex.Message);
				}
			}
			Logger.WriteLine($"WindowsUpdateGuard.SetDisabled({disable}) allOk={result.Ok} {result.Summary()}");
			return result;
		}
		catch (Exception ex)
		{
			result.Add("开关动作", ok: false, ex.Message);
			Logger.WriteLine("Windows update switch failed: " + ex.Message);
			return result;
		}
	}

	private static IEnumerable<(string Label, Action<Result> Step)> CollectSteps(bool disable)
	{
		if (disable)
		{
			yield return ("停止 wuauserv", delegate (Result r)
			{
				r.Add("停止 wuauserv", Run("net", "stop", "wuauserv") == 0, "退出码非 0");
			});
			yield return ("禁用 wuauserv 启动类型", delegate (Result r)
			{
				r.Add("禁用 wuauserv 启动类型", Run("sc", "config", "wuauserv", "start=disabled") == 0, "退出码非 0");
			});
			yield return ("停止 UsoSvc", delegate (Result r)
			{
				r.Add("停止 UsoSvc", Run("net", "stop", "UsoSvc") == 0, "退出码非 0");
			});
			yield return ("禁用 UsoSvc 启动类型", delegate (Result r)
			{
				r.Add("禁用 UsoSvc 启动类型", Run("sc", "config", "UsoSvc", "start=disabled") == 0, "退出码非 0");
			});
			yield return ("写入 Windows 更新策略", delegate (Result r)
			{
				WritePolicy(r, disabled: true);
				OptionalWaasMedicStart(r, start: 4);
			});
			yield return ("禁用计划任务", delegate (Result r)
			{
				SetTasksEnabled(r, enable: false);
			});
		}
		else
		{
			yield return ("恢复 wuauserv 启动类型", delegate (Result r)
			{
				r.Add("恢复 wuauserv 启动类型 auto", Run("sc", "config", "wuauserv", "start=auto") == 0, "退出码非 0");
			});
			yield return ("启动 wuauserv", delegate (Result r)
			{
				r.Add("启动 wuauserv", Run("net", "start", "wuauserv") == 0, "退出码非 0");
			});
			yield return ("恢复 UsoSvc 启动类型", delegate (Result r)
			{
				r.Add("恢复 UsoSvc 启动类型 auto", Run("sc", "config", "UsoSvc", "start=auto") == 0, "退出码非 0");
			});
			yield return ("启动 UsoSvc", delegate (Result r)
			{
				r.Add("启动 UsoSvc", Run("net", "start", "UsoSvc") == 0, "退出码非 0");
			});
			yield return ("清除 Windows 更新策略", delegate (Result r)
			{
				WritePolicy(r, disabled: false);
				RestoreWaasMedicStart(r);
			});
			yield return ("启用计划任务", delegate (Result r)
			{
				SetTasksEnabled(r, enable: true);
			});
		}
	}

	private static void WritePolicy(Result result, bool disabled)
	{
		if (disabled)
		{
			TryWritePolicy("策略 NoAutoUpdate=1", result, delegate
			{
				using RegistryKey au = Registry.LocalMachine.CreateSubKey(WuPolicyAuKey);
				au.SetValue("NoAutoUpdate", 1, RegistryValueKind.DWord);
			});

			TryWritePolicy("策略 DisableWindowsUpdateAccess=1", result, delegate
			{
				using RegistryKey wu = Registry.LocalMachine.CreateSubKey(WuPolicyKey);
				wu.SetValue("DisableWindowsUpdateAccess", 1, RegistryValueKind.DWord);
			});
			return;
		}
		TryDeletePolicyKey(result);
	}

	/// <summary>写一条策略注册表值；成功记成功项，失败把原因记进失败清单。</summary>
	private static void TryWritePolicy(string label, Result result, Action write)
	{
		try
		{
			write();
			result.Add(label, ok: true, "");
		}
		catch (Exception ex)
		{
			result.Add(label, ok: false, "写入注册表失败或被拒绝：" + ex.Message);
			Logger.WriteLine("Windows update policy write failed: " + ex.Message);
		}
	}

	/// <summary>还原时删掉整棵 WindowsUpdate 策略键树；失败把原因记进失败清单。</summary>
	private static void TryDeletePolicyKey(Result result)
	{
		try
		{
			Registry.LocalMachine.DeleteSubKeyTree(WuPolicyKey, throwOnMissingSubKey: false);
			result.Add("清除 WindowsUpdate 策略键", ok: true, "");
		}
		catch (Exception ex)
		{
			result.Add("清除 WindowsUpdate 策略键", ok: false, "删除注册表键失败或被拒绝：" + ex.Message);
			Logger.WriteLine("Windows update policy key removal failed: " + ex.Message);
		}
	}

	private static void OptionalWaasMedicStart(Result result, int start)
	{
		try
		{
			using RegistryKey medic = Registry.LocalMachine.CreateSubKey(WaaSMedicKey);
			medic.SetValue("Start", start, RegistryValueKind.DWord);
		}
		catch (Exception ex)
		{
			result.Skip("WaaSMedicSvc Start=" + start, "受保护服务（LaunchProtected=2）拒绝写入：" + ex.Message);
			Logger.WriteLine("Windows update WaaSMedicSvc Start write skipped: " + ex.Message);
		}
	}

	/// <summary>还原路径：清掉 WaaSMedicSvc\Start（可选项，受保护服务失败只警告）。</summary>
	private static void RestoreWaasMedicStart(Result result)
	{
		try
		{
			using RegistryKey? medic = Registry.LocalMachine.OpenSubKey(WaaSMedicKey, writable: true);
			medic?.DeleteValue("Start", throwOnMissingValue: false);
		}
		catch (Exception ex)
		{
			result.Skip("WaaSMedicSvc Start 还原", "受保护服务（LaunchProtected=2）拒绝写入：" + ex.Message);
			Logger.WriteLine("Windows update WaaSMedicSvc Start restore skipped: " + ex.Message);
		}
	}

	private static void SetTasksEnabled(Result result, bool enable)
	{
		string flag = enable ? "/ENABLE" : "/DISABLE";
		foreach (string task in UpdateTasks)
		{
			int exitCode = Run("schtasks", "/Change", "/TN", task, flag);
			if (exitCode == 0)
			{
				result.Add("计划任务 " + task + " -> " + flag, ok: true, "");
				Logger.WriteLine($"Windows update task {task} -> {flag} ok");
			}
			else if (IsTaskMissingExitCode(exitCode))
			{
				result.Skip("计划任务 " + task, "本机不存在（schtasks 退出码 " + exitCode + "）");
				Logger.WriteLine($"Windows update task {task} missing, skipped (exit {exitCode})");
			}
			else
			{
				result.Add("计划任务 " + task + " -> " + flag, ok: false, "schtasks 退出码 " + exitCode);
				Logger.WriteLine($"Windows update task {task} -> {flag} failed, exit {exitCode}");
			}
		}
	}

	private static bool IsTaskMissingExitCode(int exitCode)
	{
		return exitCode == 1 || exitCode == 2;
	}

	private static int? GetServiceStart(string keyPath)
	{
		using RegistryKey? key = Registry.LocalMachine.OpenSubKey(keyPath);
		return key?.GetValue("Start") is int start ? start : null;
	}

	private static int Run(string exe, params string[] args)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo
			{
				FileName = exe,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			foreach (string arg in args)
			{
				psi.ArgumentList.Add(arg);
			}
			using Process? p = Process.Start(psi);
			if (p == null)
			{
				Logger.WriteLine($"{exe} {string.Join(' ', args)} start failed: process is null");
				return -1;
			}
			if (!ProcessHelper.TryCollectOutput(p, 30_000, out string stdout, out string stderr))
			{
				Logger.WriteLine($"{exe} {string.Join(' ', args)} timed out");
				return -1;
			}
			int exitCode = p.ExitCode;
			string text = $"{exe} {string.Join(' ', args)} exit={exitCode}";
			if (stdout.Trim().Length > 0)
			{
				text = text + " out=" + Flatten(stdout);
			}
			if (stderr.Trim().Length > 0)
			{
				text = text + " err=" + Flatten(stderr);
			}
			Logger.WriteLine(text);
			return exitCode;
		}
		catch (Exception ex)
		{
			Logger.WriteLine($"{exe} run failed: " + ex.Message);
			return -1;
		}
	}

	/// <summary>把命令输出压成日志里的一行（换行换成分隔符）。</summary>
	private static string Flatten(string text)
	{
		return text.Trim().Replace("\r\n", " | ").Replace('\r', ' ').Replace('\n', ' ');
	}
}

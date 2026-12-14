using System;
using Probe;

namespace MROToolkit.Hardware;

public static class RuntimeModelSupport
{
	// 这个判定会被界面心跳、门控、诊断在 1 秒内调用很多次；每次都要开设备/读注册表，
	// 设备打不开时还会刷同一个错误。结论 5 秒内复用，日志按状态变化只记一次。
	private const int CacheTtlMs = 5000;
	private static readonly object CacheGate = new();
	private static SupportDecision? _cached;
	private static long _cachedAt;

	public static SupportDecision Current()
	{
		lock (CacheGate)
		{
			long now = Environment.TickCount64;
			if (_cached != null && now - _cachedAt < CacheTtlMs)
			{
				return _cached;
			}
			_cached = CurrentCore();
			_cachedAt = now;
			return _cached;
		}
	}

	/// <summary>丢掉缓存（硬件状态变化、驱动刚装好、连接状态变化后调用）。</summary>
	public static void InvalidateCache()
	{
		lock (CacheGate)
		{
			_cached = null;
			_cachedAt = 0;
		}
	}

	private static SupportDecision CurrentCore()
	{
		string text = ModelOverrideStateMachine.EnvironmentOverride();
		if (text != null)
		{
			return ModelOverrideStateMachine.ValidateManual(text);
		}
		if (Program.UiAuditMode)
		{
			return SupportDecision.Supported("audit");
		}
		try
		{

			// （那需要机器里有同方的 ACPI\INOU0000），它就会掉进下面的正常机型判定：而老接口机器
			// **没有 GCU、注册表也没有 ItemSupport** ⇒ 被判**不支持** ⇒ 顶部显示「未就绪」+ 只读降级
			// （一堆控件被灰），可它实际上是受支持的。
			// 老接口（root\WMI:MICommonInterface，以及将来给宝龙达准备的那套）**不经过 GCU、也不依赖
			// ACPI 机型码** ⇒ 只要探到它就一律判支持，与 ACPIDriver 能不能打开无关。

			MechrevoHw legacyHw = Program.hw;
			if (legacyHw != null && legacyHw.UsesLegacyMifs)
			{
				return SupportDecision.Supported("MICommonInterface");
			}
			if (legacyHw != null && legacyHw.UsesBaolongda)
			{

				return SupportDecision.Supported("Baolongda");
			}

			//

			//        `CreateFile("\\.\ACPIDriver") failed: Win32 error 2 系统找不到指定的文件` ❌）

			//

			if (IsBaolongdaModelByBoard())
			{
				Logger.WriteLine("模型支持判定：⭐ 主板型号命中宝龙达白名单 ⇒ ⭐ 判**受支持** ✅"
					+ "（⭐ 静态判据，⭐ 不依赖后端探测是否完成 ⚠️ —— ⭐ 这正是「更多开关整块灰掉」的修复 ✅）");
				return SupportDecision.Supported("Baolongda");
			}
			if (!AcpiDriverReadTransport.TryOpen(out AcpiDriverReadTransport transport, out string error) || transport == null)
			{
				Logger.WriteErrorIfChanged("model-identity", "Model identity unavailable: " + error);

				// **不再直接判 Unparsable**。首次安装的真实时序是：应用先起来 → GCU 服务刚注册/刚启动
				// （真机日志里 ServiceReady=0）→ MQTT 还没连上 ⇒ IsServiceServed()=false ⇒ 整机只读、

				// GCU 机型，先按"受支持"处理；等 GCU 连上后能力位与界面自然会补齐。

				if (IsServiceServed())
				{
					return SupportDecision.Supported("GCU");
				}
				if (MechrevoHw.IsGcuServiceInstalled)
				{
					return SupportDecision.Supported("GCU-installed (not connected yet)");
				}
				return SupportDecision.Unparsable();
			}
			using (transport)
			{
				SupportDecision supportDecision = ModelSupport.Determine(transport, IsServiceServed());
				ModelOverrideDecision modelOverrideDecision = ModelOverrideStateMachine.EvaluateConfigured(supportDecision);
				return modelOverrideDecision.ManualApplied ? ModelOverrideStateMachine.ValidateManual(modelOverrideDecision.EffectiveModel) : supportDecision;
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Model support determination failed: " + ex.Message);
			return SupportDecision.Unparsable();
		}
	}

	private static bool IsBaolongdaModelByBoard()
	{
		if (_baolongdaBoardHit.HasValue)
		{
			return _baolongdaBoardHit.Value;
		}
		bool hit = false;
		try
		{
			hit = BaolongdaBackend.IsBaolongdaModelWhitelisted(out string note);
			if (!hit && T14Mold.IsMold(out string t14Note))
			{
				hit = true;
				note = "T14 系列（" + t14Note + "）";
				Logger.WriteLine("模型支持判定：⭐ 静态板号判据命中 T14 系列 ⇒ 按宝龙达通道处理 ✅ —— " + note);
			}
			else if (!hit)
			{
				Logger.WriteLine("模型支持判定：⭐ 静态板号判据**未命中** ⇒ ⭐ 按非宝龙达处理 ✅（⭐ 安全方向 ✅）：" + note);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("模型支持判定：⭐ 静态板号判据异常 ⇒ ⭐ 按非宝龙达处理 ✅（⭐ 安全方向 ✅）：" + ex.Message);
			hit = false;
		}
		_baolongdaBoardHit = hit;
		return hit;
	}

	private static bool? _baolongdaBoardHit;

	public static bool IsPositivelyUnsupported(SupportDecision decision)
	{
		return decision.Reason == SupportReason.NotInSet;
	}

	public static bool ShouldDegradeToReadOnly(SupportDecision decision, bool gcuFirstConnectInProgress)
	{
		if (!gcuFirstConnectInProgress)
		{
			return !decision.IsSupported;
		}
		return false;
	}

	internal static bool IsServiceServed()
	{
		try
		{
			MechrevoHw hw = Program.hw;

			// ⇒ 必须看 GCU 连接而不是 IsConnected，否则老接口机型会被误判成 "GCU 已服务"。

			if (hw != null && hw.IsGcuConnected)
			{
				return true;
			}

			if (hw != null && hw.UsesBuiltInModes)
			{
				return true;
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("Service-served probe (MQTT) failed: " + ex.Message);
		}
		try
		{
			return MechrevoDeviceCapabilities.HasItemSupportContent();
		}
		catch (Exception ex2)
		{
			Logger.WriteLine("Service-served probe (ItemSupport) failed: " + ex2.Message);
			return false;
		}
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using PawnIO;

namespace MROToolkit.Hardware;

internal sealed class IntelAperfFrequencyReader : IDisposable
{
	private const uint MsrMperf = 0xE7;
	private const uint MsrAperf = 0xE8;
	private const int MeasurementWindowMs = 150;

	private readonly object _gate = new();
	private PawnIOWrapper? _pawn;
	private long _nextLoadAttemptTick;
	private bool _disposed;

	internal bool TrySample(int fallbackBaseMhz, out int averageMhz, out string detail)
	{
		averageMhz = 0;
		detail = "";
		if (!CpuVendor.IsIntel || !X86Base.IsSupported)
		{
			detail = "非 Intel CPU";
			return false;
		}
		if (!EnsureLoaded())
		{
			detail = "PawnIO IntelMSR 不可用";
			return false;
		}

		IReadOnlyList<ProcessorTarget> targets = ProcessorAffinity.ActiveLogicalProcessors();
		if (targets.Count == 0)
		{
			detail = "无可用逻辑处理器";
			return false;
		}

		List<Baseline> baselines = new(targets.Count);
		int fallbackMaxMhz = fallbackBaseMhz > 0 ? fallbackBaseMhz * 2 : 0;
		foreach (ProcessorTarget target in targets)
		{
			Baseline item = default;
			bool ok = ProcessorAffinity.RunOn(target, () =>
			{
				(int baseMhz, int maxMhz) = ReadCurrentCoreFrequencyInfo();
				if (baseMhz <= 0)
				{
					baseMhz = fallbackBaseMhz;
				}
				if (maxMhz <= 0)
				{
					maxMhz = fallbackMaxMhz;
				}
				if (baseMhz <= 0 || !TryReadCounters(out ulong mperf, out ulong aperf))
				{
					return false;
				}
				item = new Baseline(target, mperf, aperf, baseMhz, maxMhz);
				return true;
			});
			if (ok)
			{
				baselines.Add(item);
			}
		}
		if (baselines.Count == 0)
		{
			detail = "没有核心完成基线采样";
			return false;
		}

		Thread.Sleep(MeasurementWindowMs);

		long totalMhz = 0;
		int valid = 0;
		foreach (Baseline before in baselines)
		{
			bool ok = ProcessorAffinity.RunOn(before.Target, () =>
			{
				if (!TryReadCounters(out ulong mperf, out ulong aperf))
				{
					return false;
				}
				if (!TryComputeMhz(before.BaseMhz, before.MaxMhz,
					before.Mperf, before.Aperf, mperf, aperf, out double mhz))
				{
					return false;
				}
				totalMhz += (long)Math.Round(mhz);
				return true;
			});
			if (ok)
			{
				valid++;
			}
		}

		// C6 休眠核会让计数器停止；占比不足时交给下一级全核接口。
		if (valid == 0 || valid * 4 < targets.Count * 3)
		{
			detail = $"有效核心不足 {valid}/{targets.Count}";
			return false;
		}
		averageMhz = (int)Math.Round((double)totalMhz / valid);
		detail = $"全核 {averageMhz} MHz ({valid}/{targets.Count})";
		return averageMhz > 0;
	}

	internal static bool TryComputeMhz(
		int baseMhz,
		int maximumMhz,
		ulong mperfBefore,
		ulong aperfBefore,
		ulong mperfAfter,
		ulong aperfAfter,
		out double mhz)
	{
		mhz = 0;
		uint deltaMperf = unchecked((uint)(mperfAfter - mperfBefore));
		uint deltaAperf = unchecked((uint)(aperfAfter - aperfBefore));
		if (baseMhz <= 0 || deltaMperf == 0)
		{
			return false;
		}
		mhz = baseMhz * ((double)deltaAperf / deltaMperf);
		return CpuFrequencySampler.IsWithinPlausibleRange(mhz, baseMhz, maximumMhz);
	}

	private bool EnsureLoaded()
	{
		lock (_gate)
		{
			if (_disposed)
			{
				return false;
			}
			if (_pawn?.IsModuleLoaded == true)
			{
				return true;
			}
			long now = Environment.TickCount64;
			if (now < _nextLoadAttemptTick)
			{
				return false;
			}
			try
			{
				using Stream? stream = PawnIOModuleLoader.Open("MROToolkit.IntelMSR.bin");
				if (stream == null)
				{
					_nextLoadAttemptTick = now + 30000;
					return false;
				}
				using MemoryStream memory = new();
				stream.CopyTo(memory);
				PawnIOWrapper pawn = new();
				if (pawn.Connect() != PawnIOWrapper.ConnectResult.OK || !pawn.LoadModule(memory.ToArray()))
				{
					pawn.Dispose();
					_nextLoadAttemptTick = now + 30000;
					return false;
				}
				_pawn = pawn;
				return true;
			}
			catch
			{
				_nextLoadAttemptTick = now + 30000;
				return false;
			}
		}
	}

	private bool TryReadCounters(out ulong mperf, out ulong aperf)
	{
		mperf = 0;
		aperf = 0;
		lock (_gate)
		{
			if (_disposed || _pawn?.IsModuleLoaded != true)
			{
				return false;
			}
			ulong[] output = new ulong[1];
			if (!_pawn.Execute("ioctl_read_msr", new[] { (ulong)MsrMperf }, output))
			{
				return false;
			}
			mperf = output[0];
			if (!_pawn.Execute("ioctl_read_msr", new[] { (ulong)MsrAperf }, output))
			{
				return false;
			}
			aperf = output[0];
			return true;
		}
	}

	private static (int BaseMhz, int MaxMhz) ReadCurrentCoreFrequencyInfo()
	{
		if (X86Base.CpuId(0, 0).Eax < 0x16)
		{
			return (0, 0);
		}
		var frequency = X86Base.CpuId(0x16, 0);
		int baseMhz = frequency.Eax & 0xFFFF;
		int maxMhz = frequency.Ebx & 0xFFFF;
		return baseMhz > 0 && maxMhz >= baseMhz ? (baseMhz, maxMhz) : (baseMhz, 0);
	}

	public void Dispose()
	{
		lock (_gate)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			_pawn?.Dispose();
			_pawn = null;
		}
	}

	private readonly record struct Baseline(
		ProcessorTarget Target, ulong Mperf, ulong Aperf, int BaseMhz, int MaxMhz);
}

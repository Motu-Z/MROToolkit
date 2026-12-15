using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MROToolkit.Hardware;

internal readonly record struct ProcessorTarget(ushort Group, byte Number);

internal static class ProcessorAffinity
{
	private const ushort AllProcessorGroups = 0xFFFF;

	[StructLayout(LayoutKind.Sequential)]
	private struct GroupAffinity
	{
		public ulong Mask;
		public ushort Group;
		public ushort Reserved1;
		public ushort Reserved2;
		public ushort Reserved3;
	}

	[DllImport("kernel32.dll")]
	private static extern ushort GetActiveProcessorGroupCount();

	[DllImport("kernel32.dll")]
	private static extern uint GetActiveProcessorCount(ushort groupNumber);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool SetThreadGroupAffinity(IntPtr thread, ref GroupAffinity affinity, out GroupAffinity previous);

	[DllImport("kernel32.dll")]
	private static extern IntPtr GetCurrentThread();

	internal static IReadOnlyList<ProcessorTarget> ActiveLogicalProcessors()
	{
		List<ProcessorTarget> targets = new();
		try
		{
			ushort groupCount = GetActiveProcessorGroupCount();
			for (ushort group = 0; group < groupCount; group++)
			{
				uint count = Math.Min(GetActiveProcessorCount(group), 64u);
				for (byte number = 0; number < count; number++)
				{
					targets.Add(new ProcessorTarget(group, number));
				}
			}
		}
		catch
		{
			targets.Clear();
		}
		if (targets.Count == 0)
		{
			int count = Math.Clamp(Environment.ProcessorCount, 1, 64);
			for (byte number = 0; number < count; number++)
			{
				targets.Add(new ProcessorTarget(0, number));
			}
		}
		return targets;
	}

	internal static bool RunOn(ProcessorTarget target, Func<bool> action)
	{
		if (action == null || target.Number >= 64)
		{
			return false;
		}
		GroupAffinity desired = new()
		{
			Mask = 1UL << target.Number,
			Group = target.Group
		};
		IntPtr thread = GetCurrentThread();
		if (!SetThreadGroupAffinity(thread, ref desired, out GroupAffinity previous))
		{
			return false;
		}
		try
		{
			return action();
		}
		finally
		{
			SetThreadGroupAffinity(thread, ref previous, out _);
		}
	}

	internal static int ActiveLogicalProcessorCount()
	{
		try
		{
			uint count = Math.Min(GetActiveProcessorCount(AllProcessorGroups), 1024u);
			return count > 0 ? (int)count : Math.Max(1, Environment.ProcessorCount);
		}
		catch
		{
			return Math.Max(1, Environment.ProcessorCount);
		}
	}
}

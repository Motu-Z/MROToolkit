//

//

//

//

using System;
using System.Collections.Generic;

namespace MROToolkit.Hardware;

internal readonly record struct FanCurvePoint(int TempC, int Rpm);

internal static class FanCurveEngine
{

	internal const int DefaultHysteresisC = 3;

	internal const int ProtocolMaxUnits100Rpm = BaolongdaProfile.FanManualMaxUnits100Rpm;

	internal const int ProtocolMaxRpm = ProtocolMaxUnits100Rpm * 100;

	internal static FanCurvePoint[] BuildPoints(int[] temperatures, int[] rpms)
	{
		if (temperatures == null || rpms == null
			|| temperatures.Length != rpms.Length || temperatures.Length == 0)
		{
			return Array.Empty<FanCurvePoint>();
		}
		List<FanCurvePoint> list = new List<FanCurvePoint>(temperatures.Length);
		for (int i = 0; i < temperatures.Length; i++)
		{
			if (temperatures[i] <= 0 || rpms[i] < 0)
			{
				continue;
			}
			list.Add(new FanCurvePoint(temperatures[i], rpms[i]));
		}
		if (list.Count == 0)
		{
			return Array.Empty<FanCurvePoint>();
		}
		list.Sort((FanCurvePoint a, FanCurvePoint b) => a.TempC.CompareTo(b.TempC));
		return list.ToArray();
	}

	internal static int ResolveRpm(FanCurvePoint[] points, int tempC, int minRpm, int maxRpm)
	{
		return ClampToProtocol(InterpolateRpm(points, tempC, minRpm, maxRpm));
	}

	internal static int InterpolateRpm(FanCurvePoint[] points, int tempC, int minRpm, int maxRpm)
	{
		int lo = Math.Min(minRpm, maxRpm);
		int hi = Math.Max(minRpm, maxRpm);
		if (points == null || points.Length == 0)
		{
			return lo;
		}
		if (points.Length == 1)
		{
			return Math.Clamp(points[0].Rpm, lo, hi);
		}
		if (tempC <= points[0].TempC)
		{
			return Math.Clamp(points[0].Rpm, lo, hi);
		}
		int last = points.Length - 1;
		if (tempC >= points[last].TempC)
		{
			return Math.Clamp(points[last].Rpm, lo, hi);
		}
		for (int i = 0; i < last; i++)
		{
			FanCurvePoint a = points[i];
			FanCurvePoint b = points[i + 1];
			if (tempC < a.TempC || tempC > b.TempC)
			{
				continue;
			}
			if (b.TempC == a.TempC)
			{

				return Math.Clamp(b.Rpm, lo, hi);
			}
			int rpmA = Math.Clamp(a.Rpm, lo, hi);
			int rpmB = Math.Clamp(b.Rpm, lo, hi);
			int value = rpmA + (int)Math.Round((double)(tempC - a.TempC) * (rpmB - rpmA) / (b.TempC - a.TempC));
			return Math.Clamp(value, lo, hi);
		}

		return Math.Clamp(points[last].Rpm, lo, hi);
	}

	internal static int ToUnits100Rpm(int rpm)
	{
		if (rpm <= 0)
		{
			return 0;
		}
		return Math.Clamp(rpm / 100, 0, ProtocolMaxUnits100Rpm);
	}

	private static int ClampToProtocol(int rpm)
	{
		return Math.Clamp(rpm, 0, ProtocolMaxRpm);
	}
}

internal sealed class FanCurveDecider
{
	private bool _hasLast;
	private int _lastRpm;
	private int _lastTempC;

	internal bool HasLast => _hasLast;

	internal int LastRpm => _lastRpm;

	internal int LastTempC => _lastTempC;

	internal int? Decide(FanCurvePoint[] points, int tempC, int minRpm, int maxRpm, int hysteresisC)
	{
		if (points == null || points.Length == 0)
		{
			return null;
		}
		int target = FanCurveEngine.ResolveRpm(points, tempC, minRpm, maxRpm);
		if (!_hasLast)
		{
			Accept(target, tempC);
			return target;
		}
		if (target == _lastRpm)
		{
			return null;
		}
		if (target > _lastRpm)
		{

			Accept(target, tempC);
			return target;
		}

		if (hysteresisC <= 0 || _lastTempC - tempC >= hysteresisC)
		{
			Accept(target, tempC);
			return target;
		}
		return null;
	}

	internal void Reset()
	{
		_hasLast = false;
		_lastRpm = 0;
		_lastTempC = 0;
	}

	private void Accept(int rpm, int tempC)
	{
		_hasLast = true;
		_lastRpm = rpm;
		_lastTempC = tempC;
	}
}

using System;
using System.Linq;
using System.Text.Json;

namespace MROToolkit.Hardware;

internal static class Ip3FanProfile
{
    internal const byte MaxPwm = 184;
    internal const byte MinRunningPwm = 40;
    internal const int MinimumPercent = (MinRunningPwm * 100 + MaxPwm - 1) / MaxPwm;
    internal const int IntervalMs = 2000;
    internal const int StallSamples = 3;
    internal const int StallRpm = 700;
    internal const int CriticalTemp = 95;
    internal const int ResumeTemp = 90;

    internal sealed record Settings(bool Enabled, byte[] MainTemps, int[] MainPercent,
        byte[] SecondaryTemps, int[] SecondaryPercent);

    internal static bool Matches(MachineIdentity identity, bool amd) =>
        amd && identity.WujieIp3
        && (identity.Board.Trim().TrimStartIp3Prefix().Equals("ARN39P-TF", StringComparison.OrdinalIgnoreCase)
            || (identity.Board.Trim().Equals("WUJIE 14", StringComparison.OrdinalIgnoreCase)
                && identity.Model.Trim().Equals("WUJIE 14", StringComparison.OrdinalIgnoreCase)));

    internal static Settings Load(string modeId)
    {
        try
        {
            string? stored = AppConfig.GetString(Key(modeId));
            if (!string.IsNullOrEmpty(stored) && JsonSerializer.Deserialize<Settings>(stored) is { } settings && Valid(settings))
                return settings;
        }
        catch (JsonException)
        {
        }

        return new Settings(false, [40, 55, 65, 75, 85, 95], [25, 33, 48, 65, 82, 100],
            [40, 55, 65, 75, 85, 95], [25, 30, 43, 59, 76, 100]);
    }

    internal static bool Valid(Settings settings) => ValidPoints(settings.MainTemps, settings.MainPercent)
        && ValidPoints(settings.SecondaryTemps, settings.SecondaryPercent);

    private static bool ValidPoints(byte[]? temps, int[]? percent) =>
        temps is { Length: >= 2 and <= 16 } && percent?.Length == temps.Length
        && temps.All(t => t is >= 20 and <= 110)
        && temps.Zip(temps.Skip(1), (left, right) => left < right).All(increasing => increasing)
        && percent.All(value => value is >= 0 and <= 100);

    internal static byte Target(byte[] temps, int[] percent, int temperature)
    {
        var points = new FanCurvePoint[temps.Length];
        for (int i = 0; i < points.Length; i++)
            points[i] = new FanCurvePoint(temps[i], percent[i]);
        int targetPercent = FanCurveEngine.InterpolateRpm(points, temperature, 0, 100);
        return (byte)Math.Max(MinRunningPwm, (targetPercent * MaxPwm + 50) / 100);
    }

    internal static string Key(string modeId) => "ip3_fan_curve_" + modeId;

    private static string TrimStartIp3Prefix(this string board) =>
        board.StartsWith("IP3_", StringComparison.OrdinalIgnoreCase) ? board[4..] : board;
}

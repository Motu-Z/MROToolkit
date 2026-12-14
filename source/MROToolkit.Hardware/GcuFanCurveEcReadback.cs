using System.Collections.Generic;

namespace MROToolkit.Hardware;

internal static class GcuFanCurveEcReadback
{
    private const int CpuTemperatureBase = 3840;
    private const int CpuDutyBase = 3872;
    private const int GpuTemperatureBase = 3888;
    private const int GpuDutyBase = 3920;
    private const int GpuDutySlots = 13;

    internal static bool TryVerify(bool cpu, IReadOnlyList<int> expectedDuties,
        out bool matches, out string detail)
    {
        matches = false;
        detail = "";
        int slots = cpu ? 16 : GpuDutySlots;
        int temperatureBase = cpu ? CpuTemperatureBase : GpuTemperatureBase;
        int dutyBase = cpu ? CpuDutyBase : GpuDutyBase;
        byte[] temperatures = new byte[slots];

        // 第 0 个占空比有独立槽位，温度从第 1 个逻辑点开始存储。
        int validPoints = 1;
        for (; validPoints < slots; validPoints++)
        {
            if (!AcpiDriverEc.TryReadByte(temperatureBase + validPoints - 1, out byte temperature)
                || (temperature > 120 && temperature != byte.MaxValue))
            {
                detail = "EC 曲线温度轴读取失败";
                return false;
            }
            if (temperature is 0 or byte.MaxValue)
                break;
            if (temperature < temperatures[validPoints - 1])
            {
                detail = "EC 曲线温度轴顺序无效";
                return false;
            }
            temperatures[validPoints] = temperature;
        }

        if (validPoints < 2)
        {
            detail = "EC 曲线温度轴无有效值";
            return false;
        }

        for (int i = 0; i < validPoints; i++)
        {
            if (!AcpiDriverEc.TryReadByte(dutyBase + i, out byte rawDuty) || rawDuty > 200)
            {
                detail = "EC 曲线占空比读取失败";
                return false;
            }
            int duty = rawDuty / 2;
            if (duty != expectedDuties[i])
            {
                detail = "EC 占空比第 " + (i + 1) + " 点不一致：期望 " + expectedDuties[i]
                    + "%，回读 " + duty + "%（温度 " + temperatures[i] + "℃）";
                return true;
            }
        }

        matches = true;
        detail = $"EC {validPoints} 个有效槽位的占空比回读一致";
        return true;
    }
}

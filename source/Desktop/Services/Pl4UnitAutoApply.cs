using System;
using MROToolkit.Desktop.Services;

namespace MROToolkit.Desktop.Services
{

    internal static class Pl4UnitAutoApply
    {

        internal const string DesiredKey = "pl4_unit_desired";

        private const string OpenKey = "pl4_edit_open";

        internal static bool TryGetDesired(out bool doubleUnit)
        {
            doubleUnit = false;
            try
            {
                if (!MROToolkit.AppConfig.Exists(DesiredKey))
                {
                    return false;
                }
                doubleUnit = MROToolkit.AppConfig.Get(DesiredKey, 0) != 0;
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void Record(bool doubleUnit)
        {
            try
            {
                MROToolkit.AppConfig.Set(DesiredKey, doubleUnit ? 1 : 0);
                MROToolkit.AppConfig.Flush();
                Logger.WriteError("[pl4-unit] 已记录用户设置=" + (doubleUnit ? "双倍" : "单倍"));
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[pl4-unit] 记录失败：" + ex.Message);
            }
        }

        internal static void Reset()
        {
            try
            {
                if (!MROToolkit.AppConfig.Exists(DesiredKey))
                {
                    return;
                }
                MROToolkit.AppConfig.Remove(DesiredKey);
                MROToolkit.AppConfig.Flush();
                Logger.WriteError("[pl4-unit] 已复位用户设置 ⇒ 之后不再自动下发");
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[pl4-unit] 复位失败：" + ex.Message);
            }
        }

        internal static bool ApplyIfNeeded(string trigger)
        {
            try
            {
                if (!TryGetDesired(out bool desired))
                {
                    return false;
                }
                if (!MROToolkit.AppConfig.Exists(OpenKey) || !MROToolkit.AppConfig.Is(OpenKey))
                {
                    Logger.WriteErrorIfChanged("pl4-unit-auto-skip", "[pl4-unit] " + trigger + " 跳过：实验开关未打开");
                    return false;
                }
                if (!WpfBackend.EcPl4Supported())
                {
                    Logger.WriteErrorIfChanged("pl4-unit-auto-skip", "[pl4-unit] " + trigger + " 跳过：本机不可写");
                    return false;
                }
                if (!WpfBackend.EcPl4TryRead(out bool actual))
                {
                    Logger.WriteErrorIfChanged("pl4-unit-auto-skip", "[pl4-unit] " + trigger + " 跳过：EC 读取失败");
                    return false;
                }
                if (actual == desired)
                {
                    Logger.WriteErrorIfChanged("pl4-unit-auto-same", "[pl4-unit] " + trigger + " 跳过：EC 已是" + (desired ? "双倍" : "单倍"));
                    return false;
                }
                bool ok = WpfBackend.EcPl4TrySetDouble(desired, out string detail);
                Logger.WriteError("[pl4-unit] " + trigger + " 自动下发 " + (desired ? "双倍" : "单倍") + " ⇒ " + (ok ? "OK" : "FAIL") + " · " + detail);
                if (ok)
                {
                    WpfBackend.HwOrProgram?.SetPl4UnitDouble(desired);
                }
                return ok;
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[pl4-unit] " + trigger + " 自动下发异常：" + ex.Message);
                return false;
            }
        }
    }
}

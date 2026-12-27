using System;
using MROToolkit.Mode;

namespace MROToolkit.Hardware;

// 机型适配参考：OpenRevo (https://github.com/faintonce/open-revo, GPL-3.0)。

/// <summary>
/// NUC / UMI 原生性能档：直接写 EC 的 PL1/PL2，不再经过 GCU 的模式切换。
/// 只使用已经确认的 EC 地址；风扇/GPU 仍由 EC 现有策略处理。
/// </summary>
public static class NucPerformanceMode
{
    private const int Pl1WriteAddress = 1923; // 0x783
    private const int Pl2WriteAddress = 1924; // 0x784
    private const int Pl4WriteAddress = 1925; // 0x785
    private const int FanModeAddress = 1963;  // 0x7AB · 低 4 位风扇模式
    private const int FanBoostAddress = 1873; // 0x751 · 风扇增强
    private const int DStateAddress = 1931;   // 0x78B · GPU D-State 低 3 位
    private const int CustomFlagAddress = 1798; // 0x706 · 自定义档标志（64=普通，65=自定义）

    /// <summary>NUC 原厂 Benchmark/极致狂暴档；EC 风扇模式与狂暴同为性能表，靠本标志区分。</summary>
    public const int ExtremeVisualMode = 5;

    /// <summary>
    /// 固件是否提供狂暴档。0x49F bit1 是硬件事实；读不到时回退到能力位。
    /// </summary>
    internal static bool HasFirmwareTurboMode(bool capabilityTurbo, int powerInputRaw)
        => capabilityTurbo || PowerInputDecoder.TurboModeSupport(powerInputRaw);

    /// <summary>
    /// LAPKC 版号固定走 NUC 专用性能档；其余 NUC/UMI 只有无固件狂暴档时才走专用路径，
    /// 有狂暴档的机型交由同方通用 EC 控制。
    /// </summary>
    internal static bool UsesDedicatedControl(bool isNucUmiFamily, bool isNucX15,
        bool capabilityTurbo, int powerInputRaw)
        => isNucUmiFamily && (isNucX15 || !HasFirmwareTurboMode(capabilityTurbo, powerInputRaw));

    /// <summary>
    /// 视觉档 → 档位记忆里的内置档 ID：NUC 只有静音/平衡/狂暴三档，
    /// 极致狂暴是运行期标记、不落档位记忆，自定义档由调用方按 custom 处理。
    /// </summary>
    internal static string? ModeIdForVisual(int visualMode) => visualMode switch
    {
        0 => PerfModeDefinition.BuiltInId(PerfModeKind.Balanced),
        1 => PerfModeDefinition.BuiltInId(PerfModeKind.Turbo),
        2 => PerfModeDefinition.BuiltInId(PerfModeKind.Silent),
        _ => null
    };

    /// <summary>
    /// 档位记忆里的 ID → NUC 视觉档。同方的「静音狂暴」在 NUC 上没有对应档位，一律返回 -1，
    /// 避免把该档当成狂暴显示。
    /// </summary>
    internal static int VisualForModeId(string? modeId)
    {
        if (string.IsNullOrWhiteSpace(modeId))
        {
            return -1;
        }
        if (modeId.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }
        return modeId switch
        {
            "silent" => 2,
            "balanced" => 0,
            "turbo" => 1,
            _ => -1
        };
    }

    /// <summary>
    /// 视觉档 → 控制台档位号（0 静音 / 1 平衡 / 2 狂暴 / 3 自定义）。
    /// NUC 的 EC 只回读视觉档，写进 OperatingMode 前必须按这张表换算。
    /// </summary>
    internal static int ToOperatingMode(int visualMode) => visualMode switch
    {
        0 => (int)ConsoleOperatingMode.Gaming,
        1 or ExtremeVisualMode => (int)ConsoleOperatingMode.Turbo,
        2 => (int)ConsoleOperatingMode.Office,
        3 => (int)ConsoleOperatingMode.Customize,
        _ => -1
    };

    // 极致狂暴标记：EC 上这一档与普通狂暴写同一个值，回读分不出来，所以记在配置里（跨重启有效）。
    private const string ExtremeMarkerKey = "nuc_extreme_marker";

    private static int _lastAppliedVisualMode = -1;
    private sealed record LocalModeWrite(int VisualMode, long AppliedAt);
    private static LocalModeWrite? _lastLocalModeWrite;
    private static int _selfCustomMode;
    private static int _selfCustomFanMode = -1;

    internal static bool SoftwareCustomActive => System.Threading.Volatile.Read(ref _selfCustomMode) != 0;

    internal static bool TryGetRecentLocalVisualMode(int maximumAgeMs, out int visualMode)
    {
        LocalModeWrite? write = System.Threading.Volatile.Read(ref _lastLocalModeWrite);
        visualMode = write?.VisualMode ?? -1;
        long age = write == null ? -1 : Environment.TickCount64 - write.AppliedAt;
        return write != null && age >= 0 && age <= maximumAgeMs;
    }

    internal static void NoteAppliedMode(int visualMode)
    {
        bool flushMarker = false;
        lock (TongfangEcControl.ModeWriteGate)
        {
            System.Threading.Volatile.Write(ref _selfCustomMode, visualMode == 3 ? 1 : 0);
            Program.hw?.SetSoftwareCustomModeActive(visualMode == 3);
            if (visualMode != 3)
            {
                _selfCustomFanMode = -1;
            }
            flushMarker = SetExtremeMarker(visualMode);
            System.Threading.Volatile.Write(ref _lastLocalModeWrite,
                new LocalModeWrite(visualMode, Environment.TickCount64));
        }
        // 落盘放到线程池，避免在 EC 档位锁内做文件写入。
        if (flushMarker) QueueConfigFlush();
    }

    /// <summary>
    /// 记录进入自定义前 EC 风扇档字节的低 4 位基线。固件会把自定义门控位清回进入前的档位，
    /// 自定义显示按基线维持；只有基线档位被改成其它内置档时才判定退出自定义。
    /// </summary>
    internal static void CaptureCustomBaseline(int fanModeRaw)
    {
        if (fanModeRaw < 0)
        {
            return;
        }
        lock (TongfangEcControl.ModeWriteGate)
        {
            if ((fanModeRaw & 0x10) != 0)
            {
                return;
            }
            if (System.Threading.Volatile.Read(ref _selfCustomMode) != 0 && _selfCustomFanMode >= 0)
            {
                return;
            }
            _selfCustomFanMode = fanModeRaw & 0x0F;
        }
    }

    private static void QueueConfigFlush()
    {
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try { AppConfig.Flush(); } catch { }
        });
    }

    /// <summary>当前是否切到极致狂暴（EC 1963 与普通狂暴同为 1，无法靠回读区分）。</summary>
    public static bool IsExtremeActive
    {
        get
        {
            if (_lastAppliedVisualMode == ExtremeVisualMode)
            {
                return true;
            }
            return AppConfig.Get(ExtremeMarkerKey, -1) == ExtremeVisualMode;
        }
    }

    private static bool SetExtremeMarker(int visualMode)
    {
        bool was = IsExtremeActive;
        _lastAppliedVisualMode = visualMode;
        bool now = visualMode == ExtremeVisualMode;
        if (now)
        {
            AppConfig.Set(ExtremeMarkerKey, visualMode);
        }
        else if (was)
        {
            AppConfig.Remove(ExtremeMarkerKey);
        }
        return now != was;
    }

    internal static void ClearExtremeMarker()
    {
        bool flushMarker = false;
        lock (TongfangEcControl.ModeWriteGate)
        {
            if (IsExtremeActive)
            {
                flushMarker = SetExtremeMarker(-1);
                System.Threading.Volatile.Write(ref _lastLocalModeWrite, null);
            }
        }
        if (flushMarker) QueueConfigFlush();
    }

    // 各档在 EC 中的默认 PL1/PL2 来源地址
    private static (int Pl1, int Pl2) DefaultRegisters(int visualMode) => visualMode switch
    {
        1 => (1959, 1960), // Performance
        2 => (1844, 1845), // BatterySaver
        _ => (1840, 1841)  // Balanced
    };

    private static int Pl4DefaultRegister(int visualMode) => visualMode switch
    {
        1 or 5 => 1961, // Performance / Benchmark
        2 => 1846,     // BatterySaver
        _ => 1842     // Balanced
    };

    internal static bool TryReadTurboPl1Pl2(out int pl1, out int pl2)
    {
        pl1 = pl2 = 0;
        if (TongfangEcLegacyPerformanceMode.InUse)
        {
            return TongfangEcLegacyPerformanceMode.TryReadGamingDefaults(out pl1, out pl2, out _);
        }
        (int pl1Address, int pl2Address) = DefaultRegisters(1);
        if (!AcpiDriverEc.TryReadByte(pl1Address, out byte rawPl1)
            || !AcpiDriverEc.TryReadByte(pl2Address, out byte rawPl2))
        {
            return false;
        }
        pl1 = rawPl1;
        pl2 = rawPl2;
        return true;
    }

    internal static bool TryReadTurboPl4(out byte raw)
    {
        if (TongfangEcLegacyPerformanceMode.InUse)
        {
            raw = 0;
            if (!TongfangEcLegacyPerformanceMode.TryReadGamingDefaults(out _, out _, out int pl4)
                || pl4 is < 0 or > byte.MaxValue)
            {
                return false;
            }
            raw = (byte)pl4;
            return true;
        }
        return AcpiDriverEc.TryReadByte(Pl4DefaultRegister(1), out raw);
    }

    private static (byte Pl1, byte Pl2) Fallback(int visualMode) => visualMode switch
    {
        1 => (65, 90),
        2 => (30, 60),
        _ => (45, 65)
    };

    public static bool TryApply(int visualMode, out string detail)
    {
        EcTransactionGate.Enter();
        try
        {
            lock (TongfangEcControl.ModeWriteGate)
            {
                return TryApplyCore(visualMode, out detail);
            }
        }
        finally
        {
            EcTransactionGate.Exit();
        }
    }

    private static bool TryApplyCore(int visualMode, out string detail)
    {
        detail = "";
        byte pl1;
        byte pl2;
        bool extreme = visualMode == ExtremeVisualMode;
        if (extreme)
        {
            // 原厂 Benchmark 档：固定 PL1=100W、PL2=110W，CPU 不再按普通狂暴的 EC 默认值。
            pl1 = 100;
            pl2 = 110;
            detail = "极致狂暴 PL1=100 PL2=110 ";
        }
        else
        {
            (int pl1Reg, int pl2Reg) = DefaultRegisters(visualMode);
            if (!TryReadPower(pl1Reg, out pl1) || !TryReadPower(pl2Reg, out pl2))
            {
                (pl1, pl2) = Fallback(visualMode);
                detail = "默认寄存器读取失败，使用回退值 ";
            }
        }
        if (pl1 < 5 || pl1 > 200 || pl2 < 5 || pl2 > 250 || pl1 > pl2)
        {
            detail += $"默认值异常 PL1={pl1} PL2={pl2}";
            return false;
        }

        TongfangEcControl.CancelPendingModeCleanup();
        bool write1 = TryWrite(Pl1WriteAddress, pl1);
        bool write2 = TryWrite(Pl2WriteAddress, pl2);
        int pl4 = TryRead(Pl4DefaultRegister(visualMode), out int pl4Default) && pl4Default > 0
            ? pl4Default
            : 125;
        int minPl4 = Math.Min(250, pl2 + 20);
        pl4 = Math.Clamp(pl4, minPl4, 250);
        bool write3 = TryWrite(Pl4WriteAddress, pl4);
        // 按官方控制台顺序：功耗墙 → GPU DState → 模式字节 1963。
        // 模式灯由固件按模式字节接管，不再手动写 1957。
        bool fanMode = TryApplyFanMode(visualMode, out string fanDetail);
        bool fanBoost = TryApplyFanBoost(visualMode, out string fanBoostDetail);
        bool dstate = TryApplyDState(visualMode, out string dstateDetail);
        bool finalModeRead = TryRead(FanModeAddress, out int finalMode);
        int expectedFanMode = visualMode switch { 1 or 5 => 1, 2 => 3, _ => 2 };
        bool mainStateConfirmed = fanMode && finalModeRead && (finalMode & 0x1F) == expectedFanMode;
        bool read1 = TryRead(Pl1WriteAddress, out int rb1);
        bool read2 = TryRead(Pl2WriteAddress, out int rb2);
        bool read3 = TryRead(Pl4WriteAddress, out int rb3);
        detail += $"PL1={pl1} PL2={pl2} PL4={pl4} 写入={write1 && write2 && write3} 回读={rb1}/{rb2}/{rb3} "
            + fanDetail + " " + fanBoostDetail + " " + dstateDetail;
        // 模式和功耗确认后恢复默认表，避免失败切档覆盖当前自定义曲线。
        bool coreConfirmed = write1 && write2 && write3 && read1 && read2 && read3
            && mainStateConfirmed && rb1 == pl1 && rb2 == pl2 && rb3 == pl4;
        bool ok = coreConfirmed && fanBoost && dstate;
        bool fanTableConfirmed = false;
        if (coreConfirmed)
        {
            fanTableConfirmed = TryApplyFanTableForMode(visualMode, out string fanTableDetail);
            detail += " " + fanTableDetail;
        }
        // 极致狂暴：等功耗墙与档位写入确认之后，再把可配置 TGP 拉到上限；失败只记明细。
        if (ok && extreme)
        {
            string ctgpDetail = "";
            try
            {
                EcGpuPower.TryApplyMaxCtgp(Program.hw, out ctgpDetail);
            }
            catch (Exception ex)
            {
                ctgpDetail = "GPU 功耗下发异常 " + ex.GetType().Name;
            }
            if (ctgpDetail.Length > 0)
            {
                detail += " " + ctgpDetail;
            }
        }
        // 风扇表和 GPU 功耗提交都会触发锁存，所有提交结束后再确认门控。
        bool customClear = TongfangEcControl.TryClearCustomFlag(out int customBack);
        finalModeRead = TryRead(FanModeAddress, out finalMode);
        mainStateConfirmed = mainStateConfirmed && finalModeRead && (finalMode & 0x1F) == expectedFanMode;
        // 自定义使能位与默认风扇表的确认结果只记明细：主状态已确认时不能把切档判成失败。
        ok &= mainStateConfirmed;
        detail += $" CustomClear={customClear}:0x{customBack:X2} FanTable={fanTableConfirmed} State={mainStateConfirmed}";
        // 极致狂暴标记只在真的写进去之后才置位：写失败还留着标记，恢复后的界面会显示极致狂暴，
        // 下次按性能键就按极致狂暴推算下一档，直接跳进自定义档。
        if (mainStateConfirmed)
        {
            NoteAppliedMode(ok ? visualMode : DecodeVisualMode(finalMode));
            TongfangEcControl.NoteBuiltInModeApplied();
        }
        if (!ok)
        {
            ClearExtremeMarker();
            Logger.WriteError("[nuc-mode] 档位下发未确认 mode=" + visualMode + " · " + detail);
        }
        return ok;
    }

    /// <summary>自定义档：PL1/PL2/PL4 直接写自定义 EC 槽（1923/1924/1925）。</summary>
    public static bool TryApplyCustom(int? pl1, int? pl2, int? pl4, int? tcc, out string detail, bool applyModeState = true)
    {
        EcTransactionGate.Enter();
        try
        {
            lock (TongfangEcControl.ModeWriteGate)
            {
                return TryApplyCustomCore(pl1, pl2, pl4, tcc, out detail, applyModeState);
            }
        }
        finally
        {
            EcTransactionGate.Exit();
        }
    }

    private static bool TryApplyCustomCore(int? pl1, int? pl2, int? pl4, int? tcc, out string detail, bool applyModeState)
    {
        detail = "";
        if (!pl1.HasValue || !pl2.HasValue || !pl4.HasValue)
        {
            detail = "自定义功耗墙不完整";
            return false;
        }
        if (TryRead(FanModeAddress, out int baselineFanMode))
        {
            CaptureCustomBaseline(baselineFanMode);
        }
        int p1 = Math.Clamp(pl1.Value, 5, 200);
        int p2 = Math.Clamp(pl2.Value, 5, 250);
        int headroom = PowerLimitOrder.CustomPl4HeadroomWatts(CpuVendor.IsAmd);
        int p4 = Math.Clamp(pl4.Value, Math.Min(250, p2 + headroom), 250);
        bool w1 = TryWrite(Pl1WriteAddress, p1);
        bool w2 = TryWrite(Pl2WriteAddress, p2);
        bool w3 = TryWrite(Pl4WriteAddress, p4);
        bool r1 = TryRead(Pl1WriteAddress, out int rb1);
        bool r2 = TryRead(Pl2WriteAddress, out int rb2);
        bool r3 = TryRead(Pl4WriteAddress, out int rb3);
        // 原厂自定义模式标志：1798=65（必须在 trigger 之后锁存）
        // CPU 温度墙：Intel 30 系 TjMax=100℃，EC 写的是 TCC offset：
        //   启用 = 0x80 | (100 - target)
        //   关闭 = 清除 bit7，保留/回落到安全 offset（95℃）
        bool tccOk = true;
        int tccRaw = 0;
        // 关闭温度墙时算出来的就是 EC 里原有的值：记下读到的原值，回读一致就不重复写。
        int tccCurrent = 0;
        bool tccHaveCurrent = false;
        // 温度墙走哪条通道由机型声明给：tcc.smu=1 ⇒ 走 SMU（Tctl 上限），EC 的 0x786 一律不碰；
        // tcc.disabled=1 ⇒ EC 侧完全不写（该地址在这些机型上是风扇曲线区）。
        bool tccViaSmu = DeclarationRuntime.Flag("tcc", "smu");
        bool tccDisabled = DeclarationRuntime.Flag("tcc", "disabled");
        int tccBack = 0;
        bool tccSkip = false;
        bool stateOk = true;
        if (tccViaSmu)
        {
            tccOk = TryApplyTempWallViaSmu(tcc, out string wallDetail);
            detail += wallDetail;
        }
        else if (!tccDisabled)
        {
            if (CpuVendor.IsIntel)
            {
                if (tcc.HasValue)
                {
                    // 11800H TjMax = 100℃；EC 存 TCC offset。
                    int target = Math.Clamp(tcc.Value, 60, 100);
                    tccRaw = 0x80 | ((100 - target) & 0x7F);
                }
                else
                {
                    int current = 0;
                    bool read = TryRead(1926, out current);
                    tccHaveCurrent = read;
                    tccCurrent = current;
                    int factoryOffset = read ? (current & 0x7F) : -1;
                    // 0 是合法值（默认温度墙 100℃），不能把 0 当成无效值改成 5。
                    tccRaw = (factoryOffset is >= 0 and <= 30) ? factoryOffset : 5;
                }
            }
            else
            {
                // AMD 判据：EC 接受字面摄氏度，bit7 为启用位。
                if (tcc.HasValue)
                {
                    tccRaw = 0x80 | (Math.Clamp(tcc.Value, 60, 105) & 0x7F);
                }
                else
                {
                    int current = 0;
                    bool read = TryRead(1926, out current);
                    tccHaveCurrent = read;
                    tccCurrent = current;
                    int factoryCelsius = read ? (current & 0x7F) : -1;
                    tccRaw = (factoryCelsius is >= 60 and <= 105) ? factoryCelsius : 95;
                }
            }
            tccSkip = !tcc.HasValue && tccHaveCurrent && tccCurrent == tccRaw;
            tccOk = tccSkip || TryWrite(1926, tccRaw);
            bool tccRead = TryRead(1926, out tccBack);
            // 官方只要求写入成功；EC 对 TCC 的回读可能是掩码后的值，不能因此判整个自定义档失败。
            tccOk = tccOk && tccRead;
        }
        bool powerConfirmed = w1 && w2 && w3 && r1 && r2 && r3 && tccOk
            && rb1 == p1 && rb2 == p2 && rb3 == p4;
        if (powerConfirmed && applyModeState)
        {
            stateOk = TongfangEcControl.TryApplyMode(3, out string stateDetail,
                includeVendorLighting: false, assumeFirmwareCustomSlot: true);
            detail += " · " + stateDetail;
        }
        bool allOk = powerConfirmed && stateOk;
        // 技术明细只进日志；返回给界面的只说明"设了多少、成没成"。
        Logger.WriteLine("[ec-power] 自定义 PL1=" + p1 + " PL2=" + p2 + " PL4=" + p4
            + " 写入=" + (w1 && w2 && w3) + " 回读=" + rb1 + "/" + rb2 + "/" + rb3
            + " · TCC=" + (tccViaSmu ? "SMU" : "0x" + tccRaw.ToString("X2")) + "(" + (tcc.HasValue ? "开" : "关") + ")"
            + (tccViaSmu ? "SMU 通道" : (tccDisabled ? "本机是风扇表跳过" : (tccSkip ? "回读一致跳过" : ""))) + " 写入=" + tccOk
            + " 回读=0x" + tccBack.ToString("X2"));
        detail = "CPU 功耗 " + p1 + "/" + p2 + "/" + p4 + " W · 温度墙 " + (tcc.HasValue ? "开启" : "关闭")
            + " · " + (allOk ? "已生效" : ((w1 && w2 && w3 && tccOk) ? "已应用（未验证）" : "未生效"));
        return allOk;
    }

    /// <summary>
    /// 温度墙走 SMU（Tctl 上限）：与功耗墙分开，EC 侧一个字节都不写。
    /// 命令被接受后再读一次 PM 表确认；SMU 会话不可用时如实报失败，不退回去写 EC。
    /// </summary>
    private static bool TryApplyTempWallViaSmu(int? tcc, out string detail)
    {
        detail = "";
        if (!tcc.HasValue)
        {
            detail += "温度墙=未设置 ";
            return true;
        }
        int target = Math.Clamp(tcc.Value, 60, 105);
        PawnIO.RyzenSmuService smu = null;
        try
        {
            smu = MROToolkit.Mode.ModeControl.SharedSmu;
        }
        catch
        {
        }
        if (smu == null || !smu.IsInitialized)
        {
            detail += "温度墙=" + target + "℃(SMU 不可用) ";
            Logger.WriteError("[smu-wall] 温度墙未下发：SMU 会话不可用");
            return false;
        }
        PawnIO.SmuStatus status = smu.SetTctlTemp(target);
        int readback = -1;
        try
        {
            PawnIO.PowerLimits limits = smu.GetPowerLimits();
            if (limits != null)
            {
                readback = (int)Math.Round(limits.TctlTemp);
            }
        }
        catch
        {
        }
        bool writeOk = status == PawnIO.SmuStatus.OK;
        // 有回读就按回读判，读不到时以命令被接受为准（不同固件对 Tctl 回读判据不一致）。
        bool verified = writeOk && (readback < 0 || readback == target);
        detail += "温度墙=" + target + "℃(SMU " + status + (readback >= 0 ? " · 回读=" + readback + "℃" : " · 无回读") + ") ";
        Logger.WriteLine("[smu-wall] 温度墙下发 target=" + target + "℃ ⇒ " + status + "(0x" + ((uint)status).ToString("X2")
            + ") 回读=" + (readback < 0 ? "读不到" : readback + "℃") + " 确认=" + verified);
        return verified;
    }

    private static bool TryApplyModeLed(int visualMode, out string detail)
    {
        detail = "";
        // 原厂 Power LED 状态在 1957 低 2 位，不是 1963。
        const int LedAddress = 1957;
        if (!TryRead(LedAddress, out int current) || current < 0 || current > 255)
        {
            detail = "ModeLED 读取失败";
            return false;
        }
        int mode = visualMode switch
        {
            0 => 2, // 平衡
            1 => 1, // 狂暴
            2 => 3, // 静音
            _ => 0
        };
        int ledBits = mode switch
        {
            1 => 1,
            2 => 0,
            3 => 2,
            _ => 0
        };
        int value = (current & 0xFC) | ledBits;
        bool write = TryWrite(LedAddress, value);
        bool read = TryRead(LedAddress, out int after);
        detail = $"ModeLED mode={mode} bits={ledBits} 写入={write} 回读=0x{after:X2}";
        return write && read && (after & 0x03) == ledBits;
    }

    private static bool TryApplyFanMode(int visualMode, out string detail)
    {
        detail = "";
        if (!TryRead(FanModeAddress, out int current) || current < 0 || current > 255)
        {
            detail = "风扇模式读取失败";
            return false;
        }
        int wanted = visualMode switch
        {
            1 or 5 => 1, // Performance / Benchmark（原厂 Benchmark 也写性能风扇表）
            2 => 3,      // Quiet
            _ => 2       // Standard
        };
        // bit4 是自定义门控：写内置档时必须清掉，否则回读会一直当成自定义。
        int value = (current & 0xE0) | wanted;
        bool write = TryWrite(FanModeAddress, value);
        bool read = TryRead(FanModeAddress, out int back);
        detail += $"FanMode=0x{value:X2} 写入={write} 回读=0x{back:X2}";
        return write && read && back == value;
    }

    private static bool TryApplyFanBoost(int visualMode, out string detail)
    {
        if (!TryRead(FanBoostAddress, out int current) || current < 0 || current > 255)
        {
            detail = "档位字节读取失败";
            return false;
        }
        // 0x751：平衡 0x00，性能/自定义 0x10，静音 0xA0；bit6 是强冷位，必须原样保留。
        int clamp = visualMode switch
        {
            2 => 0xA0,
            1 or 5 or 3 => 0x10,
            _ => 0x00
        };
        int value = (current & 0xC0) | clamp;
        bool write = TryWrite(FanBoostAddress, value);
        bool read = TryRead(FanBoostAddress, out int back);
        detail = $"FanBoost={value} 写入={write} 回读={back}";
        return write && read && back == value;
    }

    private static bool TryApplyDState(int visualMode, out string detail)
    {
        detail = "";
        int defaultAddress = visualMode switch { 1 or 5 => 1962, 2 => 1847, _ => 1843 };
        int defaultDState;
        if (visualMode == ExtremeVisualMode)
        {
            // 原厂 Benchmark profile 固定 GPU DState=1。
            defaultDState = 1;
        }
        else if (!TryRead(defaultAddress, out defaultDState) || defaultDState < 0 || defaultDState > 7)
        {
            detail = "DState 默认值读取失败";
            return false;
        }
        if (!TryRead(DStateAddress, out int current) || current < 0 || current > 255)
        {
            detail = "DState 当前值读取失败";
            return false;
        }
        int value = (current & 0xF8) | defaultDState;
        bool write = TryWrite(DStateAddress, value);
        bool read = TryRead(DStateAddress, out int back);
        detail = $"DState 0x{value:X2} 写入={write} 回读=0x{back:X2}";
        return write && read && back == value;
    }

    /// <summary>读 EC 1963 低 4 位，换算成 LM 视觉模式：1=狂暴、2=平衡、3=静音。</summary>
    private static bool TryApplyFanTableForMode(int visualMode, out string detail)
    {
        detail = "";
        try
        {
            bool ok = NucFanTable.TryApplyDefaultMode(visualMode, out detail);
            Logger.WriteLine("[nuc-mode] 默认风扇表 mode=" + visualMode + " ok=" + ok + " · " + detail);
            return ok;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    public static bool TryReadVisualMode(out int visualMode)
    {
        lock (TongfangEcControl.ModeWriteGate)
        {
            return TryReadVisualModeCore(out visualMode);
        }
    }

    private static bool TryReadVisualModeCore(out int visualMode)
    {
        bool haveFanMode = TryRead(FanModeAddress, out int raw) && raw >= 0;
        if (!haveFanMode)
        {
            visualMode = -1;
            return false;
        }
        int decoded = DecodeVisualMode(raw);
        if (decoded == 3)
        {
            visualMode = 3;
            return true;
        }
        if (System.Threading.Volatile.Read(ref _selfCustomMode) != 0)
        {
            // 固件会把自定义门控位清回进入前的内置档：门控位没了不等于退出自定义。
            // 仍是进入自定义时的基线档位就维持自定义；被外部改到其它档位才退出。
            int fanMode = raw & 0x0F;
            if (_selfCustomFanMode < 0)
            {
                _selfCustomFanMode = fanMode;
                visualMode = 3;
                return true;
            }
            if (fanMode == _selfCustomFanMode)
            {
                visualMode = 3;
                return true;
            }
            System.Threading.Volatile.Write(ref _selfCustomMode, 0);
            _selfCustomFanMode = -1;
        }
        visualMode = decoded;
        return visualMode >= 0;
    }

    /// <summary>0x7AB 回读解码（纯函数，便于离线断言）。</summary>
    internal static int DecodeVisualMode(int fanModeRaw)
    {
        int fanMode = fanModeRaw & 0x0F;
        // 0x7AB bit4 是自定义门控；固件可能在运行中把 0x706 改回 0x40，但门控位仍保留。
        bool customGate = (fanModeRaw & 0x10) != 0;
        // 0x706 的 65 只在本程序下发自定义时写入，固件切内置档不一定清它；
        // 低 4 位在自定义写入时只保留原 bit0，拿它做“基线相等”会误判狂暴/平衡，所以只认门控位。
        if (customGate)
        {
            return 3;
        }
        return fanMode switch
        {
            0 or 2 => 0, // 开机默认值与标准档写入值都算平衡档
            1 => 1,
            3 => 2,
            _ => -1
        };
    }

    private static bool TryRead(int address, out int value)
    {
        if (AcpiDriverEc.TryReadByte(address, out byte byteValue))
        {
            value = byteValue;
            return true;
        }
        if (EcPortIo.TryReadByteStable(address, out int legacy, out _))
        {
            value = legacy;
            return true;
        }
        value = -1;
        return false;
    }

    private static bool TryWrite(int address, int value)
    {
        if (AcpiDriverEc.TryWriteByte(address, value))
        {
            return true;
        }
        return EcPortIo.TryWriteByte(address, value);
    }

    private static bool TryReadPower(int address, out byte value)
    {
        value = 0;
        if (!TryRead(address, out int raw) || raw < 0 || raw > 255)
        {
            return false;
        }
        value = (byte)raw;
        return true;
    }
}

using System;
using MROToolkit.Contracts;

namespace MROToolkit.Hardware;

/// <summary>固件灯效协议常量与已退役码表（仅作兼容回落判定，不参与效果列表）。</summary>
internal static class FirmwareProtocol
{
    internal const int CustomFrameCode = 51;
    internal const int CustomFrameMode = EffectRegistry.FirmwareBase + CustomFrameCode;

    /// <summary>实测坏掉或与其它码完全重复的固件码：加载/存档时回落到默认波浪（1003）。</summary>
    internal static readonly int[] RetiredCodes = { 7, 18, 19, 22, 33, 52, 163, 164, 165 };

    internal static bool IsRetired(int code) => Array.IndexOf(RetiredCodes, code) >= 0;

    internal static bool IsCustomFrameMode(int mode) => mode == CustomFrameMode;
}

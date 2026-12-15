using System.Linq;
using MROToolkit.Contracts;
using Xunit;

namespace MROToolkit.Tests;

public class EffectRegistryTests
{
    private static int Mode(int code) => HidStreamerEffects.FirmwareBase + code;

    [Fact]
    public void RegistryCoversLocalAndFirmwareModes()
    {
        var localModes = EffectRegistry.Variants
            .Where(v => v.Backend == EffectBackend.Local)
            .Select(v => v.Mode)
            .OrderBy(m => m)
            .ToArray();
        Assert.Equal(Enumerable.Range(0, 24).Where(m => m != 13).ToArray(), localModes);

        var firmwareCodes = EffectRegistry.Variants
            .Where(v => v.Backend == EffectBackend.Firmware)
            .Select(v => v.FirmwareCode)
            .OrderBy(c => c)
            .ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 9, 10, 14, 17, 18, 19, 21, 22, 33, 52, 163, 164, 165 }, firmwareCodes);
        Assert.Equal(43, EffectRegistry.Variants.Select(v => v.Id).Distinct().Count());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(9)]
    [InlineData(14)]
    [InlineData(21)]
    public void PaletteFirmwareEffectsUseSevenSlots(int code)
    {
        Assert.Equal(EffectColorBehavior.Palette7, EffectRegistry.ColorOf(Mode(code)));
        Assert.True(HidStreamerEffects.IsPalette(Mode(code)));
        Assert.Equal((byte)8, HidStreamerEffects.FirmwareFrame(Mode(code), 0x20, 80, 5, 1)[6]);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(52)]
    public void FixedPaletteEffectsDoNotAskForColorSlots(int code)
    {
        Assert.Equal(EffectColorBehavior.None, EffectRegistry.ColorOf(Mode(code)));
        Assert.False(HidStreamerEffects.IsPalette(Mode(code)));
    }

    [Fact]
    public void DisabledFirmwareFallsBackOnLoadButStillBuildsFrames()
    {
        Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(Mode(7)));
        Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(Mode(163), supportsExtendedWaves: true));
        Assert.False(KeyboardFirmwareEffects.AllowsEffect(163, supportsExtendedWaves: true));
        Assert.Equal((byte)3, HidStreamerEffects.FirmwareFrame(Mode(163), 0x20, 80, 5, 1, supportsExtendedWaves: true)[3]);
    }

    [Fact]
    public void DirectionCapabilityMatchesCapture()
    {
        Assert.Equal(EffectDirectionKind.Wave4, EffectRegistry.DirectionOf(Mode(3)));
        Assert.Equal(EffectDirectionKind.Wave4, EffectRegistry.DirectionOf(Mode(9)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(4)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(6)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(17)));
        Assert.Equal(EffectDirectionKind.None, EffectRegistry.DirectionOf(Mode(1)));
        Assert.Equal(EffectDirectionKind.None, EffectRegistry.DirectionOf(Mode(14)));
    }

    [Fact]
    public void StatusHidesDisabledItems()
    {
        Assert.False(EffectRegistry.IsVerified(Mode(7)));
        Assert.False(EffectRegistry.IsVerified(Mode(18)));
        Assert.False(EffectRegistry.IsVerified(Mode(163)));
        Assert.True(EffectRegistry.IsVerified(Mode(3)));
        Assert.True(EffectRegistry.IsVerified(0));
        Assert.False(EffectRegistry.IsVerified(2));
    }

    [Fact]
    public void LegacyAliasAndUiFlagsStayCompatible()
    {
        Assert.True(HidStreamerEffects.HasColor(13));
        Assert.True(HidStreamerEffects.HasSpeed(13));
        Assert.True(HidStreamerEffects.HasColor(0));
        Assert.False(HidStreamerEffects.HasColor(2));
        Assert.False(HidStreamerEffects.HasSpeed(3));
        Assert.True(HidStreamerEffects.HasSpeed(Mode(2)));
        Assert.False(HidStreamerEffects.HasSpeed(Mode(1)));
    }
}

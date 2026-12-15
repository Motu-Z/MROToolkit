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
        Assert.Equal(Enumerable.Range(0, 24).Where(m => m != 13 && m != 12 && m != 14 && m != 15 && m != 16 && m != 17 && m != 22).Concat(new[] { 29, 30, 36, 39, 42, 43 }).OrderBy(m => m).ToArray(), localModes);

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
        Assert.True(EffectRegistry.IsVerified(2));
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

    [Fact]
    public void VariantsCarryFamilyEffectAndStyleIds()
    {
        Assert.All(EffectRegistry.Variants, v =>
        {
            Assert.False(string.IsNullOrWhiteSpace(v.FamilyId));
            Assert.False(string.IsNullOrWhiteSpace(v.EffectId));
            Assert.False(string.IsNullOrWhiteSpace(v.StyleId));
            Assert.False(string.IsNullOrWhiteSpace(v.SchemaId));
        });

        EffectVariant rainbow = EffectRegistry.Find(4)!;
        Assert.Equal(EffectFamilies.Flow, rainbow.FamilyId);
        Assert.Equal("rainbow", rainbow.EffectId);
        Assert.Equal("center-k", rainbow.StyleId);
        Assert.Equal(EffectFamilies.Firmware, EffectRegistry.Find(Mode(3))!.FamilyId);
        Assert.Equal(EffectFamilies.Ambient, EffectRegistry.Find(11)!.FamilyId);
        Assert.Equal(EffectFamilies.Dynamic, EffectRegistry.Find(23)!.FamilyId);
    }

    [Fact]
    public void LegacyModesRedirectWithoutRewritingConfig()
    {
        Assert.Equal(18, LegacyModeMap.Entries[12]);
        Assert.Equal(19, LegacyModeMap.Entries[13]);
        Assert.Equal(18, LegacyModeMap.Entries[14]);
        Assert.Equal(26, LegacyModeMap.Entries[15]);
        Assert.Equal(26, LegacyModeMap.Entries[16]);
        Assert.Equal(26, LegacyModeMap.Entries[17]);
        Assert.Equal(28, LegacyModeMap.Entries[22]);

        Assert.Equal(18, LegacyModeMap.Resolve(12));
        Assert.Equal(19, LegacyModeMap.Resolve(13));
        Assert.Equal(18, LegacyModeMap.Resolve(14));
        Assert.True(EffectRegistry.IsVerified(LegacyModeMap.Resolve(15)));
        Assert.True(EffectRegistry.IsVerified(LegacyModeMap.Resolve(22)));
        Assert.Equal(23, LegacyModeMap.Resolve(23));
        Assert.Equal(2, LegacyModeMap.Resolve(2));
    }
}

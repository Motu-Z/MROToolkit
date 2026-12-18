using System.Linq;
using MROToolkit.Contracts;
using MROToolkit.Hardware;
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
            .Distinct()
            .OrderBy(m => m)
            .ToArray();
        int[] expectedLocal = Enumerable.Range(0, 12).Where(m => m != 7)
            .Concat(new[] { 18, 19, 20, 21 })
            .Concat(Enumerable.Range(23, 28).Where(m => m is not (28 or 43 or 45)))
            .Concat(new[] { 51, 52 })
            .OrderBy(m => m)
            .ToArray();
        Assert.Equal(expectedLocal, localModes);

        var firmwareCodes = EffectRegistry.Variants
            .Where(v => v.Backend == EffectBackend.Firmware)
            .Select(v => v.FirmwareCode)
            .OrderBy(c => c)
            .ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 9, 10, 14, 17, 21, 51 }, firmwareCodes);
        Assert.Equal(57, EffectRegistry.Variants.Select(v => v.Id).Distinct().Count());
    }

    [Fact]
    public void PaletteFirmwareEffectsMatchColorBehavior()
    {
        TestTable.Run("Palette7", new[] { 2, 3, 4, 5, 6, 9, 10, 14, 17, 21 }, code =>
        {
            Assert.Equal(EffectColorBehavior.Palette7, EffectRegistry.ColorOf(Mode(code)));
            Assert.True(HidStreamerEffects.IsPalette(Mode(code)));
            Assert.Equal((byte)8, HidStreamerEffects.FirmwareFrame(Mode(code), 80, 5, 1)[6]);
        });

        Assert.Equal(EffectColorBehavior.Single, EffectRegistry.ColorOf(Mode(1)));
        TestTable.Run("FixedPalette", new[] { 51 }, code =>
        {
            Assert.Equal(EffectColorBehavior.None, EffectRegistry.ColorOf(Mode(code)));
            Assert.False(HidStreamerEffects.IsPalette(Mode(code)));
        });
    }

    [Fact]
    public void RetiredFirmwareFallsBackOnLoadAndBuildsFallbackFrame()
    {
        int[] retired = { 7, 18, 19, 22, 33, 52, 163, 164, 165 };
        Assert.All(retired, code =>
        {
            Assert.Null(EffectRegistry.FindFirmwareCode(code));
            Assert.False(EffectRegistry.Allows(code, perKeyHid: true));
            Assert.False(KeyboardFirmwareEffects.AllowsEffect(code));
            Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(Mode(code)));
            Assert.Equal((byte)3, HidStreamerEffects.FirmwareFrame(Mode(code), 80, 5, 1)[3]);
        });
        Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(Mode(99)));
        Assert.False(HidStreamerEffects.IsFirmwareAllowed(Mode(99)));

        Assert.Null(EffectRegistry.Find(Mode(7)));
        Assert.Null(EffectRegistry.Find(Mode(18)));
        Assert.Null(EffectRegistry.Find(Mode(163)));
        Assert.NotNull(EffectRegistry.Find(Mode(3)));
        Assert.NotNull(EffectRegistry.Find(0));
        Assert.NotNull(EffectRegistry.Find(2));
    }

    [Fact]
    public void CustomFrameEntryRequiresPerKeyHid()
    {
        EffectVariant variant = EffectRegistry.Find(FirmwareProtocol.CustomFrameMode);
        Assert.NotNull(variant);
        Assert.Equal(EffectBackend.Firmware, variant.Backend);
        Assert.Equal(EffectColorBehavior.None, variant.Color);
        Assert.False(variant.Speed);
        Assert.True(variant.RequiresPerKeyHid);
        Assert.False(HidStreamerEffects.IsFirmwareAllowed(FirmwareProtocol.CustomFrameMode, perKeyHid: false));
        Assert.True(HidStreamerEffects.IsFirmwareAllowed(FirmwareProtocol.CustomFrameMode, perKeyHid: true));
        Assert.True(HidStreamerEffects.IsFirmwareAllowed(Mode(3), perKeyHid: false));
        Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(FirmwareProtocol.CustomFrameMode, perKeyHid: true));
        Assert.Equal(Mode(3), HidStreamerEffects.ResolveSavedMode(FirmwareProtocol.CustomFrameMode, perKeyHid: false));
    }

    [Fact]
    public void DirectionCapabilityMatchesCapture()
    {
        Assert.Equal(EffectDirectionKind.Wave4, EffectRegistry.DirectionOf(Mode(3)));
        Assert.Equal(EffectDirectionKind.Wave4, EffectRegistry.DirectionOf(Mode(9)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(4)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(6)));
        Assert.Equal(EffectDirectionKind.Binary, EffectRegistry.DirectionOf(Mode(17)));
        Assert.Equal(1, HidStreamerEffects.DefaultDirection(Mode(4)));
        Assert.Equal(1, HidStreamerEffects.NormalizeDirection(Mode(4), 9));
        Assert.Equal(1, HidStreamerEffects.DirectionFromReverse(Mode(4), false));
        Assert.Equal(0, HidStreamerEffects.DirectionFromReverse(Mode(4), true));
        Assert.Equal(EffectDirectionKind.None, EffectRegistry.DirectionOf(Mode(1)));
        Assert.Equal(EffectDirectionKind.None, EffectRegistry.DirectionOf(Mode(14)));
    }

    [Fact]
    public void ExtraLocalStylesAreRegistered()
    {
        int[] modes = { 24, 25, 26, 27, 31, 32, 33, 34, 35, 37, 38, 40, 41, 44, 46, 47, 48, 49, 50 };
        Assert.All(modes, m =>
        {
            var variant = EffectRegistry.Find(m);
            Assert.NotNull(variant);
            Assert.Equal(EffectBackend.Local, variant!.Backend);
        });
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
        Assert.Equal(EffectFamilies.Rings, rainbow.FamilyId);
        Assert.Equal("rainbow", rainbow.EffectId);
        Assert.Equal("center", rainbow.StyleId);
        Assert.Equal(EffectFamilies.Firmware, EffectRegistry.Find(Mode(3))!.FamilyId);
        Assert.Equal(EffectFamilies.Audio, EffectRegistry.Find(11)!.FamilyId);
        Assert.Equal(EffectFamilies.Particles, EffectRegistry.Find(23)!.FamilyId);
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
        Assert.Equal(32, LegacyModeMap.Entries[7]);
        Assert.Equal(3, LegacyModeMap.Entries[22]);
        Assert.Equal(3, LegacyModeMap.Entries[28]);
        Assert.Equal(9, LegacyModeMap.Entries[43]);
        Assert.Equal(9, LegacyModeMap.Entries[45]);

        Assert.Equal(18, LegacyModeMap.Resolve(12));
        Assert.Equal(19, LegacyModeMap.Resolve(13));
        Assert.Equal(18, LegacyModeMap.Resolve(14));
        Assert.NotNull(EffectRegistry.Find(LegacyModeMap.Resolve(15)));
        Assert.NotNull(EffectRegistry.Find(LegacyModeMap.Resolve(22)));
        Assert.Equal(32, LegacyModeMap.Resolve(7));
        Assert.Equal(3, LegacyModeMap.Resolve(28));
        Assert.Null(EffectRegistry.Find(28));
        Assert.Equal(9, LegacyModeMap.Resolve(43));
        Assert.Equal(9, LegacyModeMap.Resolve(45));
        Assert.Equal(23, LegacyModeMap.Resolve(23));
        Assert.Equal(2, LegacyModeMap.Resolve(2));
    }
}

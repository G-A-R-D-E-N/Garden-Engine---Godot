namespace OpenCommonwealth.Services.Hkx;

using System;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.GameDataConversion;
using OpenCommonwealth.Services.Materials;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

internal static class HairColorRamp
{
    internal const float MidGrey = RigHairRecordResolver.HairRampMidGrey;
    private static readonly ConditionalWeakTable<RadicleEnvironment, string> Paths = new();

    // ponytail: one ramp, the playable race's HNAM (the shipped HNAMs name the same file); go per race when a mod's differs.
    private static bool _reportedMissing;

    internal static Func<float, float[]?> Reader(IRecordSource records) => row =>
    {
        var path = Paths.GetValue(records.Environment, _ => ReadPath(records));
        if (PlayerAppearanceApplier.LoadDdsImage(NpcHeadParts.AssetTexturePath(path)) is { } ramp)
            return SkinTintBake.HairPaletteColour(ramp, row, MidGrey);
        if (!_reportedMissing)
        {
            _reportedMissing = true;
            Godot.GD.PrintErr($"[HairColorRamp] cannot load the hair colour ramp '{path}'; hair is left untinted.");
        }
        return null;
    };

    private static string ReadPath(IRecordSource records) =>
        OpeningActorKeys.PlayableRaceScalar(new RadicleRecordReader(records), RigHairRecordResolver.HairRampFieldPath) ?? "";
}

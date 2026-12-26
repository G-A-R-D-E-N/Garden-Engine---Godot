using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Looks;

public enum LooksMode { Start, Face, Body, Sculpt, Hair, Feature, FeatureCategory }

public enum LooksFeature { Hair, HairColor, Beard, Eyes, Extras, Morphs, None }

public enum LooksEdit { CharGen, Haircut, BodyMod }

public sealed record LooksHint(string Text, string Key, char Glyph, string Key2 = "", char Glyph2 = '\0', bool Enabled = true, bool Enabled2 = true);

public sealed record LooksFeatureRow(string Text, string? Id, bool Applied = false);

public static class LooksMenuTabLayout
{
    public const int MaxColumnsPerRow = 3;

    public static int ColumnsFor(int tabCount)
    {
        if (tabCount <= 1)
            return 1;
        if (tabCount <= MaxColumnsPerRow)
            return tabCount;
        if (tabCount == 4)
            return 2;
        return MaxColumnsPerRow;
    }
}

internal static class LooksModeConstants
{
    internal const int RegionCount = 10;
    internal const int BeardPart = 10;
    internal const int HairPart = 11;
    internal const int NoPart = -1;
    internal const int Slide = 2;
    internal const int Rotate = 3;
    internal const int Scale = 6;
    internal const int FunctionSlots = 13;
    internal const double TriangleSize = 200;
    internal const double IntensityStep = 0.01;
    internal const double IntensityRampCeiling = 3;
    internal const double IntensityRampEffect = 0.09;
    internal const double ColorRateSlow = 0.5;
    internal const double ColorRateFast = 0.2;
    internal const double ColorRateIncreaseAt = 1;
    internal const float ThinX = 1.05f / (float)TriangleSize;
    internal const float ThinY = 174f / (float)TriangleSize;
    internal const float MuscularX = 101.05f / (float)TriangleSize;
    internal const float MuscularY = 0.8f / (float)TriangleSize;
    internal const float LargeX = 201.05f / (float)TriangleSize;
    internal const float LargeY = 174f / (float)TriangleSize;
    internal const string FaceLabelKeyHair = "$HAIR";
    internal const string FaceLabelKeyFacialHair = "$FACIAL HAIR";
    internal const string NoneKey = "$NONE";

    internal static readonly CharGenExtraCategory[] ExtraCategories = Enum.GetValues<CharGenExtraCategory>();
}

internal static class LooksInputBindings
{
    private static readonly Dictionary<string, int> AllModeInputMap = new()
    {
        ["Done"] = 0, ["Accept"] = 1, ["Cancel"] = 2, ["XButton"] = 3, ["YButton"] = 4, ["LTrigger"] = 5, ["RTrigger"] = 6,
        ["LShoulder"] = 7, ["RShoulder"] = 8, ["Left"] = 9, ["Right"] = 10, ["Up"] = 11, ["Down"] = 12,
    };

    private static readonly Dictionary<string, int> StartModeInputMapKbm = new()
    {
        ["Done"] = 0, ["F"] = 1, ["B"] = 2, ["Accept"] = 3, ["X"] = 4, ["KeyLeft"] = 5, ["KeyRight"] = 6,
    };

    private static readonly Dictionary<string, int> FaceOrHairMap = new()
    {
        ["Done"] = 0, ["KeyDown"] = 1, ["Cancel"] = 2, ["T"] = 3, ["C"] = 4,
    };

    private static readonly Dictionary<string, int>[] InputMapA =
    [
        new() { ["Done"] = 0, ["Accept"] = 1, ["B"] = 2, ["XButton"] = 3, ["YButton"] = 4, ["KeyLeft"] = 5, ["KeyRight"] = 6 },
        FaceOrHairMap,
        new() { ["Done"] = 1, ["Accept"] = 1, ["Cancel"] = 2 },
        new() { ["Done"] = 1, ["Accept"] = 1, ["Cancel"] = 2, ["KeyDown"] = 9, ["KeyUp"] = 10, ["KeyLeft"] = 7, ["KeyRight"] = 8 },
        FaceOrHairMap,
        new() { ["Done"] = 1, ["Accept"] = 1, ["Cancel"] = 2, ["Space"] = 3, ["R"] = 4, ["KeyLeft"] = 7, ["KeyRight"] = 8 },
        new() { ["Accept"] = 1, ["Cancel"] = 2, ["R"] = 4 },
    ];

    internal static int ResolveSlot(LooksMode mode, string name, bool keyboard)
    {
        var map = mode == LooksMode.Start && keyboard ? StartModeInputMapKbm : InputMapA[(int)mode];
        return map.TryGetValue(name, out var mapped) && mapped != 0 ? mapped : AllModeInputMap.GetValueOrDefault(name, -1);
    }

    internal static Action?[] Row(params Action?[] functions)
    {
        var row = new Action?[LooksModeConstants.FunctionSlots];
        Array.Copy(functions, row, functions.Length);
        return row;
    }
}

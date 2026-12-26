using System;

namespace OpenCommonwealth.Services.Audio;

public enum AcousticMaterialKind
{
    Default,
    Concrete,
    Brick,
    Stone,
    MetalThin,
    MetalThick,
    WoodThin,
    WoodThick,
    Glass,
    Earth,
    Foliage,
    Water,
    Plaster,
    Tile,
    Carpet,
    Plastic,
}

public readonly record struct AcousticMaterialProps(
    AcousticMaterialKind Kind,
    float LowAbsorption,
    float MidAbsorption,
    float HighAbsorption,
    float TransmissionLossDb,
    float TransmissionCutoffHz,
    float Scattering)
{
    public float AverageAbsorption => (LowAbsorption + MidAbsorption + HighAbsorption) / 3f;

    public float Reflectivity => Math.Clamp(1f - AverageAbsorption, 0.05f, 0.98f);

    public float ReflectionLowPassHz =>
        Math.Clamp(12000f * (1f - HighAbsorption * 0.85f), 1200f, 12000f);
}

public static class AcousticMaterialTable
{
    private static readonly AcousticMaterialProps[] Materials = BuildTable();

    private static readonly (string Token, AcousticMaterialKind Kind)[] ExactTokenRules =
    [
        ("glass", AcousticMaterialKind.Glass),
        ("window", AcousticMaterialKind.Glass),
        ("pane", AcousticMaterialKind.Glass),
        ("foliage", AcousticMaterialKind.Foliage),
        ("leaf", AcousticMaterialKind.Foliage),
        ("leaves", AcousticMaterialKind.Foliage),
        ("bush", AcousticMaterialKind.Foliage),
        ("hedge", AcousticMaterialKind.Foliage),
        ("shrub", AcousticMaterialKind.Foliage),
        ("tree", AcousticMaterialKind.Foliage),
        ("grass", AcousticMaterialKind.Foliage),
        ("vine", AcousticMaterialKind.Foliage),
        ("carpet", AcousticMaterialKind.Carpet),
        ("rug", AcousticMaterialKind.Carpet),
        ("cloth", AcousticMaterialKind.Carpet),
        ("fabric", AcousticMaterialKind.Carpet),
        ("curtain", AcousticMaterialKind.Carpet),
        ("water", AcousticMaterialKind.Water),
        ("corrugated", AcousticMaterialKind.MetalThin),
        ("sheetmetal", AcousticMaterialKind.MetalThin),
        ("metalthin", AcousticMaterialKind.MetalThin),
        ("tin", AcousticMaterialKind.MetalThin),
        ("grate", AcousticMaterialKind.MetalThin),
        ("chainlink", AcousticMaterialKind.MetalThin),
        ("steel", AcousticMaterialKind.MetalThick),
        ("iron", AcousticMaterialKind.MetalThick),
        ("metal", AcousticMaterialKind.MetalThick),
        ("armor", AcousticMaterialKind.MetalThick),
        ("bulkhead", AcousticMaterialKind.MetalThick),
        ("pipe", AcousticMaterialKind.MetalThick),
        ("concrete", AcousticMaterialKind.Concrete),
        ("cement", AcousticMaterialKind.Concrete),
        ("asphalt", AcousticMaterialKind.Concrete),
        ("brick", AcousticMaterialKind.Brick),
        ("masonry", AcousticMaterialKind.Brick),
        ("cinder", AcousticMaterialKind.Brick),
        ("stone", AcousticMaterialKind.Stone),
        ("rock", AcousticMaterialKind.Stone),
        ("granite", AcousticMaterialKind.Stone),
        ("marble", AcousticMaterialKind.Stone),
        ("rubble", AcousticMaterialKind.Stone),
        ("boulder", AcousticMaterialKind.Stone),
        ("tile", AcousticMaterialKind.Tile),
        ("ceramic", AcousticMaterialKind.Tile),
        ("porcelain", AcousticMaterialKind.Tile),
        ("linoleum", AcousticMaterialKind.Tile),
        ("plaster", AcousticMaterialKind.Plaster),
        ("drywall", AcousticMaterialKind.Plaster),
        ("sheetrock", AcousticMaterialKind.Plaster),
        ("stucco", AcousticMaterialKind.Plaster),
        ("woodthin", AcousticMaterialKind.WoodThin),
        ("plywood", AcousticMaterialKind.WoodThin),
        ("plank", AcousticMaterialKind.WoodThin),
        ("board", AcousticMaterialKind.WoodThin),
        ("wood", AcousticMaterialKind.WoodThick),
        ("timber", AcousticMaterialKind.WoodThick),
        ("log", AcousticMaterialKind.WoodThick),
        ("lumber", AcousticMaterialKind.WoodThick),
        ("earth", AcousticMaterialKind.Earth),
        ("dirt", AcousticMaterialKind.Earth),
        ("mud", AcousticMaterialKind.Earth),
        ("sand", AcousticMaterialKind.Earth),
        ("gravel", AcousticMaterialKind.Earth),
        ("soil", AcousticMaterialKind.Earth),
        ("terrain", AcousticMaterialKind.Earth),
        ("ground", AcousticMaterialKind.Earth),
        ("plastic", AcousticMaterialKind.Plastic),
        ("vinyl", AcousticMaterialKind.Plastic),
        ("rubber", AcousticMaterialKind.Plastic),
        ("tire", AcousticMaterialKind.Plastic),
    ];

    public static AcousticMaterialProps Get(AcousticMaterialKind kind)
    {
        int index = (int)kind;
        return (uint)index < (uint)Materials.Length ? Materials[index] : Materials[0];
    }

    public static AcousticMaterialProps ResolveByTag(ReadOnlySpan<char> tag)
    {
        if (tag.IsEmpty) return Materials[0];
        bool hasThin = false;
        AcousticMaterialKind matched = AcousticMaterialKind.Default;
        int i = 0;
        while (i < tag.Length)
        {
            while (i < tag.Length && !char.IsLetter(tag[i])) i++;
            if (i >= tag.Length) break;
            int start = i++;
            while (i < tag.Length && char.IsLetter(tag[i]) && !IsCamelBoundary(tag, i)) i++;
            var token = tag[start..i];
            if (token.Equals("thin".AsSpan(), StringComparison.OrdinalIgnoreCase)
                || token.Equals("sheet".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                hasThin = true;
                continue;
            }
            if (matched != AcousticMaterialKind.Default) continue;
            var candidate = MatchExactToken(token);
            if (candidate != AcousticMaterialKind.Default) matched = candidate;
        }
        if (hasThin)
        {
            if (matched == AcousticMaterialKind.MetalThick) matched = AcousticMaterialKind.MetalThin;
            else if (matched == AcousticMaterialKind.WoodThick) matched = AcousticMaterialKind.WoodThin;
        }
        return Get(matched);
    }

    public static AcousticMaterialProps ResolveByTags(string? primary, string? secondary, string? tertiary = null)
    {
        if (!string.IsNullOrEmpty(primary))
        {
            var found = ResolveByTag(primary.AsSpan());
            if (found.Kind != AcousticMaterialKind.Default) return found;
        }
        if (!string.IsNullOrEmpty(secondary))
        {
            var found = ResolveByTag(secondary.AsSpan());
            if (found.Kind != AcousticMaterialKind.Default) return found;
        }
        if (!string.IsNullOrEmpty(tertiary))
        {
            var found = ResolveByTag(tertiary.AsSpan());
            if (found.Kind != AcousticMaterialKind.Default) return found;
        }
        return Materials[0];
    }

    private static bool IsCamelBoundary(ReadOnlySpan<char> span, int index)
    {
        if (!char.IsUpper(span[index])) return false;
        if (char.IsLower(span[index - 1])) return true;
        return index + 1 < span.Length && char.IsLower(span[index + 1]);
    }

    private static AcousticMaterialKind MatchExactToken(ReadOnlySpan<char> token)
    {
        for (int i = 0; i < ExactTokenRules.Length; i++)
        {
            if (token.Equals(ExactTokenRules[i].Token.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return ExactTokenRules[i].Kind;
        }
        return AcousticMaterialKind.Default;
    }

    private static AcousticMaterialProps[] BuildTable()
    {
        var table = new AcousticMaterialProps[16];
        table[(int)AcousticMaterialKind.Default] = new(AcousticMaterialKind.Default, 0.08f, 0.10f, 0.14f, -10.5f, 1100f, 0.40f);
        table[(int)AcousticMaterialKind.Concrete] = new(AcousticMaterialKind.Concrete, 0.02f, 0.03f, 0.06f, -15.0f, 650f, 0.50f);
        table[(int)AcousticMaterialKind.Brick] = new(AcousticMaterialKind.Brick, 0.03f, 0.04f, 0.07f, -13.5f, 780f, 0.55f);
        table[(int)AcousticMaterialKind.Stone] = new(AcousticMaterialKind.Stone, 0.02f, 0.03f, 0.05f, -16.0f, 580f, 0.60f);
        table[(int)AcousticMaterialKind.MetalThin] = new(AcousticMaterialKind.MetalThin, 0.04f, 0.03f, 0.02f, -9.0f, 1500f, 0.15f);
        table[(int)AcousticMaterialKind.MetalThick] = new(AcousticMaterialKind.MetalThick, 0.02f, 0.02f, 0.02f, -18.0f, 450f, 0.12f);
        table[(int)AcousticMaterialKind.WoodThin] = new(AcousticMaterialKind.WoodThin, 0.15f, 0.11f, 0.10f, -6.5f, 2200f, 0.35f);
        table[(int)AcousticMaterialKind.WoodThick] = new(AcousticMaterialKind.WoodThick, 0.12f, 0.10f, 0.12f, -10.0f, 1350f, 0.40f);
        table[(int)AcousticMaterialKind.Glass] = new(AcousticMaterialKind.Glass, 0.18f, 0.06f, 0.04f, -3.5f, 4200f, 0.08f);
        table[(int)AcousticMaterialKind.Earth] = new(AcousticMaterialKind.Earth, 0.15f, 0.35f, 0.55f, -19.0f, 400f, 0.80f);
        table[(int)AcousticMaterialKind.Foliage] = new(AcousticMaterialKind.Foliage, 0.08f, 0.28f, 0.62f, -2.0f, 5500f, 0.85f);
        table[(int)AcousticMaterialKind.Water] = new(AcousticMaterialKind.Water, 0.01f, 0.01f, 0.02f, -12.0f, 900f, 0.10f);
        table[(int)AcousticMaterialKind.Plaster] = new(AcousticMaterialKind.Plaster, 0.12f, 0.08f, 0.06f, -9.5f, 1450f, 0.25f);
        table[(int)AcousticMaterialKind.Tile] = new(AcousticMaterialKind.Tile, 0.01f, 0.02f, 0.03f, -13.0f, 820f, 0.15f);
        table[(int)AcousticMaterialKind.Carpet] = new(AcousticMaterialKind.Carpet, 0.08f, 0.30f, 0.65f, -4.5f, 3200f, 0.70f);
        table[(int)AcousticMaterialKind.Plastic] = new(AcousticMaterialKind.Plastic, 0.08f, 0.10f, 0.12f, -6.0f, 2400f, 0.20f);
        return table;
    }
}

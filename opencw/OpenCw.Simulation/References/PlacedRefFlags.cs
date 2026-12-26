using System.Collections.Generic;
using Radicle.Interop;

namespace OpenCommonwealth.Services;

public static class PlacedRefFlags
{
    public const string HiddenFromLocalMap = "Hidden From Local Map";
    public const string Persistent = "Persistent";
    public const string InitiallyDisabled = "Initially Disabled";
    public const string NoAiAcquire = "No AI Acquire";
    public const string NoRespawn = "No Respawn";
    public const string Ground = "Ground";
    public const string CastsShadows = "Casts Shadows";
    public const string MotionBlur = "Motion Blur";
    public const string StartsDead = "Starts Dead";
    public const string StartsUnconscious = "Starts Unconscious";

    public static List<(string Name, int Bit)> Applicable(string placedSignature, string? baseSignature)
    {
        var table = PlacedRefFlagTable.For(placedSignature, baseSignature);
        var list = new List<(string Name, int Bit)>(table.Count);
        for (int i = 0; i < table.Count; i++) list.Add((table[i].Name, table[i].Bit));
        return list;
    }

    public static List<string> Decode(uint raw, string placedSignature, string? baseSignature)
    {
        var table = PlacedRefFlagTable.For(placedSignature, baseSignature);
        var names = new List<string>();
        for (int i = 0; i < table.Count; i++)
        {
            var f = table[i];
            if ((raw & (1u << f.Bit)) != 0) names.Add(f.Name);
        }
        return names;
    }

    public static bool? Respawns(uint raw, string placedSignature, string? baseSignature)
    {
        var table = PlacedRefFlagTable.For(placedSignature, baseSignature);
        for (int i = 0; i < table.Count; i++)
        {
            if (table[i].Name == NoRespawn) return (raw & (1u << table[i].Bit)) == 0;
        }
        return null;
    }
}

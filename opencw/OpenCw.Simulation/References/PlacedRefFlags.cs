using System.Collections.Generic;
using System.Linq;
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

    public static List<(string Name, int Bit)> Applicable(string placedSignature, string? baseSignature) =>
        PlacedRefFlagTable.For(placedSignature, baseSignature).Select(f => (f.Name, f.Bit)).ToList();

    public static List<string> Decode(uint raw, string placedSignature, string? baseSignature) =>
        Applicable(placedSignature, baseSignature)
            .Where(f => (raw & (1u << f.Bit)) != 0)
            .Select(f => f.Name)
            .ToList();

    public static bool? Respawns(uint raw, string placedSignature, string? baseSignature)
    {
        var bit = Applicable(placedSignature, baseSignature).FirstOrDefault(f => f.Name == NoRespawn);
        if (bit.Name == null) return null;
        return (raw & (1u << bit.Bit)) == 0;
    }
}

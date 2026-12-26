using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth;

public static class PlayerFallbackClips
{
    public const string Required = "Idle";
    public const string NeutralIdle = "NeutralIdle";
    public const string RelaxedIdleEntryMale = "meshes/actors/character/animations/mt/neutral/posea_idle1.hkx";
    public const string RelaxedIdleEntryFemale = "meshes/actors/character/animations/mt/neutral/female/posea_idle1.hkx";

    public static string RelaxedIdleEntry(bool female) => female ? RelaxedIdleEntryFemale : RelaxedIdleEntryMale;

    public static string StandingIdleClip(bool weaponDrawn, bool charGenActive, bool hasNeutralIdle) =>
        hasNeutralIdle && (!weaponDrawn || charGenActive) ? NeutralIdle : Required;

    public static bool ShouldProcessWhilePaused(bool charGenActive) => charGenActive;

    public static string FirstAvailable(Func<string, bool> has, params string[] candidates)
    {
        foreach (var candidate in candidates)
            if (has(candidate)) return candidate;
        return Required;
    }
}

public sealed class UnloadableClipStamps
{
    private readonly Dictionary<string, (ulong Modified, ulong Length)> _seen = [];

    public bool IsKnownBad(string path, ulong modified, ulong length) => _seen.TryGetValue(path, out var stamp) && stamp == (modified, length);

    public void Record(string path, ulong modified, ulong length) => _seen[path] = (modified, length);

    public static (ulong Modified, ulong Length) Stat(string absolutePath)
    {
        var file = new FileInfo(absolutePath);
        return file.Exists ? ((ulong)file.LastWriteTimeUtc.Ticks, (ulong)file.Length) : (0UL, 0UL);
    }
}

public static class IdleClipAttachGate
{
    public static bool? Decide(bool exists, UnloadableClipStamps stamps, string path, ulong modified, ulong length, bool loadsAsAnimation)
    {
        if (!exists) return null;
        if (stamps.IsKnownBad(path, modified, length)) return false;
        if (!loadsAsAnimation)
        {
            stamps.Record(path, modified, length);
            return false;
        }
        return true;
    }
}

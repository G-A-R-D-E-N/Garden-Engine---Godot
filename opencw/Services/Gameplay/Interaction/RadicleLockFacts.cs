using System;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using LockKind = Radicle.Interop.Native.LockKind;

namespace OpenCommonwealth.Services.Interaction;

public class RadicleLockFacts(IRecordReader records, Func<string, bool> holdsItem, Func<string, int>? referenceLevel = null, Func<string, string?>? linkedDoor = null) : ILockFacts
{
    public LockKind Lock(string refKey)
    {
        if (Resolve(refKey) is not var (effectiveKey, data)) return LockKind.Inaccessible;
        if (!data.HasLockData && !ScriptedLockLevels.Current.TryGet(effectiveKey, out _)) return LockKind.None;
        return Rules() is { } rules ? rules.Kind(Effective(rules, effectiveKey, data))
            : ScriptedLockLevels.Current.TryGet(effectiveKey, out var scriptedLevel) && scriptedLevel == 0 ? LockKind.None
            : data.Kind;
    }

    public LockKind ScriptLockedKind(string refKey) =>
        Resolve(refKey) is var (effectiveKey, data) && ScriptedLockLevels.Current.TryGet(effectiveKey, out _) && Rules() is { } rules
            ? rules.Kind(Effective(rules, effectiveKey, data))
            : LockKind.Inaccessible;

    public int? Level(string refKey)
    {
        if (Resolve(refKey) is not var (effectiveKey, data)) return null;
        return Rules() is { } rules ? Effective(rules, effectiveKey, data) : Stored(effectiveKey, data);
    }

    public int HackLevelBonus(string refKey) =>
        Resolve(refKey) is var (effectiveKey, data) && Rules() is { } rules ? rules.HackBonus(data.LeveledLock, () => ReferenceLevel(effectiveKey)) : 0;

    public int? RecordLevel(string refKey)
    {
        var own = Read(refKey);
        if (own is null) return null;
        if (own.HasLockData) return own.Level;
        var linked = ResolveLinkedDoor(refKey);
        if (!string.IsNullOrWhiteSpace(linked) && !string.Equals(linked, refKey, StringComparison.OrdinalIgnoreCase))
        {
            var linkedData = Read(linked);
            int staticLevel = linkedData is { HasLockData: true } ? linkedData.Level : 0;
            if (ScriptedLockLevels.Current.TryGet(linked, out var linkedScripted) && linkedScripted != staticLevel)
                return null;
            return staticLevel;
        }
        return 0;
    }

    public bool HasKey(string refKey) =>
        Resolve(refKey) is var (_, data) && data.Key is { } key && holdsItem(RecordKey.Format(key));

    public string? KeyName(string refKey) =>
        Resolve(refKey) is var (_, data) && data.Key is { } key ? Held(() => records.Name(RecordKey.Format(key))) : null;

    public bool Automatic(string refKey) => Held(() =>
        records.PlacedBase(refKey) is { } baseKey && records.Signature(baseKey) == "DOOR" && AutomaticFlag(records.Scalar(baseKey, "DOOR\\Flags")));

    // Constraint: DOOR FNAM bit 0x02 is "Automatic"; the field reads as a number or as flag names.
    private static bool AutomaticFlag(string? flags) =>
        uint.TryParse(flags, out var bits) ? (bits & 0x02) != 0 : flags is not null && Array.IndexOf(flags.Split('|'), "Automatic") >= 0;

    public bool TryKey(string refKey, out FormKey? key)
    {
        var resolved = Resolve(refKey);
        key = resolved?.Data.Key;
        return resolved is not null;
    }

    private (string EffectiveKey, LockData Data)? Resolve(string refKey)
    {
        var own = Read(refKey);
        if (own is null) return null;
        if (own.HasLockData)
            return (refKey, own);
        var linked = ResolveLinkedDoor(refKey);
        bool hasOwnScripted = ScriptedLockLevels.Current.TryGet(refKey, out _);
        if (!string.IsNullOrWhiteSpace(linked) && !string.Equals(linked, refKey, StringComparison.OrdinalIgnoreCase))
        {
            if (Read(linked) is { } linkedData && (linkedData.HasLockData || (!hasOwnScripted && ScriptedLockLevels.Current.TryGet(linked, out _))))
                return (hasOwnScripted ? refKey : linked, linkedData);
        }
        return (refKey, own);
    }

    private string? ResolveLinkedDoor(string refKey) =>
        linkedDoor?.Invoke(refKey) ?? Held(() =>
        {
            try { return records.TeleportDoor(refKey); }
            catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
        });

    private static int Stored(string refKey, LockData data) =>
        ScriptedLockLevels.Current.TryGet(refKey, out var scripted) ? scripted : data.HasLockData ? data.Level : 0;

    private int Effective(LockLevelRules rules, string refKey, LockData data) =>
        rules.Effective(Stored(refKey, data), data.LeveledLock, () => ReferenceLevel(refKey));

    private int ReferenceLevel(string refKey) => referenceLevel?.Invoke(refKey) ?? SpawnedLevel(refKey);

    private static int SpawnedLevel(string refKey)
    {
        var player = PlayerLevelSource.Current;
        if (LeveledSpawnHost.Current is not { } spawns) return player;
        try { return spawns.LevelForPlaced(refKey, player, LeveledSpawnHost.Hours()); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Godot.GD.PushWarning($"[Lock] {refKey}: encounter zone level unavailable: {ex.Message}");
            return player;
        }
    }

    private LockLevelRules? Rules() => Held(() => LockLevelRules.Read(records));

    private LockData? Read(string refKey) => Held(() =>
    {
        try { return records.Lock(refKey); }
        catch (Exception ex) when (ex is RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    });

    private static T Held<T>(Func<T> read)
    {
        var take = !GameLoader.EnvLifetime.IsReadLockHeld;
        if (take) GameLoader.EnvLifetime.EnterReadLock();
        try { return read(); }
        finally { if (take) GameLoader.EnvLifetime.ExitReadLock(); }
    }
}

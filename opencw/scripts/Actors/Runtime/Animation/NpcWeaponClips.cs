using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcWeaponClips
{
    private const string ReadyMeta = "weapon_clips_ready";
    private static NodePath? _locomotionPath;
    private static StringName? _readyMetaSn;
    private static NodePath LocomotionPath => _locomotionPath ??= new(NpcLocomotion.NodeName);
    private static StringName ReadyMetaSn => _readyMetaSn ??= new(ReadyMeta);
    internal const string ReadyPose = "wpnidleready";
    private const byte KeywordRemove = 1;
    private const byte KeywordAdd = 2;
    private static readonly Dictionary<(ulong Id, string WeaponKey), (int Count, double Next)> FastAttempts = new();
    private static readonly HashSet<(ulong Id, string WeaponKey)> ResolvedPuppets = new();
    private static int _attemptSessionId = -1;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int SessionId, string Dir), string[]> HkxDirCache = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int SessionId, string Race, string Skeleton, string ActorKeywords, string WeaponKey), string[]> WeaponClipCache = new();

    private static bool TryClaimAttempt(ulong locomotionId, string weaponKey)
    {
        int session = GameLoader.SessionId;
        if (_attemptSessionId != session)
        {
            _attemptSessionId = session;
            FastAttempts.Clear();
            ResolvedPuppets.Clear();
        }
        double now = System.Environment.TickCount64 / 1000.0;
        var key = (locomotionId, weaponKey);
        if (FastAttempts.TryGetValue(key, out var a))
        {
            if (a.Count >= RetryLedger.MaxAttempts)
            {
                ResolvedPuppets.Add(key);
                return false;
            }
            if (now < a.Next) return false;
        }
        FastAttempts[key] = (a.Count + 1, now + RetryLedger.CooldownSeconds);
        return true;
    }

    // Invariant: NpcCombatAnimationMap finds these by file stem. Within a slot the first stem found wins.
    private static readonly string[][] Slots =
    [
        ["wpnfiresingleready"], ["wpnreload"], ["wpnequip", "equip"], ["wpnunequip", "unequip"], ["attackstandinga"],
        ["wpngrenadethrow"], ["wpnminethrow"], ["staggerbacksmall"], [ReadyPose],
    ];

    // ponytail: the first weapon's clips stay; replace them here if NPCs start swapping weapons.
    internal static void Ensure(Node3D puppet, string? weaponKey)
    {
        if (weaponKey is null) return;
        int session = GameLoader.SessionId;
        if (_attemptSessionId != session)
        {
            _attemptSessionId = session;
            FastAttempts.Clear();
            ResolvedPuppets.Clear();
        }
        if (puppet.GetNodeOrNull<NpcLocomotion>(LocomotionPath) is not { } locomotion) return;
        ulong locoId = locomotion.GetInstanceId();
        var doneKey = (locoId, weaponKey);
        if (ResolvedPuppets.Contains(doneKey)) return;
        if (locomotion.HasMeta(ReadyMetaSn))
        {
            ResolvedPuppets.Add(doneKey);
            return;
        }
        if (!TryClaimAttempt(locoId, weaponKey)) return;
        if (!PlayRecordAccess.TryReadRecords(records => Find(records, puppet, null, weaponKey, Slots), out var found,
                ex => GD.Print($"[Combat] stub, no weapon clips for {puppet.Name}: {ex.Message}.")))
            return;
        if (found is not { Entries.Count: > 0 } clips || !NpcIdle.PrepareClips(clips.Entries.Select(e => (e, false)), clips.Skeleton, bySkeleton: true))
        {
            GD.Print($"[Combat] stub, no weapon clips for {puppet.Name} holding {weaponKey}.");
            return;
        }
        bool complete = true;
        foreach (var entry in clips.Entries)
            if (NpcIdle.LoadClip(entry, clips.Skeleton) is { } clip)
            {
                var stem = System.IO.Path.GetFileNameWithoutExtension(entry);
                locomotion.RegisterClip(stem, clip, loop: stem.Equals(ReadyPose, StringComparison.OrdinalIgnoreCase));
            }
            else
                complete = false;
        if (complete)
        {
            locomotion.SetMeta(ReadyMetaSn, true);
            ResolvedPuppets.Add(doneKey);
        }
    }

    internal static IReadOnlyList<string> PlayerFirstPersonFolders(Node3D player, string weaponKey, IReadOnlyList<string>? instanceMods = null)
    {
        if (string.IsNullOrWhiteSpace(weaponKey) || !PlayRecordAccess.TryParseFormKey(weaponKey, out var weapon)) return [];
        var identity = (PlayerIdentity.PlayerBaseKey, PlayerIdentity.PlayerRefKey);
        return PlayRecordAccess.TryReadRecords(records =>
        {
            if (FurnitureClipSource.Resolve(records, player, identity, out _) is not { } actor) return (IReadOnlyList<string>)[];
            var furniture = RadicleFurnitureRecords.For(records);
            var rows = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(furniture, key), actor.Race);
            var keywords = Keywords(records, furniture, weapon, weaponKey, instanceMods);
            return WeaponClipDirs.FirstPersonFolderNames(rows, keywords, actor.Keywords.Cast<FormKey?>().ToArray());
        }, out var folders, ex => GD.Print($"[Combat] stub, no 1st-person weapon folders for {weaponKey}: {ex.Message}.")) ? folders : [];
    }

    internal static string? PlayerClipPath(Node3D player, string weaponKey, string[] stems)
    {
        var identity = (PlayerIdentity.PlayerBaseKey, PlayerIdentity.PlayerRefKey);
        if (!PlayRecordAccess.TryReadRecords(records => Find(records, player, identity, weaponKey, [stems]), out var found,
                ex => GD.Print($"[Combat] stub, no weapon clips for the player: {ex.Message}.")))
            return null;
        if (found is not { Entries.Count: > 0 } clips || !NpcIdle.PrepareClips([(clips.Entries[0], false)], clips.Skeleton, bySkeleton: true)) return null;
        return NpcIdle.ClipPath(clips.Entries[0], skeletonEntry: clips.Skeleton);
    }

    private static string[] CachedHkxInDir(string dir)
    {
        int session = GameLoader.SessionId;
        return HkxDirCache.GetOrAdd((session, dir), static key =>
            HkxArchiveIndex.ListUnder(key.Dir) is string[] arr ? arr : HkxArchiveIndex.ListUnder(key.Dir).ToArray());
    }

    private static (string Skeleton, List<string> Entries)? Find(
        RecordSource records, Node3D puppet, (string Npc, string Ref)? identity, string weaponKey, string[][] slots)
    {
        if (!PlayRecordAccess.TryParseFormKey(weaponKey, out var weapon)) return null;
        if (FurnitureClipSource.Resolve(records, puppet, identity, out _) is not { } actor) return null;
        if (ReferenceEquals(slots, Slots))
        {
            var actorKwKey = actor.Keywords.Count == 0
                ? string.Empty
                : string.Join("|", actor.Keywords.Select(k => k.ToString()).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
            var cacheKey = (GameLoader.SessionId, actor.Race.ToString(), actor.Skeleton, actorKwKey, weaponKey);
            if (WeaponClipCache.TryGetValue(cacheKey, out var cached))
                return (actor.Skeleton, [.. cached]);
            var furniture0 = RadicleFurnitureRecords.For(records);
            var rows0 = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(furniture0, key), actor.Race);
            var keywords0 = Keywords(records, furniture0, weapon, weaponKey);
            var dirs0 = WeaponClipDirs.Directories(rows0, keywords0, actor.Keywords.Cast<FormKey?>().ToArray());
            var paths0 = dirs0.SelectMany(CachedHkxInDir).ToList();
            var picked0 = WeaponClipDirs.Pick(dirs0, paths0, slots).ToArray();
            WeaponClipCache[cacheKey] = picked0;
            return (actor.Skeleton, [.. picked0]);
        }
        var furniture = RadicleFurnitureRecords.For(records);
        var rows = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(furniture, key), actor.Race);
        var keywords = Keywords(records, furniture, weapon, weaponKey);
        var dirs = WeaponClipDirs.Directories(rows, keywords, actor.Keywords.Cast<FormKey?>().ToArray());
        var paths = dirs.SelectMany(CachedHkxInDir).ToList();
        return (actor.Skeleton, [.. WeaponClipDirs.Pick(dirs, paths, slots)]);
    }

    // Constraint: many guns get their grip keyword from a default or installed mod, not from the weapon record.
    internal static HashSet<FormKey?> Keywords(RecordSource records, IFurnitureRecords furniture, FormKey weapon, string weaponKey, IReadOnlyList<string>? instanceMods = null)
    {
        var keywords = furniture.Keywords(weapon).Cast<FormKey?>().ToHashSet();
        var reader = new RadicleRecordReader(records);
        var mods = instanceMods is { Count: > 0 } ? instanceMods : new DefaultItemMods().For(reader, weaponKey).Mods;
        foreach (var mod in mods)
            foreach (var row in reader.OmodProperties(mod) ?? [])
            {
                if (row.Value1Form is not { } form) continue;
                if (row.FunctionType == KeywordAdd) keywords.Add(form);
                else if (row.FunctionType == KeywordRemove) keywords.Remove(form);
            }
        return keywords;
    }
}

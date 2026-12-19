using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public static class FurnitureClipSource
{
    private const string FurnitureBaseMeta = "fo4_base_form_key";
    private static (IFurnitureRecords Records, IReadOnlyList<IReadOnlyList<RadicleKey>> Rules)? _syncRules;

    public static FurnitureClips? Prepare(Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity = null, int? slot = null)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !GodotObject.IsInstanceValid(furniture)) return null;
        try
        {
            return PlayRecordAccess.TryReadRecords(records => BuildIn(records, puppet, furniture, identity, slot), out var clips) ? clips : null;
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no furniture clips for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.");
            return null;
        }
    }

    internal static IReadOnlyCollection<RadicleKey>? ActorKeywords(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return null;
        try
        {
            string failure = string.Empty;
            if (!PlayRecordAccess.TryReadRecords(records => Resolve(RadicleFurnitureRecords.For(records), puppet, null, out failure), out var actor, ex => GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.")))
                return null;
            if (actor is null)
                GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {failure}; keyword seats are skipped.");
            return actor?.Keywords;
        }
        catch (Exception ex)
        {
            GD.Print($"[Package] stub, no keywords for {(GodotObject.IsInstanceValid(puppet) ? puppet.Name.ToString() : "<freed>")}: {ex.Message}.");
            return null;
        }
    }

    internal static (string Skeleton, RadicleKey Race, HashSet<RadicleKey> Keywords)? Resolve(RecordSource records, Node3D puppet, (string Npc, string Ref)? identity, out string failure) =>
        Resolve(RadicleFurnitureRecords.For(records), puppet, identity, out failure);

    internal static (string Skeleton, RadicleKey Race, HashSet<RadicleKey> Keywords)? Resolve(IFurnitureRecords records, Node3D puppet, (string Npc, string Ref)? identity, out string failure)
    {
        if (!GodotObject.IsInstanceValid(puppet))
        {
            failure = "the NPC puppet is no longer valid";
            return null;
        }
        string npcText = identity?.Npc ?? (puppet.HasMeta(NpcPuppetMeta.ResolvedMeta)
            ? ReadStringMeta(puppet, NpcPuppetMeta.ResolvedMeta)
            : ReadStringMeta(puppet, NpcPuppetMeta.BaseKeyMeta));
        ulong seed = NpcPuppetMeta.SeedFor(identity?.Ref ?? ReadRefKeyMeta(puppet));
        bool playerFemale = puppet is IPlayerBody player && string.Equals(player.BodySex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
        var actor = FurnitureQueries.Actor(records, npcText, LevelOf(npcText), seed, playerFemale, out failure);
        if (actor is null || !NpcIdle.IsSafeSkeleton(actor.Value.Skeleton))
        {
            if (actor is not null) failure = "the NPC has no usable skeleton";
            return null;
        }
        return actor;
    }

    private static ushort LevelOf(string npcText) =>
        RecordKey.TryParse(npcText, out var plugin, out var local)
            ? (ushort)Math.Clamp((int)NpcSpawnStats.LevelOf(npcText, new RadicleKey(plugin, local)).Level, 0, ushort.MaxValue)
            : (ushort)0;

    private static FurnitureClips? BuildIn(RecordSource source, Node3D puppet, Node3D furniture, (string Npc, string Ref)? identity, int? slot)
    {
        var records = RadicleFurnitureRecords.For(source);
        if (Resolve(records, puppet, identity, out var failure) is not { } actor) return Stub(puppet, failure);
        var (skeleton, race, actorKeywords) = actor;

        if (!furniture.HasMeta(FurnitureBaseMeta) || !GameLoader.TryParseKey(ReadStringMeta(furniture, FurnitureBaseMeta), out RadicleKey furnitureKey) || records.FurnitureKeywords(furnitureKey) is not { } furnitureKeywords)
            return Stub(puppet, "the furniture base does not resolve");
        var clips = FurnitureRaceClipLookup.Pick(
            records,
            puppet,
            furniture,
            race,
            furnitureKeywords,
            actorKeywords,
            slot);
        if (!clips.Entries().Any()) return Stub(puppet, "no clip for the furniture's directories");
        if (clips.Sync is not null && !FurnitureSyncIdle.Matches(SyncRules(records), furnitureKeywords)) clips = clips with { Sync = null };

        var entries = clips.Sync is { } sync ? clips.Entries().Append((sync, false)) : clips.Entries();
        if (!NpcIdle.PrepareClips(entries, skeleton)) return Stub(puppet, "the Fallout 4 install was not found");
        return clips;
    }

    private static IReadOnlyList<IReadOnlyList<RadicleKey>> SyncRules(IFurnitureRecords records)
    {
        if (_syncRules is { } cached && cached.Records == records) return cached.Rules;
        var rules = FurnitureQueries.SyncRules(records);
        _syncRules = (records, rules);
        return rules;
    }

    private static string ReadRefKeyMeta(Node3D puppet)
    {
        if (!puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
        {
            GD.PushWarning($"[FurnitureClipSource] {puppet.Name}: missing {NpcPuppetMeta.RefKeyMeta} metadata; falling back to empty seed.");
            return "";
        }
        return ReadStringMeta(puppet, NpcPuppetMeta.RefKeyMeta);
    }

    private static string ReadStringMeta(Node node, StringName key)
    {
        using var meta = node.GetMeta(key, "");
        return meta.AsString();
    }

    private static FurnitureClips? Stub(Node3D puppet, string reason)
    {
        GD.Print($"[Package] stub, no furniture clips for {puppet.Name}: {reason}.");
        return null;
    }
}

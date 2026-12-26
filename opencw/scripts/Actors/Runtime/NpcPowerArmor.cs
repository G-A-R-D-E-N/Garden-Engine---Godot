using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class NpcPowerArmor
{
    private sealed record SuitForms(IReadOnlySet<FormKey> Worn, string? FrameLink);

    private static SuitForms? _suit;
    private static int _session = -1;
    private static readonly Dictionary<FormKey, bool> SpawnsInSuit = new();

    private static PowerArmorWearers Wearers => ContainerLedger.Current.Wearers;

    public static bool? Wears(string actorKey, FormKey? asked)
    {
        if (Suit() is not { } suit) return null;
        var spawns = SpawnsSuited(actorKey);
        var hasFrame = spawns || (suit.FrameLink is { } link && PackageAnchorResolver.ResolveLinkedRef(actorKey, link) != null);
        return PowerArmorConditions.Answer(asked, suit.Worn, Wearers.Wears(actorKey, spawns), hasFrame);
    }

    public static bool InSuit(string actorKey) => Wearers.Wears(actorKey, SpawnsSuited(actorKey));

    private static bool SpawnsSuited(string actorKey) =>
        ActorRegistry.Find(actorKey) is { } actor && GameLoader.TryParseKey(actor.NpcKey, out var npc) && HasStand(npc);

    private static bool HasStand(FormKey npc)
    {
        if (SpawnsInSuit.TryGetValue(npc, out var cached)) return cached;
        var read = PlayRecordAccess.TryReadRecords(
            records => records.Winner(npc) is { } record && records.LinkKey(record, "NPC_\\PowerArmorStand") != null,
            out var has, ex => GD.PushWarning($"[Package] power armor stand unavailable for {npc}: {ex.Message}"));
        if (!read && !PlayRecordAccess.HasRecords) return false;
        return SpawnsInSuit[npc] = read && has;
    }

    public static bool IsFrame(Node3D node) => GodotObject.IsInstanceValid(node) && FurnitureLookup.Of(node)?.IsPowerArmorFrame == true;

    public static bool Enter(string actorKey, Node3D frame)
    {
        if (!GodotObject.IsInstanceValid(frame)) return false;
        using var meta = frame.GetMeta(CellTscnWriter.FormKeyMeta, "");
        var key = meta.AsString();
        if (string.Equals(Wearers.FrameOf(actorKey), key, StringComparison.OrdinalIgnoreCase)) return true;
        if (!Wearers.Enter(actorKey, key)) return false;
        TakenReference.SetTaken(frame, true);
        return true;
    }

    public static void Exit(Node3D puppet, string actorKey)
    {
        var frame = Release(puppet, actorKey);
        Wearers.StepOut(actorKey);
        if (frame is null || !GodotObject.IsInstanceValid(frame) || !GodotObject.IsInstanceValid(puppet)) return;
        frame.GlobalPosition = puppet.GlobalPosition;
        frame.GlobalRotation = puppet.GlobalRotation;
    }

    public static Node3D? Release(Node3D puppet, string actorKey)
    {
        if (Wearers.Exit(actorKey) is not { } key || !GodotObject.IsInstanceValid(puppet) || !puppet.IsInsideTree()
            || puppet.GetTree() is not { } tree
            || PackageRefIndex.Find(tree.Root, key) is not { } frame || !GodotObject.IsInstanceValid(frame)) return null;
        TakenReference.SetTaken(frame, false);
        return frame;
    }

    private static SuitForms? Suit()
    {
        if (_session == PlayRecordAccess.RecordSessionId) return _suit;
        var read = PlayRecordAccess.TryReadRecords(Read, out var suit, ex => GD.PushWarning($"[Package] power armor records unavailable: {ex.Message}"));
        if (!read && !PlayRecordAccess.HasRecords) return null;
        _session = PlayRecordAccess.RecordSessionId;
        SpawnsInSuit.Clear();
        return _suit = read ? suit : null;
    }

    private static SuitForms? Read(RecordSource records)
    {
        if (DefaultObject(records, "PowerArmorDefaultFrameArmor_DO") is not { } armorKey || records.Winner(armorKey) is not { } armor) return null;
        var worn = new HashSet<FormKey>(records.Keywords(armor));
        if (records.LinkKey(armor, "ARMO\\Enchantment") is { } enchantmentKey && records.Winner(enchantmentKey) is { } enchantment)
            foreach (var entry in records.Environment.MagicEffects(enchantment))
                if (entry.Effect is { } effectKey && records.Winner(effectKey) is { } effect && records.LinkKey(effect, "MGEF\\PerkToApply") is { } perk)
                    worn.Add(perk);
        var link = DefaultObject(records, "PowerArmorLinkedFurnitureKeyword_DO");
        return new(worn, link is { } keyword ? $"{keyword.LocalId:X8}:{keyword.Plugin}" : null);
    }

    internal static FormKey? DefaultObject(RecordSource records, string editorId) =>
        records.FindEditorId(editorId, "DFOB") is { } entry ? records.LinkKey(entry, "DFOB\\Object") : null;
}

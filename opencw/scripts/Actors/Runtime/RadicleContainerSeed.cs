using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

internal static class RadicleContainerSeed
{
    public static IReadOnlyList<InventoryStack>? Stacks(string refKey)
    {
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(refKey, out RadicleKey placedKey)) return null;
            var records = LoadSession.Records;
            if (records.Winner(placedKey) is not { } placed || records.Environment.PlacedReference(placed).Base is not { } baseKey) return null;
            var leveled = LeveledSpawnHost.Current;
            return new RadicleContainerRecords(records, PlayerLevelSource.Current, null, leveled, LeveledSpawnHost.Hours).Read(refKey, RecordKey.Format(baseKey))?.Stacks;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    public static void SeedCorpse(string refKey)
    {
        if (ReadActor(refKey) is { } setup) ActorInventory.Seed(ContainerLedger.Current, refKey, setup);
    }

    public static LedgerInventoryAccess LedgerAccessFor(ContainerLedger ledger, PlayerItems player, Func<string, bool> isPlayer) =>
        new(ledger, player, isPlayer, ReadActor, Stacks, IsDead);

    private static bool IsDead(string refKey) => ActorRegistry.Find(refKey) is { Kind: ActorKind.Npc } actor
        && (!NpcPuppetSpawner.IsAlive(actor.Node) || ActorDetection.IsDead(actor));

    private static ActorSetup? ReadActor(string refKey)
    {
        var actor = ActorRegistry.Find(refKey);
        if (actor is not { Kind: ActorKind.Npc } || !GodotObject.IsInstanceValid(actor.Node)) return null;
        bool alive = !IsDead(refKey);
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return null;
            var level = ActorCombat.Of(actor.Node)?.State.LootLevel(PlayerLevelSource.Current) ?? PlayerLevelSource.Current;
            var runtime = !alive ? PapyrusRuntime.Find(actor.Node) : null;
            return new RadicleNpcInventoryRecords(LoadSession.Records, level, dead: !alive, LeveledSpawnHost.Current, LeveledSpawnHost.Hours)
                {
                    SkipWornOnDeath = !alive ? ContainerLedger.Current.HasOutfitSeeded : null,
                    IsOutfitWithheld = runtime is not null ? (r, id) => runtime.Equipment.IsOutfitWithheld(r, id) : null,
                }
                .Read(refKey, actor.NpcKey);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }
}

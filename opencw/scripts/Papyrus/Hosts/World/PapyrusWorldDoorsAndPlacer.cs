using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal sealed class PapyrusWorldDoors(
    Func<GameSession?> getSession,
    ScriptedDoorLocks doorLocks,
    Func<string, int?> fallbackOpenState,
    HazardHost hazards)
{
    private readonly DoorOpenAccess _doors = new();
    private readonly ScriptedLockLevels _scriptedLockLevels = ScriptedLockLevels.Begin();

    internal bool IsDoorLocked(string key) => IsReference(key) && doorLocks.IsLocked(key);

    internal int GetLockLevel(string key) =>
        _scriptedLockLevels.TryGet(key, out var scripted) ? scripted : RecordLockLevel(key) ?? 0;

    private static int? RecordLockLevel(string key) =>
        UiRecordSources.Current() is { } sources ? new RadicleLockFacts(sources.Records, _ => false).RecordLevel(key) : null;

    internal bool SetLockLevel(string key, int lockLevel)
    {
        if (lockLevel < 0 || !IsReference(key)) return false;
        _scriptedLockLevels.Set(key, lockLevel, RecordLockLevel(key));
        return true;
    }

    internal bool SetDoorLocked(string key, bool locked)
    {
        if (!IsReference(key)) return false;
        doorLocks.SetLocked(key, locked);
        return true;
    }

    internal bool? SetReferenceEnabled(string key, bool enabled)
    {
        SpawnService.QueueEnabled(key, enabled);
        return true;
    }

    internal bool? SetOpenState(string key, bool open) => _doors.TrySetOpen(key, open);

    internal int? GetOpenState(string key) =>
        _doors.TryGetOpen(key, out var open)
            ? (open ? ReferenceOpenStates.Open : ReferenceOpenStates.Closed)
            : fallbackOpenState(key) ?? 0;

    private bool IsReference(string key) => RadicleFormLookup.Resolve(key)?.Signature is "REFR" or "ACHR"
        || getSession()?.Host is RadicleScriptHost host
            && host.HasReferenceIdentity(key, candidate => hazards.HasToken(candidate) || IsRegisteredActor(candidate) || BuiltObjectLedger.Current.Contains(candidate));

    private static bool IsRegisteredActor(string key) => ActorRegistry.Find(key) is not null;
}

internal sealed class LiveFormPlacer(HazardHost hazards, Func<LeveledListRuntime?> leveled) : IFormPlacer
{
    public string? ScriptType(string baseFormKey) =>
        hazards.Supports(baseFormKey) || KindOf(baseFormKey) is not { } kind ? null : PlaceableForms.ScriptType(kind);

    public bool Supports(string baseFormKey) => hazards.Supports(baseFormKey) || KindOf(baseFormKey) is not null;

    public string? Place(string receiverRefKey, string baseFormKey)
    {
        if (hazards.Supports(baseFormKey)) return hazards.Place(receiverRefKey, baseFormKey);
        if (KindOf(baseFormKey) is not { } kind
            || (ReferenceEnable.Find(receiverRefKey) ?? ActorRegistry.Find(receiverRefKey)?.Node) is not { } anchor
            || anchor.GetParent() is not { } parent)
            return null;
        return kind switch
        {
            PlacedFormKind.Actor => SpawnActor(baseFormKey, anchor, parent),
            PlacedFormKind.LeveledActor => NpcLeveledResolver.ChoiceOf(SpawnIdentity.LeveledType, baseFormKey, SpawnService.NextToken(), NpcPuppetSpawner.SpawnLevel) is { } choice
                ? SpawnActor(choice.NpcKey, anchor, parent)
                : null,
            PlacedFormKind.Item => SpawnItem(baseFormKey, 1, anchor, parent),
            PlacedFormKind.LeveledItem => SpawnFromList(baseFormKey, anchor, parent),
            _ => SpawnObject(baseFormKey, anchor, parent),
        };
    }

    private static PlacedFormKind? KindOf(string baseFormKey) => PlaceableForms.KindOf(RadicleFormLookup.Resolve(baseFormKey)?.Signature);

    private static string? SpawnActor(string npcKey, Node3D anchor, Node parent)
    {
        var actor = SpawnService.Place(npcKey, anchor.GlobalTransform, parent);
        if (actor is null) return null;
        var token = actor.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        if (ActorRegistry.Find(token)?.Node == actor) return token;
        SpawnService.RemoveActor(actor);
        return null;
    }

    private string? SpawnFromList(string listKey, Node3D anchor, Node parent)
    {
        var picked = leveled()?.Resolve(listKey, PlayerLevelSource.Current, (ulong)Random.Shared.NextInt64()).Entries;
        string? last = null;
        foreach (var entry in picked ?? [])
            last = SpawnItem(entry.Form, entry.Count, anchor, parent) ?? last;
        return last;
    }

    private static string? SpawnItem(string baseKey, int count, Node3D anchor, Node parent)
    {
        if (ItemRecordTypes.PickupBaseType(RadicleFormLookup.Resolve(baseKey)?.Signature) is not { } baseType) return null;
        using var scene = BuiltObjectSpawner.SceneOf(baseKey);
        if (scene is null || BuiltObjectSpawner.InstantiateBuilt(scene) is not { } node)
        {
            GD.PushWarning($"[PlaceAtMe] {baseKey}: its model is not converted; nothing placed");
            return null;
        }
        count = Math.Max(1, count);
        var token = DroppedItemStates.Current.Remember(ItemState.Plain);
        DroppedRefSpawner.Mark(node, token, baseKey, baseType, count);
        if (AddAt(node, anchor, parent) is { } cell)
        {
            var local = cell.ToLocal(node.GlobalPosition);
            try
            {
                DroppedItemStates.Current.Place(new DroppedRef(token, cell.GetMeta(CellCompiler.CellFormKeyMetadata).AsString(), baseKey, baseType, count, ItemState.Plain,
                    local.X, local.Y, local.Z, node.GlobalRotation.Y - cell.GlobalRotation.Y));
            }
            catch (ArgumentException ex)
            {
                GD.PushWarning($"[PlaceAtMe] {baseKey}: {ex.Message}; nothing placed");
                DroppedItemStates.Current.Take(token);
                node.GetParent()?.RemoveChild(node);
                node.Free();
                return null;
            }
            DroppedRefSpawner.PromoteClutter(node);
        }
        return token;
    }

    private static string SpawnObject(string baseKey, Node3D anchor, Node parent)
    {
        using var scene = BuiltObjectSpawner.SceneOf(baseKey);
        var built = scene is null ? null : BuiltObjectSpawner.InstantiateBuilt(scene);
        var node = built ?? new Node3D();
        var token = SpawnService.NextToken();
        if (built is null)
            GD.Print($"[PlaceAtMe] {baseKey}: its model is not converted; placed {token} as an empty reference");
        node.Name = token.Replace(':', '_');
        node.SetMeta("fo4_form_key", token);
        node.SetMeta("fo4_base_form_key", baseKey);
        node.SetMeta("fo4_base_type", RecordVocabulary.ClassName(RadicleFormLookup.Resolve(baseKey)?.Signature ?? string.Empty));
        node.SetMeta("fo4_dynamic_ref", true);
        AddAt(node, anchor, parent);
        return token;
    }

    private static Node3D? AddAt(Node3D node, Node3D anchor, Node parent)
    {
        var cell = WorkshopScene.CellOf(anchor);
        (cell ?? parent).AddChild(node);
        node.GlobalTransform = anchor.GlobalTransform;
        if (cell is not null) ReferenceEnable.Register(cell);
        return cell;
    }
}

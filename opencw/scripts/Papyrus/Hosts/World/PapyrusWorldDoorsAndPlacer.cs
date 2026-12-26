using System;
using System.Linq;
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
        LockFacts()?.Level(key) ?? (_scriptedLockLevels.TryGet(key, out var scripted) ? scripted : 0);

    private static RadicleLockFacts? LockFacts() =>
        UiRecordSources.Current() is { } sources ? new RadicleLockFacts(sources.Records, _ => false) : null;

    private static int? RecordLockLevel(string key) => LockFacts()?.RecordLevel(key);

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
        if ((ReferenceEnable.Find(receiverRefKey) ?? ActorRegistry.Find(receiverRefKey)?.Node) is { } anchor && anchor.GetParent() is not null)
            return PlaceAt(anchor, baseFormKey, 1);
        return KindOf(baseFormKey) is { } unloaded ? PlaceUnloaded(unloaded, baseFormKey, receiverRefKey) : null;
    }

    internal string? PlaceAt(Node3D anchor, string baseFormKey, int count, bool attach = false)
    {
        if (KindOf(baseFormKey) is not { } kind || anchor.GetParent() is not { } parent) return null;
        return kind switch
        {
            PlacedFormKind.Actor or PlacedFormKind.LeveledActor => ActorKeyOf(kind, baseFormKey) is { } npcKey
                ? SpawnActor(npcKey, anchor.GlobalTransform, parent)
                : null,
            PlacedFormKind.Item => SpawnItem(baseFormKey, count, anchor, parent, attach),
            PlacedFormKind.LeveledItem => SpawnFromList(baseFormKey, anchor, parent, attach),
            _ => SpawnObject(baseFormKey, anchor, parent, attach),
        };
    }

    private static PlacedFormKind? KindOf(string baseFormKey) => PlaceableForms.KindOf(RadicleFormLookup.Resolve(baseFormKey)?.Signature);

    private static string? ActorKeyOf(PlacedFormKind kind, string baseFormKey) => kind switch
    {
        PlacedFormKind.Actor => baseFormKey,
        PlacedFormKind.LeveledActor => NpcLeveledResolver.ChoiceOf(SpawnIdentity.LeveledType, baseFormKey, SpawnService.NextToken(), NpcPuppetSpawner.SpawnLevel)?.NpcKey,
        _ => null,
    };

    private static string? PlaceUnloaded(PlacedFormKind kind, string baseFormKey, string receiverRefKey)
    {
        if (RadicleFormLookup.PlacementWithCell(receiverRefKey) is not { } placement
            || RadicleFormLookup.GridCellKey(receiverRefKey) is not { } cell) return null;
        var at = new Vector3(placement.X, placement.Z, -placement.Y) * WorldScale.Fo4ToGodot;
        var basis = new Basis(Vector3.Up, -placement.Heading);
        var loaded = SavedSpawns.LoadedCells().FirstOrDefault(root => PlayTravelRouter.KeysEqual(AutosaveCellResetHost.CellKeyOf(root), cell));
        var local = placement.IsInterior == true ? at : at - Services.Worldspace.WorldGrid.CellOrigin(Services.Worldspace.WorldGrid.ToGrid(at));
        var turn = basis.GetRotationQuaternion();
        if (kind is PlacedFormKind.Actor or PlacedFormKind.LeveledActor)
        {
            if (ActorKeyOf(kind, baseFormKey) is not { } npcKey) return null;
            if (loaded is not null) return SpawnActor(npcKey, new Transform3D(basis, at), loaded);
            var token = SpawnService.NextToken();
            PlacedRows.Actors.Add(new SpawnedActorRow(token, cell, npcKey, npcKey, NpcPuppetSpawner.SeedFor(npcKey),
                local.X, local.Y, local.Z, turn.X, turn.Y, turn.Z, turn.W));
            return token;
        }
        if (kind == PlacedFormKind.Item)
        {
            if (ItemRecordTypes.PickupBaseType(RadicleFormLookup.Resolve(baseFormKey)?.Signature) is not { } baseType) return null;
            var token = DroppedItemStates.Current.Remember(ItemState.Plain);
            DroppedItemStates.Current.Place(new DroppedRef(token, cell, baseFormKey, baseType, 1, ItemState.Plain,
                local.X, local.Y, local.Z, -placement.Heading));
            return token;
        }
        if (kind == PlacedFormKind.LeveledItem) return null;
        var objToken = SpawnService.NextToken();
        var sig = RadicleFormLookup.Resolve(baseFormKey)?.Signature ?? string.Empty;
        var dynamicId = Services.DynamicFormIdAllocator.Current.Bind(objToken);
        PlacedRows.Objects.Add(new SpawnedObjectRow(objToken, cell, baseFormKey, sig,
            local.X, local.Y, local.Z, turn.X, turn.Y, turn.Z, turn.W, dynamicId));
        return objToken;
    }

    private static string? SpawnActor(string npcKey, Transform3D at, Node parent)
    {
        var actor = SpawnService.Place(npcKey, at, parent);
        if (actor is null) return null;
        var token = actor.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString();
        if (ActorRegistry.Find(token)?.Node == actor) return token;
        SpawnService.RemoveActor(actor);
        return null;
    }

    private string? SpawnFromList(string listKey, Node3D anchor, Node parent, bool attach)
    {
        var picked = leveled()?.Resolve(listKey, PlayerLevelSource.Current, (ulong)Random.Shared.NextInt64()).Entries;
        string? last = null;
        foreach (var entry in picked ?? [])
            last = SpawnItem(entry.Form, entry.Count, anchor, parent, attach) ?? last;
        return last;
    }

    private static string? SpawnItem(string baseKey, int count, Node3D anchor, Node parent, bool attach)
    {
        if (ItemRecordTypes.PickupBaseType(RadicleFormLookup.Resolve(baseKey)?.Signature) is not { } baseType) return null;
        if (DroppedRefSpawner.Instantiate(baseKey) is not { } node)
        {
            GD.PushWarning($"[PlaceAtMe] {baseKey}: its model is not converted; nothing placed");
            return null;
        }
        count = Math.Max(1, count);
        var token = DroppedItemStates.Current.Remember(ItemState.Plain);
        DroppedRefSpawner.Mark(node, token, baseKey, baseType, count);
        if (AddAt(node, anchor, parent, attach, token) is { } cell && !attach)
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

    internal static Node3D BuildObjectNode(string baseKey, string sig, string token, out bool builtFromSceneOrFrame)
    {
        using var scene = BuiltObjectSpawner.SceneOf(baseKey);
        var built = scene is null ? null : BuiltObjectSpawner.InstantiateBuilt(scene);
        var node = built ?? new Node3D();
        bool isPowerArmor = sig == "FURN" && PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).IsPowerArmorFrame(baseKey), out var pa) && pa;
        if (built is null && isPowerArmor && PowerArmorEntryChoreography.TryAttachStaticFrame(node))
            built = node;
        builtFromSceneOrFrame = built is not null;
        node.Name = token.Replace(':', '_');
        node.SetMeta("fo4_form_key", token);
        node.SetMeta("fo4_base_form_key", baseKey);
        node.SetMeta("fo4_base_type", RecordVocabulary.ClassName(sig));
        node.SetMeta("fo4_dynamic_ref", true);
        if (sig == "FURN")
        {
            node.AddToGroup("furniture");
            if (PlayRecordAccess.TryReadRecords(records => new RadicleRecordReader(records).Name(baseKey), out var furnName) && !string.IsNullOrWhiteSpace(furnName))
                node.SetMeta("fo4_base_name", furnName);
            else if (isPowerArmor)
                node.SetMeta("fo4_base_name", "Power Armor");
            if (!BuiltObjectSpawner.HasCollision(node))
                node.AddChild(built is not null ? BuiltObjectSpawner.Body(node) : PowerArmorFallbackBody());
        }
        return node;
    }

    private static string SpawnObject(string baseKey, Node3D anchor, Node parent, bool attach)
    {
        var sig = RadicleFormLookup.Resolve(baseKey)?.Signature ?? string.Empty;
        var token = SpawnService.NextToken();
        var node = BuildObjectNode(baseKey, sig, token, out var builtFromSceneOrFrame);
        if (!builtFromSceneOrFrame)
            GD.Print($"[PlaceAtMe] {baseKey}: its model is not converted; placed {token} as an empty reference");
        var cell = AddAt(node, anchor, parent, attach, token);
        if (!attach && cell is not null && AutosaveCellResetHost.CellKeyOf(cell) is { } cellKey)
        {
            var local = cell.GlobalTransform.AffineInverse() * node.GlobalTransform;
            var q = local.Basis.GetRotationQuaternion();
            var dynamicId = Services.DynamicFormIdAllocator.Current.Bind(token);
            PlacedRows.Objects.Add(new SpawnedObjectRow(token, cellKey, baseKey, sig,
                local.Origin.X, local.Origin.Y, local.Origin.Z, q.X, q.Y, q.Z, q.W, dynamicId));
        }
        return token;
    }

    internal static StaticBody3D PowerArmorFallbackBody()
    {
        var body = new StaticBody3D { Name = "BuiltBody" };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.95f, 2.15f, 0.9f) }, Position = new Vector3(0f, 1.075f, 0f) });
        return body;
    }

    private static Node3D? AddAt(Node3D node, Node3D anchor, Node parent, bool attach, string refKey)
    {
        var cell = WorkshopScene.CellOf(anchor);
        (attach ? parent : cell ?? parent).AddChild(node);
        node.GlobalTransform = anchor.GlobalTransform;
        if (attach) ReferenceEnable.RegisterAttached(node, refKey);
        else if (cell is not null) ReferenceEnable.Register(cell);
        return cell;
    }
}

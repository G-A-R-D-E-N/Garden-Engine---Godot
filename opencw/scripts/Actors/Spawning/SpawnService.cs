using System;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;

namespace OpenCommonwealth;

public static class SpawnService
{
    public const string DynamicPrefix = SpawnedActorRow.DynamicPrefix;

    private static long _next;

    internal static long TokenCounter => _next;

    internal static void ReserveTokens(long used) => _next = Math.Max(_next, used);

    public static Node3D? Place(string baseKey, Transform3D at, Node parent, ulong? seed = null)
    {
        if (!GodotObject.IsInstanceValid(parent) || !parent.IsInsideTree())
        {
            GD.PrintErr($"[Spawn] {baseKey}: the parent must be in the tree; nothing placed.");
            return null;
        }
        string token = NextToken();
        try
        {
            var cell = SavedSpawns.CellRootAt(parent, at.Origin);
            var puppets = cell is null ? null : SavedSpawns.PuppetsFor(cell);
            ulong used = seed ?? NpcPuppetSpawner.SeedFor(baseKey);
            var actor = NpcPuppetSpawner.Build(baseKey, baseKey, token, used, token.Replace(':', '_'), puppets ?? parent, at, true);
            if (actor is not null)
            {
                if (cell is not null) SavedSpawns.RecordActor(cell, token, baseKey, baseKey, used, at);
                else GD.PushWarning($"[Spawn] {baseKey}: {token} has no loaded cell to belong to; it will not survive a save.");
            }
            return actor;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Spawn] {baseKey}: {ex}");
            return null;
        }
    }

    internal static string NextToken()
    {
        string token = DynamicPrefix + (++_next).ToString("X8", CultureInfo.InvariantCulture);
        OpenCommonwealth.Services.DynamicFormIdAllocator.Current.Bind(token);
        ActorEnableState.Clear(token);
        return token;
    }

    public static void RemoveActor(Node3D actor)
    {
        if (!GodotObject.IsInstanceValid(actor)) return;
        PlacedRows.Actors.Remove(actor.GetMeta(NpcPuppetSpawner.RefKeyMeta, "").AsString());
        NpcPuppetSpawner.Despawn(actor);
    }

    /* Requires: main thread. A sound marker's enable starts its looping sound (MQ101's air-raid siren) and its disable stops it; every other reference is ignored by the loop audio. */
    public static int SetEnabled(string refKey, bool enabled)
    {
        ActorEnableState.Set(refKey, enabled);
        RefLoopAudio.Apply(refKey, enabled);
        return Refresh(refKey);
    }

    public static void QueueEnabled(string refKey, bool enabled)
    {
        ActorEnableState.Set(refKey, enabled);
        ReferenceEnable.QueueActorRefresh(refKey, SyncActors);
        SyncWater();
    }

    internal static void SyncWater()
    {
        foreach (var streamer in WorldspaceStreamer.InTree) streamer.ApplyWaterEnableState();
        foreach (var interior in WaterInterior.InTree) interior.ApplyWaterEnableState();
    }

    internal static int SyncActors()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return 0;
        int changed = 0;
        foreach (var node in tree.GetNodesInGroup(NpcPuppetSpawner.MarkerGroup))
            if (node is Node3D marker && GodotObject.IsInstanceValid(marker) && marker.IsInsideTree()) changed += NpcPuppetSpawner.Sync(marker);
        foreach (var actor in ActorRegistry.Npcs(includeDisabled: true))
            if (GodotObject.IsInstanceValid(actor.Node) && actor.Node.IsInsideTree()
                && (actor.Node.HasMeta(NpcPuppetSpawner.DynamicMeta) || !actor.Node.HasMeta(NpcPuppetSpawner.MarkerMeta))) changed += ReferenceEnableApplier.ApplyCurrent(actor.Node);
        return changed;
    }

    public static int ClearEnabled(string refKey)
    {
        RefLoopAudio.Stop(refKey);
        return ActorEnableState.Clear(refKey) ? Refresh(refKey) : 0;
    }

    public static int Refresh(string? refKey = null)
    {
        ReferenceEnable.Refresh(refKey);
        SyncWater();
        return SyncActors();
    }
}

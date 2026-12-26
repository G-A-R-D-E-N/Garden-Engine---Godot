using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

internal static class FrozenRagdollPoseSceneBridge
{
    public static void CaptureCell(this FrozenRagdollPoseStore store, Node cellRoot)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return;
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is not Node3D puppet || !GodotObject.IsInstanceValid(puppet) || puppet.IsQueuedForDeletion())
                continue;
            if (!puppet.HasMeta(NpcPuppetMeta.RefKeyMeta)) continue;
            using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
            string refKey = refKeyMeta.AsString();
            if (string.IsNullOrWhiteSpace(refKey)) continue;

            var combat = ActorCombat.Of(puppet)?.State;
            bool alive = NpcPuppetMeta.IsAlive(puppet) && combat?.IsDead != true;
            if (alive)
            {
                store.Remove(refKey);
                continue;
            }
            if (ActorRagdoll.CaptureFrozenPose(puppet) is { } pose)
                store.Set(refKey, pose);
        }
    }

    public static void ApplyToPuppet(this FrozenRagdollPoseStore store, Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet) || !puppet.HasMeta(NpcPuppetMeta.RefKeyMeta)) return;
        var combat = ActorCombat.Of(puppet)?.State;
        bool alive = NpcPuppetMeta.IsAlive(puppet) && combat?.IsDead != true;
        if (alive) return;
        using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
        if (store.TryGet(refKeyMeta.AsString(), out var pose))
            ActorRagdoll.RestoreFrozenPose(puppet, pose);
    }

    public static void ApplyToCell(this FrozenRagdollPoseStore store, Node cellRoot, IReadOnlySet<string>? skipRefKeys = null)
    {
        if (!GodotObject.IsInstanceValid(cellRoot)) return;
        if (cellRoot.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) return;
        for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
        {
            if (puppets.GetChild(i) is not Node3D puppet || !GodotObject.IsInstanceValid(puppet) || puppet.IsQueuedForDeletion())
                continue;
            if (skipRefKeys is not null && skipRefKeys.Count > 0 && puppet.HasMeta(NpcPuppetMeta.RefKeyMeta))
            {
                using var refKeyMeta = puppet.GetMeta(NpcPuppetMeta.RefKeyMeta);
                if (skipRefKeys.Contains(refKeyMeta.AsString())) continue;
            }
            store.ApplyToPuppet(puppet);
        }
    }

    public static List<(Node3D Puppet, FrozenRagdollPose Pose)> SnapshotLiveCorpsePoses(IReadOnlyList<Node> cells)
    {
        var snapshot = new List<(Node3D Puppet, FrozenRagdollPose Pose)>();
        foreach (var cell in cells)
        {
            if (!GodotObject.IsInstanceValid(cell)) continue;
            if (cell.GetNodeOrNull<Node3D>(NpcPuppetSpawner.PuppetsName) is not { } puppets) continue;
            for (int i = 0, count = puppets.GetChildCount(); i < count; i++)
            {
                if (puppets.GetChild(i) is not Node3D puppet || !GodotObject.IsInstanceValid(puppet) || puppet.IsQueuedForDeletion())
                    continue;
                var combat = ActorCombat.Of(puppet)?.State;
                bool alive = NpcPuppetMeta.IsAlive(puppet) && combat?.IsDead != true;
                if (alive) continue;
                if (ActorRagdoll.CaptureFrozenPose(puppet) is { } pose)
                    snapshot.Add((puppet, pose));
            }
        }
        return snapshot;
    }

    public static void RestoreLiveCorpsePoses(IReadOnlyList<(Node3D Puppet, FrozenRagdollPose Pose)> snapshot)
    {
        foreach (var (puppet, pose) in snapshot)
        {
            if (GodotObject.IsInstanceValid(puppet) && !puppet.IsQueuedForDeletion())
                ActorRagdoll.RestoreFrozenPose(puppet, pose);
        }
    }
}

internal sealed class FrozenRagdollSaveSection(IWorldStoreSaveProvider stores) : IWorldStoreSaveProvider
{
    public int PlayerLevel => stores.PlayerLevel;

    public void EnsureExperienceCurve() => stores.EnsureExperienceCurve();

    public void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections)
    {
        stores.WriteSections(nowSeconds, sections);
        foreach (var (name, payload) in FrozenRagdollPoseStore.Current.Sections())
            sections[name] = payload;
    }

    public void ValidateSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        stores.ValidateSections(sections);
        FrozenRagdollPoseStore.Validate(sections);
    }

    public Action CaptureShaderRollback() => stores.CaptureShaderRollback();

    public Dictionary<string, byte[]> CaptureSections(double nowSeconds)
    {
        var sections = stores.CaptureSections(nowSeconds);
        foreach (var (name, payload) in FrozenRagdollPoseStore.Current.Sections())
            sections[name] = payload;
        return sections;
    }

    public void ApplySections(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds)
    {
        stores.ApplySections(sections, nowSeconds);
        FrozenRagdollPoseStore.Current.Apply(sections);
    }

    public bool HasAutosaveContent(double nowSeconds) =>
        !FrozenRagdollPoseStore.Current.IsEmpty || stores.HasAutosaveContent(nowSeconds);

    public void ResetForNewGame()
    {
        stores.ResetForNewGame();
        FrozenRagdollPoseStore.Current.Clear();
    }
}

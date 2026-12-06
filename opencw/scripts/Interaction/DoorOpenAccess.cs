namespace OpenCommonwealth
{
using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.Trade;

public sealed class DoorOpenAccess : IReferenceOpenAccess
{
    public bool TryGetOpen(string refKey, out bool open)
    {
        open = false;
        if (!IsOpenable(refKey)) return false;
        open = ContainerLedger.Current.IsOpened(refKey);
        return true;
    }

    public bool TrySetOpen(string refKey, bool open)
    {
        if (!IsOpenable(refKey)) return false;
        var ledger = ContainerLedger.Current;
        if (ledger.IsOpened(refKey) == open) return true;
        ledger.SetOpened(refKey, open);
        if (Find(refKey) is { } node)
        {
            node.SetMeta(DoorInteraction.OpenMeta, open);
            if (node.IsInGroup("doors") && !node.IsInGroup("teleport_doors"))
            {
                DoorToggle.Apply(node, open);
                if (DoorInteraction.SwingEnabled) DoorSwingPlayer.Play(node, open, DoorBaseLookup.SwingPlanOf(node));
            }
        }
        return true;
    }

    private static string? KeyOf(Node3D node) =>
        node.HasMeta(DoorInteraction.FormKeyMeta) ? node.GetMeta(DoorInteraction.FormKeyMeta).AsString() : null;

    private static Node3D? Find(string refKey)
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return null;
        foreach (var group in new[] { "doors", "teleport_doors", "containers" })
            foreach (var node in tree.GetNodesInGroup(group))
                if (node is Node3D found && GodotObject.IsInstanceValid(found) && found.IsInsideTree()
                    && string.Equals(KeyOf(found), refKey, StringComparison.OrdinalIgnoreCase)) return found;
        return null;
    }

    private static bool IsOpenable(string refKey)
    {
        if (Find(refKey) is not null) return true;
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(refKey, out Radicle.Interop.FormKey key)) return false;
            var records = LoadSession.Records;
            return records.Winner(key) is { } placed && records.Info(placed).Signature == "REFR"
                && records.Environment.PlacedReference(placed).Base is { } baseKey
                && records.Winner(baseKey) is { } basis && records.Info(basis).Signature is "DOOR" or "CONT";
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return false; }
    }

}
}

namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Events;

public sealed class NifAnimationClipSource : IAnimationClips
{
    private static readonly string[] Groups = ["activators", "doors", "teleport_doors", "containers", "furniture", "terminals", "actors"];

    private readonly Dictionary<string, IReadOnlyDictionary<string, AnimationClip>> _byBase = new(StringComparer.OrdinalIgnoreCase);
    private int _session = -1;

    public AnimationClip? Find(string refKey, string animation)
    {
        try
        {
            var playerClip = PlayerClip(refKey, animation);
            if (!GameLoader.HasLoadOrder || BaseKeyOf(refKey) is not { } baseKey) return playerClip;
            if (_session != GameLoader.SessionId)
            {
                _byBase.Clear();
                _session = GameLoader.SessionId;
            }
            if (!_byBase.TryGetValue(baseKey, out var clips)) _byBase[baseKey] = clips = Read(baseKey);
            if (!clips.TryGetValue(animation, out var clip)) return playerClip;
            if (playerClip is null) return clip;
            var keys = clip.Keys.Select(key => new AnimationKey(key.Time * playerClip.Seconds / clip.Seconds, key.Text)).ToArray();
            return playerClip with { Keys = keys };
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException or IOException or ObjectDisposedException)
        {
            return PlayerClip(refKey, animation);
        }
    }

    public static Node3D? NodeOf(string refKey)
    {
        if (ActorRegistry.Find(refKey)?.Node is { } actor) return actor;
        if (Engine.GetMainLoop() is not SceneTree tree) return null;
        foreach (var group in Groups)
            foreach (var node in tree.GetNodesInGroup(group))
                if (node is Node3D found && GodotObject.IsInstanceValid(found) && found.HasMeta("fo4_form_key") && found.HasMeta("fo4_base_form_key")
                    && string.Equals(found.GetMeta("fo4_form_key").AsString(), refKey, StringComparison.OrdinalIgnoreCase))
                    return found;
        return null;
    }

    public static (AnimationPlayer Player, string Name)? PlayerOf(string refKey, string animation)
    {
        if (NodeOf(refKey) is not { } node) return null;
        foreach (var child in node.FindChildren("*", "AnimationPlayer", true, false))
        {
            if (child is not AnimationPlayer player || !player.IsInsideTree()) continue;
            foreach (var name in player.GetAnimationList())
                if (string.Equals(name.ToString(), animation, StringComparison.OrdinalIgnoreCase)) return (player, name.ToString());
        }
        return null;
    }

    private static AnimationClip? PlayerClip(string refKey, string animation)
    {
        if (PlayerOf(refKey, animation) is not { } match) return null;
        var seconds = match.Player.GetAnimation(match.Name).Length;
        return double.IsFinite(seconds) && seconds > 0 && seconds <= float.MaxValue
            ? new AnimationClip(match.Name, (float)seconds, Array.Empty<AnimationKey>()) : null;
    }

    private static string? BaseKeyOf(string refKey) =>
        NodeOf(refKey) is { } node && node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : null;

    private static NifRoot? RootOf(byte[] bytes)
    {
        try { return Radicle.Interop.NifFile.FromBytes(bytes).Nodes.FirstOrDefault(node => node.IsRoot) is { } node ? NifRoot.From(node) : null; }
        catch (Exception) { return null; }
    }

    private static IReadOnlyDictionary<string, AnimationClip> Read(string baseKey)
    {
        var clips = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
        using (LoadSession.Hold())
        {
            var records = LoadSession.Records;
            if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record
                || ModelPathResolver.PrimaryModelPath(records.Environment, record) is not { Length: > 0 } model) return clips;
            var clean = model.Replace('/', '\\').TrimStart('\\');
            foreach (var candidate in new[] { "meshes\\" + clean, clean })
            {
                if (records.Locate(candidate) is null || records.ReadArchive(candidate) is not { } bytes) continue;
                using var file = Radicle.Interop.NifAnimFile.FromBytes(bytes);
                var sequences = file.Sequences;
                var root = RootOf(bytes);
                foreach (var sequence in sequences)
                    if (!clips.ContainsKey(sequence.Name) && NifAnimationClips.From(sequences, file.ReadTextKeys, sequence.Name, root, file.Evaluate) is { } clip) clips[sequence.Name] = clip;
                break;
            }
        }
        return clips;
    }
}
}

namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using RadicleKey = Radicle.Interop.FormKey;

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
            return new RadicleContainerRecords(records, PlayerLevelSource.Current).Read(refKey, RecordKey.Format(baseKey))?.Stacks;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    public static LedgerInventoryAccess Access(ContainerLedger ledger, PlayerItems player, Func<string, bool> isPlayer) =>
        new(ledger, player, isPlayer, ReadActor, Stacks, IsDead);

    private static bool IsDead(string refKey) => ActorRegistry.Find(refKey) is { Kind: ActorKind.Npc } actor
        && (!NpcPuppetSpawner.IsAlive(actor.Node) || ActorDetection.IsDead(actor));

    private static ActorSetup? ReadActor(string refKey)
    {
        var actor = ActorRegistry.Find(refKey);
        if (actor is not { Kind: ActorKind.Npc } || !Godot.GodotObject.IsInstanceValid(actor.Node)) return null;
        bool alive = !IsDead(refKey);
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return null;
            return new RadicleNpcInventoryRecords(LoadSession.Records, PlayerLevelSource.Current, dead: !alive)
                .Read(refKey, actor.NpcKey);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }
}
}

namespace OpenCommonwealth
{
using System;
using OpenCommonwealth.Services;
using RadicleKey = Radicle.Interop.FormKey;

internal static class RadicleLinkedRefs
{
    public static string? Read(string refKey, string? keywordKey)
    {
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return null;
            RadicleKey? wanted = null;
            if (keywordKey is not null)
            {
                if (!GameLoader.TryParseKey(keywordKey, out RadicleKey parsed)) return null;
                wanted = parsed;
            }
            if (!GameLoader.TryParseKey(refKey, out RadicleKey placedKey)) return null;
            var records = LoadSession.Records;
            if (records.Winner(placedKey) is not { } record) return null;
            if (records.Info(record).Signature is not ("REFR" or "ACHR")) return null;
            foreach (var link in records.Environment.PlacedReference(record).LinkedReferences)
                if (object.Equals(link.Keyword, wanted)) return link.Reference?.ToString();
            return null;
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { return null; }
    }

    public static System.Collections.Generic.List<(string RefKey, byte? Flags, System.Collections.Generic.IReadOnlyList<(string ParentRefKey, float Delay)> Parents)> ReadActivateParentsBatch(
        System.Collections.Generic.IEnumerable<string> refKeys)
    {
        var results = new System.Collections.Generic.List<(string RefKey, byte? Flags, System.Collections.Generic.IReadOnlyList<(string ParentRefKey, float Delay)> Parents)>();
        using var hold = LoadSession.Hold();
        try
        {
            if (!GameLoader.HasLoadOrder) return results;
            var records = LoadSession.Records;
            foreach (var refKey in refKeys)
            {
                if (string.IsNullOrWhiteSpace(refKey) || !GameLoader.TryParseKey(refKey, out RadicleKey placedKey)) continue;
                if (records.Winner(placedKey) is not { } record) continue;
                if (records.Info(record).Signature is not ("REFR" or "ACHR")) continue;
                var placed = records.Environment.PlacedReference(record);
                if (placed.ActivateParentFlags is null && placed.ActivateParents.Count == 0) continue;
                var parents = new System.Collections.Generic.List<(string ParentRefKey, float Delay)>(placed.ActivateParents.Count);
                foreach (var parent in placed.ActivateParents)
                {
                    if (parent.Reference is { } parentKey)
                        parents.Add((parentKey.ToString(), parent.Delay));
                }
                results.Add((refKey, placed.ActivateParentFlags, parents));
            }
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or InvalidOperationException or ObjectDisposedException) { }
        return results;
    }
}
}

namespace OpenCommonwealth
{
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Events;

public sealed class ReferencePoseSink : IAnimationSink
{
    private const string DoorSwingChild = "DoorSwingPlayer";

    private readonly Dictionary<string, Transform3D> _rest = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Transform3D> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ulong> _nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node3D> _activeNodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (AnimationPlayer Player, string Name, AnimationMixer.AnimationFinishedEventHandler Handler)> _players = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _finished = new(StringComparer.OrdinalIgnoreCase);

    public void Started(string refKey, AnimationClip clip)
    {
        if (NifAnimationClipSource.NodeOf(refKey) is { } active) _activeNodes[refKey] = active;
        if (NifAnimationClipSource.PlayerOf(refKey, clip.Name) is { } match)
        {
            void Finished(StringName name)
            {
                if (string.Equals(name.ToString(), match.Name, StringComparison.Ordinal)) _finished.Add(refKey);
            }
            match.Player.AnimationFinished += Finished;
            _players[refKey] = (match.Player, match.Name, Finished);
            match.Player.Play(match.Name);
            return;
        }
        if (clip.PoseBlocked is { } reason && _told.Add(refKey + "|" + clip.Name)) GD.Print($"[Animation] {refKey} {clip.Name}: not driven, {reason}; the node stays in its closed pose.");
        if (clip.Root is not null && Driven(refKey) is { } node) Capture(refKey, node);
    }

    public void Stepped(string refKey, AnimationClip clip, double seconds)
    {
        if (_players.ContainsKey(refKey) || clip.Root is not { } root || Driven(refKey) is not { } node || !_nodes.TryGetValue(refKey, out var id)
            || id != node.GetInstanceId() || !_rest.TryGetValue(refKey, out var rest)) return;
        var delta = root.At(seconds).ToGodot(WorldScale.Fo4ToGodot);
        var move = new Transform3D(new Basis(new Quaternion(delta.Rotation.X, delta.Rotation.Y, delta.Rotation.Z, delta.Rotation.W)),
            new Vector3(delta.Translation.X, delta.Translation.Y, delta.Translation.Z));
        node.Transform = _applied[refKey] = rest * move;
    }

    public bool Available(string refKey) => _activeNodes.TryGetValue(refKey, out var node)
        && GodotObject.IsInstanceValid(node) && node.IsInsideTree()
        && ReferenceEquals(node, NifAnimationClipSource.NodeOf(refKey))
        && (!_players.TryGetValue(refKey, out var match) || GodotObject.IsInstanceValid(match.Player) && match.Player.IsInsideTree());

    public bool Completed(string refKey, AnimationClip clip) => _finished.Remove(refKey);

    public void Ended(string refKey, AnimationClip clip, bool completed)
    {
        _activeNodes.Remove(refKey, out var node);
        _finished.Remove(refKey);
        if (_players.Remove(refKey, out var match) && GodotObject.IsInstanceValid(match.Player))
        {
            match.Player.AnimationFinished -= match.Handler;
            if (match.Player.IsInsideTree() && match.Player.CurrentAnimation.ToString() == match.Name) match.Player.Stop();
        }
        if (!completed && (node is null || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree()))
        {
            _rest.Remove(refKey);
            _applied.Remove(refKey);
            _nodes.Remove(refKey);
        }
    }

    public void Clear()
    {
        foreach (var match in _players.Values)
            if (GodotObject.IsInstanceValid(match.Player)) match.Player.AnimationFinished -= match.Handler;
        _activeNodes.Clear();
        _players.Clear();
        _finished.Clear();
        _rest.Clear();
        _applied.Clear();
        _nodes.Clear();
        _told.Clear();
    }

    private void Capture(string refKey, Node3D node)
    {
        var id = node.GetInstanceId();
        if (_nodes.TryGetValue(refKey, out var previous) && previous == id && _rest.ContainsKey(refKey)
            && _applied.TryGetValue(refKey, out var last) && node.Transform.IsEqualApprox(last)) return;
        _nodes[refKey] = id;
        _rest[refKey] = node.Transform;
        _applied[refKey] = node.Transform;
    }

    private static Node3D? Driven(string refKey) =>
        NifAnimationClipSource.NodeOf(refKey) is { } node && node.GetNodeOrNull(DoorSwingChild) is null ? node : null;
}
}

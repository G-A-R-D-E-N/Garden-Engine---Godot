using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Events;

namespace OpenCommonwealth;

public sealed class NifAnimationClipSource : IAnimationClips
{
    private static readonly string[] Groups = ["activators", "doors", "teleport_doors", "containers", "furniture", "terminals", "actors"];

    private readonly Dictionary<string, IReadOnlyDictionary<string, AnimationClip>> _byBase = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ReferenceBehaviourGraph?> _graphs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AnimationClip?> _hkx = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _namesGraph = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Node3D> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private int _session = -1;

    internal static Func<string, Node3D?>? ActorNodeOf { get; set; }

    public AnimationClip? Find(string refKey, string animation)
    {
        try
        {
            if (ReferenceBehaviourGraph.IsClipFile(animation)) return HkxClip(refKey, animation);
            var playerClip = PlayerClip(refKey, animation);
            if (!GameLoader.HasLoadOrder || BaseKeyOf(refKey) is not { } baseKey) return playerClip;
            DropOtherSessions();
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

    public ReferenceBehaviourGraph? Graph(string refKey)
    {
        if (!GameLoader.HasLoadOrder || BaseKeyOf(refKey) is not { } baseKey || IsActor(refKey)) return null;
        DropOtherSessions();
        if (_graphs.TryGetValue(baseKey, out var graph)) return graph;
        try { graph = ReadGraph(baseKey); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException or IOException or ObjectDisposedException)
        {
            GD.PushWarning($"[Animation] {baseKey}: behaviour graph not read: {ex.Message}");
        }
        return _graphs[baseKey] = graph;
    }

    public bool IsActor(string refKey) =>
        IsPlayer(refKey) || ActorNodeOf?.Invoke(refKey) is not null || NodeOf(refKey)?.IsInGroup("actors") == true;

    public bool Has3D(string refKey)
    {
        if (IsPlayer(refKey)) return true;
        if (ActorEnableState.StateOf(refKey) == false) return false;
        DropOtherSessions();
        if (_loaded.TryGetValue(refKey, out var held) && GodotObject.IsInstanceValid(held) && held.IsInsideTree() && !held.IsQueuedForDeletion()) return true;
        if ((ReferenceEnable.Find(refKey) ?? NodeOf(refKey)) is { } node)
        {
            _loaded[refKey] = node;
            return true;
        }
        _loaded.Remove(refKey);
        return false;
    }

    private static bool IsPlayer(string refKey) => string.Equals(refKey, PlayerIdentity.PlayerRefKey, StringComparison.OrdinalIgnoreCase);

    public bool HasGraph(string refKey)
    {
        if (IsActor(refKey) || !GameLoader.HasLoadOrder) return true;
        if ((NodeOf(refKey) ?? ReferenceEnable.Find(refKey)) is not { } node) return false;
        if (!node.HasMeta("fo4_base_form_key")) return true;
        using var baseMeta = node.GetMeta("fo4_base_form_key");
        var baseKey = baseMeta.AsString();
        DropOtherSessions();
        if (_namesGraph.TryGetValue(baseKey, out var named)) return named;
        try { named = NamesGraph(baseKey); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException or IOException or ObjectDisposedException)
        {
            GD.PushWarning($"[Animation] {baseKey}: model not read for its behaviour graph: {ex.Message}");
            named = true;
        }
        return _namesGraph[baseKey] = named;
    }

    private static bool NamesGraph(string baseKey)
    {
        using (LoadSession.Hold())
        {
            if (ModelOf(baseKey) is not { } bytes) return false;
            using var file = Radicle.Interop.NifAnimFile.FromBytes(bytes);
            return file.Graphs.FirstOrDefault()?.GraphFile is { Length: > 0 };
        }
    }

    public string? GraphModelOf(string refKey)
    {
        if (Graph(refKey) is null || BaseKeyOf(refKey) is not { } baseKey) return null;
        using (LoadSession.Hold())
            return ModelPathOf(baseKey);
    }

    private AnimationClip? HkxClip(string refKey, string animation)
    {
        if (Graph(refKey) is not { Skeleton: { } rig } graph || BaseKeyOf(refKey) is not { } baseKey) return null;
        var key = baseKey + "|" + animation;
        if (_hkx.TryGetValue(key, out var cached)) return cached;
        AnimationClip? clip = null;
        if (ReadMesh(rig) is { } skeleton && ReadMesh(animation) is { } bytes)
        {
            var loops = graph.Looping?.Contains(animation) == true;
            var plain = RadicleHkxPlain.Clip(skeleton, bytes, loops);
            clip = new AnimationClip(animation, plain.Length, plain.Events.Select(item => new AnimationKey(item.Time, item.Name)).ToArray(), Loops: loops);
        }
        return _hkx[key] = clip;
    }

    internal static byte[]? ReadMesh(string path)
    {
        using (LoadSession.Hold())
            return Mesh(path);
    }

    private void DropOtherSessions()
    {
        if (_session == GameLoader.SessionId) return;
        _byBase.Clear();
        _graphs.Clear();
        _hkx.Clear();
        _namesGraph.Clear();
        _loaded.Clear();
        _session = GameLoader.SessionId;
    }

    public static Node3D? NodeOf(string refKey)
    {
        if (ActorNodeOf?.Invoke(refKey) is { } actor && GodotObject.IsInstanceValid(actor)) return actor;
        if (Engine.GetMainLoop() is not SceneTree tree) return null;
        foreach (var group in Groups)
            foreach (var node in tree.GetNodesInGroup(group))
            {
                if (node is not Node3D found || !GodotObject.IsInstanceValid(found) || !found.HasMeta("fo4_form_key") || !found.HasMeta("fo4_base_form_key"))
                    continue;
                using var keyMeta = found.GetMeta("fo4_form_key");
                if (string.Equals(keyMeta.AsString(), refKey, StringComparison.OrdinalIgnoreCase))
                    return found;
            }
        return null;
    }

    public static (AnimationPlayer Player, string Name)? PlayerOf(string refKey, string animation) =>
        NodeOf(refKey) is { } node ? FindPlayerRecursive(node, animation) : null;

    private static (AnimationPlayer Player, string Name)? FindPlayerRecursive(Node root, string animation)
    {
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = root.GetChild(i);
            if (child is AnimationPlayer player && GodotObject.IsInstanceValid(player) && player.IsInsideTree())
            {
                foreach (var name in player.GetAnimationList())
                    if (string.Equals(name.ToString(), animation, StringComparison.OrdinalIgnoreCase))
                        return (player, name.ToString());
            }
            if (FindPlayerRecursive(child, animation) is { } nested)
                return nested;
        }
        return null;
    }

    private static AnimationClip? PlayerClip(string refKey, string animation)
    {
        if (PlayerOf(refKey, animation) is not { } match || match.Player.GetAnimation(match.Name) is not { } anim) return null;
        var seconds = anim.Length;
        return double.IsFinite(seconds) && seconds > 0 && seconds <= float.MaxValue
            ? new AnimationClip(match.Name, (float)seconds, Array.Empty<AnimationKey>()) : null;
    }

    private static string? BaseKeyOf(string refKey)
    {
        if (NodeOf(refKey) is not { } node || !node.HasMeta("fo4_base_form_key")) return null;
        using var baseMeta = node.GetMeta("fo4_base_form_key");
        return baseMeta.AsString();
    }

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
            if (ModelOf(baseKey) is not { } bytes) return clips;
            using var file = Radicle.Interop.NifAnimFile.FromBytes(bytes);
            var sequences = file.Sequences;
            var root = RootOf(bytes);
            foreach (var sequence in sequences)
                if (!clips.ContainsKey(sequence.Name) && NifAnimationClips.From(sequences, file.ReadTextKeys, sequence.Name, root, file.Evaluate) is { } clip) clips[sequence.Name] = clip;
        }
        return clips;
    }

    private static ReferenceBehaviourGraph? ReadGraph(string baseKey)
    {
        using (LoadSession.Hold())
        {
            if (ModelOf(baseKey) is not { } bytes) return null;
            using var file = Radicle.Interop.NifAnimFile.FromBytes(bytes);
            if (file.Graphs.FirstOrDefault()?.GraphFile is not { Length: > 0 } graphFile
                || Mesh(graphFile) is not { } projectBytes
                || Radicle.Interop.HkxFile.FromBytes(projectBytes).Project?.CharacterFilenames.FirstOrDefault() is not { Length: > 0 } characterName) return null;
            var folder = graphFile.Replace('/', '\\');
            folder = folder[..(folder.LastIndexOf('\\') + 1)];
            if (Mesh(folder + characterName) is not { } characterBytes
                || Radicle.Interop.HkxFile.FromBytes(characterBytes).Character is not { BehaviorFilename: { Length: > 0 } behaviorName } character
                || Mesh(folder + behaviorName) is not { } behaviorBytes
                || Radicle.Interop.HkxFile.FromBytes(behaviorBytes).Behavior is not { } behavior) return null;
            return ReferenceBehaviourGraph.From(behavior, folder, character.RigName);
        }
    }

    private static byte[]? ModelOf(string baseKey) => ModelPathOf(baseKey) is { } model ? Mesh(model) : null;

    private static string? ModelPathOf(string baseKey)
    {
        var records = LoadSession.Records;
        return GameLoader.TryParseKey(baseKey, out var key) && records.Winner(key) is { } record
            && ModelPathResolver.PrimaryModelPath(records.Environment, record) is { Length: > 0 } model
            ? model : null;
    }

    internal static byte[]? Mesh(string path)
    {
        var records = LoadSession.Records;
        var clean = path.Replace('/', '\\').TrimStart('\\');
        foreach (var candidate in new[] { "meshes\\" + clean, clean })
            if (records.Locate(candidate) is not null && records.ReadArchive(candidate) is { } bytes) return bytes;
        return null;
    }
}

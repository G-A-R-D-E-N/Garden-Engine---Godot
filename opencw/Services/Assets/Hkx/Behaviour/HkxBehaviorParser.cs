using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

internal static class LooseAssetBytes
{
    private static readonly ConcurrentDictionary<string, AssetResolver> _dirResolvers = new(StringComparer.Ordinal);

    internal static AssetResolver ResolverFor(string directory) =>
        _dirResolvers.GetOrAdd(directory, static dir => AssetResolver.OpenRoots(new[] { dir }, Array.Empty<string>()));

    internal static void ClearCache()
    {
        foreach (var kv in _dirResolvers.ToArray())
            if (_dirResolvers.TryRemove(kv.Key, out var resolver))
                resolver.Dispose();
    }

    internal static bool TryLocateFile(string path, out AssetResolver resolver, out string name, out LooseAsset asset)
    {
        resolver = null!;
        name = "";
        asset = default;
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir)) return false;
        name = Path.GetFileName(fullPath);
        resolver = ResolverFor(dir);
        if (resolver.LocateLoose(name) is not { } hit) return false;
        asset = hit;
        return true;
    }

    internal static long ClampSize(ulong size) => size <= (ulong)long.MaxValue ? (long)size : long.MaxValue;

    internal static byte[]? ReadFileWithCap(string path, Func<long, bool> checkCap)
    {
        if (!TryLocateFile(path, out var resolver, out var name, out var hit)) return null;
        return checkCap(ClampSize(hit.Size)) ? resolver.Read(name) : null;
    }

    internal static byte[] ReadFile(string path, ulong maxBytes = ulong.MaxValue, bool returnEmptyOnMissing = false)
    {
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir))
            return returnEmptyOnMissing ? [] : throw new FileNotFoundException("Asset not found", fullPath);
        var name = Path.GetFileName(fullPath);
        var resolver = ResolverFor(dir);
        if (maxBytes != ulong.MaxValue)
        {
            if (resolver.LocateLoose(name) is not { } hit)
                return returnEmptyOnMissing ? [] : throw new FileNotFoundException("Asset not found", fullPath);
            if (hit.Size > maxBytes)
                return returnEmptyOnMissing ? [] : throw new InvalidDataException($"Asset exceeds size limit: {fullPath}");
        }
        var bytes = resolver.Read(name);
        if (bytes != null) return bytes;
        return returnEmptyOnMissing ? [] : throw new FileNotFoundException("Asset not found", fullPath);
    }
}

public class HkxBehaviorParser
{
    public class BehaviorNode
    {
        public int Offset { get; set; }
        public string ClassName { get; set; } = "";
        public string NodeName { get; set; } = "";
        public string AnimationName { get; set; } = "";
        public List<BehaviorNode> Children { get; } = new();
        public List<string> StringAttributes { get; } = new();
    }

    public static bool IsFo4Hkx(string filepath)
    {
        try
        {
            var bytes = LooseAssetBytes.ReadFile(filepath, returnEmptyOnMissing: true);
            if (bytes.Length == 0) return false;
            HkxFile.FromBytes(bytes);
            return true;
        }
        catch (Exception e) when (e is RadicleException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static HkbGraph? GraphFrom(byte[] bytes) => HkxFile.FromBytes(bytes).Behavior;

    public static List<BehaviorNode> LastObjects { get; private set; } = new();

    public static BehaviorNode? ParseBehavior(string filepath)
    {
        LastObjects = new();

        HkbGraph? graph;
        try
        {
            var bytes = LooseAssetBytes.ReadFile(filepath, returnEmptyOnMissing: true);
            if (bytes.Length == 0) return null;
            graph = HkxFile.FromBytes(bytes).Behavior;
        }
        catch (Exception e) when (e is RadicleException or ArgumentException or OverflowException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (graph == null) return null;

        var rows = Link(graph);
        LastObjects = rows;
        return ResolveRoot(graph, rows);
    }

    internal static List<BehaviorNode> Link(HkbGraph graph)
    {
        var rows = new BehaviorNode[graph.Nodes.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var node = graph.Nodes[i];
            rows[i] = new BehaviorNode { Offset = node.Object, ClassName = node.ClassName, NodeName = node.Name };
            if (node.Name.Length > 0) rows[i].StringAttributes.Add(node.Name);
        }

        foreach (var clip in graph.Clips)
        {
            if (clip.Node < 0 || clip.Node >= rows.Length) continue;
            rows[clip.Node].AnimationName = clip.Animation;
            if (clip.Animation.Length > 0) rows[clip.Node].StringAttributes.Add(clip.Animation);
        }

        void Add(BehaviorNode owner, int index)
        {
            if (index < 0 || index >= rows.Length) return;
            var child = rows[index];
            if (child != owner && !owner.Children.Contains(child)) owner.Children.Add(child);
        }

        foreach (var machine in graph.StateMachines)
        {
            if (machine.Node < 0 || machine.Node >= rows.Length) continue;
            var owner = rows[machine.Node];
            foreach (var state in graph.StatesOf(machine))
            {
                Add(owner, state.GeneratorNode);
                if (state.GeneratorNode < 0 || state.GeneratorNode >= rows.Length) continue;
                var generator = rows[state.GeneratorNode];
                foreach (var transition in graph.TransitionsOf(state)) Add(generator, transition.EffectNode);
            }

            foreach (var transition in graph.WildcardsOf(machine)) Add(owner, transition.EffectNode);
        }

        foreach (var blender in graph.Blenders)
        {
            if (blender.Node < 0 || blender.Node >= rows.Length) continue;
            foreach (var child in graph.ChildrenOf(blender)) Add(rows[blender.Node], child.GeneratorNode);
        }

        foreach (var edge in graph.Edges)
            if (edge.Parent >= 0 && edge.Parent < rows.Length) Add(rows[edge.Parent], edge.Child);

        return rows.ToList();
    }

    internal static BehaviorNode? ResolveRoot(HkbGraph graph, List<BehaviorNode> rows)
    {
        if (graph.RootNode >= 0 && graph.RootNode < rows.Count && rows[graph.RootNode].ClassName.Length > 0)
            return rows[graph.RootNode];

        foreach (var machine in graph.StateMachines)
            if (machine.Node >= 0 && machine.Node < rows.Count) return rows[machine.Node];

        return rows.Count > 0 ? rows[0] : null;
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Hkx;

internal static class LooseAssetBytes
{
    internal static byte[] ReadFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        using var resolver = AssetResolver.OpenRoots(new[] { Path.GetDirectoryName(fullPath)! }, Array.Empty<string>());
        return resolver.Read(Path.GetFileName(fullPath)) ?? throw new FileNotFoundException("Asset not found", fullPath);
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
        if (!File.Exists(filepath)) return false;
        try
        {
            HkxFile.FromBytes(LooseAssetBytes.ReadFile(filepath));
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
        if (!File.Exists(filepath)) return null;

        HkbGraph? graph;
        try
        {
            graph = HkxFile.FromBytes(LooseAssetBytes.ReadFile(filepath)).Behavior;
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

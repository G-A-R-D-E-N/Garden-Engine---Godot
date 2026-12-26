using System;
using System.Collections.Generic;
using BehaviorCondition = Radicle.Interop.BehaviorCondition;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using PackageProcedureNode = Radicle.Interop.PackageProcedureNode;
using PackageProcedureTree = Radicle.Interop.PackageProcedureTree;
using RuleVerdict = Radicle.Interop.RuleVerdict;

namespace OpenCommonwealth;

public sealed record PackageTreeExecutionPlan(
    int PrimaryNodeIndex,
    PackageProcedureNode PrimaryLeaf,
    IReadOnlyList<int> ConcurrentNodeIndices,
    IReadOnlyList<PackageProcedureNode> ConcurrentLeaves);

/* Per-actor runtime cursor executing a PACK procedure tree hierarchy (Sequence, Stacked, Simultaneous, Random, RandomPercent). */
public sealed class PackageTreeCursor
{
    private const int MaxTreeDepth = 64;

    private readonly Dictionary<int, int> _sequenceCursor = new();
    private readonly Dictionary<int, int> _stackedActive = new();
    private readonly Dictionary<int, int> _randomChoice = new();
    private readonly Dictionary<int, HashSet<int>> _simultaneousDone = new();
    private readonly HashSet<int> _completedNodes = new();
    private readonly List<int> _activeBranchStack = new();

    public int ActiveNodeIndex { get; private set; } = -1;
    public bool Completed { get; private set; }

    public void Reset()
    {
        _sequenceCursor.Clear();
        _stackedActive.Clear();
        _randomChoice.Clear();
        _simultaneousDone.Clear();
        _completedNodes.Clear();
        _activeBranchStack.Clear();
        ActiveNodeIndex = -1;
        Completed = false;
    }

    public PackageTreeExecutionPlan? Begin(
        PackageProcedureTree tree,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        Random? random = null)
    {
        Reset();
        if (tree is not { Decoded: true, Nodes.Count: > 0 })
        {
            Completed = true;
            return null;
        }
        var plan = EnterNode(tree, 0, 0, evaluate, random ?? Random.Shared);
        if (plan is null)
        {
            Completed = true;
            return null;
        }
        ActiveNodeIndex = plan.PrimaryNodeIndex;
        return plan;
    }

    public PackageTreeExecutionPlan? AdvanceOnCompletion(
        PackageProcedureTree tree,
        int completedNodeIndex,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        Random? random = null)
    {
        if (tree is not { Decoded: true, Nodes.Count: > 0 } || completedNodeIndex < 0 || completedNodeIndex >= tree.Nodes.Count)
        {
            Completed = true;
            return null;
        }
        _completedNodes.Add(completedNodeIndex);
        var rng = random ?? Random.Shared;

        // Walk up the active branch stack from innermost parent to root.
        for (int s = _activeBranchStack.Count - 1; s >= 0; s--)
        {
            int branchIndex = _activeBranchStack[s];
            if (branchIndex < 0 || branchIndex >= tree.Nodes.Count) continue;
            var branch = tree.Nodes[branchIndex];

            if (branch.BranchType == PackageBranchType.Sequence)
            {
                int currentSlot = _sequenceCursor.TryGetValue(branchIndex, out var slot) ? slot : 0;
                for (int nextSlot = currentSlot + 1; nextSlot < branch.Children.Count; nextSlot++)
                {
                    int childIndex = (int)branch.Children[nextSlot];
                    if (childIndex < 0 || childIndex >= tree.Nodes.Count) continue;
                    _sequenceCursor[branchIndex] = nextSlot;
                    // Trim deeper stack entries before descending into next sibling.
                    if (s + 1 < _activeBranchStack.Count)
                        _activeBranchStack.RemoveRange(s + 1, _activeBranchStack.Count - (s + 1));
                    var nextPlan = EnterNode(tree, childIndex, s + 1, evaluate, rng);
                    if (nextPlan is not null)
                    {
                        ActiveNodeIndex = nextPlan.PrimaryNodeIndex;
                        return nextPlan;
                    }
                }
                _completedNodes.Add(branchIndex);
                _sequenceCursor.Remove(branchIndex);
                continue;
            }

            if (branch.BranchType == PackageBranchType.Simultaneous)
            {
                if (!_simultaneousDone.TryGetValue(branchIndex, out var done))
                {
                    done = new HashSet<int>();
                    _simultaneousDone[branchIndex] = done;
                }
                done.Add(completedNodeIndex);
                bool allDone = true;
                for (int c = 0; c < branch.Children.Count; c++)
                {
                    int childIndex = (int)branch.Children[c];
                    if (childIndex >= 0 && childIndex < tree.Nodes.Count && !_completedNodes.Contains(childIndex) && !done.Contains(childIndex))
                    {
                        if (NodeEligible(tree.Nodes[childIndex], evaluate))
                        {
                            allDone = false;
                            break;
                        }
                    }
                }
                if (!allDone)
                {
                    // Re-collect remaining concurrent children; primary is the first unfinished eligible leaf.
                    return RebuildSimultaneous(tree, branchIndex, s, evaluate, rng);
                }
                _completedNodes.Add(branchIndex);
                _simultaneousDone.Remove(branchIndex);
                continue;
            }

            // Stacked / Random / RandomPercent: completing the chosen child completes the branch.
            _completedNodes.Add(branchIndex);
            _stackedActive.Remove(branchIndex);
            _randomChoice.Remove(branchIndex);
        }

        Completed = true;
        ActiveNodeIndex = -1;
        return null;
    }

    public PackageTreeExecutionPlan? CheckPreemption(
        PackageProcedureTree tree,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        Random? random = null)
    {
        if (evaluate is null || tree is not { Decoded: true, Nodes.Count: > 0 }) return null;
        var rng = random ?? Random.Shared;

        for (int s = 0; s < _activeBranchStack.Count; s++)
        {
            int branchIndex = _activeBranchStack[s];
            if (branchIndex < 0 || branchIndex >= tree.Nodes.Count) continue;
            var branch = tree.Nodes[branchIndex];
            if (branch.BranchType != PackageBranchType.Stacked) continue;
            if (!_stackedActive.TryGetValue(branchIndex, out int activeSlot)) continue;

            for (int candidateSlot = 0; candidateSlot < activeSlot && candidateSlot < branch.Children.Count; candidateSlot++)
            {
                int childIndex = (int)branch.Children[candidateSlot];
                if (childIndex < 0 || childIndex >= tree.Nodes.Count) continue;
                var childNode = tree.Nodes[childIndex];
                if (!NodeStrictlyTrue(childNode, evaluate)) continue;

                // Higher-priority Stacked sibling became true; preempt active lower branch.
                var savedBranches = new List<int>(_activeBranchStack);
                var savedSeq = new Dictionary<int, int>(_sequenceCursor);
                var savedStack = new Dictionary<int, int>(_stackedActive);
                var savedRand = new Dictionary<int, int>(_randomChoice);
                var savedSim = new Dictionary<int, HashSet<int>>();
                foreach (var kv in _simultaneousDone) savedSim[kv.Key] = new HashSet<int>(kv.Value);

                if (s + 1 < _activeBranchStack.Count)
                    _activeBranchStack.RemoveRange(s + 1, _activeBranchStack.Count - (s + 1));
                _stackedActive[branchIndex] = candidateSlot;
                var plan = EnterNode(tree, childIndex, s + 1, evaluate, rng);
                if (plan is not null)
                {
                    ActiveNodeIndex = plan.PrimaryNodeIndex;
                    return plan;
                }

                // Restore previous state if higher branch had no executable leaves.
                _sequenceCursor.Clear();
                foreach (var kv in savedSeq) _sequenceCursor[kv.Key] = kv.Value;
                _stackedActive.Clear();
                foreach (var kv in savedStack) _stackedActive[kv.Key] = kv.Value;
                _randomChoice.Clear();
                foreach (var kv in savedRand) _randomChoice[kv.Key] = kv.Value;
                _simultaneousDone.Clear();
                foreach (var kv in savedSim) _simultaneousDone[kv.Key] = kv.Value;
                _activeBranchStack.Clear();
                _activeBranchStack.AddRange(savedBranches);
            }
        }
        return null;
    }

    private PackageTreeExecutionPlan? EnterNode(
        PackageProcedureTree tree,
        int index,
        int depth,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        Random rng)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return null;
        var node = tree.Nodes[index];
        if (!NodeEligible(node, evaluate)) return null;

        if (node.IsLeaf)
        {
            var proc = PackageTreeConditions.ProcedureOf(node);
            if (PackageRecordMap.KindOf(proc) == PackageProcedureKind.Unsupported) return null;
            return new PackageTreeExecutionPlan(index, node, Array.Empty<int>(), Array.Empty<PackageProcedureNode>());
        }

        _activeBranchStack.Add(index);

        if (node.BranchType == PackageBranchType.Sequence)
        {
            for (int c = 0; c < node.Children.Count; c++)
            {
                int childIndex = (int)node.Children[c];
                _sequenceCursor[index] = c;
                var childPlan = EnterNode(tree, childIndex, depth + 1, evaluate, rng);
                if (childPlan is not null) return childPlan;
            }
            _activeBranchStack.RemoveAt(_activeBranchStack.Count - 1);
            _sequenceCursor.Remove(index);
            return null;
        }

        if (node.BranchType == PackageBranchType.Stacked)
        {
            for (int c = 0; c < node.Children.Count; c++)
            {
                int childIndex = (int)node.Children[c];
                _stackedActive[index] = c;
                var childPlan = EnterNode(tree, childIndex, depth + 1, evaluate, rng);
                if (childPlan is not null) return childPlan;
            }
            _activeBranchStack.RemoveAt(_activeBranchStack.Count - 1);
            _stackedActive.Remove(index);
            return null;
        }

        if (node.BranchType == PackageBranchType.Simultaneous)
        {
            return RebuildSimultaneous(tree, index, depth, evaluate, rng);
        }

        if (node.BranchType == PackageBranchType.Random || node.BranchType == PackageBranchType.RandomPercent)
        {
            var eligible = new List<int>();
            for (int c = 0; c < node.Children.Count; c++)
            {
                int childIndex = (int)node.Children[c];
                if (childIndex >= 0 && childIndex < tree.Nodes.Count && NodeEligible(tree.Nodes[childIndex], evaluate))
                    eligible.Add(c);
            }
            while (eligible.Count > 0)
            {
                int pickPos = rng.Next(eligible.Count);
                int slot = eligible[pickPos];
                eligible.RemoveAt(pickPos);
                int childIndex = (int)node.Children[slot];
                _randomChoice[index] = slot;
                var childPlan = EnterNode(tree, childIndex, depth + 1, evaluate, rng);
                if (childPlan is not null) return childPlan;
            }
            _activeBranchStack.RemoveAt(_activeBranchStack.Count - 1);
            _randomChoice.Remove(index);
            return null;
        }

        // Fallback for unrecognized branch types: first eligible child.
        for (int c = 0; c < node.Children.Count; c++)
        {
            var childPlan = EnterNode(tree, (int)node.Children[c], depth + 1, evaluate, rng);
            if (childPlan is not null) return childPlan;
        }
        _activeBranchStack.RemoveAt(_activeBranchStack.Count - 1);
        return null;
    }

    private PackageTreeExecutionPlan? RebuildSimultaneous(
        PackageProcedureTree tree,
        int branchIndex,
        int depth,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        Random rng)
    {
        var branch = tree.Nodes[branchIndex];
        _simultaneousDone.TryGetValue(branchIndex, out var done);
        PackageTreeExecutionPlan? primary = null;
        var concurrentIndices = new List<int>();
        var concurrentLeaves = new List<PackageProcedureNode>();

        for (int c = 0; c < branch.Children.Count; c++)
        {
            int childIndex = (int)branch.Children[c];
            if (childIndex < 0 || childIndex >= tree.Nodes.Count) continue;
            if (done is not null && done.Contains(childIndex)) continue;
            if (_completedNodes.Contains(childIndex)) continue;
            var childPlan = EnterNode(tree, childIndex, depth + 1, evaluate, rng);
            if (childPlan is null) continue;

            if (primary is null)
            {
                primary = childPlan;
            }
            else if (IsConcurrentOverlayLeaf(childPlan.PrimaryLeaf) && !IsConcurrentOverlayLeaf(primary.PrimaryLeaf))
            {
                concurrentIndices.Add(childPlan.PrimaryNodeIndex);
                concurrentLeaves.Add(childPlan.PrimaryLeaf);
            }
            else if (IsConcurrentOverlayLeaf(primary.PrimaryLeaf) && !IsConcurrentOverlayLeaf(childPlan.PrimaryLeaf))
            {
                concurrentIndices.Add(primary.PrimaryNodeIndex);
                concurrentLeaves.Add(primary.PrimaryLeaf);
                primary = childPlan;
            }
            else
            {
                concurrentIndices.Add(childPlan.PrimaryNodeIndex);
                concurrentLeaves.Add(childPlan.PrimaryLeaf);
            }
            for (int k = 0; k < childPlan.ConcurrentNodeIndices.Count; k++)
            {
                concurrentIndices.Add(childPlan.ConcurrentNodeIndices[k]);
                concurrentLeaves.Add(childPlan.ConcurrentLeaves[k]);
            }
        }

        if (primary is null)
        {
            if (_activeBranchStack.Count > 0 && _activeBranchStack[^1] == branchIndex)
                _activeBranchStack.RemoveAt(_activeBranchStack.Count - 1);
            return null;
        }
        ActiveNodeIndex = primary.PrimaryNodeIndex;
        return new PackageTreeExecutionPlan(primary.PrimaryNodeIndex, primary.PrimaryLeaf, concurrentIndices, concurrentLeaves);
    }

    private static bool IsConcurrentOverlayLeaf(PackageProcedureNode leaf)
    {
        var kind = PackageRecordMap.KindOf(PackageTreeConditions.ProcedureOf(leaf));
        return kind is PackageProcedureKind.Headtrack
            or PackageProcedureKind.GuardArea
            or PackageProcedureKind.UseWeapon
            or PackageProcedureKind.Wait
            or PackageProcedureKind.Eat
            or PackageProcedureKind.Say
            or PackageProcedureKind.KeepAnEyeOn
            or PackageProcedureKind.Stay;
    }

    private static bool NodeEligible(PackageProcedureNode node, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate)
    {
        if (node.Conditions.Count == 0) return true;
        if (evaluate is null) return !PackageTreeConditions.IsProcedure(node, Radicle.Interop.PackageProcedure.Hover)
            && !PackageTreeConditions.IsProcedure(node, Radicle.Interop.PackageProcedure.Orbit)
            && !PackageTreeConditions.IsProcedure(node, Radicle.Interop.PackageProcedure.Flee);
        var verdict = evaluate(node.Conditions);
        if (verdict == RuleVerdict.False) return false;
        if (verdict != RuleVerdict.True && PackageTreeConditions.ProcedureOf(node) is Radicle.Interop.PackageProcedure.Hover or Radicle.Interop.PackageProcedure.Orbit or Radicle.Interop.PackageProcedure.Flee)
            return false;
        return true;
    }

    private static bool NodeStrictlyTrue(PackageProcedureNode node, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate) =>
        node.Conditions.Count > 0 && evaluate(node.Conditions) == RuleVerdict.True;
}

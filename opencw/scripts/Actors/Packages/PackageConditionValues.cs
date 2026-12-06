using Radicle.Interop;
using OpenCommonwealth.Services.Papyrus;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;

namespace OpenCommonwealth;

public static class PackageConditionValues
{
    public static readonly ConditionInput Unknown = RadicleCtdaAdapter.Unknown;
}

public static class PackageTemplateRouting
{
    public static PackageProcedureTree Resolve(FormKey key, PackageProcedureTree instance,
        Func<FormKey, (bool IsTemplate, PackageProcedureTree Tree)?> load)
    {
        if (!instance.Decoded || instance.TemplatePackage is not { } template || template == key)
            return instance;
        var target = load(template);
        if (target is not { IsTemplate: true } || !target.Value.Tree.Decoded || instance.Version < target.Value.Tree.Version)
            return instance;
        var inputs = target.Value.Tree.Inputs.Select(input => input with
        {
            FromTemplate = true, SubrecordBegin = 0, SubrecordEnd = 0, ValueIndex = 0,
            Location = input.Location is { } location ? location with { SubrecordIndex = 0 } : null,
            Target = input.Target is { } targetValue ? targetValue with { SubrecordIndex = 0 } : null
        }).ToList();
        foreach (var input in instance.Inputs)
        {
            var index = inputs.FindIndex(candidate => candidate.Index == input.Index);
            var replacement = input with { FromTemplate = false };
            if (index < 0) inputs.Add(replacement);
            else
            {
                replacement = replacement with
                {
                    DisplayName = string.IsNullOrEmpty(replacement.DisplayName) ? inputs[index].DisplayName : replacement.DisplayName,
                    InputFlags = replacement.InputFlags ?? inputs[index].InputFlags
                };
                inputs[index] = replacement;
            }
        }
        var nodes = target.Value.Tree.Nodes.Select(node => node with { OpaqueBegin = 0, OpaqueEnd = 0 }).ToArray();
        return instance with { Inputs = inputs, Nodes = nodes, ResolvedFromTemplate = true };
    }
}

public static class PackageTreeTravel
{
    public static PackageProcedureNode? SingleUnconditionalLeaf(PackageProcedureTree? tree)
    {
        if (tree is not { Decoded: true, Nodes.Count: 1 } ||
            (tree.TemplatePackage != null && !tree.ResolvedFromTemplate)) return null;
        var node = tree.Nodes[0];
        return node.IsLeaf && node.Conditions.Count == 0 && node.ConditionCount == 0 ? node : null;
    }

    public static PackageLocation? Destination(PackageProcedureTree? tree)
    {
        return Destination(tree, SingleUnconditionalLeaf(tree));
    }

    public static PackageLocation? Destination(PackageProcedureTree? tree, PackageProcedureNode? node)
    {
        if (tree is null || node is null || node.Name != "Travel" ||
            node.InputBindings.Count == 0 || node.InputBindings[0] == 0xFF) return null;
        var matches = tree!.Inputs.Where(input => input.Index == node.InputBindings[0]).ToArray();
        return matches.Length == 1 && matches[0].Kind == PackageInputValueKind.Location ? matches[0].Location : null;
    }
}

public static class PackageTreeConditions
{
    public static (bool Legacy, PackageProcedureNode? Leaf) Select(PackageProcedureTree? tree, bool forced, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate) =>
        forced || tree is not { Nodes.Count: 1 } ? (true, null) : (false, EligibleSingleLeaf(tree, evaluate));

    public static bool MissingConditionalTravelDestination(PackageProcedureNode? leaf, bool destinationResolved) =>
        leaf is { Name: "Travel", Conditions.Count: > 0 } && !destinationResolved;

    public static PackageProcedureNode? EligibleSingleLeaf(PackageProcedureTree? tree, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        if (tree is not { Decoded: true, Nodes.Count: 1 } ||
            (tree.TemplatePackage != null && !tree.ResolvedFromTemplate)) return null;
        var node = tree.Nodes[0];
        if (!node.IsLeaf || node.ConditionCount != node.Conditions.Count) return null;
        return node.Conditions.Count == 0 || evaluate(node.Conditions) == RuleVerdict.True ? node : null;
    }
}

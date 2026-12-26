using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Lists;
using BehaviorCondition = Radicle.Interop.BehaviorCondition;
using ConditionInput = Radicle.Interop.ConditionInput;
using ConditionRule = Radicle.Interop.ConditionRule;
using ConditionRunOn = Radicle.Interop.ConditionRunOn;
using FormKey = Radicle.Interop.FormKey;
using PackageBranchType = Radicle.Interop.Native.PackageBranchType;
using PackageInputValueKind = Radicle.Interop.Native.PackageInputValueKind;
using PackageLocation = Radicle.Interop.PackageLocation;
using PackageLocationType = Radicle.Interop.PackageLocationType;
using PackageProcedure = Radicle.Interop.PackageProcedure;
using PackageProcedureInput = Radicle.Interop.PackageProcedureInput;
using PackageProcedureNode = Radicle.Interop.PackageProcedureNode;
using PackageProcedureTree = Radicle.Interop.PackageProcedureTree;
using PackageTarget = Radicle.Interop.PackageTarget;
using PackageTargetType = Radicle.Interop.PackageTargetType;
using RadicleCondition = Radicle.Interop.RadicleCondition;
using RuleVerdict = Radicle.Interop.RuleVerdict;
using ConditionFunctions = Radicle.Interop.ConditionFunctions;

namespace OpenCommonwealth;

public static class PackageConditionValues
{
    public static readonly ConditionInput Unknown = RadicleCtdaAdapter.Unknown;
}

public static class PackageLocationConditions
{
    private const float MinReachUnits = 100f;

    public static PackageTarget? DataSubject(PackageProcedureTree tree, RadicleCondition row) =>
        row.RunOn == (uint)ConditionRunOn.PackageData
            ? tree.Inputs.FirstOrDefault(input => input.Index == row.Unknown3)?.Target
            : null;

    public static void Fill(PackageProcedureTree tree, IReadOnlyList<RadicleCondition> rows, IReadOnlyList<ConditionRule> rules,
        ConditionInput[] inputs, Func<int, PackageLocation, (float Flat, float Height)?> offsetUnits)
    {
        for (int i = 0; i < rows.Count && i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || rows[i].Function != ConditionFunctions.GetWithinPackageLocation) continue;
            var location = tree.Inputs.FirstOrDefault(input => input.Index == rows[i].Param1)?.Location;
            if (location?.Radius is not { } radius || (PackageLocationType)location.Type == PackageLocationType.NearPackageStart
                || offsetUnits(i, location) is not { } offset) continue;
            inputs[i] = RadicleCtdaAdapter.Input(rules[i], Within((float)radius, offset) ? 1 : 0, () => null);
        }
    }

    public static bool Within(float radiusUnits, (float Flat, float Height) offset)
    {
        float reach = Math.Max(radiusUnits, MinReachUnits);
        return offset.Flat <= reach && offset.Height <= reach;
    }
}

public static class DetectionConditions
{
    public static bool Answers(ushort function) => function == ConditionFunctions.GetDetected;

    public static void Fill(IReadOnlyList<RadicleCondition> rows, IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs,
        Func<int, bool?> detected)
    {
        for (int i = 0; i < rows.Count && i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || rows[i].RunOn != (uint)ConditionRunOn.Subject || !Answers(rows[i].Function)) continue;
            if (detected(i) is { } seen) inputs[i] = RadicleCtdaAdapter.Input(rules[i], seen ? 1 : 0, () => null);
        }
    }
}

public static class PackageStateConditions
{
    public static bool Answers(ushort function) =>
        function == ConditionFunctions.GetNumericPackageData || function == ConditionFunctions.IsScenePlaying || AsksWorn(function);

    private static bool AsksWorn(ushort function) =>
        function == ConditionFunctions.HasPerk || function == ConditionFunctions.WornHasKeyword;

    public static void Fill(PackageProcedureTree tree, IReadOnlyList<RadicleCondition> rows, IReadOnlyList<ConditionRule> rules,
        ConditionInput[] inputs, Func<int, bool?> scenePlaying, Func<int, bool?>? powerArmor = null)
    {
        for (int i = 0; i < rows.Count && i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || !Answers(rows[i].Function)) continue;
            double? value = rows[i].Function == ConditionFunctions.IsScenePlaying ? Flag(scenePlaying(i))
                : AsksWorn(rows[i].Function) ? (rows[i].RunOn == 0 ? Flag(powerArmor?.Invoke(i)) : null)
                : Number(tree.Inputs.FirstOrDefault(input => input.Index == rows[i].Param1));
            if (value is { } known) inputs[i] = RadicleCtdaAdapter.Input(rules[i], known, () => null);
        }
    }

    private static double? Flag(bool? value) => value switch { true => 1, false => 0, _ => null };

    private static double? Number(PackageProcedureInput? input) => input?.Kind switch
    {
        PackageInputValueKind.Boolean => input.Boolean ? 1 : 0,
        PackageInputValueKind.Integer => input.Integer,
        PackageInputValueKind.Real => input.Real,
        _ => null,
    };
}

public static class PowerArmorConditions
{
    public static bool? Answer(FormKey? asked, IReadOnlySet<FormKey> suitForms, bool wearing, bool hasFrame) =>
        asked is not { } form || !suitForms.Contains(form) ? null : wearing ? true : hasFrame ? false : null;
}

public static class PackageDataConditions
{
    private const byte UsePackDataFlag = 0x08;

    public static string? SubjectKey(PackageProcedureTree tree, int index, string actorKey, Func<PackageTarget, string?> reference) =>
        tree.Inputs.FirstOrDefault(input => input.Index == index)?.Target is not { } target ? null
        : (PackageTargetType)target.Type == PackageTargetType.Self ? actorKey
        : reference(target) is { } key ? RuntimeFormKey.Normalize(key) ?? key : null;

    public static RadicleCondition[] Readable(IEnumerable<RadicleCondition> rows) =>
        rows.Select(row => row.RunOn == (uint)ConditionRunOn.PackageData && HasNoReferenceParameter(row.Function)
            ? row with { FlagsByte = (byte)(row.FlagsByte & ~UsePackDataFlag) }
            : row).ToArray();

    private static bool HasNoReferenceParameter(ushort function) => function == ConditionFunctions.GetDead || Answers(function);

    public static bool Answers(ushort function) => function == ConditionFunctions.IsActor || function == ConditionFunctions.HasLinkedRef;

    public static void Fill(IReadOnlyList<RadicleCondition> rows, IReadOnlyList<ConditionRule> rules, ConditionInput[] inputs,
        Func<int, bool?> isActor, Func<int, bool?> hasLinkedRef)
    {
        for (int i = 0; i < rows.Count && i < rules.Count && i < inputs.Length; i++)
        {
            if (inputs[i].Known || rows[i].RunOn != (uint)ConditionRunOn.PackageData || !Answers(rows[i].Function)) continue;
            bool? value = rows[i].Function == ConditionFunctions.IsActor ? isActor(i)
                : rows[i].Param1 == 0 ? hasLinkedRef(i) : null;
            if (value is { } known) inputs[i] = RadicleCtdaAdapter.Input(rules[i], known ? 1 : 0, () => null);
        }
    }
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
    public static bool IsOwnPosition(PackageLocation location) =>
        (PackageLocationType)location.Type is PackageLocationType.NearPackageStart or PackageLocationType.NearSelf;

    public static string? UnanchoredNote(string package, bool staysPut) =>
        staysPut ? null : $"stub, travel package {package} has no destination the engine can resolve; holding position.";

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
        if (tree is null || node is null || !PackageTreeConditions.IsProcedure(node, PackageProcedure.Travel) ||
            node.InputBindings.Count == 0 || node.InputBindings[0] == 0xFF) return null;
        var matches = tree!.Inputs.Where(input => input.Index == node.InputBindings[0]).ToArray();
        return matches.Length == 1 && matches[0].Kind == PackageInputValueKind.Location ? matches[0].Location : null;
    }
}

public static class PackageTreeConditions
{
    private const int MaxTreeDepth = 64;
    private const int MaxPatrolChain = 64;

    public static bool PatrolFinished(bool repeatable, string? currentKey, string? startKey, Func<string, string?> linkedNext)
    {
        if (repeatable || currentKey is null) return false;
        string? next = linkedNext(currentKey);
        return next is null || (startKey is not null && string.Equals(next, startKey, StringComparison.OrdinalIgnoreCase));
    }

    public static string? NearestOnChain(string? startKey, Func<string, string?> linkedNext, Func<string, float?> distanceMeters)
    {
        var chain = new List<string>();
        string? cursor = startKey;
        while (cursor is not null && !chain.Contains(cursor, StringComparer.OrdinalIgnoreCase) && chain.Count < MaxPatrolChain)
        {
            chain.Add(cursor);
            cursor = linkedNext(cursor);
        }
        string? best = null;
        float bestDistance = float.MaxValue;
        foreach (var key in chain)
        {
            if (distanceMeters(key) is not { } distance || !float.IsFinite(distance) || distance < 0f || distance >= bestDistance) continue;
            bestDistance = distance;
            best = key;
        }
        return best ?? chain.FirstOrDefault();
    }

    public static bool FollowShouldMove(float distanceMeters, float minRadiusMeters) =>
        float.IsFinite(distanceMeters) && distanceMeters > minRadiusMeters;

    public static bool FollowShouldRun(float distanceMeters, float maxRadiusMeters) =>
        maxRadiusMeters > 0f && float.IsFinite(distanceMeters) && distanceMeters > maxRadiusMeters;

    public static bool FollowNeedsRepath(bool inToAnchor, bool isMoving, bool wasRunning, bool shouldRun, float homeShiftMeters, float reachTolerance) =>
        !inToAnchor || !isMoving || wasRunning != shouldRun || homeShiftMeters > reachTolerance;

    public static (bool Legacy, PackageProcedureNode? Leaf) SelectLeaf(PackageProcedureTree? tree, bool forced, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        if (tree is not { Decoded: true, Nodes.Count: > 0 }) return (true, null);
        if (tree.Nodes.Count == 1)
            return forced ? (true, null) : (false, EligibleSingleLeaf(tree, evaluate));
        PackageProcedureNode? passive = null;
        var leaf = WalkActiveLeaf(tree, 0, 0, evaluate, ref passive) ?? passive;
        return leaf is null ? (true, null) : (false, leaf);
    }

    private static PackageProcedureNode? WalkActiveLeaf(
        PackageProcedureTree tree,
        int index,
        int depth,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate,
        ref PackageProcedureNode? passive)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return null;
        var node = tree.Nodes[index];
        if (evaluate is not null && node.Conditions.Count > 0)
        {
            var verdict = evaluate(node.Conditions);
            if (verdict == RuleVerdict.False || (verdict != RuleVerdict.True && ProcedureOf(node) is PackageProcedure.Hover or PackageProcedure.Orbit or PackageProcedure.Flee)) return null;
        }
        if (node.IsLeaf)
        {
            var procedure = ProcedureOf(node);
            if (IsPassive(procedure))
            {
                passive ??= node;
                return null;
            }
            return IsSupported(procedure) ? node : null;
        }
        var beside = node.BranchType == PackageBranchType.Simultaneous && node.Children.Count > 1;
        foreach (var child in node.Children)
        {
            if (beside && ProcedureOf(tree.Nodes.ElementAtOrDefault((int)child)) is PackageProcedure.UseWeapon or PackageProcedure.GuardArea or PackageProcedure.Guard) continue;
            var found = WalkActiveLeaf(tree, (int)child, depth + 1, evaluate, ref passive);
            if (found is not null) return found;
        }
        return null;
    }

    public static bool GreetsOnArrival(PackageProcedureTree tree, PackageProcedureNode leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate = null) => GreetLeafOf(tree, leaf, evaluate) is not null;

    public static Radicle.Interop.PackageTopic? GreetTopicOf(PackageProcedureTree tree, PackageProcedureNode? leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate = null) =>
        leaf is not null && GreetLeafOf(tree, leaf, evaluate) is { } greet ? InputAt(tree, greet, 0)?.Topic : null;

    public static (PackageLocation? Wait, PackageLocation? Player) GreetPlacesOf(PackageProcedureTree tree, PackageProcedureNode? leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate = null) =>
        leaf is not null && GreetLeafOf(tree, leaf, evaluate) is { } greet
            ? (InputAt(tree, greet, 1)?.Location, InputAt(tree, greet, 2)?.Location)
            : default;

    private static PackageProcedureNode? GreetLeafOf(PackageProcedureTree tree, PackageProcedureNode leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate)
    {
        if (IsProcedure(leaf, PackageProcedure.ForceGreet)) return leaf;
        if (!IsProcedure(leaf, PackageProcedure.Travel)) return null;
        return tree.Nodes.Where(node => node.BranchType == PackageBranchType.Sequence)
            .SelectMany(node => node.Children.SkipWhile(child => !Reaches(tree, (int)child, 0, found => ReferenceEquals(found, leaf))).Skip(1))
            .Select(child => FirstReached(tree, (int)child, 0, found => found.IsLeaf && IsProcedure(found, PackageProcedure.ForceGreet),
                node => evaluate is not null && node.Conditions.Count > 0 && evaluate(node.Conditions) == RuleVerdict.False))
            .FirstOrDefault(found => found is not null);
    }

    public static PackageProcedureNode? StepAfter(PackageProcedureTree tree, PackageProcedureNode leaf, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        if (!IsProcedure(leaf, PackageProcedure.Travel)) return null;
        foreach (var node in tree.Nodes)
        {
            if (node.BranchType != PackageBranchType.Sequence) continue;
            var matched = false;
            foreach (var child in node.Children)
            {
                var idx = (int)child;
                if (idx < 0 || idx >= tree.Nodes.Count) continue;
                var candidate = tree.Nodes[idx];
                if (!matched) { matched = ReferenceEquals(candidate, leaf); continue; }
                return candidate.IsLeaf && ProcedureOf(candidate) is PackageProcedure.Activate or PackageProcedure.UseWeapon
                    && (candidate.Conditions.Count == 0 || evaluate(candidate.Conditions) != RuleVerdict.False)
                    ? candidate
                    : null;
            }
        }
        return null;
    }

    public static PackageProcedureInput? InputAt(PackageProcedureTree tree, PackageProcedureNode leaf, int slot) =>
        slot < leaf.InputBindings.Count && leaf.InputBindings[slot] != 0xFF
            ? tree.Inputs.FirstOrDefault(input => input.Index == leaf.InputBindings[slot])
            : null;

    public static PackageWeaponUse WeaponUseOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        PackageProcedureInput? At(int slot) => InputAt(tree, leaf, slot);
        return new(At(15)?.Boolean == true, At(5)?.Boolean == true, At(9)?.Real ?? 0f, At(10)?.Real ?? 0f,
            At(11)?.Integer ?? 0, At(12)?.Integer ?? 1, At(13)?.Integer ?? 1);
    }

    public static PackageFlight FlightOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        float Real(int slot) => InputAt(tree, leaf, slot)?.Real ?? 0f;
        float Meters(float units) => units / Services.WorldScale.Fo4UnitsPerMeter;
        var proc = ProcedureOf(leaf);
        if (proc == PackageProcedure.Orbit)
            return new(Meters(Real(3)), Meters((Real(1) + Real(2)) / 2f), Real(4) < 0f ? -1 : 1, PackageFlightMode.Orbit, ClearanceMeters: Math.Max(0f, Meters(Real(3)) * 0.25f));
        if (proc == PackageProcedure.Travel)
        {
            float height = Math.Max(0f, Meters(Real(1)));
            float clearance = Math.Max(height > 0f ? height : 0f, Meters(Real(2)));
            return new(height, 0f, 1, PackageFlightMode.Travel, ClearanceMeters: clearance);
        }
        float hoverHeight = Meters(Real(1));
        return new(hoverHeight, 0f, 1, PackageFlightMode.Hover, ClearanceMeters: Math.Max(0f, hoverHeight * 0.25f));
    }

    public static PackageSandboxData? SandboxOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        if (InputAt(tree, leaf, 0)?.Location is not { } location || location.Radius is not > 0)
            return null;
        float height = InputAt(tree, leaf, 14)?.Real ?? 0f;
        if (height < 0f) height = InputAt(tree, leaf, 15)?.Real ?? 0f;
        bool Allows(int slot) => InputAt(tree, leaf, slot)?.Boolean != false;
        float? energy = InputAt(tree, leaf, 8) is { Real: >= 0f } given ? given.Real : null;
        return new(Math.Max(height, 0f) / Services.WorldScale.Fo4UnitsPerMeter, Allows(2), Allows(4), Allows(5), Allows(6),
            InputAt(tree, leaf, 12)?.Boolean == true, Allows(1), energy, Allows(3));
    }

    public static PackagePatrolData? PatrolOf(PackageProcedureTree tree, PackageProcedureNode leaf) =>
        new(InputAt(tree, leaf, 1)?.Real / Services.WorldScale.Fo4UnitsPerMeter ?? 0f,
            InputAt(tree, leaf, 2)?.Boolean == true, InputAt(tree, leaf, 3)?.Boolean == true);

    public static PackageFollowData? FollowOf(PackageProcedureTree tree, PackageProcedureNode leaf) =>
        new(Math.Max(InputAt(tree, leaf, 1)?.Real ?? 0f, 0f) / Services.WorldScale.Fo4UnitsPerMeter,
            Math.Max(InputAt(tree, leaf, 2)?.Real ?? 0f, 0f) / Services.WorldScale.Fo4UnitsPerMeter);

    public static float RealAt(PackageProcedureTree tree, PackageProcedureNode leaf, int slot) =>
        InputAt(tree, leaf, slot)?.Real ?? 0f;

    public static PackageSitData? SitOf(PackageProcedureTree tree, PackageProcedureNode leaf)
    {
        if (leaf.Name != "Sit") return null;
        if (leaf.InputBindings.Count > 1)
            return new(InputAt(tree, leaf, 1)?.Real ?? 0f, InputAt(tree, leaf, 2)?.Boolean == true);
        if (PairedSitSteps(tree, leaf) is not { } paired) return null;
        return new(RealAt(tree, paired.Wait, 0), BooleanAt(tree, paired.Wait, 1), paired.HasEat);
    }

    public static bool BooleanAt(PackageProcedureTree tree, PackageProcedureNode leaf, int slot) =>
        InputAt(tree, leaf, slot)?.Boolean == true;

    private static (PackageProcedureNode Wait, bool HasEat)? PairedSitSteps(PackageProcedureTree tree, PackageProcedureNode sit)
    {
        foreach (var branch in tree.Nodes.Where(node => node.BranchType == PackageBranchType.Simultaneous))
        {
            if (!branch.Children.Any(child => Reaches(tree, (int)child, 0, found => ReferenceEquals(found, sit)))) continue;
            PackageProcedureNode? wait = null;
            bool hasEat = false;
            foreach (var child in branch.Children.Select(child => tree.Nodes.ElementAtOrDefault((int)child)))
            {
                if (child is not { IsLeaf: true }) continue;
                if (child.Name == "Wait") wait ??= child;
                if (child.Name == "Eat") hasEat = true;
            }
            if (wait is not null) return (wait, hasEat);
        }
        return null;
    }

    public static bool GuardWarned(bool warned, bool inside, Func<bool> warn) => inside && (warned || warn());

    public static PackageProcedureNode? GuardBeside(PackageProcedureTree tree, PackageProcedureNode running, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        bool Holds(PackageProcedureNode node) => node.Conditions.Count == 0 || evaluate(node.Conditions) == RuleVerdict.True;
        return tree.Nodes.Where(node => node.BranchType == PackageBranchType.Simultaneous
                && node.Children.Any(child => Reaches(tree, (int)child, 0, found => ReferenceEquals(found, running)))
                && Holds(node))
            .SelectMany(node => node.Children.Select(child => tree.Nodes.ElementAtOrDefault((int)child)))
            .FirstOrDefault(child => child is { IsLeaf: true } && IsProcedure(child, PackageProcedure.GuardArea) && Holds(child));
    }

    private static bool Reaches(PackageProcedureTree tree, int index, int depth, Func<PackageProcedureNode, bool> match) =>
        FirstReached(tree, index, depth, match) is not null;

    private static PackageProcedureNode? FirstReached(PackageProcedureTree tree, int index, int depth, Func<PackageProcedureNode, bool> match,
        Func<PackageProcedureNode, bool>? skip = null)
    {
        if (depth > MaxTreeDepth || index < 0 || index >= tree.Nodes.Count) return null;
        var node = tree.Nodes[index];
        if (skip?.Invoke(node) == true) return null;
        if (match(node)) return node;
        foreach (var child in node.Children)
            if (FirstReached(tree, (int)child, depth + 1, match, skip) is { } found) return found;
        return null;
    }

    public static PackageProcedure? ProcedureOf(PackageProcedureNode? node) =>
        node is null || string.IsNullOrEmpty(node.Name) ? null : Radicle.Interop.PackageProcedures.Parse(node.Name);

    public static bool IsProcedure(PackageProcedureNode? node, PackageProcedure procedure) =>
        node is not null && ProcedureOf(node) == procedure;

    public static bool IsPassive(PackageProcedure? procedure) =>
        procedure is PackageProcedure.Wait or PackageProcedure.HoldPosition or PackageProcedure.Headtrack;

    private static readonly IReadOnlySet<PackageProcedure> Supported =
        new HashSet<PackageProcedure>
        {
            PackageProcedure.Travel, PackageProcedure.Sandbox, PackageProcedure.Sleep, PackageProcedure.Eat,
            PackageProcedure.Sit, PackageProcedure.Wander, PackageProcedure.Patrol, PackageProcedure.UseIdleMarker,
            PackageProcedure.Follow, PackageProcedure.FollowTo, PackageProcedure.Escort, PackageProcedure.Activate,
            PackageProcedure.UseWeapon, PackageProcedure.Hover, PackageProcedure.Orbit, PackageProcedure.Flee,
            PackageProcedure.ForceGreet, PackageProcedure.Guard, PackageProcedure.GuardArea, PackageProcedure.UseItemAt,
            PackageProcedure.Find, PackageProcedure.Acquire, PackageProcedure.KeepAnEyeOn, PackageProcedure.Dialogue,
            PackageProcedure.Say, PackageProcedure.Range, PackageProcedure.LockDoors, PackageProcedure.UnlockDoors,
            PackageProcedure.UseMagic, PackageProcedure.Wait, PackageProcedure.HoldPosition, PackageProcedure.Headtrack,
        };

    public static bool IsSupported(PackageProcedure? procedure) =>
        procedure is { } value && Supported.Contains(value);

    public static bool MissingConditionalTravelDestination(PackageProcedureNode? leaf, bool destinationResolved) =>
        leaf is { Conditions.Count: > 0 } && IsProcedure(leaf, PackageProcedure.Travel) && !destinationResolved;

    public static PackageProcedureNode? EligibleSingleLeaf(PackageProcedureTree? tree, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        if (tree is not { Decoded: true, Nodes.Count: 1 } ||
            (tree.TemplatePackage != null && !tree.ResolvedFromTemplate)) return null;
        var node = tree.Nodes[0];
        if (!node.IsLeaf || node.ConditionCount != node.Conditions.Count) return null;
        return node.Conditions.Count == 0 || evaluate(node.Conditions) == RuleVerdict.True ? node : null;
    }
}

public sealed record PackageSandboxData(float HeightDifferenceMeters, bool AllowSleeping = true,
    bool AllowIdleMarkers = true, bool AllowSitting = true, bool AllowWandering = true,
    bool OwnedRefsOnly = false, bool AllowEating = true, float? Energy = null, bool AllowConversation = true);

public sealed record PackagePatrolData(float PointRadiusMeters, bool Repeatable, bool StartAtNearest);

public sealed record PackageFollowData(float MinRadiusMeters, float MaxRadiusMeters = 0f);

public sealed record PackageSitData(float ActualSeconds, bool StopMovement, bool HasEat = false);

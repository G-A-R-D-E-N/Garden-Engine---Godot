namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Ui.Records;

public enum PowerNodeKind
{
    None,
    Generator,
    Consumer,
    Pylon,
    Switch,
    LogicAnd,
    LogicOr,
    LogicNot,
    LogicCounter,
}

public sealed record PowerNodeFacts(
    PowerNodeKind Kind,
    int Supply = 0,
    int Demand = 0,
    bool Connectable = false,
    double RadiationRadius = 0,
    int CounterTarget = 0,
    bool HasConnector = false);

public sealed record ScriptObjectHit(string Record, string Value, int RecordPluginOrder, int ValuePluginOrder);

public interface IScriptObjectSource
{
    IReadOnlyList<ScriptObjectHit> ScriptObjects(string signature, string property);
}

public static class PowerRecordPaths
{
    public const string PropertyActorValue = "PropertyActorValue";
    public const string PropertyValue = "PropertyValue";
    public const string KeywordsLink = "KWDA";
}

public static class PowerNodeClassifier
{
    public const string KeywordsLink = "KWDA";

    public const string SwitchKeyword = "WorkshopSwitchActivatorKeyword";
    public const string ConnectionKeyword = "WorkshopPowerConnection";
    public const string CanBePoweredKeyword = "WorkshopCanBePowered";
    public const string LogicAndKeyword = "WorkshopLogicGateAND";
    public const string LogicOrKeyword = "WorkshopLogicGateOR";
    public const string LogicNotKeyword = "WorkshopLogicGateNOT";
    public const string LogicCounterKeyword = "WorkshopPowerCounter";
    public const string PowerGeneratedProperty = "PowerGenerated";
    public const string PowerRequiredProperty = "PowerRequired";
    public const string PowerRadiationProperty = "PowerRadiation";
    public const string CounterTargetProperty = "CounterTarget";

    public const uint EngineFormLimit = 0x800;

    public static PowerNodeFacts Facts(IRecordReader reader, string baseKey)
    {
        var generated = PropertyAmount(reader, baseKey, PowerGeneratedValue(reader));
        var required = PropertyAmount(reader, baseKey, ActorValue(reader, PowerRequiredProperty));
        var keywords = KeywordSet(reader, baseKey);
        var editorId = reader.EditorId(baseKey);
        var kind = KindOf(keywords, generated, required, editorId);
        var radiation = PropertyAmount(reader, baseKey, reader.FindEditorId(PowerRadiationProperty, "AVIF") ?? ActorValue(reader, PowerRadiationProperty));
        var counterTarget = kind == PowerNodeKind.LogicCounter
            ? PropertyAmount(reader, baseKey, reader.FindEditorId(CounterTargetProperty, "AVIF") ?? ActorValue(reader, CounterTargetProperty))
            : 0;
        return new PowerNodeFacts(kind, generated, kind == PowerNodeKind.Consumer ? required : 0, kind != PowerNodeKind.None,
            radiation / WorldScale.UnitsPerMeter, CounterTarget: counterTarget, HasConnector: keywords.Contains(ConnectionKeyword));
    }

    public static IScriptObjectSource? GameScripts { get; set; }

    public static string? PowerGeneratedValue(IRecordReader reader) => ActorValue(reader, PowerGeneratedProperty);

    private static string? ActorValue(IRecordReader reader, string property) =>
        (reader as IScriptObjectSource ?? GameScripts)?.ScriptObjects("QUST", property)
            .Where(hit => IsEngineActorValue(reader, hit))
            .OrderBy(hit => hit.RecordPluginOrder)
            .Select(hit => hit.Value)
            .FirstOrDefault();

    public static bool IsEngineActorValue(IRecordReader reader, ScriptObjectHit hit) =>
        hit.ValuePluginOrder == 0 && reader.Signature(hit.Value) is null && hit.Value.IndexOf(':') is > 0 and var colon
        && uint.TryParse(hit.Value.AsSpan(0, colon), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id < EngineFormLimit;

    private static int PropertyAmount(IRecordReader reader, string baseKey, string? actorValue)
    {
        if (actorValue is null || reader.Signature(baseKey) is not { } signature) return 0;
        var rows = reader.List(baseKey, signature + "\\" + PowerRecordPaths.PropertyActorValue);
        var values = reader.List(baseKey, signature + "\\" + PowerRecordPaths.PropertyValue);
        if (rows is null || values is null) return 0;
        for (var i = 0; i < rows.Count && i < values.Count; i++)
            if (string.Equals(rows[i], actorValue, StringComparison.OrdinalIgnoreCase)) return Amount(values[i]);
        return 0;
    }

    private static HashSet<string> KeywordSet(IRecordReader reader, string baseKey)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in reader.FormLinks(baseKey, PowerRecordPaths.KeywordsLink))
            if (reader.EditorId(link) is { } editorId) keywords.Add(editorId);
        return keywords;
    }

    public static PowerNodeKind KindOf(HashSet<string> keywords, int generated, int required, string? editorId = null)
    {
        if (generated > 0) return PowerNodeKind.Generator;
        var gate = LogicGateKindOf(keywords, editorId);
        if (gate != PowerNodeKind.None) return gate;
        // The switch keyword is also on TVs and sirens; only a wired object that uses no power gates the grid.
        if (required == 0 && keywords.Contains(SwitchKeyword) && keywords.Contains(ConnectionKeyword)) return PowerNodeKind.Switch;
        if (WorkshopTrapClassifier.Classify(keywords, editorId) is var trap && trap != WorkshopTrapKind.None && WorkshopTrapClassifier.RequiresPower(trap))
            return PowerNodeKind.Consumer;
        return keywords.Contains(CanBePoweredKeyword) ? PowerNodeKind.Consumer
            : keywords.Contains(ConnectionKeyword) ? PowerNodeKind.Pylon
            : PowerNodeKind.None;
    }

    public static PowerNodeKind LogicGateKindOf(IEnumerable<string>? keywords, string? editorId = null)
    {
        if (keywords is not null)
        {
            foreach (var keyword in keywords)
            {
                var found = MatchLogicGate(keyword);
                if (found != PowerNodeKind.None) return found;
            }
        }
        return MatchLogicGate(editorId);
    }

    private static PowerNodeKind MatchLogicGate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return PowerNodeKind.None;
        if (string.Equals(text, LogicCounterKeyword, StringComparison.OrdinalIgnoreCase))
            return PowerNodeKind.LogicCounter;
        if (string.Equals(text, LogicAndKeyword, StringComparison.OrdinalIgnoreCase))
            return PowerNodeKind.LogicAnd;
        if (string.Equals(text, LogicNotKeyword, StringComparison.OrdinalIgnoreCase))
            return PowerNodeKind.LogicNot;
        if (string.Equals(text, LogicOrKeyword, StringComparison.OrdinalIgnoreCase))
            return PowerNodeKind.LogicOr;
        return PowerNodeKind.None;
    }

    private static int Amount(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? (int)Math.Clamp(Math.Round(value), 0, int.MaxValue)
            : 0;
}

public sealed record PowerNodeState(
    string Token,
    PowerNodeKind Kind,
    int Supply,
    int Demand,
    double X,
    double Y,
    double Z,
    bool SwitchOn = true,
    int CounterTarget = 0,
    bool CounterLatch = false,
    bool Powered = false,
    bool Connectable = false,
    double RadiationRadius = 0,
    bool HasConnector = false);

public sealed record PowerSubnet(
    IReadOnlyList<string> NodeTokens,
    int Supply,
    int Demand,
    bool Overloaded,
    bool Live);

public sealed record PowerSnapshot(
    IReadOnlyList<PowerSubnet> Subnets,
    IReadOnlyDictionary<string, bool> Powered)
{
    public bool IsPowered(string token) => Powered.GetValueOrDefault(token);
}

public sealed record WireResult(bool Connected, PlacementStatus Status);

public static class WorkshopPowerSolver
{
    public static IReadOnlySet<string> GatherPowered(
        IReadOnlyList<PowerNodeState> nodes,
        IReadOnlyList<(string A, string B)> wires,
        string? overrideToken = null,
        bool overrideState = true,
        bool overloadChecks = false)
    {
        var effective = overrideToken is null ? nodes : ApplyOverride(nodes, overrideToken, overrideState);
        var snapshot = Solve(effective, wires, overloadChecks);
        return snapshot.Powered.Where(pair => pair.Value).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
    }

    public static bool ShareGrid(
        IReadOnlyList<PowerNodeState> nodes,
        IReadOnlyList<(string A, string B)> wires,
        string firstToken,
        string secondToken)
    {
        if (string.IsNullOrEmpty(firstToken) || string.IsNullOrEmpty(secondToken)) return false;
        var byToken = new Dictionary<string, PowerNodeState>(StringComparer.Ordinal);
        foreach (var node in nodes) byToken[node.Token] = node;
        if (!byToken.ContainsKey(firstToken) || !byToken.ContainsKey(secondToken)) return false;
        if (string.Equals(firstToken, secondToken, StringComparison.Ordinal)) return true;
        var links = BuildLinks(wires, byToken);
        var seen = new HashSet<string>(StringComparer.Ordinal) { firstToken };
        var stack = new Stack<string>();
        stack.Push(firstToken);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!links.TryGetValue(current, out var next)) continue;
            foreach (var neighbor in next)
            {
                if (string.Equals(neighbor, secondToken, StringComparison.Ordinal)) return true;
                if (seen.Add(neighbor)) stack.Push(neighbor);
            }
        }
        return false;
    }

    private static PowerNodeState[] ApplyOverride(IReadOnlyList<PowerNodeState> nodes, string token, bool state)
    {
        var updated = new PowerNodeState[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            if (!string.Equals(node.Token, token, StringComparison.Ordinal))
            {
                updated[i] = node;
                continue;
            }
            updated[i] = node.Kind == PowerNodeKind.Switch ? node with { SwitchOn = state }
                : node.Kind == PowerNodeKind.Generator && !state ? node with { Supply = 0 }
                : node;
        }
        return updated;
    }

    public static PowerSnapshot Solve(
        IReadOnlyList<PowerNodeState> nodes,
        IReadOnlyList<(string A, string B)> wires,
        bool overloadChecks = false)
    {
        var byToken = new Dictionary<string, PowerNodeState>(StringComparer.Ordinal);
        foreach (var node in nodes) byToken[node.Token] = node;
        var links = BuildLinks(wires, byToken);
        var powered = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var node in nodes) powered[node.Token] = false;
        var components = SplitComponents(nodes, links, byToken);
        SolvePower(nodes, links, byToken, LiveByToken(components), powered);
        if (overloadChecks) ShedLoad(nodes, components, powered);
        FeedWireless(nodes, links, powered);
        var subnets = components.Select(members => SubnetOf(members, overloadChecks)).ToArray();
        return new PowerSnapshot(subnets, powered);
    }

    private static Dictionary<string, List<string>> BuildLinks(
        IReadOnlyList<(string A, string B)> wires,
        Dictionary<string, PowerNodeState> byToken)
    {
        var links = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Link(string a, string b)
        {
            if (!byToken.ContainsKey(a) || !byToken.ContainsKey(b)) return;
            if (!links.TryGetValue(a, out var fromA)) links[a] = fromA = [];
            if (!links.TryGetValue(b, out var fromB)) links[b] = fromB = [];
            if (!fromA.Contains(b)) fromA.Add(b);
            if (!fromB.Contains(a)) fromB.Add(a);
        }
        foreach (var (a, b) in wires) Link(a, b);
        return links;
    }

    // An unwired receiver takes no grid capacity and never carries power onward.
    private static void FeedWireless(IReadOnlyList<PowerNodeState> nodes, Dictionary<string, List<string>> links, Dictionary<string, bool> powered)
    {
        var radiators = nodes.Where(node => node.RadiationRadius > 0 && powered[node.Token]).ToArray();
        foreach (var target in nodes)
        {
            if (target.Kind != PowerNodeKind.Consumer || target.HasConnector || target.RadiationRadius > 0 || links.ContainsKey(target.Token)) continue;
            powered[target.Token] = radiators.Any(source => InRange(source, target));
        }
    }

    private static bool InRange(PowerNodeState source, PowerNodeState target)
    {
        var dx = target.X - source.X; var dy = target.Y - source.Y; var dz = target.Z - source.Z;
        return dx * dx + dy * dy + dz * dz <= source.RadiationRadius * source.RadiationRadius;
    }

    // The nodes are in placement order, which decides which receivers stay on.
    private static void ShedLoad(IReadOnlyList<PowerNodeState> nodes, List<List<PowerNodeState>> components, Dictionary<string, bool> powered)
    {
        var componentOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < components.Count; i++)
            foreach (var member in components[i]) componentOf[member.Token] = i;
        var supply = components.Select(SupplyOf).ToArray();
        var load = new long[components.Count];
        foreach (var node in nodes)
        {
            if (node.Kind != PowerNodeKind.Consumer || !powered[node.Token]) continue;
            var component = componentOf[node.Token];
            load[component] += node.Demand;
            if (supply[component] > 0 && load[component] > supply[component]) powered[node.Token] = false;
        }
    }

    private static bool Passable(PowerNodeState from, PowerNodeState to) =>
        !IsOffSwitch(from) && !IsOffSwitch(to);

    private static bool IsOffSwitch(PowerNodeState node) =>
        node.Kind == PowerNodeKind.Switch && !node.SwitchOn;

    private static List<PowerNodeState> CollectComponent(
        PowerNodeState seed,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        HashSet<string> seen)
    {
        var members = new List<PowerNodeState>();
        var stack = new Stack<string>();
        stack.Push(seed.Token);
        while (stack.Count > 0)
        {
            var current = byToken[stack.Pop()];
            members.Add(current);
            if (!links.TryGetValue(current.Token, out var next)) continue;
            foreach (var neighbor in next)
                if (Passable(current, byToken[neighbor]) && seen.Add(neighbor)) stack.Push(neighbor);
        }
        return members;
    }

    private static List<List<PowerNodeState>> SplitComponents(
        IReadOnlyList<PowerNodeState> nodes,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        var components = new List<List<PowerNodeState>>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (!seen.Add(node.Token)) continue;
            components.Add(CollectComponent(node, links, byToken, seen));
        }
        return components;
    }

    private static Dictionary<string, bool> LiveByToken(List<List<PowerNodeState>> components)
    {
        var live = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var members in components)
        {
            var supplied = SupplyOf(members) > 0;
            foreach (var member in members)
                live[member.Token] = supplied;
        }
        return live;
    }

    private static long SupplyOf(List<PowerNodeState> members) =>
        members.Where(m => m.Kind == PowerNodeKind.Generator).Sum(m => (long)m.Supply);

    private static PowerSubnet SubnetOf(List<PowerNodeState> members, bool overloadChecks)
    {
        var supply = SupplyOf(members);
        var demand = members.Where(m => m.Kind == PowerNodeKind.Consumer).Sum(m => (long)m.Demand);
        var overloaded = overloadChecks && supply > 0 && demand > supply;
        return new PowerSubnet(members.Select(m => m.Token).ToArray(), Clamped(supply), Clamped(demand), overloaded, supply > 0);
    }

    private static int Clamped(long amount) => (int)Math.Clamp(amount, int.MinValue, int.MaxValue);

    private readonly record struct PowerSolveState(
        IReadOnlyList<PowerNodeState> Nodes, Dictionary<string, List<string>> Links, Dictionary<string, PowerNodeState> ByToken,
        Dictionary<string, bool> LiveByToken, HashSet<string> MemberSet, Dictionary<string, bool> Powered);

    private static void SolvePower(
        IReadOnlyList<PowerNodeState> nodes, Dictionary<string, List<string>> links, Dictionary<string, PowerNodeState> byToken,
        Dictionary<string, bool> liveByToken, Dictionary<string, bool> powered)
    {
        var memberSet = new HashSet<string>(nodes.Select(m => m.Token), StringComparer.Ordinal);
        var state = new PowerSolveState(nodes, links, byToken, liveByToken, memberSet, powered);
        var canSupply = nodes.Where(m => liveByToken.GetValueOrDefault(m.Token) && m.Kind == PowerNodeKind.Generator).ToArray();
        var reached = Wavefront(canSupply, links, byToken, memberSet);
        foreach (var m in nodes) powered[m.Token] = m.Kind == PowerNodeKind.Generator && m.Supply > 0;
        var baseReached = Wavefront(canSupply, links, byToken, memberSet, powered);
        foreach (var m in nodes)
            if (m.Kind != PowerNodeKind.Generator) powered[m.Token] = BasePowered(m, baseReached) && liveByToken.GetValueOrDefault(m.Token);
        PropagateGates(state, reached);
        var gateSeeds = nodes.Where(m => powered[m.Token]).ToArray();
        var gateReached = Wavefront(gateSeeds, links, byToken, memberSet, powered);
        foreach (var m in nodes) ApplyGateWave(m, powered, gateReached);
    }

    private static void PropagateGates(PowerSolveState s, HashSet<string> reached)
    {
        var gates = s.Nodes.Where(m => IsGate(m.Kind) && (m.Kind == PowerNodeKind.LogicNot
            ? ContraFeeds(m, s.Links, s.ByToken, reached)
            : s.LiveByToken.GetValueOrDefault(m.Token))).ToArray();
        for (var pass = 0; pass < gates.Length; pass++)
        {
            var changed = false;
            foreach (var gate in gates)
            {
                var next = gate.Kind == PowerNodeKind.LogicNot
                    ? NotPowers(gate, s.Links, s.ByToken, s.Powered, reached)
                    : GateOutputValue(gate, s.Links, s.ByToken, s.Powered);
                if (s.Powered[gate.Token] != next) { s.Powered[gate.Token] = next; changed = true; }
            }
            if (!changed) break;
            var seeds = s.Nodes.Where(m => (m.Kind == PowerNodeKind.Generator && s.LiveByToken.GetValueOrDefault(m.Token))
                || (IsGate(m.Kind) && s.Powered[m.Token])).ToArray();
            var step = Wavefront(seeds, s.Links, s.ByToken, s.MemberSet, s.Powered);
            foreach (var m in s.Nodes)
                if (m.Kind is PowerNodeKind.Pylon or PowerNodeKind.Switch)
                    s.Powered[m.Token] = BasePowered(m, step);
        }
    }

    private static HashSet<string> Wavefront(PowerNodeState[] seeds, Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken, HashSet<string> memberSet,
        Dictionary<string, bool>? powered = null)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var flow = new Stack<PowerNodeState>();
        foreach (var seed in seeds)
            if (reached.Add(seed.Token)) flow.Push(seed);
        while (flow.Count > 0)
        {
            var current = flow.Pop();
            if (powered is not null && BlockedInWave(current, powered)) continue;
            if (!links.TryGetValue(current.Token, out var next)) continue;
            foreach (var neighbor in next)
            {
                if (!memberSet.Contains(neighbor)) continue;
                if (powered is not null && IsGate(current.Kind) && IsUpstreamInput(byToken[neighbor], current.Token, links, byToken)) continue;
                if (reached.Add(neighbor)) flow.Push(byToken[neighbor]);
            }
        }
        return reached;
    }

    private static bool BlockedInWave(PowerNodeState node, Dictionary<string, bool> powered) =>
        IsOffSwitch(node) || (IsGate(node.Kind) && !powered.GetValueOrDefault(node.Token));

    private static bool BasePowered(PowerNodeState member, HashSet<string> reached) =>
        member.Kind == PowerNodeKind.Generator
        || (member.Kind == PowerNodeKind.Pylon && reached.Contains(member.Token))
        || (member.Kind == PowerNodeKind.Switch && member.SwitchOn && reached.Contains(member.Token));

    private static void ApplyGateWave(PowerNodeState member, Dictionary<string, bool> powered, HashSet<string> gateReached)
    {
        if (member.Kind == PowerNodeKind.Generator || member.Kind == PowerNodeKind.Switch) return;
        if (IsGate(member.Kind))
        {
            if (member.Kind != PowerNodeKind.LogicNot)
                powered[member.Token] = powered[member.Token] && gateReached.Contains(member.Token);
            return;
        }
        powered[member.Token] = gateReached.Contains(member.Token);
    }

    private static bool IsGate(PowerNodeKind kind) =>
        kind is PowerNodeKind.LogicAnd or PowerNodeKind.LogicOr or PowerNodeKind.LogicNot or PowerNodeKind.LogicCounter;

    private static bool IsInputKind(PowerNodeState node) =>
        node.Kind is PowerNodeKind.Generator or PowerNodeKind.Switch or PowerNodeKind.Pylon
            or PowerNodeKind.LogicAnd or PowerNodeKind.LogicOr or PowerNodeKind.LogicNot or PowerNodeKind.LogicCounter;

    private static bool GateOutputValue(PowerNodeState gate, Dictionary<string, List<string>> links, Dictionary<string, PowerNodeState> byToken, Dictionary<string, bool> powered)
    {
        var inputs = GateInputs(gate, links, byToken).Select(m => powered.GetValueOrDefault(m.Token)).ToArray();
        return inputs.Length > 0 && CombineInputs(gate, inputs);
    }

    private static bool NotPowers(PowerNodeState gate, Dictionary<string, List<string>> links, Dictionary<string, PowerNodeState> byToken, Dictionary<string, bool> powered, HashSet<string> reached)
    {
        if (!ContraFeeds(gate, links, byToken, reached)) return false;
        var inputs = GateInputs(gate, links, byToken);
        return inputs.Length > 0 && !inputs.Any(m => powered.GetValueOrDefault(m.Token));
    }

    private static bool CombineInputs(PowerNodeState gate, bool[] inputs) =>
        gate.Kind == PowerNodeKind.LogicAnd ? inputs.All(v => v)
        : gate.Kind == PowerNodeKind.LogicOr ? inputs.Any(v => v)
        : gate.Kind == PowerNodeKind.LogicNot ? !inputs.Any(v => v)
        : gate.Kind == PowerNodeKind.LogicCounter && gate.CounterLatch && inputs.Any(v => v);

    private static PowerNodeState[] GateInputs(PowerNodeState gate, Dictionary<string, List<string>> links, Dictionary<string, PowerNodeState> byToken)
    {
        if (!links.TryGetValue(gate.Token, out var neighbors)) return [];
        var inputs = new List<PowerNodeState>();
        foreach (var token in neighbors)
            if (IsUpstreamInput(byToken[token], gate.Token, links, byToken)) inputs.Add(byToken[token]);
        return inputs.ToArray();
    }

    private static bool IsUpstreamInput(PowerNodeState candidate, string gateToken, Dictionary<string, List<string>> links, Dictionary<string, PowerNodeState> byToken) =>
        IsInputKind(candidate)
        && (candidate.Kind == PowerNodeKind.Generator || ReachesGeneratorAvoiding(candidate, gateToken, links, byToken));

    private static bool ContraFeeds(
        PowerNodeState gate,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        HashSet<string> reached)
    {
        foreach (var seed in ContraSeeds(gate, links, byToken, reached))
            if (ReachesGeneratorAvoiding(seed, gate.Token, links, byToken)) return true;
        return false;
    }

    private static PowerNodeState[] ContraSeeds(
        PowerNodeState gate,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        HashSet<string> reached)
    {
        if (!links.TryGetValue(gate.Token, out var neighbors)) return [];
        var seeds = new List<PowerNodeState>();
        foreach (var token in neighbors)
        {
            var node = byToken[token];
            if (node.Kind == PowerNodeKind.Switch && !node.SwitchOn) seeds.Add(node);
            else if (reached.Contains(token)) seeds.Add(node);
        }
        return seeds.ToArray();
    }

    private static bool ReachesGeneratorAvoiding(
        PowerNodeState from,
        string avoidToken,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<PowerNodeState>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current.Token)) continue;
            if (current.Kind == PowerNodeKind.Generator) return true;
            if (!links.TryGetValue(current.Token, out var next)) continue;
            foreach (var neighborToken in next)
            {
                if (neighborToken == avoidToken) continue;
                var neighbor = byToken[neighborToken];
                if (neighbor.Kind is PowerNodeKind.Consumer or PowerNodeKind.None) continue;
                stack.Push(neighbor);
            }
        }
        return false;
    }
}

public sealed class WorkshopPowerGrid
{
    public const string SectionName = "workshop.power.json";

    private readonly List<PowerNodeState> _nodes = [];
    private readonly List<(string A, string B)> _wires = [];
    private readonly Dictionary<string, int> _counterInputs = new(StringComparer.Ordinal);
    private PowerSnapshot _snapshot = new([], new Dictionary<string, bool>());
    private bool _overloadChecks = true;

    public static WorkshopPowerGrid Current { get; } = new();

    public const string WireMaxLengthSetting = "fWorkshopWireMaxLength";

    public Func<double?>? WireMaxLength { get; set; }

    public bool OverloadChecks
    {
        get => _overloadChecks;
        set
        {
            if (_overloadChecks == value) return;
            _overloadChecks = value;
            Revision++;
            Resolve();
            Changed?.Invoke();
        }
    }

    public long Revision { get; private set; }

    public bool IsEmpty => _nodes.Count == 0 && _wires.Count == 0 && _counterInputs.Count == 0;

    public IReadOnlyList<PowerNodeState> Nodes => _nodes;

    public IReadOnlyList<(string A, string B)> Wires => _wires;

    public PowerSnapshot Snapshot => _snapshot;

    public event Action? Changed;

    public bool IsPowered(string token) => _snapshot.IsPowered(token);

    public IReadOnlySet<string> GatherPowered(string? overrideToken = null, bool overrideState = true) =>
        overrideToken is null
            ? _snapshot.Powered.Where(pair => pair.Value).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal)
            : WorkshopPowerSolver.GatherPowered(_nodes, _wires, overrideToken, overrideState, _overloadChecks);

    public bool HasSharedPowerGrid(string firstToken, string secondToken) =>
        WorkshopPowerSolver.ShareGrid(_nodes, _wires, firstToken, secondToken);

    public IReadOnlySet<string> WirelessFed()
    {
        var wired = _wires.SelectMany(wire => new[] { wire.A, wire.B }).ToHashSet(StringComparer.Ordinal);
        return _nodes
            .Where(node => node.Kind == PowerNodeKind.Consumer && !node.HasConnector && node.RadiationRadius <= 0 && IsPowered(node.Token)
                && !wired.Contains(node.Token))
            .Select(node => node.Token).ToHashSet(StringComparer.Ordinal);
    }

    public static int Total(IEnumerable<int> amounts) => (int)Math.Clamp(amounts.Sum(amount => (long)amount), int.MinValue, int.MaxValue);

    public int? LiveSupply(IReadOnlySet<string> tokens) => !_nodes.Any(node => tokens.Contains(node.Token)) ? null
        : Total(_nodes.Where(node => node.Kind == PowerNodeKind.Generator && tokens.Contains(node.Token) && _snapshot.Subnets.Any(subnet => subnet.Live && subnet.NodeTokens.Contains(node.Token))).Select(node => node.Supply));

    public PowerNodeState? NodeOf(string token) => _nodes.FirstOrDefault(n => n.Token == token);

    public bool HasNode(string token) => NodeOf(token) is not null;

    public void Register(PowerNodeState node)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentException.ThrowIfNullOrEmpty(node.Token);
        var index = _nodes.FindIndex(n => n.Token == node.Token);
        if (index >= 0)
        {
            var existing = _nodes[index];
            var preserveSwitch = node.Kind == PowerNodeKind.Switch ? existing.SwitchOn : node.SwitchOn;
            var preserveLatch = node.Kind == PowerNodeKind.LogicCounter ? existing.CounterLatch : node.CounterLatch;
            var preserveTarget = node.Kind == PowerNodeKind.LogicCounter && node.CounterTarget == 0 ? existing.CounterTarget : node.CounterTarget;
            _nodes[index] = node with { SwitchOn = preserveSwitch, CounterLatch = preserveLatch, CounterTarget = preserveTarget };
        }
        else _nodes.Add(node);
        Resolve();
        Changed?.Invoke();
    }

    public bool Remove(string token)
    {
        var removed = _nodes.RemoveAll(n => n.Token == token) > 0;
        removed |= _wires.RemoveAll(w => w.A == token || w.B == token) > 0;
        removed |= _counterInputs.Remove(token);
        if (removed)
        {
            Resolve();
            Changed?.Invoke();
        }
        return removed;
    }

    public bool ObjectGone(string token) => Remove(token);

    public void Clear()
    {
        if (IsEmpty) return;
        _nodes.Clear();
        _wires.Clear();
        _counterInputs.Clear();
        Resolve();
        Changed?.Invoke();
    }

    public void SetSwitch(string token, bool on)
    {
        var index = _nodes.FindIndex(n => n.Token == token && n.Kind == PowerNodeKind.Switch);
        if (index < 0 || _nodes[index].SwitchOn == on) return;
        _nodes[index] = _nodes[index] with { SwitchOn = on };
        Revision++;
        Resolve();
        Changed?.Invoke();
    }

    public bool ToggleSwitch(string token)
    {
        var node = NodeOf(token);
        if (node is null || node.Kind != PowerNodeKind.Switch) return false;
        SetSwitch(token, !node.SwitchOn);
        return true;
    }

    public OpenCommonwealth.Services.Interaction.ActivatorOpener SwitchOpener() =>
        new("power switch", target => ToggleSwitch(target.RefKey));

    public WireResult Connect(string a, string b)
    {
        var first = NodeOf(a);
        var second = NodeOf(b);
        if (first is null || second is null || !first.Connectable || !second.Connectable)
            return new WireResult(false, PlacementStatus.Blocked);
        if (a == b) return new WireResult(false, PlacementStatus.WireDuplicate);
        if (_wires.Any(w => (w.A == a && w.B == b) || (w.A == b && w.B == a)))
            return new WireResult(false, PlacementStatus.WireDuplicate);
        var dx = first.X - second.X; var dy = first.Y - second.Y; var dz = first.Z - second.Z;
        if (WireMaxLength is { } limit)
        {
            if (limit() is not { } units) return new WireResult(false, PlacementStatus.Blocked);
            if (Math.Sqrt(dx * dx + dy * dy + dz * dz) > units / WorldScale.UnitsPerMeter)
                return new WireResult(false, PlacementStatus.WireTooLong);
        }
        _wires.Add(Normalize(a, b));
        Revision++;
        Resolve();
        Changed?.Invoke();
        return new WireResult(true, PlacementStatus.Valid);
    }

    public bool Disconnect(string a, string b)
    {
        if (!_wires.Remove(Normalize(a, b))) return false;
        Resolve();
        Changed?.Invoke();
        return true;
    }

    public bool PulseInput(string token)
    {
        var node = NodeOf(token);
        if (node is null || node.Kind != PowerNodeKind.LogicCounter) return false;
        _counterInputs[token] = _counterInputs.GetValueOrDefault(token) + 1;
        Revision++;
        if (node.CounterLatch) return false;
        Revision++;
        Resolve();
        Changed?.Invoke();
        return NodeOf(token)?.CounterLatch == true;
    }

    public void Resolve()
    {
        Revision++;
        for (var i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if (node.Kind == PowerNodeKind.LogicCounter && !node.CounterLatch
                && node.CounterTarget > 0 && _counterInputs.GetValueOrDefault(node.Token) >= node.CounterTarget)
                _nodes[i] = node with { CounterLatch = true };
        }
        _snapshot = WorkshopPowerSolver.Solve(_nodes, _wires, _overloadChecks);
        for (var i = 0; i < _nodes.Count; i++)
            _nodes[i] = _nodes[i] with { Powered = _snapshot.IsPowered(_nodes[i].Token) };
    }

    public PowerGridRepairReport Repair()
    {
        var validTokens = new HashSet<string>(_nodes.Select(n => n.Token), StringComparer.Ordinal);
        var seen = new HashSet<(string A, string B)>();
        var kept = new List<(string A, string B)>(_wires.Count);
        var removedDangling = 0;
        var removedDuplicate = 0;

        foreach (var wire in _wires)
        {
            if (wire.A == wire.B || !validTokens.Contains(wire.A) || !validTokens.Contains(wire.B))
            {
                removedDangling++;
                continue;
            }
            var normalized = Normalize(wire.A, wire.B);
            if (!seen.Add(normalized))
            {
                removedDuplicate++;
                continue;
            }
            kept.Add(normalized);
        }

        var changed = removedDangling > 0 || removedDuplicate > 0;
        if (changed)
        {
            _wires.Clear();
            _wires.AddRange(kept);
        }

        Resolve();
        if (changed)
            Changed?.Invoke();

        var powered = GatherPowered().Count;
        return new PowerGridRepairReport(removedDangling, removedDuplicate, _nodes.Count, _wires.Count, powered);
    }

    public PowerGridScanReport Scan()
    {
        var validTokens = new HashSet<string>(_nodes.Select(n => n.Token), StringComparer.Ordinal);
        var dangling = _wires.Count(w => w.A == w.B || !validTokens.Contains(w.A) || !validTokens.Contains(w.B));
        var powered = GatherPowered().Count;
        var generators = _nodes.Count(n => n.Kind == PowerNodeKind.Generator);
        var consumers = _nodes.Count(n => n.Kind == PowerNodeKind.Consumer);
        return new PowerGridScanReport(_nodes.Count, _wires.Count, generators, consumers, powered, dangling);
    }

    public int ResetWires()
    {
        var count = _wires.Count;
        if (count == 0)
            return 0;
        _wires.Clear();
        Resolve();
        Changed?.Invoke();
        return count;
    }

    private static (string A, string B) Normalize(string a, string b) =>
        string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        var root = new JsonObject
        {
            ["nodes"] = new JsonArray(_nodes.Select(n => (JsonNode)new JsonObject
            {
                ["token"] = n.Token, ["kind"] = n.Kind.ToString(), ["supply"] = n.Supply, ["demand"] = n.Demand,
                ["x"] = n.X, ["y"] = n.Y, ["z"] = n.Z, ["switchOn"] = n.SwitchOn,
                ["counterTarget"] = n.CounterTarget, ["counterLatch"] = n.CounterLatch,
                ["connectable"] = n.Connectable, ["radius"] = n.RadiationRadius, ["connector"] = n.HasConnector,
            }).ToArray()),
            ["wires"] = new JsonArray(_wires.Select(w => (JsonNode)new JsonObject { ["a"] = w.A, ["b"] = w.B }).ToArray()),
            ["counterInputs"] = new JsonObject(_counterInputs.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, JsonValue.Create(p.Value)))),
        };
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString()) };
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections) => ReplaceSections(sections);

    private void ReplaceSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        var loaded = LoadSections(sections);
        SwapLoaded(loaded);
        Resolve();
        Changed?.Invoke();
    }

    private static LoadedSection LoadSections(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.TryGetValue(SectionName, out var payload) ? ParseSection(payload) : EmptySection();

    private void SwapLoaded(LoadedSection loaded)
    {
        _nodes.Clear(); _nodes.AddRange(loaded.Nodes);
        _wires.Clear(); _wires.AddRange(loaded.Wires);
        _counterInputs.Clear();
        foreach (var pair in loaded.Inputs) _counterInputs[pair.Key] = pair.Value;
    }

    private sealed record LoadedSection(
        List<PowerNodeState> Nodes,
        List<(string, string)> Wires,
        Dictionary<string, int> Inputs);

    private static LoadedSection EmptySection() =>
        new([], [], new Dictionary<string, int>(StringComparer.Ordinal));

    private static LoadedSection ParseSection(byte[] payload)
    {
        try
        {
            var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject
                ?? throw new FormatException("power grid is not an object");
            var nodes = ParseNodes(root);
            var wires = ParseWires(root, nodes);
            return new LoadedSection(nodes, wires, ParseInputs(root, nodes));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw new FormatException("power grid is malformed", ex); }
    }

    private static List<PowerNodeState> ParseNodes(JsonObject root)
    {
        var nodes = new List<PowerNodeState>();
        foreach (var node in root["nodes"] as JsonArray ?? throw new FormatException("power nodes are not a list"))
            nodes.Add(ParseNode(node, nodes));
        return nodes;
    }

    private static PowerNodeState ParseNode(JsonNode? node, List<PowerNodeState> existing)
    {
        var token = Text(node, "token");
        if (existing.Any(n => n.Token == token)) throw new FormatException("power node is duplicated");
        if (!Enum.TryParse<PowerNodeKind>(Text(node, "kind"), ignoreCase: false, out var kind)) throw new FormatException("power node kind is unknown");
        return new PowerNodeState(token, kind,
            Number(node, "supply"), Number(node, "demand"),
            Real(node, "x"), Real(node, "y"), Real(node, "z"),
            Flag(node, "switchOn"), Number(node, "counterTarget"), Flag(node, "counterLatch"),
            Connectable: Flag(node, "connectable"), RadiationRadius: Real(node, "radius"),
            HasConnector: node?["connector"]?.GetValue<bool>() == true);
    }

    private static List<(string, string)> ParseWires(JsonObject root, List<PowerNodeState> nodes)
    {
        var wires = new List<(string, string)>();
        foreach (var wire in root["wires"] as JsonArray ?? throw new FormatException("power wires are not a list"))
            wires.Add(ParseWire(wire, nodes, wires));
        return wires;
    }

    private static (string, string) ParseWire(JsonNode? wire, List<PowerNodeState> nodes, List<(string, string)> existing)
    {
        var a = Text(wire, "a"); var b = Text(wire, "b");
        if (a == b || nodes.All(n => n.Token != a) || nodes.All(n => n.Token != b)) throw new FormatException("power wire endpoint is unknown");
        var pair = Normalize(a, b);
        if (existing.Contains(pair)) throw new FormatException("power wire is duplicated");
        return pair;
    }

    private static Dictionary<string, int> ParseInputs(JsonObject root, List<PowerNodeState> nodes)
    {
        var inputs = new Dictionary<string, int>(StringComparer.Ordinal);
        if (root["counterInputs"] is not JsonObject counters) return inputs;
        foreach (var pair in counters)
            inputs[pair.Key] = ParseInput(pair, nodes);
        return inputs;
    }

    private static int ParseInput(KeyValuePair<string, JsonNode?> pair, List<PowerNodeState> nodes)
    {
        if (pair.Value?.GetValue<int>() is not { } count || count < 0 || nodes.All(n => n.Token != pair.Key))
            throw new FormatException("power counter input is malformed");
        return count;
    }

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new FormatException($"power {name} is missing");

    private static int Number(JsonNode? node, string name) =>
        node?[name]?.GetValue<int>() is { } value && value >= 0 ? value : throw new FormatException($"power {name} is not a count");

    private static double Real(JsonNode? node, string name) =>
        node?[name]?.GetValue<double>() is { } value && double.IsFinite(value) ? value : throw new FormatException($"power {name} is not a number");

    private static bool Flag(JsonNode? node, string name) =>
        node?[name]?.GetValue<bool>() is { } value ? value : throw new FormatException($"power {name} is not a flag");
}

public sealed record PowerGridRepairReport(
    int RemovedDanglingWires,
    int RemovedDuplicateWires,
    int NodeCount,
    int WireCount,
    int PoweredCount);

public sealed record PowerGridScanReport(
    int NodeCount,
    int WireCount,
    int GeneratorCount,
    int ConsumerCount,
    int PoweredCount,
    int DanglingWireCount)
{
    public string Summary =>
        $"nodes={NodeCount} wires={WireCount} generators={GeneratorCount} consumers={ConsumerCount} powered={PoweredCount} dangling={DanglingWireCount}";
}

public static class WorkshopPowerFacts
{
    public static PowerNodeFacts Of(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        return PowerNodeClassifier.Facts(reader, baseKey);
    }
}
}

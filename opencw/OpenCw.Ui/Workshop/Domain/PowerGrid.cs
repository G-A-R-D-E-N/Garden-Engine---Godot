namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Collections.Generic;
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
    int CounterTarget = 0);

public static class PowerRecordPaths
{
    public const string GeneratedPath = "WORK\\PowerGenerated";
    public const string RequiredPath = "WORK\\PowerRequired";
    public const string CounterTargetPath = "WORK\\CounterTarget";
    public const string RadiusPath = "WORK\\WirelessRadius";
    public const string KindPath = "WORK\\PowerKind";
    public const string KeywordsLink = "KWDA";
}

public static class PowerNodeClassifier
{
    public const string KeywordsLink = "KWDA";

    public const string SwitchKeyword = "PowerSwitch";
    public const string LogicAndKeyword = "LogicGateAnd";
    public const string LogicOrKeyword = "LogicGateOr";
    public const string LogicNotKeyword = "LogicGateNot";
    public const string LogicCounterKeyword = "LogicGateCounter";
    public const string PylonKeyword = "PowerPylon";
    public const string ConduitKeyword = "PowerConduit";
    public const string LargeKeyword = "PowerPylonLarge";
    public const string WirelessKeyword = "PowerWireless";
    public const string CanBePoweredKeyword = "CanBePowered";

    private static readonly Dictionary<string, PowerNodeKind> KindKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        [SwitchKeyword] = PowerNodeKind.Switch,
        [LogicAndKeyword] = PowerNodeKind.LogicAnd,
        [LogicOrKeyword] = PowerNodeKind.LogicOr,
        [LogicNotKeyword] = PowerNodeKind.LogicNot,
        [LogicCounterKeyword] = PowerNodeKind.LogicCounter,
        [PylonKeyword] = PowerNodeKind.Pylon,
        [LargeKeyword] = PowerNodeKind.Pylon,
        [ConduitKeyword] = PowerNodeKind.Pylon,
    };

    public static PowerNodeFacts Facts(IRecordReader reader, string baseKey)
    {
        var generated = Amount(reader.Scalar(baseKey, PowerRecordPaths.GeneratedPath));
        var required = Amount(reader.Scalar(baseKey, PowerRecordPaths.RequiredPath));
        var hasKeyword = KeywordSet(reader, baseKey);
        var kind = KindOf(reader, baseKey, hasKeyword, generated, required);
        var radius = RadiationOf(reader, baseKey, hasKeyword);
        return new PowerNodeFacts(kind, generated, required, Connectable: kind != PowerNodeKind.None, radius,
            kind == PowerNodeKind.LogicCounter ? Math.Max(1, CounterOf(reader, baseKey)) : 0);
    }

    private static int CounterOf(IRecordReader reader, string baseKey) =>
        Amount(reader.Scalar(baseKey, PowerRecordPaths.CounterTargetPath));

    private static HashSet<string> KeywordSet(IRecordReader reader, string baseKey)
    {
        var keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in reader.FormLinks(baseKey, PowerRecordPaths.KeywordsLink))
            if (reader.EditorId(link) is { } editorId) keywords.Add(editorId);
        return keywords;
    }

    private static PowerNodeKind KindOf(IRecordReader reader, string baseKey, HashSet<string> keywords, int generated, int required)
    {
        if (NamedKind(reader.Scalar(baseKey, PowerRecordPaths.KindPath)) is { } named) return named;
        foreach (var pair in KindKeywords)
            if (keywords.Contains(pair.Key)) return pair.Value;
        if (generated > 0) return PowerNodeKind.Generator;
        return required > 0 || keywords.Contains(CanBePoweredKeyword) ? PowerNodeKind.Consumer : PowerNodeKind.None;
    }

    private static PowerNodeKind? NamedKind(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return Enum.TryParse<PowerNodeKind>(text.Trim(), ignoreCase: true, out var kind) && kind != PowerNodeKind.None ? kind : null;
    }

    private static double RadiationOf(IRecordReader reader, string baseKey, HashSet<string> keywords)
    {
        var scaled = Amount(reader.Scalar(baseKey, PowerRecordPaths.RadiusPath));
        if (scaled > 0) return scaled;
        return keywords.Contains(LargeKeyword) ? WorkshopPowerFacts.LargePylonRadius
            : keywords.Contains(PylonKeyword) || keywords.Contains(WirelessKeyword) ? WorkshopPowerFacts.SmallPylonRadius
            : 0;
    }

    private static int Amount(string? text) =>
        text is not null && int.TryParse(text, out var value) ? Math.Clamp(value, 0, int.MaxValue) : 0;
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
    double RadiationRadius = 0);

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
    public const double MaxWireLength = 25.0;

    public static PowerSnapshot Solve(
        IReadOnlyList<PowerNodeState> nodes,
        IReadOnlyList<(string A, string B)> wires)
    {
        var byToken = new Dictionary<string, PowerNodeState>(StringComparer.Ordinal);
        foreach (var node in nodes) byToken[node.Token] = node;
        var links = BuildLinks(nodes, wires, byToken);
        var powered = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var node in nodes) powered[node.Token] = false;
        var components = SplitComponents(nodes, links, byToken);
        var liveByToken = LiveByToken(components);
        var overloadedByToken = OverloadedByToken(components);
        SolvePower(nodes, links, byToken, liveByToken, overloadedByToken, powered);
        var subnets = components.Select(members => SubnetOf(members)).ToArray();
        return new PowerSnapshot(subnets, powered);
    }

    private static Dictionary<string, List<string>> BuildLinks(
        IReadOnlyList<PowerNodeState> nodes,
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
        LinkRadiation(nodes, Link);
        return links;
    }

    private static void LinkRadiation(IReadOnlyList<PowerNodeState> nodes, Action<string, string> link)
    {
        foreach (var source in nodes)
        {
            if (source.RadiationRadius <= 0 || source.Kind is not (PowerNodeKind.Generator or PowerNodeKind.Pylon)) continue;
            foreach (var target in nodes)
            {
                if (target.Token == source.Token || !target.Connectable) continue;
                var dx = target.X - source.X; var dy = target.Y - source.Y; var dz = target.Z - source.Z;
                if (dx * dx + dy * dy + dz * dz <= source.RadiationRadius * source.RadiationRadius)
                    link(source.Token, target.Token);
            }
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

    private static Dictionary<string, bool> LiveByToken(
        List<List<PowerNodeState>> components)
    {
        var live = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var members in components)
            foreach (var member in members)
                live[member.Token] = IsLive(members);
        return live;
    }

    private static Dictionary<string, bool> OverloadedByToken(
        List<List<PowerNodeState>> components)
    {
        var overloaded = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var members in components)
        {
            var supply = members.Where(m => m.Kind == PowerNodeKind.Generator).Sum(m => m.Supply);
            var demand = members.Where(m => m.Kind == PowerNodeKind.Consumer).Sum(m => m.Demand);
            var isOverloaded = supply > 0 && demand > supply;
            foreach (var member in members)
                overloaded[member.Token] = isOverloaded;
        }
        return overloaded;
    }

    private static bool IsLive(List<PowerNodeState> members)
    {
        var supply = members.Where(m => m.Kind == PowerNodeKind.Generator).Sum(m => m.Supply);
        var demand = members.Where(m => m.Kind == PowerNodeKind.Consumer).Sum(m => m.Demand);
        return supply > 0 && demand <= supply;
    }

    private static PowerSubnet SubnetOf(List<PowerNodeState> members)
    {
        var supply = members.Where(m => m.Kind == PowerNodeKind.Generator).Sum(m => m.Supply);
        var demand = members.Where(m => m.Kind == PowerNodeKind.Consumer).Sum(m => m.Demand);
        var overloaded = supply > 0 && demand > supply;
        return new PowerSubnet(members.Select(m => m.Token).ToArray(), supply, demand, overloaded, supply > 0 && !overloaded);
    }

    private static void SolvePower(
        IReadOnlyList<PowerNodeState> nodes,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        Dictionary<string, bool> liveByToken,
        Dictionary<string, bool> overloadedByToken,
        Dictionary<string, bool> powered)
    {
        var memberSet = new HashSet<string>(nodes.Select(m => m.Token), StringComparer.Ordinal);
        var canSupply = nodes.Where(m => liveByToken.GetValueOrDefault(m.Token) && m.Kind == PowerNodeKind.Generator).ToArray();
        var reached = Wavefront(canSupply, links, byToken, memberSet);
        foreach (var member in nodes)
            powered[member.Token] = member.Kind == PowerNodeKind.Generator
                ? member.Supply > 0
                : BasePowered(member, reached) && liveByToken.GetValueOrDefault(member.Token);
        foreach (var gate in nodes.Where(m => IsGate(m.Kind) && (m.Kind == PowerNodeKind.LogicNot || liveByToken.GetValueOrDefault(m.Token))))
            powered[gate.Token] = gate.Kind == PowerNodeKind.LogicNot
                ? NotPowers(gate, links, byToken, powered, reached)
                : GateOutputValue(gate, links, byToken, powered);
        var gateSeeds = nodes.Where(m => powered[m.Token] && !overloadedByToken.GetValueOrDefault(m.Token)).ToArray();
        var gateReached = Wavefront(gateSeeds, links, byToken, memberSet, powered);
        foreach (var member in nodes)
            ApplyGateWave(member, powered, gateReached, overloadedByToken);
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
                if (memberSet.Contains(neighbor) && reached.Add(neighbor)) flow.Push(byToken[neighbor]);
        }
        return reached;
    }

    private static bool BlockedInWave(PowerNodeState node, Dictionary<string, bool> powered) =>
        IsOffSwitch(node) || (IsGate(node.Kind) && !powered.GetValueOrDefault(node.Token));

    private static bool BasePowered(PowerNodeState member, HashSet<string> reached) =>
        member.Kind == PowerNodeKind.Generator
        || (member.Kind == PowerNodeKind.Switch && member.SwitchOn && reached.Contains(member.Token));

    private static void ApplyGateWave(PowerNodeState member,
        Dictionary<string, bool> powered, HashSet<string> gateReached, Dictionary<string, bool> overloadedByToken)
    {
        if (member.Kind == PowerNodeKind.Generator || member.Kind == PowerNodeKind.Switch) return;
        if (IsGate(member.Kind))
        {
            if (member.Kind != PowerNodeKind.LogicNot)
                powered[member.Token] = powered[member.Token] && gateReached.Contains(member.Token);
            return;
        }
        powered[member.Token] = !overloadedByToken.GetValueOrDefault(member.Token) && gateReached.Contains(member.Token);
    }

    private static bool IsGate(PowerNodeKind kind) =>
        kind is PowerNodeKind.LogicAnd or PowerNodeKind.LogicOr or PowerNodeKind.LogicNot or PowerNodeKind.LogicCounter;

    private static bool IsInputKind(PowerNodeState node) =>
        node.Kind is PowerNodeKind.Generator or PowerNodeKind.Switch or PowerNodeKind.Pylon
            or PowerNodeKind.LogicAnd or PowerNodeKind.LogicOr or PowerNodeKind.LogicNot or PowerNodeKind.LogicCounter;

    private static bool GateOutputValue(
        PowerNodeState gate,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        Dictionary<string, bool> powered)
    {
        var inputs = GateInputs(gate, links, byToken)
            .Select(m => powered.GetValueOrDefault(m.Token))
            .ToArray();
        if (inputs.Length == 0) return false;
        return CombineInputs(gate, inputs);
    }

    private static bool NotPowers(
        PowerNodeState gate,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken,
        Dictionary<string, bool> powered,
        HashSet<string> reached)
    {
        if (!ContraFeeds(gate, links, byToken, reached)) return false;
        var inputs = GateInputs(gate, links, byToken);
        return inputs.Length > 0 && !inputs.Any(m => powered.GetValueOrDefault(m.Token));
    }

    private static bool CombineInputs(PowerNodeState gate, bool[] inputs) =>
        gate.Kind switch
        {
            PowerNodeKind.LogicAnd => inputs.All(v => v),
            PowerNodeKind.LogicOr => inputs.Any(v => v),
            PowerNodeKind.LogicNot => !inputs.Any(v => v),
            PowerNodeKind.LogicCounter => gate.CounterLatch && inputs.Any(v => v),
            _ => false,
        };

    private static PowerNodeState[] GateInputs(
        PowerNodeState gate,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        if (!links.TryGetValue(gate.Token, out var neighbors)) return [];
        var inputs = new List<PowerNodeState>();
        foreach (var token in neighbors)
            if (IsUpstreamInput(byToken[token], gate.Token, links, byToken)) inputs.Add(byToken[token]);
        return inputs.ToArray();
    }

    private static bool IsUpstreamInput(
        PowerNodeState candidate,
        string gateToken,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        if (!IsInputKind(candidate)) return false;
        if ((IsGate(candidate.Kind) || candidate.Kind == PowerNodeKind.Pylon) && !FedWithoutGate(candidate, gateToken, links, byToken)) return false;
        return true;
    }

    private static bool FedWithoutGate(
        PowerNodeState from,
        string targetToken,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        var upstream = NodesFeeding(from, targetToken, links, byToken);
        return upstream.Any(m => m.Kind is PowerNodeKind.Generator or PowerNodeKind.Switch);
    }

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

    private static List<PowerNodeState> NodesFeeding(
        PowerNodeState from,
        string targetToken,
        Dictionary<string, List<string>> links,
        Dictionary<string, PowerNodeState> byToken)
    {
        var feeding = new List<PowerNodeState>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<PowerNodeState>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (!visited.Add(current.Token)) continue;
            feeding.Add(current);
            if (!links.TryGetValue(current.Token, out var next)) continue;
            foreach (var neighborToken in next)
            {
                var neighbor = byToken[neighborToken];
                if (neighborToken == targetToken) continue;
                if (neighbor.Kind == PowerNodeKind.Consumer || neighbor.Kind == PowerNodeKind.None) continue;
                stack.Push(neighbor);
            }
        }
        return feeding;
    }
}

public sealed class WorkshopPowerGrid
{
    public const string SectionName = "workshop.power.json";

    private readonly List<PowerNodeState> _nodes = [];
    private readonly List<(string A, string B)> _wires = [];
    private readonly Dictionary<string, int> _counterInputs = new(StringComparer.Ordinal);
    private PowerSnapshot _snapshot = new([], new Dictionary<string, bool>());

    public static WorkshopPowerGrid Current { get; } = new();

    public long Revision { get; private set; }

    public bool IsEmpty => _nodes.Count == 0 && _wires.Count == 0 && _counterInputs.Count == 0;

    public IReadOnlyList<PowerNodeState> Nodes => _nodes;

    public IReadOnlyList<(string A, string B)> Wires => _wires;

    public PowerSnapshot Snapshot => _snapshot;

    public event Action? Changed;

    public bool IsPowered(string token) => _snapshot.IsPowered(token);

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
        Revision++;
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
            Revision++;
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
        Revision++;
        Resolve();
        Changed?.Invoke();
    }

    public void SetSwitch(string token, bool on)
    {
        var index = _nodes.FindIndex(n => n.Token == token && n.Kind == PowerNodeKind.Switch);
        if (index < 0 || _nodes[index].SwitchOn == on) return;
        _nodes[index] = _nodes[index] with { SwitchOn = on };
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
        if (Math.Sqrt(dx * dx + dy * dy + dz * dz) > WorkshopPowerSolver.MaxWireLength)
            return new WireResult(false, PlacementStatus.WireTooLong);
        _wires.Add(Normalize(a, b));
        Resolve();
        Changed?.Invoke();
        return new WireResult(true, PlacementStatus.Valid);
    }

    public bool PulseInput(string token)
    {
        var node = NodeOf(token);
        if (node is null || node.Kind != PowerNodeKind.LogicCounter) return false;
        _counterInputs[token] = _counterInputs.GetValueOrDefault(token) + 1;
        if (node.CounterLatch) return false;
        Resolve();
        Changed?.Invoke();
        return NodeOf(token)?.CounterLatch == true;
    }

    public void Resolve()
    {
        for (var i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            if (node.Kind == PowerNodeKind.LogicCounter && !node.CounterLatch
                && node.CounterTarget > 0 && _counterInputs.GetValueOrDefault(node.Token) >= node.CounterTarget)
                _nodes[i] = node with { CounterLatch = true };
        }
        _snapshot = WorkshopPowerSolver.Solve(_nodes, _wires);
        for (var i = 0; i < _nodes.Count; i++)
            _nodes[i] = _nodes[i] with { Powered = _snapshot.IsPowered(_nodes[i].Token) };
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
                ["connectable"] = n.Connectable, ["radius"] = n.RadiationRadius,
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
        Revision++;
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
            Connectable: Flag(node, "connectable"), RadiationRadius: Real(node, "radius"));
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

public static class WorkshopPowerFacts
{
    public const double SmallPylonRadius = 6.0;
    public const double LargePylonRadius = 10.0;

    public static PowerNodeFacts Of(IRecordReader reader, string baseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(baseKey);
        return PowerNodeClassifier.Facts(reader, baseKey);
    }
}
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenCommonwealth.Editor.Scripting;

public enum BlueprintPinType
{
    Exec,
    Object,
    Int,
    Float,
    Bool,
    String,
    Form,
}

public enum BlueprintPinDirection
{
    Input,
    Output,
}

public enum BlueprintNodeKind
{
    Event,
    Branch,
    CallFunction,
    SetProperty,
    GetProperty,
    Literal,
    Sequence,
    Return,
}

public sealed record BlueprintPin(
    string Id,
    string Name,
    BlueprintPinType Type,
    BlueprintPinDirection Direction,
    bool Optional = false,
    string? DefaultValue = null);

public sealed class BlueprintNode
{
    public string Id { get; set; }
    public BlueprintNodeKind Kind { get; set; }
    public string Title { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public string? Comment { get; set; }
    public Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BlueprintPin> Pins { get; } = [];

    public BlueprintNode(string id, BlueprintNodeKind kind, string title, float x = 0, float y = 0)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Kind = kind;
        Title = title ?? string.Empty;
        X = x;
        Y = y;
    }

    public BlueprintPin? FindPin(string pinId) =>
        Pins.FirstOrDefault(p => string.Equals(p.Id, pinId, StringComparison.Ordinal));

    public static BlueprintNode CreateEvent(string id, string eventName = "OnInit", float x = 0, float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.Event, eventName, x, y);
        node.Pins.Add(new BlueprintPin("exec_out", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        return node;
    }

    public static BlueprintNode CreateBranch(string id, float x = 0, float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.Branch, "Branch", x, y);
        node.Pins.Add(new BlueprintPin("exec_in", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Input));
        node.Pins.Add(new BlueprintPin("cond", "Condition", BlueprintPinType.Bool, BlueprintPinDirection.Input, DefaultValue: "false"));
        node.Pins.Add(new BlueprintPin("true", "True", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        node.Pins.Add(new BlueprintPin("false", "False", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        return node;
    }

    public static BlueprintNode CreateCallFunction(
        string id,
        string functionName = "Debug.Notification",
        IReadOnlyList<BlueprintPin>? extraInputs = null,
        BlueprintPinType? returnType = null,
        float x = 0,
        float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.CallFunction, functionName, x, y);
        node.Properties["FunctionName"] = functionName;
        node.Pins.Add(new BlueprintPin("exec_in", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Input));
        node.Pins.Add(new BlueprintPin("target", "Target", BlueprintPinType.Object, BlueprintPinDirection.Input, Optional: true));
        if (extraInputs is not null)
        {
            node.Pins.AddRange(extraInputs);
        }
        node.Pins.Add(new BlueprintPin("exec_out", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        if (returnType.HasValue)
        {
            node.Pins.Add(new BlueprintPin("result", "Result", returnType.Value, BlueprintPinDirection.Output));
        }
        return node;
    }

    public static BlueprintNode CreateSetProperty(
        string id,
        string propertyName = "Value",
        BlueprintPinType valueType = BlueprintPinType.Int,
        float x = 0,
        float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.SetProperty, $"Set {propertyName}", x, y);
        node.Properties["PropertyName"] = propertyName;
        node.Properties["PropertyType"] = valueType.ToString();
        node.Pins.Add(new BlueprintPin("exec_in", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Input));
        node.Pins.Add(new BlueprintPin("value", "Value", valueType, BlueprintPinDirection.Input));
        node.Pins.Add(new BlueprintPin("exec_out", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        return node;
    }

    public static BlueprintNode CreateGetProperty(
        string id,
        string propertyName = "Value",
        BlueprintPinType valueType = BlueprintPinType.Int,
        float x = 0,
        float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.GetProperty, $"Get {propertyName}", x, y);
        node.Properties["PropertyName"] = propertyName;
        node.Properties["PropertyType"] = valueType.ToString();
        node.Pins.Add(new BlueprintPin("value", "Value", valueType, BlueprintPinDirection.Output));
        return node;
    }

    public static BlueprintNode CreateLiteral(
        string id,
        BlueprintPinType valueType,
        string value,
        float x = 0,
        float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.Literal, $"{valueType}: {value}", x, y);
        node.Properties["Value"] = value ?? string.Empty;
        node.Properties["ValueType"] = valueType.ToString();
        node.Pins.Add(new BlueprintPin("value", "Value", valueType, BlueprintPinDirection.Output, DefaultValue: value));
        return node;
    }

    public static BlueprintNode CreateSequence(string id, int branchCount = 2, float x = 0, float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.Sequence, "Sequence", x, y);
        node.Pins.Add(new BlueprintPin("exec_in", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Input));
        int count = Math.Max(1, branchCount);
        for (int i = 0; i < count; i++)
        {
            node.Pins.Add(new BlueprintPin($"then_{i}", $"Then {i}", BlueprintPinType.Exec, BlueprintPinDirection.Output));
        }
        return node;
    }

    public static BlueprintNode CreateReturn(string id, BlueprintPinType? valueType = null, float x = 0, float y = 0)
    {
        var node = new BlueprintNode(id, BlueprintNodeKind.Return, "Return", x, y);
        node.Pins.Add(new BlueprintPin("exec_in", "Exec", BlueprintPinType.Exec, BlueprintPinDirection.Input));
        if (valueType.HasValue)
        {
            node.Pins.Add(new BlueprintPin("value", "Value", valueType.Value, BlueprintPinDirection.Input, Optional: true));
        }
        return node;
    }
}

public sealed record BlueprintEdge(
    string Id,
    string FromNodeId,
    string FromPinId,
    string ToNodeId,
    string ToPinId);

public sealed record BlueprintDiagnostic(
    string Code,
    string Severity,
    string Message,
    string? NodeId = null,
    string? PinId = null,
    string? EdgeId = null);

/// <summary>
/// Typed visual scripting graph model with pin compatibility validation,
/// cycle/orphan diagnostics, and deterministic Papyrus .psc code generation.
/// </summary>
public sealed class BlueprintGraphModel
{
    private readonly List<BlueprintNode> _nodes = [];
    private readonly List<BlueprintEdge> _edges = [];
    private int _nextEdgeSeq = 1;

    public IReadOnlyList<BlueprintNode> Nodes => _nodes;
    public IReadOnlyList<BlueprintEdge> Edges => _edges;

    public BlueprintNode AddNode(BlueprintNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        int idx = _nodes.FindIndex(n => string.Equals(n.Id, node.Id, StringComparison.Ordinal));
        if (idx >= 0)
        {
            _nodes[idx] = node;
        }
        else
        {
            _nodes.Add(node);
        }
        return node;
    }

    public bool RemoveNode(string nodeId)
    {
        int idx = _nodes.FindIndex(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (idx < 0)
            return false;
        _nodes.RemoveAt(idx);
        _edges.RemoveAll(e =>
            string.Equals(e.FromNodeId, nodeId, StringComparison.Ordinal) ||
            string.Equals(e.ToNodeId, nodeId, StringComparison.Ordinal));
        return true;
    }

    public BlueprintNode? GetNode(string nodeId) =>
        _nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));

    public static bool AreTypesCompatible(BlueprintPinType outputType, BlueprintPinType inputType)
    {
        if (outputType == inputType)
            return true;

        if (outputType == BlueprintPinType.Exec || inputType == BlueprintPinType.Exec)
            return false;

        // Standard Papyrus widening / coercion rules
        if (outputType == BlueprintPinType.Int && inputType == BlueprintPinType.Float)
            return true;

        if (inputType is BlueprintPinType.String or BlueprintPinType.Bool)
            return true;

        if ((outputType == BlueprintPinType.Form && inputType == BlueprintPinType.Object) ||
            (outputType == BlueprintPinType.Object && inputType == BlueprintPinType.Form))
            return true;

        return false;
    }

    public static bool CanConnect(BlueprintPin fromPin, BlueprintPin toPin)
    {
        ArgumentNullException.ThrowIfNull(fromPin);
        ArgumentNullException.ThrowIfNull(toPin);

        if (fromPin.Direction == toPin.Direction)
            return false;

        var output = fromPin.Direction == BlueprintPinDirection.Output ? fromPin : toPin;
        var input = fromPin.Direction == BlueprintPinDirection.Input ? fromPin : toPin;
        return AreTypesCompatible(output.Type, input.Type);
    }

    public bool TryConnect(
        string fromNodeId,
        string fromPinId,
        string toNodeId,
        string toPinId,
        out BlueprintEdge? edge,
        out string? error)
    {
        edge = null;
        error = null;

        if (string.Equals(fromNodeId, toNodeId, StringComparison.Ordinal))
        {
            error = "Cannot connect a node to itself.";
            return false;
        }

        var fromNode = GetNode(fromNodeId);
        var toNode = GetNode(toNodeId);
        if (fromNode is null || toNode is null)
        {
            error = "One or both nodes do not exist.";
            return false;
        }

        var fromPin = fromNode.FindPin(fromPinId);
        var toPin = toNode.FindPin(toPinId);
        if (fromPin is null || toPin is null)
        {
            error = "One or both pins do not exist.";
            return false;
        }

        if (fromPin.Direction != BlueprintPinDirection.Output || toPin.Direction != BlueprintPinDirection.Input)
        {
            error = "Edges must connect an Output pin to an Input pin.";
            return false;
        }

        if (!CanConnect(fromPin, toPin))
        {
            error = $"Incompatible pin types: {fromPin.Type} -> {toPin.Type}.";
            return false;
        }

        bool duplicate = _edges.Any(e =>
            string.Equals(e.FromNodeId, fromNodeId, StringComparison.Ordinal) &&
            string.Equals(e.FromPinId, fromPinId, StringComparison.Ordinal) &&
            string.Equals(e.ToNodeId, toNodeId, StringComparison.Ordinal) &&
            string.Equals(e.ToPinId, toPinId, StringComparison.Ordinal));
        if (duplicate)
        {
            error = "Edge already exists.";
            return false;
        }

        edge = new BlueprintEdge($"e{_nextEdgeSeq++}", fromNodeId, fromPinId, toNodeId, toPinId);
        _edges.Add(edge);
        return true;
    }

    public bool Disconnect(string edgeId)
    {
        int idx = _edges.FindIndex(e => string.Equals(e.Id, edgeId, StringComparison.Ordinal));
        if (idx < 0)
            return false;
        _edges.RemoveAt(idx);
        return true;
    }

    public IReadOnlyList<BlueprintDiagnostic> Validate()
    {
        var diagnostics = new List<BlueprintDiagnostic>();

        // Validate edge references and pin compatibility
        foreach (var edge in _edges)
        {
            var fromNode = GetNode(edge.FromNodeId);
            var toNode = GetNode(edge.ToNodeId);
            if (fromNode is null || toNode is null)
            {
                diagnostics.Add(new BlueprintDiagnostic("BP001", "error", "Edge references missing node.", EdgeId: edge.Id));
                continue;
            }

            var fromPin = fromNode.FindPin(edge.FromPinId);
            var toPin = toNode.FindPin(edge.ToPinId);
            if (fromPin is null || toPin is null)
            {
                diagnostics.Add(new BlueprintDiagnostic("BP002", "error", "Edge references missing pin.", EdgeId: edge.Id));
                continue;
            }

            if (!CanConnect(fromPin, toPin))
            {
                diagnostics.Add(new BlueprintDiagnostic(
                    "BP003",
                    "error",
                    $"Incompatible edge {fromPin.Type} -> {toPin.Type}.",
                    EdgeId: edge.Id));
            }
        }

        // Detect cycles in Exec edges (DFS 3-color)
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in _nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            if (state.GetValueOrDefault(node.Id) == 0)
            {
                DetectExecCycle(node.Id, state, diagnostics);
            }
        }

        // Detect orphan nodes (non-event nodes with neither incoming nor outgoing edges)
        foreach (var node in _nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            if (node.Kind == BlueprintNodeKind.Event)
                continue;

            bool hasIncident = _edges.Any(e =>
                string.Equals(e.FromNodeId, node.Id, StringComparison.Ordinal) ||
                string.Equals(e.ToNodeId, node.Id, StringComparison.Ordinal));
            if (!hasIncident)
            {
                diagnostics.Add(new BlueprintDiagnostic(
                    "BP010",
                    "warning",
                    $"Orphan node '{node.Title}' is not connected to any edge.",
                    NodeId: node.Id));
            }
        }

        return diagnostics;
    }

    private void DetectExecCycle(string nodeId, Dictionary<string, int> state, List<BlueprintDiagnostic> diagnostics)
    {
        state[nodeId] = 1; // visiting
        var node = GetNode(nodeId);
        if (node is not null)
        {
            var outgoingExec = _edges
                .Where(e => string.Equals(e.FromNodeId, nodeId, StringComparison.Ordinal))
                .Where(e => node.FindPin(e.FromPinId)?.Type == BlueprintPinType.Exec)
                .OrderBy(e => e.ToNodeId, StringComparer.Ordinal);

            foreach (var edge in outgoingExec)
            {
                int nextState = state.GetValueOrDefault(edge.ToNodeId);
                if (nextState == 1)
                {
                    diagnostics.Add(new BlueprintDiagnostic(
                        "BP020",
                        "error",
                        $"Exec cycle detected on edge '{edge.Id}' to node '{edge.ToNodeId}'.",
                        NodeId: edge.ToNodeId,
                        EdgeId: edge.Id));
                }
                else if (nextState == 0)
                {
                    DetectExecCycle(edge.ToNodeId, state, diagnostics);
                }
            }
        }
        state[nodeId] = 2; // visited
    }

    /// <summary>
    /// Deterministically generates clean Papyrus .psc source code from the current graph.
    /// </summary>
    public string GeneratePapyrusSource(string scriptName, string extendsType = "ScriptObject")
    {
        string safeName = string.IsNullOrWhiteSpace(scriptName) ? "GeneratedScript" : scriptName.Trim();
        string safeExtends = string.IsNullOrWhiteSpace(extendsType) ? string.Empty : extendsType.Trim();

        var sb = new StringBuilder();
        sb.Append("Scriptname ").Append(safeName);
        if (safeExtends.Length > 0)
        {
            sb.Append(" extends ").Append(safeExtends);
        }
        sb.Append('\n');

        // Emit auto properties for all GetProperty/SetProperty nodes in deterministic order
        var properties = _nodes
            .Where(n => n.Kind is BlueprintNodeKind.SetProperty or BlueprintNodeKind.GetProperty)
            .Select(n => (
                Name: n.Properties.TryGetValue("PropertyName", out var pName) && !string.IsNullOrWhiteSpace(pName)
                    ? pName.Trim()
                    : "Value",
                Type: n.Properties.TryGetValue("PropertyType", out var pType) && !string.IsNullOrWhiteSpace(pType)
                    ? pType.Trim()
                    : "Int"))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(p => p.Name, StringComparer.Ordinal);

        bool wroteProperty = false;
        foreach (var prop in properties)
        {
            if (!wroteProperty)
            {
                sb.Append('\n');
                wroteProperty = true;
            }
            sb.Append(prop.Type).Append(" Property ").Append(prop.Name).Append(" Auto\n");
        }

        // Emit each Event node in deterministic order
        var events = _nodes
            .Where(n => n.Kind == BlueprintNodeKind.Event)
            .OrderBy(n => n.Title, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal);

        foreach (var ev in events)
        {
            sb.Append('\n');
            string eventHeader = string.IsNullOrWhiteSpace(ev.Title) ? "OnInit" : ev.Title.Trim();
            if (!eventHeader.Contains('('))
            {
                eventHeader += "()";
            }
            sb.Append("Event ").Append(eventHeader).Append('\n');

            var visited = new HashSet<string>(StringComparer.Ordinal) { ev.Id };
            EmitExecChain(ev, "exec_out", sb, indentLevel: 1, visited);

            sb.Append("EndEvent\n");
        }

        return sb.ToString();
    }

    private void EmitExecChain(
        BlueprintNode fromNode,
        string fromPinId,
        StringBuilder sb,
        int indentLevel,
        HashSet<string> visited)
    {
        var nextEdges = _edges
            .Where(e =>
                string.Equals(e.FromNodeId, fromNode.Id, StringComparison.Ordinal) &&
                string.Equals(e.FromPinId, fromPinId, StringComparison.Ordinal))
            .OrderBy(e => e.ToNodeId, StringComparer.Ordinal)
            .ThenBy(e => e.Id, StringComparer.Ordinal);

        foreach (var edge in nextEdges)
        {
            if (!visited.Add(edge.ToNodeId))
                continue;

            var target = GetNode(edge.ToNodeId);
            if (target is null)
                continue;

            EmitStatement(target, sb, indentLevel, visited);
            visited.Remove(edge.ToNodeId);
        }
    }

    private void EmitStatement(BlueprintNode node, StringBuilder sb, int indentLevel, HashSet<string> visited)
    {
        string indent = new(' ', indentLevel * 4);
        if (node.Kind == BlueprintNodeKind.Branch)
        {
            string condExpr = ResolveInputExpression(node, "cond", "false");
            sb.Append(indent).Append("If ").Append(condExpr).Append('\n');
            EmitExecChain(node, "true", sb, indentLevel + 1, visited);
            bool hasFalse = _edges.Any(e =>
                string.Equals(e.FromNodeId, node.Id, StringComparison.Ordinal) &&
                string.Equals(e.FromPinId, "false", StringComparison.Ordinal));
            if (hasFalse)
            {
                sb.Append(indent).Append("Else\n");
                EmitExecChain(node, "false", sb, indentLevel + 1, visited);
            }
            sb.Append(indent).Append("EndIf\n");
        }
        else if (node.Kind == BlueprintNodeKind.CallFunction)
        {
            string funcName = node.Properties.TryGetValue("FunctionName", out var fn) && !string.IsNullOrWhiteSpace(fn)
                ? fn.Trim()
                : node.Title.Trim();
            string targetExpr = ResolveInputExpression(node, "target", string.Empty);
            var args = node.Pins
                .Where(p => p.Direction == BlueprintPinDirection.Input &&
                            p.Type != BlueprintPinType.Exec &&
                            !string.Equals(p.Id, "target", StringComparison.Ordinal))
                .Select(p => ResolveInputExpression(node, p.Id, DefaultLiteralForType(p.Type)))
                .ToArray();

            sb.Append(indent);
            if (!string.IsNullOrWhiteSpace(targetExpr))
            {
                sb.Append(targetExpr).Append('.');
            }
            sb.Append(funcName).Append('(').Append(string.Join(", ", args)).Append(")\n");
            EmitExecChain(node, "exec_out", sb, indentLevel, visited);
        }
        else if (node.Kind == BlueprintNodeKind.SetProperty)
        {
            string propName = node.Properties.TryGetValue("PropertyName", out var pn) && !string.IsNullOrWhiteSpace(pn)
                ? pn.Trim()
                : "Value";
            string valueExpr = ResolveInputExpression(node, "value", "0");
            sb.Append(indent).Append(propName).Append(" = ").Append(valueExpr).Append('\n');
            EmitExecChain(node, "exec_out", sb, indentLevel, visited);
        }
        else if (node.Kind == BlueprintNodeKind.Sequence)
        {
            var thenPins = node.Pins
                .Where(p => p.Direction == BlueprintPinDirection.Output && p.Type == BlueprintPinType.Exec)
                .OrderBy(p => p.Id, StringComparer.Ordinal);
            foreach (var pin in thenPins)
            {
                EmitExecChain(node, pin.Id, sb, indentLevel, visited);
            }
        }
        else if (node.Kind == BlueprintNodeKind.Return)
        {
            var valuePin = node.FindPin("value");
            if (valuePin is not null)
            {
                string expr = ResolveInputExpression(node, "value", DefaultLiteralForType(valuePin.Type));
                sb.Append(indent).Append("Return ").Append(expr).Append('\n');
            }
            else
            {
                sb.Append(indent).Append("Return\n");
            }
        }
    }

    private string ResolveInputExpression(BlueprintNode node, string pinId, string fallback)
    {
        var incoming = _edges.FirstOrDefault(e =>
            string.Equals(e.ToNodeId, node.Id, StringComparison.Ordinal) &&
            string.Equals(e.ToPinId, pinId, StringComparison.Ordinal));
        if (incoming is not null)
        {
            var srcNode = GetNode(incoming.FromNodeId);
            if (srcNode is not null)
            {
                if (srcNode.Kind == BlueprintNodeKind.Literal)
                    return FormatLiteral(
                        srcNode.Properties.GetValueOrDefault("ValueType", "String"),
                        srcNode.Properties.GetValueOrDefault("Value", ""));
                if (srcNode.Kind == BlueprintNodeKind.GetProperty)
                    return srcNode.Properties.GetValueOrDefault("PropertyName", "Value");
                if (srcNode.Kind == BlueprintNodeKind.CallFunction)
                    return $"{srcNode.Properties.GetValueOrDefault("FunctionName", srcNode.Title)}()";
                return fallback;
            }
        }

        var pin = node.FindPin(pinId);
        if (pin?.DefaultValue is not null)
        {
            return FormatLiteral(pin.Type.ToString(), pin.DefaultValue);
        }

        return fallback;
    }

    private static string FormatLiteral(string typeName, string value)
    {
        if (string.Equals(typeName, nameof(BlueprintPinType.String), StringComparison.OrdinalIgnoreCase))
        {
            string escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal)
                                  .Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"\"{escaped}\"";
        }
        return value;
    }

    private static string DefaultLiteralForType(BlueprintPinType type)
    {
        if (type == BlueprintPinType.Int) return "0";
        if (type == BlueprintPinType.Float) return "0.0";
        if (type == BlueprintPinType.Bool) return "false";
        if (type == BlueprintPinType.String) return "\"\"";
        return "None";
    }
}

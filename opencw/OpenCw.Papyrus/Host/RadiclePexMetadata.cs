using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;

namespace OpenCommonwealth.Services.Papyrus.Host;

public sealed record HostScalarProperty(string Name, string Type, object Value);

public sealed record HostScalarDeclaration(string Name, string Type, object Default);

internal sealed class RadiclePexMetadata : IHostTypeMetadata
{
    private const int MaxParentDepth = PapyrusHostDefaults.FrameDepthLimit;

    private readonly Dictionary<string, string> _parents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Script, string Function), string> _nativeReturnTypes = new();
    private readonly Dictionary<NativeId, bool> _declaredNatives = new();
    private readonly Dictionary<(string Script, string Property), string> _propertyTypes = new();
    private readonly Dictionary<(string Struct, string Member), string> _structMembers = new();
    private readonly Dictionary<string, List<(string Name, string Type, string AutoVariable, object Default)>> _scalarProperties = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<(string Script, string Property), string> _autoVariables = new();

    internal bool ContainsScript(string name) => _parents.ContainsKey(name);

    internal bool TryGetParent(string script, out string? parent) => _parents.TryGetValue(script, out parent);

    internal bool? IsDeclaredGlobal(NativeId native) => _declaredNatives.TryGetValue(native, out var isGlobal) ? isGlobal : null;

    internal void RecordParents(byte[] bytes)
    {
        using var pex = Radicle.Interop.PexFile.FromBytes(bytes);
        for (var index = 0; index < pex.Objects.Count; ++index)
        {
            var script = Encoding.Latin1.GetString(pex.Objects[index].Name);
            _parents[script] = Encoding.Latin1.GetString(pex.Objects[index].ParentClassName);
            var code = pex.ReadCode(index);
            RecordNativeReturnTypes(pex, code, script);
            RecordScalarProperties(pex, code, script);
            foreach (var structure in code.Structs)
                foreach (var member in structure.Members)
                    if (structure.Name >= 0 && member.Name >= 0 && member.Type >= 0
                        && structure.Name < pex.StringTable.Count && member.Name < pex.StringTable.Count && member.Type < pex.StringTable.Count)
                        _structMembers[($"{script}#{Encoding.Latin1.GetString(pex.StringTable[structure.Name])}".ToLowerInvariant(), Encoding.Latin1.GetString(pex.StringTable[member.Name]).ToLowerInvariant())] =
                            Encoding.Latin1.GetString(pex.StringTable[member.Type]);
            foreach (var property in code.Properties)
                if (property.Name >= 0 && property.Type >= 0 && property.Name < pex.StringTable.Count && property.Type < pex.StringTable.Count)
                {
                    var key = (script.ToLowerInvariant(), Encoding.Latin1.GetString(pex.StringTable[property.Name]).ToLowerInvariant());
                    _propertyTypes[key] = Encoding.Latin1.GetString(pex.StringTable[property.Type]);
                    if (property.AutoVarName >= 0 && property.AutoVarName < pex.StringTable.Count && pex.StringTable[property.AutoVarName].Length > 0)
                        _autoVariables[key] = Encoding.Latin1.GetString(pex.StringTable[property.AutoVarName]);
                }
        }
    }

    public bool ScriptInherits(string script, string required)
    {
        var current = script;
        for (var depth = 0; depth < MaxParentDepth; ++depth)
        {
            if (string.Equals(current, required, StringComparison.OrdinalIgnoreCase)) return true;
            if (!_parents.TryGetValue(current, out var parent) || string.IsNullOrEmpty(parent)) return false;
            current = parent;
        }
        return false;
    }

    public string? StructMemberType(string structType, string member) =>
        _structMembers.TryGetValue((structType.ToLowerInvariant(), member.ToLowerInvariant()), out var declared)
        && (_parents.ContainsKey(declared) || declared.Contains('#')) ? declared : null;

    internal string DeclaredPropertyType(string script, string property)
    {
        var current = script;
        for (var hop = 0; hop < 64 && !string.IsNullOrEmpty(current); ++hop, _parents.TryGetValue(current, out current))
            if (_propertyTypes.TryGetValue((current.ToLowerInvariant(), property.ToLowerInvariant()), out var type)) return type;
        return "";
    }

    internal string? ObjectVariable(string script, string property)
    {
        if (!ContainsScript(DeclaredPropertyType(script, property))) return null;
        var current = script;
        for (var hop = 0; hop < 64 && !string.IsNullOrEmpty(current); ++hop, _parents.TryGetValue(current, out current))
            if (_autoVariables.TryGetValue((current.ToLowerInvariant(), property.ToLowerInvariant()), out var variable)) return variable;
        return null;
    }

    internal string? FindNativeReturnType(string script, string function)
    {
        var current = script;
        for (var depth = 0; depth < MaxParentDepth; ++depth)
        {
            if (_nativeReturnTypes.TryGetValue((current.ToLowerInvariant(), function.ToLowerInvariant()), out var returnType))
                return _parents.ContainsKey(returnType) ? returnType : null;
            if (!_parents.TryGetValue(current, out var parent) || string.IsNullOrEmpty(parent)) return null;
            current = parent;
        }
        return null;
    }

    internal bool HasInvalidParentChain(string name)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_parents.TryGetValue(name, out var parent))
        {
            if (!visited.Add(name)) return true;
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, "ScriptObject", StringComparison.OrdinalIgnoreCase)) return false;
            name = parent;
        }
        return true;
    }

    internal bool ChainEndsInLoadedRoot(string script)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (_parents.TryGetValue(script, out var parent))
        {
            if (!visited.Add(script)) return false;
            if (string.IsNullOrEmpty(parent)) return true;
            script = parent;
        }
        return false;
    }

    internal IEnumerable<(string Name, string Type, string AutoVariable, object Default)> DeclaredScalars(string script)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!string.IsNullOrEmpty(script) && visited.Add(script))
        {
            if (_scalarProperties.TryGetValue(script, out var own))
                foreach (var property in own)
                    if (seen.Add(property.Name)) yield return property;
            if (!_parents.TryGetValue(script, out var parent)) yield break;
            script = parent;
        }
    }

    internal IReadOnlyList<HostScalarProperty> ReadScalarProperties(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance)
    {
        var handle = table.HandleOf(instance);
        var read = new List<HostScalarProperty>();
        foreach (var (name, type, _, _) in DeclaredScalars(instance.ScriptName))
            if (runtime.TryGetProperty(handle, name, out var raw) && Normalize(type, raw) is { } value)
                read.Add(new HostScalarProperty(name, type, value));
        return read;
    }

    internal IReadOnlyList<HostScalarDeclaration> DeclaredScalarProperties(ScriptInstance instance) =>
        DeclaredScalars(instance.ScriptName).Select(property => new HostScalarDeclaration(property.Name, property.Type, property.Default)).ToArray();

    internal bool TryReadScalarProperty(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, string name, out object value)
    {
        value = null!;
        var declared = DeclaredScalars(instance.ScriptName)
            .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
        if (declared.Name is null) return false;
        var raw = runtime.TryGetProperty(table.HandleOf(instance), name, out var stored) ? stored : declared.Default;
        return Normalize(declared.Type, raw) is { } read && (value = read) is not null;
    }

    internal void WriteScalarProperty(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, string name, object value, int callbackDepth)
    {
        if (callbackDepth > 0) throw new InvalidOperationException("a property cannot be written inside a native callback");
        var variable = DeclaredScalars(instance.ScriptName)
            .First(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)).AutoVariable;
        runtime.SetVariable(table.HandleOf(instance), variable, value);
    }

    internal static object? Normalize(string type, object? raw) => (type, raw) switch
    {
        ("Int", int number) => number,
        ("Int", long number) when number is >= int.MinValue and <= int.MaxValue => (int)number,
        ("Float", float real) when float.IsFinite(real) => real,
        ("Float", double real) when double.IsFinite(real) && float.IsFinite((float)real) => (float)real,
        ("Bool", bool flag) => flag,
        ("String", string text) => text,
        _ => null,
    };

    private void RecordNativeReturnTypes(Radicle.Interop.PexFile pex, Radicle.Interop.PexObjectCode code, string script)
    {
        foreach (var function in code.Functions)
        {
            if (!function.IsNative || function.Name < 0 || function.ReturnType < 0
                || function.Name >= pex.StringTable.Count || function.ReturnType >= pex.StringTable.Count) continue;
            _declaredNatives[new NativeId(script, Encoding.Latin1.GetString(pex.StringTable[function.Name]))] = function.IsGlobal;
            var returnType = Encoding.Latin1.GetString(pex.StringTable[function.ReturnType]);
            if (IsValueReturnType(returnType)) continue;
            var name = Encoding.Latin1.GetString(pex.StringTable[function.Name]);
            _nativeReturnTypes[(script.ToLowerInvariant(), name.ToLowerInvariant())] = returnType;
        }
    }

    private static bool IsValueReturnType(string type) =>
        type.Length == 0 || type.EndsWith("[]", StringComparison.Ordinal)
        || type.ToLowerInvariant() is "int" or "float" or "bool" or "string" or "var" or "none";

    private void RecordScalarProperties(Radicle.Interop.PexFile pex, Radicle.Interop.PexObjectCode code, string script)
    {
        var found = new List<(string, string, string, object)>();
        foreach (var property in code.Properties)
        {
            if (property.Name < 0 || property.Type < 0 || property.AutoVarName < 0) continue;
            var count = pex.StringTable.Count;
            if (property.Name >= count || property.Type >= count || property.AutoVarName >= count) continue;
            var type = Encoding.Latin1.GetString(pex.StringTable[property.Type]).ToLowerInvariant() switch
            {
                "int" => "Int",
                "float" => "Float",
                "bool" => "Bool",
                "string" => "String",
                _ => null,
            };
            var variable = Encoding.Latin1.GetString(pex.StringTable[property.AutoVarName]);
            if (type is null || variable.Length == 0) continue;
            found.Add((Encoding.Latin1.GetString(pex.StringTable[property.Name]), type, variable, InitialValue(pex, code, property.AutoVarName, type)));
        }
        _scalarProperties[script] = found;
    }

    private static object InitialValue(Radicle.Interop.PexFile pex, Radicle.Interop.PexObjectCode code, int variable, string type)
    {
        var declared = code.Variables.FirstOrDefault(candidate => candidate.Name == variable)?.DefaultValue;
        var count = pex.StringTable.Count;
        return (type, declared) switch
        {
            ("Int", { Type: Radicle.Interop.PexValueType.Integer } value) => value.Integer,
            ("Float", { Type: Radicle.Interop.PexValueType.Float } value) when float.IsFinite(value.Real) => value.Real,
            ("Bool", { Type: Radicle.Interop.PexValueType.Bool } value) => value.Boolean,
            ("String", { Type: Radicle.Interop.PexValueType.String } value) when value.String >= 0 && value.String < count => Encoding.Latin1.GetString(pex.StringTable[value.String]),
            ("Int", _) => 0,
            ("Float", _) => 0f,
            ("Bool", _) => false,
            _ => string.Empty,
        };
    }
}

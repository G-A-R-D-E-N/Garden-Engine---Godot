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

    private sealed class CaseInsensitivePairComparer : IEqualityComparer<(string, string)>
    {
        public static readonly CaseInsensitivePairComparer Instance = new();
        public bool Equals((string, string) x, (string, string) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Item1, y.Item1) && StringComparer.OrdinalIgnoreCase.Equals(x.Item2, y.Item2);
        public int GetHashCode((string, string) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item1), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Item2));
    }

    private readonly Dictionary<string, string> _parents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Script, string Function), string> _nativeReturnTypes = new(CaseInsensitivePairComparer.Instance);
    private readonly Dictionary<NativeId, bool> _declaredNatives = new();
    private readonly Dictionary<(string Script, string Property), string> _propertyTypes = new(CaseInsensitivePairComparer.Instance);
    private readonly Dictionary<(string Struct, string Member), string> _structMembers = new(CaseInsensitivePairComparer.Instance);
    private readonly Dictionary<string, Dictionary<string, object?>> _structDefaults = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(string Name, string Type, string AutoVariable, object Default)>> _scalarProperties = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Name, string Type, string AutoVariable, object Default)[]> _declaredScalarsCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<(string Script, string Property), string> _autoVariables = new(CaseInsensitivePairComparer.Instance);
    private Action<string>? _ensureMetadata;

    internal void SetLazyLoader(Action<string>? ensureMetadata) => _ensureMetadata = ensureMetadata;

    internal bool ContainsScript(string name) => _parents.ContainsKey(name);

    internal bool TryGetParent(string script, out string? parent) => _parents.TryGetValue(script, out parent);

    internal bool? IsDeclaredGlobal(NativeId native)
    {
        _ensureMetadata?.Invoke(native.Script);
        return _declaredNatives.TryGetValue(native, out var isGlobal) ? isGlobal : null;
    }

    internal List<string> IndexHeader(byte[] bytes)
    {
        using var pex = Radicle.Interop.PexFile.FromBytes(bytes);
        var names = new List<string>(pex.Objects.Count);
        for (var index = 0; index < pex.Objects.Count; ++index)
        {
            var script = Encoding.Latin1.GetString(pex.Objects[index].Name);
            _parents[script] = Encoding.Latin1.GetString(pex.Objects[index].ParentClassName);
            names.Add(script);
        }
        return names;
    }

    internal void RecordParents(byte[] bytes, Action<string>? onStringTableEntry = null)
    {
        using var pex = Radicle.Interop.PexFile.FromBytes(bytes);
        if (onStringTableEntry is not null)
        {
            for (var s = 0; s < pex.StringTable.Count; ++s)
                onStringTableEntry(Encoding.Latin1.GetString(pex.StringTable[s]));
        }
        for (var index = 0; index < pex.Objects.Count; ++index)
        {
            var script = Encoding.Latin1.GetString(pex.Objects[index].Name);
            _parents[script] = Encoding.Latin1.GetString(pex.Objects[index].ParentClassName);
            var code = pex.ReadCode(index);
            RecordNativeReturnTypes(pex, code, script);
            RecordScalarProperties(pex, code, script);
            RecordStructs(pex, code, script);
            RecordProperties(pex, code, script);
        }
    }

    private void RecordStructs(Radicle.Interop.PexFile pex, Radicle.Interop.PexObjectCode code, string script)
    {
        var count = pex.StringTable.Count;
        foreach (var structure in code.Structs)
        {
            if (structure.Name < 0 || structure.Name >= count) continue;
            var prefix = $"{script}#{Encoding.Latin1.GetString(pex.StringTable[structure.Name])}";
            var defaults = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var member in structure.Members)
            {
                if (member.Name < 0 || member.Type < 0 || member.Name >= count || member.Type >= count) continue;
                var name = Encoding.Latin1.GetString(pex.StringTable[member.Name]);
                var type = Encoding.Latin1.GetString(pex.StringTable[member.Type]);
                _structMembers[(prefix, name)] = type;
                defaults[name] = ScalarType(type) is { } scalar ? InitialValue(pex, member.DefaultValue, scalar) : null;
            }
            _structDefaults[prefix] = defaults;
        }
    }

    private void RecordProperties(Radicle.Interop.PexFile pex, Radicle.Interop.PexObjectCode code, string script)
    {
        var count = pex.StringTable.Count;
        foreach (var property in code.Properties)
        {
            if (property.Name < 0 || property.Type < 0 || property.Name >= count || property.Type >= count) continue;
            var key = (script, Encoding.Latin1.GetString(pex.StringTable[property.Name]));
            _propertyTypes[key] = Encoding.Latin1.GetString(pex.StringTable[property.Type]);
            if (property.AutoVarName >= 0 && property.AutoVarName < count && pex.StringTable[property.AutoVarName].Length > 0)
                _autoVariables[key] = Encoding.Latin1.GetString(pex.StringTable[property.AutoVarName]);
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

    public IReadOnlyDictionary<string, object?>? StructDefaults(string structType)
    {
        var hash = structType.IndexOf('#');
        if (hash > 0) _ensureMetadata?.Invoke(structType[..hash]);
        return _structDefaults.GetValueOrDefault(structType);
    }

    public string? StructMemberType(string structType, string member)
    {
        var hash = structType.IndexOf('#');
        if (hash > 0) _ensureMetadata?.Invoke(structType[..hash]);
        return _structMembers.TryGetValue((structType, member), out var declared)
            && (_parents.ContainsKey(declared) || declared.Contains('#')) ? declared : null;
    }

    internal string DeclaredPropertyType(string script, string property)
    {
        var current = script;
        for (var hop = 0; hop < 64 && !string.IsNullOrEmpty(current); ++hop, _parents.TryGetValue(current, out current))
        {
            _ensureMetadata?.Invoke(current);
            if (_propertyTypes.TryGetValue((current, property), out var type)) return type;
        }
        return "";
    }

    internal string? ObjectVariable(string script, string property)
    {
        if (!ContainsScript(DeclaredPropertyType(script, property))) return null;
        var current = script;
        for (var hop = 0; hop < 64 && !string.IsNullOrEmpty(current); ++hop, _parents.TryGetValue(current, out current))
        {
            _ensureMetadata?.Invoke(current);
            if (_autoVariables.TryGetValue((current, property), out var variable)) return variable;
        }
        return null;
    }

    internal string? FindNativeReturnType(string script, string function)
    {
        var current = script;
        for (var depth = 0; depth < MaxParentDepth; ++depth)
        {
            _ensureMetadata?.Invoke(current);
            if (_nativeReturnTypes.TryGetValue((current, function), out var returnType))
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

    internal (string Name, string Type, string AutoVariable, object Default)[] DeclaredScalars(string script)
    {
        if (string.IsNullOrEmpty(script)) return Array.Empty<(string, string, string, object)>();
        if (_declaredScalarsCache.TryGetValue(script, out var cached)) return cached;
        var list = new List<(string Name, string Type, string AutoVariable, object Default)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = script;
        while (!string.IsNullOrEmpty(current) && visited.Add(current))
        {
            _ensureMetadata?.Invoke(current);
            if (_scalarProperties.TryGetValue(current, out var own))
            {
                for (int i = 0; i < own.Count; i++)
                {
                    var property = own[i];
                    if (seen.Add(property.Name)) list.Add(property);
                }
            }
            if (!_parents.TryGetValue(current, out var parent)) break;
            current = parent;
        }
        var result = list.Count == 0 ? Array.Empty<(string, string, string, object)>() : list.ToArray();
        _declaredScalarsCache[script] = result;
        return result;
    }

    internal void ReadEffectiveScalarProperties(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, Action<string, object?> sink)
    {
        var declared = DeclaredScalars(instance.ScriptName);
        if (declared.Length == 0) return;
        var handle = table.HandleOf(instance);
        for (int i = 0; i < declared.Length; i++)
        {
            var (name, type, _, defaultValue) = declared[i];
            object? value = runtime.TryGetProperty(handle, name, out var raw) && Normalize(type, raw) is { } normalized
                ? normalized
                : defaultValue;
            sink(name, value);
        }
    }

    internal IReadOnlyList<HostScalarProperty> ReadScalarProperties(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance)
    {
        var declared = DeclaredScalars(instance.ScriptName);
        if (declared.Length == 0) return Array.Empty<HostScalarProperty>();
        var handle = table.HandleOf(instance);
        var read = new List<HostScalarProperty>(declared.Length);
        for (int i = 0; i < declared.Length; i++)
        {
            var (name, type, _, _) = declared[i];
            if (runtime.TryGetProperty(handle, name, out var raw) && Normalize(type, raw) is { } value)
                read.Add(new HostScalarProperty(name, type, value));
        }
        return read;
    }

    internal IReadOnlyList<HostScalarDeclaration> DeclaredScalarProperties(ScriptInstance instance) =>
        DeclaredScalars(instance.ScriptName).Select(property => new HostScalarDeclaration(property.Name, property.Type, property.Default)).ToArray();

    internal bool TryGetDeclaredScalar(string script, string name, out (string Name, string Type, string AutoVariable, object Default) declared)
    {
        var current = script;
        for (var hop = 0; hop < MaxParentDepth && !string.IsNullOrEmpty(current); ++hop)
        {
            _ensureMetadata?.Invoke(current);
            if (_scalarProperties.TryGetValue(current, out var own))
            {
                for (var i = 0; i < own.Count; i++)
                {
                    if (string.Equals(own[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        declared = own[i];
                        return true;
                    }
                }
            }
            if (!_parents.TryGetValue(current, out var parent)) break;
            current = parent;
        }
        declared = default;
        return false;
    }

    internal bool TryReadScalarProperty(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, string name, out object value)
    {
        value = null!;
        if (!TryGetDeclaredScalar(instance.ScriptName, name, out var declared)) return false;
        var raw = runtime.TryGetProperty(table.HandleOf(instance), name, out var stored) ? stored : declared.Default;
        return Normalize(declared.Type, raw) is { } read && (value = read) is not null;
    }

    internal void WriteScalarProperty(InteropRuntime runtime, HostObjectTable table, ScriptInstance instance, string name, object value, int callbackDepth)
    {
        if (callbackDepth > 0) throw new InvalidOperationException("a property cannot be written inside a native callback");
        if (!TryGetDeclaredScalar(instance.ScriptName, name, out var declared))
            throw new InvalidOperationException($"Scalar property '{name}' was not found on script '{instance.ScriptName}'.");
        runtime.SetVariable(table.HandleOf(instance), declared.AutoVariable, value);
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
            _nativeReturnTypes[(script, name)] = returnType;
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
            var type = ScalarType(Encoding.Latin1.GetString(pex.StringTable[property.Type]));
            var variable = Encoding.Latin1.GetString(pex.StringTable[property.AutoVarName]);
            if (type is null || variable.Length == 0) continue;
            found.Add((Encoding.Latin1.GetString(pex.StringTable[property.Name]), type, variable, InitialValue(pex, code.Variables.FirstOrDefault(candidate => candidate.Name == property.AutoVarName)?.DefaultValue, type)));
        }
        _scalarProperties[script] = found;
        _declaredScalarsCache.Clear();
    }

    private static string? ScalarType(string type) => type.ToLowerInvariant() switch
    {
        "int" => "Int",
        "float" => "Float",
        "bool" => "Bool",
        "string" => "String",
        _ => null,
    };

    private static object InitialValue(Radicle.Interop.PexFile pex, Radicle.Interop.PexValue? declared, string type)
    {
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

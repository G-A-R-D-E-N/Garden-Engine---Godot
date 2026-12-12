using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;
using InteropRuntime = Radicle.Interop.PapyrusRuntime;

namespace OpenCommonwealth.Services.Papyrus.Host;

internal sealed class RadicleEnginePropertyBridge
{
    private readonly InteropRuntime _runtime;
    private readonly HostObjectTable _table;
    private readonly RadiclePexMetadata _metadata;
    private readonly List<ScriptInstance> _instances;
    private readonly Func<InteropObjectRef?, object?> _resolve;
    private readonly Action<string> _setFailure;
    private readonly Action<string> _setAnswer;

    private readonly Dictionary<(string Quest, string Property), (string Variable, object? Value)> _held = new();

    internal RadicleEnginePropertyBridge(
        InteropRuntime runtime,
        HostObjectTable table,
        RadiclePexMetadata metadata,
        List<ScriptInstance> instances,
        Func<InteropObjectRef?, object?> resolve,
        Action<string> setFailure,
        Action<string> setAnswer)
    {
        _runtime = runtime;
        _table = table;
        _metadata = metadata;
        _instances = instances;
        _resolve = resolve;
        _setFailure = setFailure;
        _setAnswer = setAnswer;
    }

    internal (bool Handled, object? Value) ReadEngineProperty(InteropObjectRef target, string name)
    {
        if (EngineScriptHolding(target, name, out var describe) is not { } instance)
        {
            if (UnattachedQuest(target) is { } quest && _held.TryGetValue((quest, name.ToLowerInvariant()), out var held))
                return (true, held.Value);
            _setFailure($"the property {name} was read on {describe} and no attached script declares it");
            return (false, null);
        }
        var handle = _table.HandleOf(instance);
        var value = ReadHeldProperty(instance, handle, name);
        _setAnswer($"property {name} on {describe} answered {(value is null ? "None" : "a value")}");
        return (true, value);
    }

    private object? ReadHeldProperty(ScriptInstance instance, ulong handle, string name)
    {
        if (_runtime.TryGetProperty(handle, name, out var bound)) return bound;
        var declared = _metadata.DeclaredScalars(instance.ScriptName)
            .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
        if (declared.Name is null) return null;
        return _runtime.TryGetVariable(handle, declared.AutoVariable, out var stored) && stored is not null ? stored : declared.Default;
    }

    internal bool WriteEngineProperty(InteropObjectRef target, string name, object? value)
    {
        var instance = EngineScriptHolding(target, name, out var describe);
        var quest = instance is null ? UnattachedQuest(target) : null;
        var script = instance?.ScriptName ?? target.Type;
        if (instance is null && (quest is null || _metadata.DeclaredPropertyType(script, name).Length == 0))
        {
            _setFailure($"the property {name} was written on {describe} and no attached script declares it");
            return false;
        }
        if (Writable(script, name, value) is not { } write)
        {
            _setFailure($"the property {name} on {describe} is not a scalar or object auto property the host can write");
            return false;
        }
        if (instance is null) _held[(quest!, name.ToLowerInvariant())] = write;
        else _runtime.SetVariable(_table.HandleOf(instance), write.Variable, write.Value);
        return true;
    }

    internal void ApplyHeld(ScriptInstance instance)
    {
        if (instance.Owner is not { Kind: PapyrusOwnerKind.Form } owner) return;
        var quest = owner.BaseFormKey.ToLowerInvariant();
        foreach (var (key, write) in _held.Where(entry => entry.Key.Quest == quest
            && _metadata.DeclaredPropertyType(instance.ScriptName, entry.Key.Property).Length > 0).ToArray())
        {
            _runtime.SetVariable(_table.HandleOf(instance), write.Variable, write.Value);
            _held.Remove(key);
        }
    }

    private string? UnattachedQuest(InteropObjectRef target) =>
        _resolve(target) is EngineObjectReference engine && _metadata.ScriptInherits(target.Type, "Quest")
            ? engine.Identity.ToLowerInvariant() : null;

    private (string Variable, object? Value)? Writable(string script, string name, object? value)
    {
        var scalar = _metadata.DeclaredScalars(script)
            .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
        if (scalar.Name is not null)
            return RadiclePexMetadata.Normalize(scalar.Type, value) is { } normalized ? (scalar.AutoVariable, normalized) : null;
        return value is null or InteropObjectRef && _metadata.ObjectVariable(script, name) is { } variable ? (variable, value) : null;
    }

    private ScriptInstance? EngineScriptHolding(InteropObjectRef target, string property, out string describe)
    {
        describe = $"handle {target.Handle} of type {target.Type}";
        if (_resolve(target) is not EngineObjectReference engine) return null;
        describe = $"{engine.Identity} ({(target.Type.Length == 0 ? "untyped" : target.Type)})";
        return _instances.FirstOrDefault(candidate => !candidate.Detached && candidate.Owner is { } owner
            && (OwnsReference(owner, engine)
                || string.Equals(owner.BaseFormKey, engine.Identity, StringComparison.OrdinalIgnoreCase))
            && _metadata.DeclaredPropertyType(candidate.ScriptName, property).Length > 0);
    }

    internal ulong? CastEngineHandle(InteropObjectRef target, string targetType)
    {
        switch (_resolve(target))
        {
            case EngineObjectReference engine:
            {
                var held = _instances.FirstOrDefault(candidate => !candidate.Detached
                    && string.Equals(candidate.ScriptName, targetType, StringComparison.OrdinalIgnoreCase)
                    && candidate.Owner is { } owner
                    && (OwnsReference(owner, engine)
                        || owner.Kind == PapyrusOwnerKind.Form && string.Equals(owner.BaseFormKey, engine.Identity, StringComparison.OrdinalIgnoreCase)));
                return held is null ? null : _table.HandleOf(held);
            }
            case ScriptInstance { Owner: { } sourceOwner } source:
            {
                var exact = _instances.FirstOrDefault(candidate => !candidate.Detached
                    && candidate.Owner is { } owner
                    && string.Equals(owner.Key, sourceOwner.Key, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(candidate.ScriptName, targetType, StringComparison.OrdinalIgnoreCase));
                if (exact is not null) return _table.HandleOf(exact);
                if (_metadata.ScriptInherits(source.ScriptName, targetType)) return null;
                var inherited = _instances.FirstOrDefault(candidate => !candidate.Detached
                    && candidate.Owner is { } owner
                    && string.Equals(owner.Key, sourceOwner.Key, StringComparison.OrdinalIgnoreCase)
                    && _metadata.ScriptInherits(candidate.ScriptName, targetType));
                return inherited is null ? null : _table.HandleOf(inherited);
            }
            default:
                return null;
        }
    }

    internal string? TypeOfLookedUp(EngineObjectReference engine, string known)
    {
        var owned = _instances.Where(candidate => !candidate.Detached && candidate.Owner is { } owner
            && (OwnsReference(owner, engine)
                || owner.Kind == PapyrusOwnerKind.Form && string.Equals(owner.BaseFormKey, engine.Identity, StringComparison.OrdinalIgnoreCase))
            && _metadata.ContainsScript(candidate.ScriptName)).Select(candidate => candidate.ScriptName).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return owned.Count switch { 0 => known, 1 => _metadata.ScriptInherits(owned[0], known) ? owned[0] : known, _ => null };
    }

    internal string UntypedHandleNote(EngineObjectReference engine)
    {
        if (engine.ScriptType is not { } known || !_metadata.ContainsScript(known)) return "";
        var names = AttachedScriptNames(engine);
        return names.Count < 2 ? "" : $" (untyped handle: the scripts {string.Join(", ", names)} are attached to it and Radicle cannot call a script function on an untyped handle, so a FunctionNotFound right after this answer is such a call)";
    }

    private List<string> AttachedScriptNames(EngineObjectReference engine) => _instances.Where(candidate => !candidate.Detached && candidate.Owner is { } owner
        && (OwnsReference(owner, engine) || owner.Kind == PapyrusOwnerKind.Form && string.Equals(owner.BaseFormKey, engine.Identity, StringComparison.OrdinalIgnoreCase))
        && _metadata.ContainsScript(candidate.ScriptName)).Select(candidate => candidate.ScriptName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool OwnsReference(PapyrusOwnerId owner, EngineObjectReference engine) =>
        string.Equals(owner.Key, engine.Identity, StringComparison.OrdinalIgnoreCase)
        || owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference
            && string.Equals(owner.Discriminator, HostObjectTable.CanonicalKey(engine), StringComparison.Ordinal);
}

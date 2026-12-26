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
    private readonly Func<InteropObjectRef?, object?> _resolve;
    private readonly Action<string> _setFailure;
    private readonly Action<string> _setAnswer;
    private readonly Action<string>? _onInputLayerReleased;

    private readonly Dictionary<(string Quest, string Property), (string Variable, object? Value)> _held = new();
    private readonly Dictionary<string, List<(int Order, ScriptInstance Instance)>> _byOwnerKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(int Order, ScriptInstance Instance)>> _byBaseFormKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(int Order, ScriptInstance Instance)>> _byDiscriminator = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<(ScriptInstance Instance, string Variable)>> _layerHolders = new(StringComparer.OrdinalIgnoreCase);
    private int _nextOrder;

    internal RadicleEnginePropertyBridge(
        InteropRuntime runtime,
        HostObjectTable table,
        RadiclePexMetadata metadata,
        Func<InteropObjectRef?, object?> resolve,
        Action<string> setFailure,
        Action<string> setAnswer,
        Action<string>? onInputLayerReleased = null)
    {
        _runtime = runtime;
        _table = table;
        _metadata = metadata;
        _resolve = resolve;
        _setFailure = setFailure;
        _setAnswer = setAnswer;
        _onInputLayerReleased = onInputLayerReleased;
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
        if (!_metadata.TryGetDeclaredScalar(instance.ScriptName, name, out var declared)) return null;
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
        if (instance is null)
        {
            _held[(quest!, name.ToLowerInvariant())] = write;
            _setAnswer($"property {name} on {describe} is held until the quest script attaches");
        }
        else
        {
            var handle = _table.HandleOf(instance);
            var releasedLayer = value is null or InteropObjectRef ? TrackInputLayerChange(instance, handle, write.Variable, value) : null;
            _runtime.SetVariable(handle, write.Variable, write.Value);
            if (releasedLayer is not null) _onInputLayerReleased?.Invoke(releasedLayer);
        }
        return true;
    }

    private string? TrackInputLayerChange(ScriptInstance instance, ulong handle, string variable, object? nextValue)
    {
        if (_onInputLayerReleased is null) return null;
        var prevId = _runtime.TryGetVariable(handle, variable, out var previous) ? InputLayerIdOf(previous) : null;
        var nextId = InputLayerIdOf(nextValue);
        if (string.Equals(prevId, nextId, StringComparison.OrdinalIgnoreCase))
        {
            if (nextId is not null) AddLayerHolder(nextId, instance, variable);
            return null;
        }
        if (nextId is not null) AddLayerHolder(nextId, instance, variable);
        if (prevId is null) return null;
        if (!_layerHolders.TryGetValue(prevId, out var holders)) return prevId;
        holders.Remove((instance, variable));
        if (holders.Count > 0) return null;
        _layerHolders.Remove(prevId);
        return prevId;
    }

    private string? InputLayerIdOf(object? raw) =>
        raw is InteropObjectRef reference
        && _resolve(reference) is EngineObjectReference engine
        && engine.Identity.StartsWith("InputEnableLayer:", StringComparison.OrdinalIgnoreCase)
            ? engine.Identity
            : null;

    private void AddLayerHolder(string layerId, ScriptInstance instance, string variable)
    {
        if (!_layerHolders.TryGetValue(layerId, out var holders))
            _layerHolders[layerId] = holders = new HashSet<(ScriptInstance Instance, string Variable)>();
        holders.Add((instance, variable));
    }

    internal void ApplyHeld(ScriptInstance instance)
    {
        if (instance.Owner is not { Kind: PapyrusOwnerKind.Form } owner) return;
        var quest = owner.BaseFormKey.ToLowerInvariant();
        foreach (var (key, write) in _held.Where(entry => entry.Key.Quest == quest
            && _metadata.DeclaredPropertyType(instance.ScriptName, entry.Key.Property).Length > 0).ToArray())
        {
            var handle = _table.HandleOf(instance);
            if (InputLayerIdOf(write.Value) is { } layerId) AddLayerHolder(layerId, instance, write.Variable);
            _runtime.SetVariable(handle, write.Variable, write.Value);
            _held.Remove(key);
        }
    }

    private string? UnattachedQuest(InteropObjectRef target) =>
        _resolve(target) is EngineObjectReference engine && _metadata.ScriptInherits(target.Type, "Quest")
            ? engine.Identity.ToLowerInvariant() : null;

    private (string Variable, object? Value)? Writable(string script, string name, object? value)
    {
        if (_metadata.TryGetDeclaredScalar(script, name, out var scalar))
            return RadiclePexMetadata.Normalize(scalar.Type, value) is { } normalized ? (scalar.AutoVariable, normalized) : null;
        return value is null or InteropObjectRef && _metadata.ObjectVariable(script, name) is { } variable ? (variable, value) : null;
    }

    internal void RegisterInstance(ScriptInstance instance)
    {
        if (instance.Owner is not { } owner) return;
        var entry = (++_nextOrder, instance);
        AddBucket(_byOwnerKey, owner.Key, entry);
        AddBucket(_byBaseFormKey, owner.BaseFormKey, entry);
        if (owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
            AddBucket(_byDiscriminator, owner.Discriminator, entry);
    }

    internal void UnregisterInstance(ScriptInstance instance)
    {
        if (instance.Owner is not { } owner)
        {
            ReleaseHoldersOf(instance);
            return;
        }
        RemoveBucket(_byOwnerKey, owner.Key, instance);
        RemoveBucket(_byBaseFormKey, owner.BaseFormKey, instance);
        if (owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
            RemoveBucket(_byDiscriminator, owner.Discriminator, instance);
        ReleaseHoldersOf(instance);
    }

    private void ReleaseHoldersOf(ScriptInstance instance)
    {
        if (_layerHolders.Count == 0) return;
        List<string>? emptied = null;
        foreach (var (layerId, holders) in _layerHolders)
        {
            holders.RemoveWhere(entry => ReferenceEquals(entry.Instance, instance));
            if (holders.Count == 0) (emptied ??= new List<string>()).Add(layerId);
        }
        if (emptied is null) return;
        for (var i = 0; i < emptied.Count; i++)
        {
            _layerHolders.Remove(emptied[i]);
            _onInputLayerReleased?.Invoke(emptied[i]);
        }
    }

    private static void AddBucket(Dictionary<string, List<(int Order, ScriptInstance Instance)>> map, string key, (int Order, ScriptInstance Instance) entry)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = new List<(int, ScriptInstance)>(1);
        list.Add(entry);
    }

    private static void RemoveBucket(Dictionary<string, List<(int Order, ScriptInstance Instance)>> map, string key, ScriptInstance instance)
    {
        if (!map.TryGetValue(key, out var list)) return;
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(list[i].Instance, instance)) list.RemoveAt(i);
        }
        if (list.Count == 0) map.Remove(key);
    }

    private ScriptInstance? EngineScriptHolding(InteropObjectRef target, string property, out string describe)
    {
        describe = $"handle {target.Handle} of type {target.Type}";
        if (_resolve(target) is not EngineObjectReference engine) return null;
        describe = $"{engine.Identity} ({(target.Type.Length == 0 ? "untyped" : target.Type)})";
        var bestOrder = int.MaxValue;
        ScriptInstance? best = null;
        var canonical = HostObjectTable.CanonicalKey(engine);
        ScanPropertyBucket(_byOwnerKey, engine.Identity, property, ref bestOrder, ref best);
        ScanPropertyBucket(_byDiscriminator, canonical, property, ref bestOrder, ref best);
        ScanPropertyBucket(_byBaseFormKey, engine.Identity, property, ref bestOrder, ref best);
        return best;
    }

    private void ScanPropertyBucket(
        Dictionary<string, List<(int Order, ScriptInstance Instance)>> map,
        string key,
        string property,
        ref int bestOrder,
        ref ScriptInstance? best)
    {
        if (!map.TryGetValue(key, out var list)) return;
        for (var i = 0; i < list.Count; i++)
        {
            var (order, candidate) = list[i];
            if (order >= bestOrder || candidate.Detached) continue;
            if (_metadata.DeclaredPropertyType(candidate.ScriptName, property).Length > 0)
            {
                bestOrder = order;
                best = candidate;
            }
        }
    }

    internal ulong? CastEngineHandle(InteropObjectRef target, string targetType)
    {
        switch (_resolve(target))
        {
            case EngineObjectReference engine:
            {
                var bestOrder = int.MaxValue;
                ScriptInstance? held = null;
                var canonical = HostObjectTable.CanonicalKey(engine);
                ScanCastBucket(_byOwnerKey, engine.Identity, targetType, formOnly: false, ref bestOrder, ref held);
                ScanCastBucket(_byDiscriminator, canonical, targetType, formOnly: false, ref bestOrder, ref held);
                ScanCastBucket(_byBaseFormKey, engine.Identity, targetType, formOnly: true, ref bestOrder, ref held);
                return held is null ? null : _table.HandleOf(held);
            }
            case ScriptInstance { Owner: { } sourceOwner } source:
            {
                if (!_byOwnerKey.TryGetValue(sourceOwner.Key, out var list)) return null;
                for (var i = 0; i < list.Count; i++)
                {
                    var candidate = list[i].Instance;
                    if (!candidate.Detached && string.Equals(candidate.ScriptName, targetType, StringComparison.OrdinalIgnoreCase))
                        return _table.HandleOf(candidate);
                }
                if (_metadata.ScriptInherits(source.ScriptName, targetType)) return null;
                for (var i = 0; i < list.Count; i++)
                {
                    var candidate = list[i].Instance;
                    if (!candidate.Detached && _metadata.ScriptInherits(candidate.ScriptName, targetType))
                        return _table.HandleOf(candidate);
                }
                return null;
            }
            default:
                return null;
        }
    }

    private static void ScanCastBucket(
        Dictionary<string, List<(int Order, ScriptInstance Instance)>> map,
        string key,
        string targetType,
        bool formOnly,
        ref int bestOrder,
        ref ScriptInstance? best)
    {
        if (!map.TryGetValue(key, out var list)) return;
        for (var i = 0; i < list.Count; i++)
        {
            var (order, candidate) = list[i];
            if (order >= bestOrder || candidate.Detached) continue;
            if (formOnly && candidate.Owner?.Kind != PapyrusOwnerKind.Form) continue;
            if (string.Equals(candidate.ScriptName, targetType, StringComparison.OrdinalIgnoreCase))
            {
                bestOrder = order;
                best = candidate;
            }
        }
    }

    internal string? TypeOfLookedUp(EngineObjectReference engine, string known)
    {
        string? first = null;
        var multiple = false;
        var canonical = HostObjectTable.CanonicalKey(engine);
        ScanTypeBucket(_byOwnerKey, engine.Identity, formOnly: false, ref first, ref multiple);
        if (!multiple) ScanTypeBucket(_byDiscriminator, canonical, formOnly: false, ref first, ref multiple);
        if (!multiple) ScanTypeBucket(_byBaseFormKey, engine.Identity, formOnly: true, ref first, ref multiple);
        if (multiple) return null;
        if (first is null) return known;
        return _metadata.ScriptInherits(first, known) ? first : known;
    }

    private void ScanTypeBucket(
        Dictionary<string, List<(int Order, ScriptInstance Instance)>> map,
        string key,
        bool formOnly,
        ref string? first,
        ref bool multiple)
    {
        if (!map.TryGetValue(key, out var list)) return;
        for (var i = 0; i < list.Count; i++)
        {
            var candidate = list[i].Instance;
            if (candidate.Detached) continue;
            if (formOnly && candidate.Owner?.Kind != PapyrusOwnerKind.Form) continue;
            if (!_metadata.ContainsScript(candidate.ScriptName)) continue;
            if (first is null) first = candidate.ScriptName;
            else if (!string.Equals(first, candidate.ScriptName, StringComparison.OrdinalIgnoreCase))
            {
                multiple = true;
                return;
            }
        }
    }

    internal string UntypedHandleNote(EngineObjectReference engine)
    {
        if (engine.ScriptType is not { } known || !_metadata.ContainsScript(known)) return "";
        var names = AttachedScriptNames(engine);
        return names.Count < 2 ? "" : $" (untyped handle: the scripts {string.Join(", ", names)} are attached to it and Radicle cannot call a script function on an untyped handle, so a FunctionNotFound right after this answer is such a call)";
    }

    private List<string> AttachedScriptNames(EngineObjectReference engine)
    {
        var ordered = new List<(int Order, string Name)>();
        var canonical = HostObjectTable.CanonicalKey(engine);
        CollectOrderedScriptNames(_byOwnerKey, engine.Identity, formOnly: false, ordered);
        CollectOrderedScriptNames(_byDiscriminator, canonical, formOnly: false, ordered);
        CollectOrderedScriptNames(_byBaseFormKey, engine.Identity, formOnly: true, ordered);
        ordered.Sort(static (left, right) => left.Order.CompareTo(right.Order));
        var names = new List<string>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var name = ordered[i].Name;
            if (!ContainsIgnoreCase(names, name)) names.Add(name);
        }
        return names;
    }

    private void CollectOrderedScriptNames(
        Dictionary<string, List<(int Order, ScriptInstance Instance)>> map,
        string key,
        bool formOnly,
        List<(int Order, string Name)> ordered)
    {
        if (!map.TryGetValue(key, out var list)) return;
        for (var i = 0; i < list.Count; i++)
        {
            var (order, candidate) = list[i];
            if (candidate.Detached) continue;
            if (formOnly && candidate.Owner?.Kind != PapyrusOwnerKind.Form) continue;
            if (_metadata.ContainsScript(candidate.ScriptName))
                ordered.Add((order, candidate.ScriptName));
        }
    }

    private static bool ContainsIgnoreCase(List<string> names, string candidate)
    {
        for (var i = 0; i < names.Count; i++)
            if (string.Equals(names[i], candidate, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

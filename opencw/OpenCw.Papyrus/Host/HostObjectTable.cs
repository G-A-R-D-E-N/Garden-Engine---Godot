using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using InteropObjectRef = Radicle.Interop.PapyrusObjectRef;

namespace OpenCommonwealth.Services.Papyrus.Host;
public interface IHostTypeMetadata
{
    bool ScriptInherits(string script, string required);
    string? StructMemberType(string structType, string member);
    IReadOnlyDictionary<string, object?>? StructDefaults(string structType) => null;
}

public sealed class HostObjectTable
{
    private const ulong EngineHandleBit = 0x8000000000000000UL;

    private readonly Dictionary<ulong, ScriptInstance> _instances = new();
    private readonly Dictionary<ScriptInstance, ulong> _instanceHandles = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, List<ScriptInstance>> _instancesByDiscriminator = new(StringComparer.Ordinal);
    private readonly List<EngineObjectReference> _engines = new();
    private readonly Dictionary<string, ulong> _engineHandles = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, string> _types = new();

    public IHostTypeMetadata? TypeMetadata { get; set; }

    public void Register(ScriptInstance instance, ulong id)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if ((id & EngineHandleBit) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), "A script instance handle must leave the engine bit clear.");
        }
        if (_instances.ContainsKey(id))
        {
            throw new InvalidOperationException($"Script instance handle {id} is already registered.");
        }
        if (_instanceHandles.ContainsKey(instance))
        {
            throw new InvalidOperationException("The script instance is already registered.");
        }
        _instances.Add(id, instance);
        _instanceHandles.Add(instance, id);
        if (instance.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner)
        {
            if (!_instancesByDiscriminator.TryGetValue(owner.Discriminator, out var list))
                _instancesByDiscriminator[owner.Discriminator] = list = new List<ScriptInstance>(1);
            list.Add(instance);
        }
    }

    public void Unregister(ScriptInstance instance)
    {
        if (!_instanceHandles.Remove(instance, out var id)) return;
        _instances.Remove(id);
        if (instance.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
            && _instancesByDiscriminator.TryGetValue(owner.Discriminator, out var list))
        {
            list.Remove(instance);
            if (list.Count == 0) _instancesByDiscriminator.Remove(owner.Discriminator);
        }
    }

    public bool Contains(ScriptInstance instance) => _instanceHandles.ContainsKey(instance);

    public bool TryGetInstance(ulong id, out ScriptInstance? instance) => _instances.TryGetValue(id, out instance);

    public ulong HandleOf(ScriptInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (_instanceHandles.TryGetValue(instance, out var id))
        {
            return id;
        }
        throw new KeyNotFoundException("The script instance is not registered.");
    }

    public InteropObjectRef Describe(object? reference, string? engineType = null) => reference switch
    {
        ScriptInstance instance => new InteropObjectRef(HandleOf(instance), instance.ScriptName, ""),
        EngineObjectReference engine => DescribeEngine(engine, engineType),
        _ => throw new NotSupportedException($"Papyrus object reference type {reference?.GetType().Name ?? "null"} has no host handle."),
    };

    public object Resolve(InteropObjectRef reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if ((reference.Handle & EngineHandleBit) != 0)
        {
            var index = reference.Handle & ~EngineHandleBit;
            if (index >= 1 && index <= (ulong)_engines.Count)
            {
                return _engines[(int)(index - 1)];
            }
        }
        else if (_instances.TryGetValue(reference.Handle, out var instance))
        {
            return instance;
        }
        throw new KeyNotFoundException($"Papyrus object handle {reference.Handle} is not registered.");
    }

    public bool TryGetEngine(ulong handle, out EngineObjectReference? reference)
    {
        reference = null;
        var index = handle & ~EngineHandleBit;
        if ((handle & EngineHandleBit) == 0 || index < 1 || index > (ulong)_engines.Count) return false;
        reference = _engines[(int)(index - 1)];
        return true;
    }

    public bool ContainsReference(string key, Func<string, bool> isLiveDynamic)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (_engineHandles.TryGetValue(key, out var handle) && TryGetEngine(handle, out var reference)
            && reference?.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
            && owner.Discriminator == key) return owner.Kind != PapyrusOwnerKind.DynamicReference || isLiveDynamic(key);
        if (_instancesByDiscriminator.TryGetValue(key, out var list))
        {
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } scriptOwner
                    && scriptOwner.Discriminator == key)
                    return scriptOwner.Kind != PapyrusOwnerKind.DynamicReference || isLiveDynamic(key);
            }
        }
        return false;
    }

    public ulong HandleOf(EngineObjectReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return Intern(reference);
    }

    public string? KnownType(EngineObjectReference reference) =>
        _engineHandles.TryGetValue(CanonicalKey(reference), out var handle) && _types.TryGetValue(handle, out var type) ? type : null;

    private InteropObjectRef DescribeEngine(EngineObjectReference engine, string? engineType)
    {
        var handle = Intern(engine);
        if (string.IsNullOrEmpty(engineType)) return new InteropObjectRef(handle, "", "");
        if (!_types.TryGetValue(handle, out var known) || TypeMetadata?.ScriptInherits(engineType, known) == true) _types[handle] = known = engineType;
        return new InteropObjectRef(handle, known, "");
    }

    internal static string CanonicalKey(EngineObjectReference reference) =>
        reference.Owner is { Kind: PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference } owner
            && MatchesReferenceOwnerKey(reference.Identity, owner)
            ? owner.Discriminator
            : reference.Identity;

    private static bool MatchesReferenceOwnerKey(string identity, PapyrusOwnerId owner)
    {
        var prefix = owner.Kind == PapyrusOwnerKind.PlacedReference ? "placed:" : "dynamic:";
        var formOffset = prefix.Length;
        var hashOffset = formOffset + owner.BaseFormKey.Length;
        if (identity.Length != hashOffset + 1 + owner.Discriminator.Length || identity[hashOffset] != '#') return false;
        return identity.StartsWith(prefix, StringComparison.Ordinal)
            && identity.AsSpan(formOffset, owner.BaseFormKey.Length).Equals(owner.BaseFormKey.AsSpan(), StringComparison.Ordinal)
            && identity.AsSpan(hashOffset + 1).Equals(owner.Discriminator.AsSpan(), StringComparison.Ordinal);
    }

    private ulong Intern(EngineObjectReference reference)
    {
        var key = CanonicalKey(reference);
        if (_engineHandles.TryGetValue(key, out var handle))
        {
            var index = (int)(handle & ~EngineHandleBit) - 1;
            if (reference.Owner is not null && _engines[index].Owner is null)
                _engines[index] = reference with { ScriptType = reference.ScriptType ?? _engines[index].ScriptType };
            else if (_engines[index].ScriptType is null && reference.ScriptType is not null)
                _engines[index] = _engines[index] with { ScriptType = reference.ScriptType };
            return handle;
        }
        _engines.Add(reference);
        handle = EngineHandleBit | (ulong)(uint)_engines.Count;
        _engineHandles.Add(key, handle);
        return handle;
    }
}



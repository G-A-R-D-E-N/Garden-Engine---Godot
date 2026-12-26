namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed record EngineEvent(string Name, IReadOnlyList<PapyrusValue> Arguments, PapyrusOwnerId? Target = null);

public enum EventDelivery
{
    Delivered,

    Refused,

    SkippedParked,

    NoHandler,

    UnknownOwner,
    Pending,
}

public sealed record EventOutcome(PapyrusOwnerId Owner, EventDelivery Result, string? Reason);

public sealed record EventBatch(
    string Name,
    IReadOnlyList<EventOutcome> Outcomes,
    int Delivered,
    int Refused,
    int SkippedParked,
    int NoHandler,
    int UnknownOwner,
    int Pending = 0);

public sealed class PapyrusEventBridge
{
    public const string KeyPrefix = "event.";
    private static readonly string[] RemoteSenderTypes = { "Actor", "ObjectReference", "Quest", "Terminal", "Location", "Form", "ReferenceAlias", "LocationAlias", "ScriptObject" };

    private readonly IScriptHost _host;
    private const int MaxDepth = 8;
    private int _depth;
    private readonly Dictionary<PapyrusOwnerId, List<ScriptInstance>> _instances = new();
    private readonly Dictionary<string, List<PapyrusOwnerId>> _byRefKey = new(StringComparer.Ordinal);
    private readonly HashSet<PapyrusOwnerId> _parked = new();

    public PapyrusEventBridge(IScriptHost host, EvidenceGate gate)
    {
        _host = host;
    }

    public EventRegistrations? RemoteEventRegistrations { get; set; }

    public int Delivered { get; private set; }

    public int Refused { get; private set; }

    public int SkippedParked { get; private set; }

    public int NoHandler { get; private set; }

    public int UnknownOwner { get; private set; }

    public int Pending { get; private set; }

    public int RegisteredOwners => _instances.Count;

    public void Register(PapyrusOwnerId owner, ScriptInstance instance)
    {
        if (!_instances.TryGetValue(owner, out var instances))
        {
            _instances[owner] = instances = new List<ScriptInstance>();
            IndexReferenceOwner(owner);
        }
        if (!instances.Contains(instance)) instances.Add(instance);
        _parked.Remove(owner);
    }

    public void Unregister(PapyrusOwnerId owner, ScriptInstance instance)
    {
        if (!_instances.TryGetValue(owner, out var instances) || !instances.Remove(instance)) return;
        if (instances.Count == 0)
        {
            _instances.Remove(owner);
            RemoveReferenceOwner(owner);
        }
    }

    public bool IsRegistered(PapyrusOwnerId owner) => _instances.ContainsKey(owner);

    public bool TryFindReference(string refKey, out PapyrusOwnerId owner)
    {
        if (refKey is not null && _byRefKey.TryGetValue(refKey, out var owners) && owners.Count > 0)
        {
            owner = owners[0];
            return true;
        }
        owner = default;
        return false;
    }

    private static bool IsReferenceOwner(PapyrusOwnerId owner) =>
        owner.Kind is PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference
        && owner.Discriminator is not null;

    private void IndexReferenceOwner(PapyrusOwnerId owner)
    {
        if (!IsReferenceOwner(owner)) return;
        var key = owner.Discriminator!;
        if (!_byRefKey.TryGetValue(key, out var owners))
            _byRefKey[key] = owners = new List<PapyrusOwnerId>(1);
        if (!owners.Contains(owner)) owners.Add(owner);
    }

    private void RemoveReferenceOwner(PapyrusOwnerId owner)
    {
        if (!IsReferenceOwner(owner)) return;
        var key = owner.Discriminator!;
        if (_byRefKey.TryGetValue(key, out var owners) && owners.Remove(owner) && owners.Count == 0)
            _byRefKey.Remove(key);
    }

    public void Park(PapyrusOwnerId owner) => _parked.Add(owner);

    public void Unpark(PapyrusOwnerId owner) => _parked.Remove(owner);

    public EventBatch Send(EngineEvent engineEvent)
    {
        if (_depth >= MaxDepth)
        {
            Refused++;
            var target = engineEvent.Target is { } owner ? new[] { new EventOutcome(owner, EventDelivery.Refused, "event delivery nested too deeply") }
                : Array.Empty<EventOutcome>();
            return new EventBatch(engineEvent.Name, target, 0, target.Length, 0, 0, 0, 0);
        }
        _depth++;
        try { return Deliver(engineEvent); }
        finally { _depth--; }
    }

    public EventDelivery SendRemote(ScriptInstance instance, string handler, PapyrusValue[] arguments)
    {
        if (instance.Detached || IsInstanceParked(instance))
        {
            SkippedParked++;
            return EventDelivery.SkippedParked;
        }
        if (_depth >= MaxDepth)
        {
            Refused++;
            return EventDelivery.Refused;
        }
        _depth++;
        try
        {
            var result = _host.RunEvent(instance, handler, arguments);
            if (result.Reason == VmStopReason.Waiting)
            {
                Pending++;
                return EventDelivery.Pending;
            }
            if (result.Completed)
            {
                Delivered++;
                return EventDelivery.Delivered;
            }
            Refused++;
            return EventDelivery.Refused;
        }
        finally { _depth--; }
    }

    private bool IsInstanceParked(ScriptInstance instance)
    {
        if (_parked.Count == 0) return false;
        foreach (var owner in _parked)
            if (_instances.TryGetValue(owner, out var held) && held.Contains(instance))
                return true;
        return false;
    }

    private struct BatchCounts
    {
        public int Delivered;
        public int Refused;
        public int SkippedParked;
        public int NoHandler;
        public int UnknownOwner;
        public int Pending;
    }

    private EventBatch Deliver(EngineEvent engineEvent)
    {
        var handler = PapyrusEventContract.HandlerName(engineEvent.Name);
        var args = engineEvent.Arguments as PapyrusValue[]
            ?? (engineEvent.Arguments.Count == 0 ? Array.Empty<PapyrusValue>() : engineEvent.Arguments.ToArray());

        var outcomes = new List<EventOutcome>(engineEvent.Target.HasValue ? 1 : _instances.Count);
        var counts = new BatchCounts();

        if (engineEvent.Target is { } target)
        {
            DeliverToOwner(target, handler, args, outcomes, ref counts);
            DeliverRemoteListeners(target, engineEvent.Name, args, outcomes, ref counts);
        }
        else if (_instances.Count > 0)
        {
            var owners = new PapyrusOwnerId[_instances.Count];
            _instances.Keys.CopyTo(owners, 0);
            Array.Sort(owners, static (a, b) => string.CompareOrdinal(a.Key, b.Key));
            for (var i = 0; i < owners.Length; i++)
                DeliverToOwner(owners[i], handler, args, outcomes, ref counts);
        }

        return new EventBatch(engineEvent.Name, outcomes, counts.Delivered, counts.Refused, counts.SkippedParked,
            counts.NoHandler, counts.UnknownOwner, counts.Pending);
    }

    private void DeliverToOwner(
        PapyrusOwnerId owner,
        string handler,
        PapyrusValue[] args,
        List<EventOutcome> outcomes,
        ref BatchCounts counts)
    {
        if (!_instances.TryGetValue(owner, out var instances) || instances.Count == 0)
        {
            DeliverToInstance(owner, null, handler, args, outcomes, ref counts);
            return;
        }
        if (instances.Count == 1)
        {
            DeliverToInstance(owner, instances[0], handler, args, outcomes, ref counts);
            return;
        }
        var snapshot = instances.ToArray();
        for (var i = 0; i < snapshot.Length; i++)
            DeliverToInstance(owner, snapshot[i], handler, args, outcomes, ref counts);
    }

    private void DeliverToInstance(
        PapyrusOwnerId owner,
        ScriptInstance? instance,
        string handler,
        PapyrusValue[] args,
        List<EventOutcome> outcomes,
        ref BatchCounts counts)
    {
        if (_parked.Contains(owner) || instance?.Detached == true)
        {
            SkippedParked++;
            counts.SkippedParked++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.SkippedParked,
                "the owner is parked, so its cell is not attached"));
            return;
        }
        if (instance is null)
        {
            UnknownOwner++;
            counts.UnknownOwner++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.UnknownOwner, "no instance is registered for this owner"));
            return;
        }
        if (!instance.DefinesFunction(handler))
        {
            NoHandler++;
            counts.NoHandler++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.NoHandler,
                $"the script {instance.ScriptName} does not declare {handler}"));
            return;
        }

        var result = _host.RunEvent(instance, handler, args);
        if (result.Reason == VmStopReason.Waiting)
        {
            Pending++;
            counts.Pending++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.Pending,
                $"{handler} latent wait: {result.Message}"));
            return;
        }
        if (result.Completed)
        {
            Delivered++;
            counts.Delivered++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.Delivered, null));
        }
        else
        {
            Refused++;
            counts.Refused++;
            outcomes.Add(new EventOutcome(owner, EventDelivery.Refused, result.Message ?? result.Reason.ToString()));
        }
    }

    internal List<EventOutcome> DeliverRemote(string eventName, PapyrusOwnerId sender, PapyrusValue[] args)
    {
        var outcomes = new List<EventOutcome>();
        var counts = new BatchCounts();
        DeliverRemoteListeners(sender, eventName, args, outcomes, ref counts);
        return outcomes;
    }

    private void DeliverRemoteListeners(
        PapyrusOwnerId sender,
        string eventName,
        PapyrusValue[] args,
        List<EventOutcome> outcomes,
        ref BatchCounts counts)
    {
        if (RemoteEventRegistrations is not { } registrations || string.IsNullOrWhiteSpace(eventName)) return;
        var senderKey = sender.Kind == PapyrusOwnerKind.Form ? sender.BaseFormKey : sender.Discriminator;
        if (string.IsNullOrWhiteSpace(senderKey)) return;
        List<string>? extraTypes = null;
        if (_instances.TryGetValue(sender, out var senderInstances))
        {
            for (var i = 0; i < senderInstances.Count; i++)
            {
                var name = senderInstances[i].ScriptName;
                if (Array.IndexOf(RemoteSenderTypes, name) < 0) (extraTypes ??= new List<string>()).Add(name);
            }
        }
        HashSet<ScriptInstance>? dispatched = null;
        foreach (var (receiver, _, filter) in registrations.Of("RemoteEvent"))
        {
            var bar = filter.LastIndexOf('|');
            if (bar < 0 || !string.Equals(filter[(bar + 1)..], eventName, StringComparison.OrdinalIgnoreCase)
                || !FormKeyComparer.Instance.Equals(ScriptEventNativeAdapters.InventoryFilterKey(filter[..bar]), senderKey)
                || !_host.HasInstance(receiver)
                || !(dispatched ??= new(ReferenceEqualityComparer.Instance)).Add(receiver))
                continue;
            foreach (var type in RemoteSenderTypes)
                DispatchRemoteType(receiver, sender, type, eventName, args, outcomes, ref counts);
            if (extraTypes is not null)
                for (var i = 0; i < extraTypes.Count; i++)
                    DispatchRemoteType(receiver, sender, extraTypes[i], eventName, args, outcomes, ref counts);
        }
    }

    private void DispatchRemoteType(
        ScriptInstance receiver,
        PapyrusOwnerId sender,
        string type,
        string eventName,
        PapyrusValue[] args,
        List<EventOutcome> outcomes,
        ref BatchCounts counts)
    {
        var handler = PapyrusEventContract.HandlerName($"{type}.{eventName}");
        if (!receiver.DefinesFunction(handler)) return;
        var remoteArgs = new PapyrusValue[args.Length + 1];
        remoteArgs[0] = PapyrusValue.FromObject(new EngineObjectReference(sender) { ScriptType = type });
        Array.Copy(args, 0, remoteArgs, 1, args.Length);
        var result = SendRemote(receiver, handler, remoteArgs);
        if (result == EventDelivery.Delivered) counts.Delivered++;
        else if (result == EventDelivery.Pending) counts.Pending++;
        else if (result == EventDelivery.SkippedParked) counts.SkippedParked++;
        else if (result == EventDelivery.Refused) counts.Refused++;
        outcomes.Add(new EventOutcome(receiver.Owner ?? sender, result, result == EventDelivery.Delivered ? null : handler));
    }
}
}

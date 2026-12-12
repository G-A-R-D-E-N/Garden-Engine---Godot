namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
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

    private readonly IScriptHost _host;
    private const int MaxDepth = 8;
    private int _depth;
    private readonly Dictionary<PapyrusOwnerId, List<ScriptInstance>> _instances = new();
    private readonly HashSet<PapyrusOwnerId> _parked = new();

    public PapyrusEventBridge(IScriptHost host, EvidenceGate gate)
    {
        _host = host;
    }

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
            _instances[owner] = instances = new List<ScriptInstance>();
        if (!instances.Contains(instance)) instances.Add(instance);
        _parked.Remove(owner);
    }

    public void Unregister(PapyrusOwnerId owner, ScriptInstance instance)
    {
        if (!_instances.TryGetValue(owner, out var instances) || !instances.Remove(instance)) return;
        if (instances.Count == 0) _instances.Remove(owner);
    }

    public bool IsRegistered(PapyrusOwnerId owner) => _instances.ContainsKey(owner);

    public bool TryFindReference(string refKey, out PapyrusOwnerId owner)
    {
        foreach (var candidate in _instances.Keys)
        {
            if (candidate.Kind is not (PapyrusOwnerKind.PlacedReference or PapyrusOwnerKind.DynamicReference)
                || candidate.Discriminator != refKey) continue;
            owner = candidate;
            return true;
        }
        owner = default;
        return false;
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

    public void SendRemote(ScriptInstance instance, string handler, PapyrusValue[] arguments)
    {
        if (instance.Detached || _parked.Any(owner => _instances.TryGetValue(owner, out var held) && held.Contains(instance)))
        {
            SkippedParked++;
            return;
        }
        if (_depth >= MaxDepth)
        {
            Refused++;
            return;
        }
        _depth++;
        try
        {
            var result = _host.RunEvent(instance, handler, arguments);
            if (result.Reason == VmStopReason.Waiting) Pending++;
            else if (result.Completed) Delivered++;
            else Refused++;
        }
        finally { _depth--; }
    }

    private EventBatch Deliver(EngineEvent engineEvent)
    {
        var owners = engineEvent.Target is { } target
            ? new[] { target }
            : _instances.Keys.OrderBy(owner => owner.Key, StringComparer.Ordinal).ToArray();

        var outcomes = new List<EventOutcome>(owners.Length);
        foreach (var owner in owners)
        {
            IEnumerable<ScriptInstance?> recipients = _instances.TryGetValue(owner, out var instances)
                ? instances.ToArray() : new ScriptInstance?[] { null };
            foreach (var instance in recipients)
            {
                if (_parked.Contains(owner) || instance?.Detached == true)
                {
                    SkippedParked++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.SkippedParked,
                        "the owner is parked, so its cell is not attached"));
                    continue;
                }
                if (instance is null)
                {
                    UnknownOwner++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.UnknownOwner, "no instance is registered for this owner"));
                    continue;
                }
                var handler = PapyrusEventContract.HandlerName(engineEvent.Name);
                if (!instance.DefinesFunction(handler))
                {
                    NoHandler++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.NoHandler,
                        $"the script {instance.ScriptName} does not declare {handler}"));
                    continue;
                }

                var result = _host.RunEvent(instance, handler, engineEvent.Arguments.ToArray());
                if (result.Reason == VmStopReason.Waiting)
                {
                    Pending++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.Pending,
                        $"{handler} latent wait: {result.Message}"));
                    continue;
                }
                if (result.Completed)
                {
                    Delivered++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.Delivered, null));
                }
                else
                {
                    Refused++;
                    outcomes.Add(new EventOutcome(owner, EventDelivery.Refused, result.Message ?? result.Reason.ToString()));
                }
            }
        }

        return new EventBatch(engineEvent.Name, outcomes, outcomes.Count(outcome => outcome.Result == EventDelivery.Delivered),
            outcomes.Count(outcome => outcome.Result == EventDelivery.Refused),
            outcomes.Count(outcome => outcome.Result == EventDelivery.SkippedParked),
            outcomes.Count(outcome => outcome.Result == EventDelivery.NoHandler),
            outcomes.Count(outcome => outcome.Result == EventDelivery.UnknownOwner),
            outcomes.Count(outcome => outcome.Result == EventDelivery.Pending));
    }
}
}

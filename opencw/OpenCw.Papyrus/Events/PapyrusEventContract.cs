namespace OpenCommonwealth.Services.Papyrus.Events
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum EventSupportState
{
    Supported,

    Approximated,

    Blocked,

    NotEmitted,
}

public sealed record EventEmitter(string Name, string Family, string FamilyKey);

public sealed record EventSupport(string Name, string? FamilyKey, EventSupportState State, string Reason)
{
    public bool Deliverable => State == EventSupportState.Supported || State == EventSupportState.Approximated;
}

public static class PapyrusEventContract
{
    public const string KeyPrefix = "event.";

    public static IReadOnlyList<EventEmitter> Emitters { get; } = new[]
    {
        new EventEmitter("OnActivate", "reference activation", "vm.session.activation_routing"),
        new EventEmitter("OnInit", "script lifecycle", EvidenceKeys.OnInitBarrier),
        new EventEmitter("OnTriggerEnter", "reference trigger", "event.engine_bridge"),
        new EventEmitter("OnTriggerLeave", "reference trigger", "event.engine_bridge"),
        new EventEmitter("OnLoad", "reference lifecycle", "event.reference.lifecycle"),
        new EventEmitter("OnCellLoad", "reference lifecycle", "event.reference.lifecycle"),
        new EventEmitter("OnCellAttach", "reference lifecycle", "event.reference.lifecycle"),
        new EventEmitter("OnCellDetach", "reference lifecycle", "event.reference.lifecycle"),
        new EventEmitter("OnUnload", "reference unload", "event.reference.unloaded"),
        new EventEmitter("OnDying", "actor death", "event.actor.direct_owner"),
        new EventEmitter("OnDeath", "actor death", "event.actor.direct_owner"),
        new EventEmitter("OnHit", "reference hit", "event.reference.hit"),
        new EventEmitter("Quest.OnStageSet", "quest alias stage event", "quest.alias.runtime"),
    };

    public static IReadOnlyList<EventSupport> Classify(EvidenceRegistry registry)
    {
        if (registry is null)
        {
            throw new ArgumentNullException(nameof(registry));
        }
        return Emitters
            .OrderBy(emitter => emitter.Name, StringComparer.Ordinal)
            .Select(emitter => Evaluate(emitter, registry))
            .ToList();
    }

    public static EventSupport Classify(string name, EvidenceRegistry registry)
    {
        if (registry is null)
        {
            throw new ArgumentNullException(nameof(registry));
        }
        var emitter = Emitters.FirstOrDefault(entry => Handles(entry.Name, name));
        return emitter is null
            ? new EventSupport(name, null, EventSupportState.NotEmitted,
                "Garden constructs no fixed emitter for this name, so no Garden system can emit it")
            : Evaluate(emitter, registry);
    }

    public static string HandlerName(string eventName)
    {
        var dot = eventName.IndexOf('.');
        return dot < 0 ? eventName : $"::remote_{eventName[..dot]}_{eventName[(dot + 1)..]}";
    }

    public static bool Handles(string eventName, string handler) =>
        string.Equals(HandlerName(eventName), handler, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlySet<string> Deliverable(EvidenceRegistry registry) =>
        Classify(registry)
            .Where(support => support.Deliverable)
            .Select(support => support.Name)
            .ToHashSet(StringComparer.Ordinal);

    private static EventSupport Evaluate(EventEmitter emitter, EvidenceRegistry registry)
    {
        var family = Allowance(registry, emitter.FamilyKey);
        var own = Allowance(registry, KeyPrefix + emitter.Name);
        var state = family == EventSupportState.Blocked || own == EventSupportState.Blocked
            ? EventSupportState.Blocked
            : family == EventSupportState.Approximated || own == EventSupportState.Approximated
                ? EventSupportState.Approximated
                : EventSupportState.Supported;
        return new EventSupport(emitter.Name, emitter.FamilyKey, state,
            $"{emitter.Name} needs {emitter.FamilyKey} and {KeyPrefix}{emitter.Name}; the family key is {Describe(registry, emitter.FamilyKey)} and the event key is {Describe(registry, KeyPrefix + emitter.Name)}");
    }

    private static EventSupportState Allowance(EvidenceRegistry registry, string key)
    {
        if (!registry.TryStatus(key, out var status))
        {
            return EventSupportState.Blocked;
        }
        return status switch
        {
            EvidenceStatus.Proven => EventSupportState.Supported,
            EvidenceStatus.EnginePolicy => EventSupportState.Supported,
            EvidenceStatus.Approximated => EventSupportState.Approximated,
            _ => EventSupportState.Blocked,
        };
    }

    private static string Describe(EvidenceRegistry registry, string key) =>
        registry.TryStatus(key, out var status) ? status.ToString() : "absent, which fails closed";
}
}

namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ActorDeathEvents
{
    public const string Dying = "OnDying";
    public const string Death = "OnDeath";

    private readonly ActorEventFamilies _families;

    public ActorDeathEvents(ActorEventFamilies families) => _families = families;

    public IReadOnlyList<ActorEventReport> Died(PapyrusOwnerId dead, PapyrusOwnerId? killer)
    {
        var arguments = new[] { killer is { } who ? PapyrusValue.FromObject(new EngineObjectReference(who)) : PapyrusValue.None };
        return new[]
        {
            _families.Deliver(dead, new ActorEvent(Dying, ActorEventPath.DirectOwner, null, arguments)),
            _families.Deliver(dead, new ActorEvent(Death, ActorEventPath.DirectOwner, null, arguments)),
        };
    }
}

public sealed class ActorCombatStateEvents
{
    public const string Changed = "OnCombatStateChanged";

    private readonly ActorEventFamilies _families;

    public ActorCombatStateEvents(ActorEventFamilies families) => _families = families;

    public ActorEventReport? Relay(PapyrusOwnerId? actor, string? target, int state, System.Func<string, PapyrusOwnerId?> ownerOf) =>
        actor is { } fighter ? Send(fighter, target is null ? null : ownerOf(target), state) : null;

    public ActorEventReport Send(PapyrusOwnerId actor, PapyrusOwnerId? target, int state)
    {
        var arguments = new[]
        {
            target is { } who ? PapyrusValue.FromObject(new EngineObjectReference(who)) : PapyrusValue.None,
            PapyrusValue.FromInt(state),
        };
        return _families.Deliver(actor, new ActorEvent(Changed, ActorEventPath.DirectOwner, null, arguments));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public enum ActorEventPath
{
    DirectOwner,

    RegistrationRequired,
}

public sealed record ActorEvent(string Name, ActorEventPath Path, string? Filter, IReadOnlyList<PapyrusValue> Arguments);

public enum ActorEventState
{
    Delivered,

    Refused,

    FilteredOut,
}

public sealed record ActorEventOutcome(
    PapyrusOwnerId Owner,
    string Name,
    ActorEventPath Path,
    ActorEventState State,
    string Reason);

public sealed record ActorEventReport(IReadOnlyList<ActorEventOutcome> Outcomes, int Delivered, int Refused, int Filtered)
{
    public string ToReport()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"events={Outcomes.Count} delivered={Delivered} refused={Refused} filtered={Filtered}\n");
        foreach (var outcome in Outcomes)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"  {outcome.Owner.Key} {outcome.Name} {outcome.Path.ToString().ToLowerInvariant()} {outcome.State.ToString().ToLowerInvariant()} {outcome.Reason}\n");
        }
        return text.ToString();
    }

    public string Digest() => Sha256Hex.OfText(ToReport());
}

public sealed class ActorEventFamilies
{
    public const string DirectKey = "event.actor.direct_owner";
    public const string RegisteredKey = "event.actor.registration_required";

    private readonly PapyrusEventBridge _bridge;
    private readonly ScriptRegistrationRegistry _registrations;
    private readonly EvidenceGate _gate;
    private readonly Dictionary<(PapyrusOwnerId Owner, string Name), string> _filters = new();
    private readonly Func<string, PapyrusOwnerId, PapyrusValue[], EventBatch>? _sendDirect;

    public ActorEventFamilies(
        PapyrusEventBridge bridge,
        ScriptRegistrationRegistry registrations,
        EvidenceGate gate,
        Func<string, PapyrusOwnerId, PapyrusValue[], EventBatch>? sendDirect = null)
    {
        _bridge = bridge;
        _sendDirect = sendDirect;
        _registrations = registrations;
        _gate = gate;
    }

    public int Delivered { get; private set; }

    public int Refused { get; private set; }

    public int Filtered { get; private set; }

    public void SetFilter(PapyrusOwnerId owner, string eventName, string filter) =>
        _filters[(owner, eventName)] = filter;

    public ActorEventReport Deliver(PapyrusOwnerId owner, ActorEvent actorEvent)
    {
        var key = actorEvent.Path == ActorEventPath.DirectOwner ? DirectKey : RegisteredKey;
        if (!_gate.Gate(key).Allowed)
        {
            Refused++;
            return new ActorEventReport(new[]
            {
                new ActorEventOutcome(owner, actorEvent.Name, actorEvent.Path, ActorEventState.Refused,
                    $"the {actorEvent.Path} route is not proven, so nothing was delivered"),
            }, 0, 1, 0);
        }

        if (actorEvent.Path == ActorEventPath.DirectOwner)
        {
            return Send(owner, actorEvent, "the owner event was delivered directly");
        }

        var registration = _registrations.MatchCustomEvent(actorEvent.Name)
            .FirstOrDefault(entry => entry.Owner == owner);
        if (registration is null)
        {
            Refused++;
            return new ActorEventReport(new[]
            {
                new ActorEventOutcome(owner, actorEvent.Name, actorEvent.Path, ActorEventState.Refused,
                    "the owner did not register for this event, so it was not delivered"),
            }, 0, 1, 0);
        }

        if (_filters.TryGetValue((owner, actorEvent.Name), out var registeredFilter)
            && !string.Equals(registeredFilter, actorEvent.Filter ?? "", StringComparison.Ordinal))
        {
            Filtered++;
            return new ActorEventReport(new[]
            {
                new ActorEventOutcome(owner, actorEvent.Name, actorEvent.Path, ActorEventState.FilteredOut,
                    $"the registration's filter {registeredFilter} does not match {actorEvent.Filter}"),
            }, 0, 0, 1);
        }

        return Send(owner, actorEvent, "the registered owner received the event");
    }

    private ActorEventReport Send(PapyrusOwnerId owner, ActorEvent actorEvent, string reason)
    {
        var batch = actorEvent.Path == ActorEventPath.DirectOwner && _sendDirect is not null
            ? _sendDirect(actorEvent.Name, owner, actorEvent.Arguments.ToArray())
            : _bridge.Send(new EngineEvent(actorEvent.Name, actorEvent.Arguments, owner));
        if (batch.Delivered > 0)
        {
            Delivered++;
            return new ActorEventReport(new[]
            {
                new ActorEventOutcome(owner, actorEvent.Name, actorEvent.Path, ActorEventState.Delivered, reason),
            }, 1, 0, 0);
        }

        Refused++;
        return new ActorEventReport(new[]
        {
            new ActorEventOutcome(owner, actorEvent.Name, actorEvent.Path, ActorEventState.Refused,
                batch.Outcomes.FirstOrDefault()?.Reason ?? batch.Outcomes.FirstOrDefault()?.Result.ToString() ?? "the event was not delivered"),
        }, 0, 1, 0);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Linq;

public static class CompanionNpcScript
{
    public const string ScriptName = "CompanionActorScript";

    public static bool IsPossibleCompanion(IReadOnlyList<ScriptAttachment> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        return scripts.Any(item => string.Equals(item.Name, ScriptName, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsPossibleCompanion(IReadOnlyList<ScriptAttachment> scripts, Func<IReadOnlyList<string>> baseNames)
    {
        ArgumentNullException.ThrowIfNull(baseNames);
        return IsPossibleCompanion(scripts) || baseNames().Any(name => string.Equals(name, ScriptName, StringComparison.OrdinalIgnoreCase));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Actors
{
using System;
using System.Collections.Generic;
using System.Linq;

public sealed record WorkshopNpcFacts(bool HasScript, bool Commandable);

public static class WorkshopNpcScript
{
    public const string ScriptName = "WorkshopNPCScript";
    public const string CommandableProperty = "bCommandable";

    public static WorkshopNpcFacts Read(IReadOnlyList<ScriptAttachment> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        var script = scripts.FirstOrDefault(item => string.Equals(item.Name, ScriptName, StringComparison.OrdinalIgnoreCase));
        if (script is null) return new WorkshopNpcFacts(false, false);
        var flag = script.Values.FirstOrDefault(value => string.Equals(value.Name, CommandableProperty, StringComparison.OrdinalIgnoreCase));
        var commandable = flag is { Kind: ScriptValueKind.Bool, Value: { } text } && bool.TryParse(text, out var on) && on;
        return new WorkshopNpcFacts(true, commandable);
    }
}
}

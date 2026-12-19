using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed record ActorPresentation(
    string? AnimArchetype = null,
    string? FaceArchetype = null,
    string? AnimFlavor = null,
    string? InteractionTarget = null);

public delegate ActorPresentation ActorPresentationChange(ActorPresentation current);

public interface IActorPresentationHost
{
    bool ChangeAnimArchetype(string actor, string? archetypeKeyword);
    bool ChangeAnimFaceArchetype(string actor, string? archetypeKeyword);
    bool ChangeAnimFlavor(string actor, string? flavorKeyword);
    bool SnapIntoInteraction(string actor, string target);
    bool SetOutfit(string actor, string? outfit, bool sleepOutfit);
    bool SendAnimationEvent(string actor, string eventName) => false;
    bool SetAnimationVariableFloat(string actor, string name, double value) => false;
    bool SetAnimationVariableInt(string actor, string name, int value) => false;
    bool SetAnimationVariableBool(string actor, string name, bool value) => false;
    bool TryGetAnimationVariable(string actor, string name, out double value)
    {
        value = 0;
        return false;
    }
    string? ActiveBehaviourClip(string actor) => null;
}

public sealed class ActorPresentationStore
{
    private readonly ConcurrentDictionary<string, ActorPresentation> _byActor = new(StringComparer.OrdinalIgnoreCase);

    public ActorPresentation Get(string actor) =>
        _byActor.TryGetValue(actor, out var state) ? state : new ActorPresentation();

    public ActorPresentation Update(string actor, ActorPresentationChange change) =>
        _byActor.AddOrUpdate(actor, _ => change(new ActorPresentation()), (_, current) => change(current));

    public IReadOnlyDictionary<string, ActorPresentation> Snapshot() =>
        _byActor.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    public void Clear() => _byActor.Clear();
}

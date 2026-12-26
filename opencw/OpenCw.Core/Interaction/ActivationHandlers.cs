using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

public sealed record ActivationTarget(
    string RefKey, string BaseKey, string BaseType, IReadOnlySet<string> Groups,
    int Count = 0, string? Owner = null, bool OwnerNoCrime = false, int OwnerRank = 0, object? Handle = null);

public enum ActivationStatus { Unhandled, Handled, Blocked }

public sealed record ActivationResult(ActivationStatus Status, string Detail = "", bool Reported = false)
{
    public bool NeedsNotice => Status == ActivationStatus.Blocked && !Reported;
}

public interface IActivationHandler
{
    bool HandlesTarget(ActivationTarget target);

    ActivationResult ActivateTarget(ActivationTarget target);
}

public sealed class DelegateActivationHandler(Func<ActivationTarget, bool> handles, Func<ActivationTarget, ActivationResult> activate)
    : IActivationHandler
{
    public bool HandlesTarget(ActivationTarget target) => handles(target);

    public ActivationResult ActivateTarget(ActivationTarget target) => activate(target);
}

/* InOrder is the dispatch priority; the first handler that accepts the target runs, and Settler (when set) is asked before all others. */
public sealed record ActivationHandlers(
    IActivationHandler Pickup, IActivationHandler PowerArmor, IActivationHandler Container, IActivationHandler Door,
    IActivationHandler Terminal, IActivationHandler Furniture, IActivationHandler Activator, IActivationHandler ActorLoot,
    IActivationHandler Pickpocket, IActivationHandler CatchAll)
{
    public IActivationHandler? Settler { get; init; }

    public IActivationHandler? Flora { get; init; }

    public IReadOnlyList<IActivationHandler> InOrder()
    {
        IActivationHandler[] rest = [Pickup, PowerArmor, Container, Door, Terminal, Furniture, Activator, ActorLoot, Pickpocket, CatchAll];
        if (Flora is { } flora) rest = [flora, .. rest];
        if (Settler is not { } first) return rest;
        return [first, .. rest];
    }
}

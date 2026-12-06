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
    bool Handles(ActivationTarget target);

    ActivationResult Activate(ActivationTarget target);
}

public sealed class DelegateActivationHandler(Func<ActivationTarget, bool> handles, Func<ActivationTarget, ActivationResult> activate)
    : IActivationHandler
{
    public bool Handles(ActivationTarget target) => handles(target);

    public ActivationResult Activate(ActivationTarget target) => activate(target);
}

/* Requires: main thread only. Handlers are tried in registration order; the first that accepts the target runs. */
public sealed class ActivationDispatcher(
    Func<ActivationTarget, bool>? deliverScriptEvent = null,
    Func<string, bool>? isBlocked = null,
    Func<string, bool>? isParentActivateOnly = null,
    Action<ActivationTarget>? onActivated = null,
    Action<ActivationTarget, IReadOnlySet<string>?, int>? onActivatedChain = null)
{
    private readonly List<IActivationHandler> _handlers = [];
    private readonly HashSet<string> _blocked = new(StringComparer.Ordinal);

    public static Action<ActivationTarget, ActivationResult>? Dispatched { get; set; }

    public int ScriptEventsDelivered { get; private set; }

    public static bool SupportsScriptDefault(ActivationTarget target) =>
        target.Groups.Contains("doors") || target.Groups.Contains("teleport_doors") || target.Groups.Contains("containers")
        || target.Groups.Contains("furniture") || target.Groups.Contains("actors") || target.Groups.Contains("activators");

    public static ActivationDispatcher Build(
        Func<ActivationTarget, bool>? deliverScriptEvent,
        Func<string, bool>? isBlocked,
        ActivationHandlers handlers,
        Func<string, bool>? isParentActivateOnly = null,
        Action<ActivationTarget>? onActivated = null,
        Action<ActivationTarget, IReadOnlySet<string>?, int>? onActivatedChain = null)
    {
        var dispatcher = new ActivationDispatcher(deliverScriptEvent, isBlocked, isParentActivateOnly, onActivated, onActivatedChain);
        foreach (var handler in handlers.InOrder()) dispatcher.Register(handler);
        return dispatcher;
    }

    public void Register(IActivationHandler handler) => _handlers.Add(handler);

    public void Block(string refKey, bool blocked)
    {
        if (blocked) _blocked.Add(refKey);
        else _blocked.Remove(refKey);
    }

    public ActivationResult DispatchDefault(ActivationTarget target, bool bypassBlock = false)
    {
        if (!bypassBlock && (_blocked.Contains(target.RefKey) || isBlocked?.Invoke(target.RefKey) == true))
            return new(ActivationStatus.Blocked, "a script blocked the default activation");
        foreach (var handler in _handlers)
            if (handler.Handles(target))
            {
                var result = handler.Activate(target);
                Dispatched?.Invoke(target, result);
                return result;
            }
        return new(ActivationStatus.Unhandled);
    }

    public ActivationResult Dispatch(ActivationTarget target) => Dispatch(target, fromActivateParent: false);

    public ActivationResult Dispatch(ActivationTarget target, bool fromActivateParent, IReadOnlySet<string>? visited = null, int hop = 0)
    {
        if (!fromActivateParent && isParentActivateOnly?.Invoke(target.RefKey) == true)
            return new(ActivationStatus.Blocked, "parent activate only");
        if (deliverScriptEvent?.Invoke(target) == true) ScriptEventsDelivered++;
        if (_blocked.Contains(target.RefKey) || isBlocked?.Invoke(target.RefKey) == true) return new(ActivationStatus.Blocked, "a script blocked the default activation");
        if (onActivatedChain is not null) onActivatedChain(target, visited, hop);
        else onActivated?.Invoke(target);
        foreach (var handler in _handlers)
            if (handler.Handles(target))
            {
                var result = handler.Activate(target);
                Dispatched?.Invoke(target, result);
                return result;
            }
        return new(ActivationStatus.Unhandled);
    }
}

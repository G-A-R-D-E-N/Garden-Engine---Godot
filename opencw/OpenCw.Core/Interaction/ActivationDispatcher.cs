using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Interaction;

/* Requires: main thread only. Handlers are tried in registration order; the first that accepts the target runs. */
public sealed class ActivationDispatcher(
    Func<ActivationTarget, bool>? deliverScriptEvent = null,
    Func<string, bool>? isBlocked = null,
    Func<string, bool>? isParentActivateOnly = null,
    Action<ActivationTarget>? onActivated = null,
    Action<ActivationTarget, IReadOnlySet<string>?, int>? onActivatedChain = null,
    Func<string, bool>? isHidden = null)
{
    private readonly List<IActivationHandler> _handlers = [];
    private readonly HashSet<string> _blocked = new(StringComparer.OrdinalIgnoreCase);

    public static Action<ActivationTarget, ActivationResult>? Dispatched { get; set; }

    public int ScriptEventsDelivered { get; private set; }

    public Action<ActivationTarget>? DefaultStarting { get; set; }

    private static readonly string[] ScriptDefaultGroups =
        ["doors", "teleport_doors", "containers", "furniture", "actors", "activators", "flora"];

    public static bool SupportsScriptDefault(ActivationTarget target) =>
        Array.Exists(ScriptDefaultGroups, target.Groups.Contains);

    public static ActivationDispatcher Build(
        Func<ActivationTarget, bool>? deliverScriptEvent,
        Func<string, bool>? isBlocked,
        ActivationHandlers handlers,
        Func<string, bool>? isParentActivateOnly = null,
        Action<ActivationTarget>? onActivated = null,
        Action<ActivationTarget, IReadOnlySet<string>?, int>? onActivatedChain = null,
        Func<string, bool>? isHidden = null)
    {
        var dispatcher = new ActivationDispatcher(deliverScriptEvent, isBlocked, isParentActivateOnly, onActivated, onActivatedChain, isHidden);
        foreach (var handler in handlers.InOrder()) dispatcher.Register(handler);
        return dispatcher;
    }

    public void Register(IActivationHandler handler) => _handlers.Add(handler);

    public void Block(string refKey, bool blocked)
    {
        var key = ActivationBlocks.Normalize(refKey);
        if (blocked) _blocked.Add(key);
        else _blocked.Remove(key);
    }

    public ActivationResult DispatchDefault(ActivationTarget target, bool bypassBlock = false)
    {
        if (!bypassBlock && (_blocked.Contains(ActivationBlocks.Normalize(target.RefKey)) || isBlocked?.Invoke(target.RefKey) == true))
            return new(ActivationStatus.Blocked, "a script blocked the default activation");
        DefaultStarting?.Invoke(target);
        foreach (var handler in _handlers)
            if (handler.HandlesTarget(target))
            {
                var result = handler.ActivateTarget(target);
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
        if (!fromActivateParent && isHidden?.Invoke(target.RefKey) == true)
            return new(ActivationStatus.Blocked, "a script hid the activation");
        if (deliverScriptEvent?.Invoke(target) == true) ScriptEventsDelivered++;
        if (_blocked.Contains(ActivationBlocks.Normalize(target.RefKey)) || isBlocked?.Invoke(target.RefKey) == true) return new(ActivationStatus.Blocked, "a script blocked the default activation");
        if (onActivatedChain is not null) onActivatedChain(target, visited, hop);
        else onActivated?.Invoke(target);
        if (!fromActivateParent) DefaultStarting?.Invoke(target);
        foreach (var handler in _handlers)
            if (handler.HandlesTarget(target))
            {
                var result = handler.ActivateTarget(target);
                Dispatched?.Invoke(target, result);
                return result;
            }
        return new(ActivationStatus.Unhandled);
    }
}

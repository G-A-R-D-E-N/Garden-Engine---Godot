namespace OpenCommonwealth.Services.Ui.Vats
{
using global::OpenCommonwealth.Services.Ui.Hud;

public static class VatsHudFeed
{
    public static void Attach(VatsMenuModel model, HudInstruments instruments)
    {
        if (model.Phase == VatsPhase.Closed)
            return;
        void Feed()
        {
            if (model.Phase == VatsPhase.Closed)
                return;
            instruments.SetActionPointPreview(model.ActionPointPreview, null);
            instruments.SetCritical(model.Snapshot.Critical, model.Snapshot.CriticalReady ? 1 : 0);
        }
        model.Changed += Feed;
        model.Closed += _ =>
        {
            instruments.SetActionPointPreview(null, null);
            instruments.ClearCritical();
        };
        Feed();
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;

public sealed class VatsMenuLifecycle(VatsMenuModel model, Action removeFromStack, Action<VatsOutcome> finished)
{
    private bool _closing;
    private bool _stackRemoving;

    public void Attach()
    {
        model.Closed -= OnModelClosed;
        model.Closed += OnModelClosed;
    }

    public void StackRemoved()
    {
        _stackRemoving = true;
        try { model.Abort(); }
        finally
        {
            model.Closed -= OnModelClosed;
            _stackRemoving = false;
        }
    }

    private void OnModelClosed(VatsOutcome outcome)
    {
        if (_closing)
            return;
        _closing = true;
        try
        {
            if (!_stackRemoving)
                removeFromStack();
        }
        finally { finished(outcome); }
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System;
using global::System.Collections.Generic;

public static class VatsTargetPicker
{
    public static string? Pick(string? preferredId, IEnumerable<VatsPick> candidates) =>
        VatsPick.Pick(preferredId, candidates);

    public static T? Resolve<T>(VatsMenuModel model, Func<string, T?> target) where T : class
        => model.Focus is { } focus ? target(focus.Id) : null;

    public static void Follow<T>(VatsMenuModel model, Func<string, T?> target, Action<T> focused) where T : class
        => model.FocusChanged += id => { if (target(id) is { } node) focused(node); };
}
}

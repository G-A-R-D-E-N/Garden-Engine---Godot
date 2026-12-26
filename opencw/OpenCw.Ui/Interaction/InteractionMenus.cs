namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::OpenCommonwealth.Services.Ui.Workshop;
public sealed class SettlerCommandActivation(SettlerCommandSession session, Func<ActivationTarget, CommandTarget?> targetOf, Action<CommandResult>? reported = null)
    : IActivationHandler
{
    public bool HandlesTarget(ActivationTarget target) => session.Commanding && targetOf(target) is not null;

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        if (targetOf(target) is not { } command) return new ActivationResult(ActivationStatus.Unhandled);
        var result = session.Give(command);
        reported?.Invoke(result);
        return result.Outcome switch
        {
            CommandOutcome.Assigned or CommandOutcome.Ended => new ActivationResult(ActivationStatus.Handled, result.Outcome.ToString()),
            CommandOutcome.Refused => new ActivationResult(ActivationStatus.Blocked, "the settler assignment was refused", true),
            _ => new ActivationResult(ActivationStatus.Unhandled),
        };
    }

    public static bool IsSettlerOutcome(ActivationResult result) => result.Detail is nameof(CommandOutcome.Assigned) or nameof(CommandOutcome.Ended);
}
}

namespace OpenCommonwealth.Services.Interaction
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.Terminals;
public interface ITerminalActivationHost
{
    bool Show(TerminalFlowModel flow);
    void Refuse(string reason);
}

public sealed class TerminalActivation(ITerminalSource source, ITerminalActivationHost host) : IActivationHandler
{
    public const string InUse = "This terminal is already in use.";

    private readonly HashSet<string> _open = new(StringComparer.Ordinal);

    public bool HandlesTarget(ActivationTarget target) => target.Groups.Contains("terminals") && target.RefKey.Length > 0;

    public ActivationResult ActivateTarget(ActivationTarget target)
    {
        if (_open.Contains(target.RefKey))
            return Refuse(InUse);
        TerminalFlowModel? flow = TerminalFlowModel.TryOpen(source, target.RefKey, out string reason);
        if (flow is null)
            return reason.Length == 0 ? new ActivationResult(ActivationStatus.Handled) : Refuse(reason);
        _open.Add(target.RefKey);
        flow.Closed += () => _open.Remove(target.RefKey);
        bool shown;
        try
        {
            shown = host.Show(flow);
        }
        catch
        {
            flow.Close();
            throw;
        }
        if (shown)
            return new ActivationResult(ActivationStatus.Handled);
        flow.Close();
        return new ActivationResult(ActivationStatus.Blocked, "the menu stack refused the terminal");
    }

    private ActivationResult Refuse(string reason)
    {
        host.Refuse(reason);
        return new ActivationResult(ActivationStatus.Blocked, reason, Reported: true);
    }
}
}

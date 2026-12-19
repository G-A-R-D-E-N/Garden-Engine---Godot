using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Terminals;
using System;
using EngineObjectReference = OpenCommonwealth.Services.Papyrus.Vm.EngineObjectReference;
using PapyrusValue = OpenCommonwealth.Services.Papyrus.Vm.PapyrusValue;

namespace OpenCommonwealth.UI.Terminals;

public static class TerminalOpener
{
    private sealed class TerminalUiHost(GameUI ui) : ITerminalActivationHost
    {
        public bool Show(TerminalFlowModel flow)
        {
            if (!GodotObject.IsInstanceValid(ui))
                return false;
            TerminalHolotapePlayer.ClearCache();
            var menu = new TerminalMenu(flow);
            Action<OpenCommonwealth.UI.Menus.MenuView> onClosed = _ => StopTape();
            menu.ViewClosed += onClosed;
            if (ui.OpenMenu(menu))
            {
                ReportHackToStory(ui, flow, _activating);
                return true;
            }
            menu.ViewClosed -= onClosed;
            if (GodotObject.IsInstanceValid(menu))
                menu.QueueFree();
            return false;
        }

        public void Refuse(string reason)
        {
            if (GodotObject.IsInstanceValid(ui))
                ui.OpenMessage(reason, new[] { ("OK", 0) }, _ => { });
        }
    }

    private static void ReportHackToStory(GameUI ui, TerminalFlowModel flow, string refKey)
    {
        if (PapyrusRuntime.Find(ui)?.Flow is not { } story) return;
        flow.PasswordGuessed += success => story.QueueEngineStoryEvent("OnStoryHackTerminal", new[]
        {
            PapyrusValue.FromObject(new EngineObjectReference(refKey)),
            PapyrusValue.FromBool(success),
        });
    }

    public const string HolotapeInSound = TerminalHolotapePlayer.HolotapeInSound;

    private static TerminalActivation? _handler;
    private static GameUI? _ui;
    private static int _session = -1;
    private static string _activating = "";

    public static IActivationHandler Handler() => new DelegateActivationHandler(
        target => target.Groups.Contains("terminals") && target.RefKey.Length > 0, ActivateTerminal);

    public static double Clock() => Time.GetTicksMsec() / 1000.0;

    public static void StopTape() => TerminalHolotapePlayer.StopPlayback();

    private static ActivationResult ActivateTerminal(ActivationTarget target)
    {
        var ui = GameUI.Current;
        if (ui is null || !GodotObject.IsInstanceValid(ui))
            return new ActivationResult(ActivationStatus.Unhandled);
        try
        {
            if (_handler is null || _session != PlayRecordAccess.RecordSessionId || !ReferenceEquals(_ui, ui))
            {
                _handler = new TerminalActivation(TerminalFragmentRunner.CreateSource(ui, Clock), new TerminalUiHost(ui));
                _ui = ui;
                _session = PlayRecordAccess.RecordSessionId;
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Terminal] {target.RefKey}: record-backed terminal unavailable: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
        _activating = target.RefKey;
        try
        {
            return _handler.ActivateTarget(target);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Terminal] {target.RefKey}: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
    }
}

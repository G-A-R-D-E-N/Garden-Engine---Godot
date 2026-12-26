using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Net.Session;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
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
            var lockedRefKey = _activating;
            var activeNet = NetSessionController.Active is { IsNetworked: true } netSession ? netSession : null;
            var localId = activeNet?.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
            Node3D? terminalNode = _activatingNode;
            CameraRig? rig = ActorRegistry.Player?.Node?.GetNodeOrNull<CameraRig>("CameraRig");
            bool enteredCamera = false;
            Action<OpenCommonwealth.UI.Menus.MenuView> onClosed = _ =>
            {
                activeNet?.InteractionLocks.Release(lockedRefKey, localId);
                StopTape();
                if (enteredCamera && rig is not null && GodotObject.IsInstanceValid(rig) && rig.Mode == CameraMode.Terminal)
                    rig.ExitTransient();
            };
            menu.ViewClosed += onClosed;
            if (ui.OpenMenu(menu))
            {
                if (rig is not null && GodotObject.IsInstanceValid(rig) && terminalNode is not null && GodotObject.IsInstanceValid(terminalNode))
                {
                    rig.EnterTerminal(terminalNode);
                    enteredCamera = rig.Mode == CameraMode.Terminal;
                }
                ReportHackToStory(ui, flow, _activating);
                return true;
            }
            menu.ViewClosed -= onClosed;
            activeNet?.InteractionLocks.Release(lockedRefKey, localId);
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
        var story = PapyrusRuntime.Find(ui)?.Flow;
        flow.PasswordGuessed += success =>
        {
            if (success)
                CompanionPackDriver.SendAffinityEvent(ui, CompanionAffinityStore.EventHack);
            story?.QueueEngineStoryEvent("OnStoryHackTerminal", new[]
            {
                PapyrusValue.FromObject(new EngineObjectReference(refKey)),
                PapyrusValue.FromBool(success),
            });
        };
    }

    public const string HolotapeInSound = TerminalHolotapePlayer.HolotapeInSound;

    private static TerminalActivation? _handler;
    private static GameUI? _ui;
    private static int _session = -1;
    private static string _activating = "";
    private static Node3D? _activatingNode;

    public static IActivationHandler Handler() => new DelegateActivationHandler(
        target => target.Groups.Contains("terminals") && target.RefKey.Length > 0, ActivateTerminal);

    public static double Clock() => Time.GetTicksMsec() / 1000.0;

    public static void StopTape() => TerminalHolotapePlayer.StopPlayback();

    public static bool ShowOnPipboy(string refKey)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var ui = GameUI.Current;
        if (ui is null || !GodotObject.IsInstanceValid(ui)) return false;
        try
        {
            if (_handler is null || _session != PlayRecordAccess.RecordSessionId || !ReferenceEquals(_ui, ui))
            {
                _handler = new TerminalActivation(TerminalFragmentRunner.CreateSource(ui, Clock), new TerminalUiHost(ui));
                _ui = ui;
                _session = PlayRecordAccess.RecordSessionId;
            }
            var node = ReferenceEnable.Find(refKey);
            _activating = refKey;
            _activatingNode = node;
            var groups = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "terminals" };
            var baseKey = node is not null && node.HasMeta("fo4_base_form_key") ? node.GetMeta("fo4_base_form_key").AsString() : refKey;
            var result = _handler.ActivateTarget(new ActivationTarget(refKey, baseKey, "TERM", groups, Handle: node));
            return result.Status == ActivationStatus.Handled;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Terminal] ShowOnPipboy({refKey}) failed: {ex.Message}");
            return false;
        }
    }

    private static ActivationResult ActivateTerminal(ActivationTarget target)
    {
        var ui = GameUI.Current;
        if (ui is null || !GodotObject.IsInstanceValid(ui))
            return new ActivationResult(ActivationStatus.Unhandled);
        var activeNet = NetSessionController.Active is { IsNetworked: true } netSession ? netSession : null;
        var localId = activeNet?.Client is { LocalPlayerId.IsValid: true } c ? c.LocalPlayerId : PlayerId.Primary;
        if (activeNet is not null
            && !activeNet.InteractionLocks.TryAcquire(target.RefKey, WorldInteractionLockKind.Terminal, localId, Clock(), out _))
        {
            ui.Hud.Toasts.Post("Another player is using this terminal.", ToastKind.Info);
            return new ActivationResult(ActivationStatus.Handled);
        }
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
            activeNet?.InteractionLocks.Release(target.RefKey, localId);
            GD.PushWarning($"[Terminal] {target.RefKey}: record-backed terminal unavailable: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
        _activating = target.RefKey;
        _activatingNode = target.Handle as Node3D;
        try
        {
            var result = _handler.ActivateTarget(target);
            if (result.Status != ActivationStatus.Handled)
            {
                activeNet?.InteractionLocks.Release(target.RefKey, localId);
            }
            else if (target.Handle is Node3D terminalNode && GodotObject.IsInstanceValid(terminalNode))
            {
                TrespassHost.Report(terminalNode);
            }
            return result;
        }
        catch (Exception ex)
        {
            activeNet?.InteractionLocks.Release(target.RefKey, localId);
            GD.PushWarning($"[Terminal] {target.RefKey}: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
    }
}

using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Events;

public sealed class TutorialEvents(EventRegistrations registrations)
{
    public const string HandlerName = "OnTutorialEvent";
    public const string FaceModeEntered = "LooksMenuFaceModeEntered";
    public const string MessageDone = "MessageDoneDisplaying";
    public const string ThirdPersonEntered = "ThirdPersonEntered";
    public const string IronSightsEntered = "IronSightsEntered";
    public const string IronSightsExited = "IronSightsExited";
    public const string PickpocketingEntered = "PickpocketingEntered";
    public const string PickpocketingExited = "PickpocketingExited";
    public const string HackingEntered = "HackingEntered";
    public const string HackingExited = "HackingExited";
    public const string TerminalLockout = "TerminalLockout";
    public const string OnEnterPipBoyMapPage = "OnEnterPipBoyMapPage";
    public const string OnEnterPipBoyRadioPage = "OnEnterPipBoyRadioPage";
    public const string OnEnterPipBoyInvWeaponsPage = "OnEnterPipBoyInvWeaponsPage";
    public const string OnEnterPipBoyInvApparelPage = "OnEnterPipBoyInvApparelPage";
    public const string OnEnterPipBoyInvAidPage = "OnEnterPipBoyInvAidPage";

    private readonly Queue<(string Name, PapyrusValue Message)> _pending = new();

    public void Raise(string name, PapyrusValue message = default) => _pending.Enqueue((name, message));

    public int Drain(IScriptHost host)
    {
        var sent = 0;
        for (var left = _pending.Count; left > 0; left--)
        {
            var (name, message) = _pending.Dequeue();
            foreach (var (receiver, kind, filter) in registrations.Of(ScriptEventNativeAdapters.TutorialKind))
            {
                if (!string.Equals(filter, name, StringComparison.OrdinalIgnoreCase)) continue;
                registrations.Remove(receiver, kind, filter);
                var result = host.RunEvent(receiver, HandlerName, PapyrusValue.FromString(name), message);
                if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
                else registrations.Add(receiver, kind, filter);
            }
        }
        return sent;
    }

    public void Clear() => _pending.Clear();
}

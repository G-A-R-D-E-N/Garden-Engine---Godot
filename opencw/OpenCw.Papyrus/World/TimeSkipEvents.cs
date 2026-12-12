using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.World;

internal sealed class TimeSkipEvents
{
    private readonly EventRegistrations _registrations;
    private readonly IScriptHost _host;

    public TimeSkipEvents(EventRegistrations registrations, IScriptHost host)
    {
        _registrations = registrations;
        _host = host;
    }

    public int Delivered { get; private set; }

    public int Failed { get; private set; }

    internal void Raise(string registration, string handler, params PapyrusValue[] arguments)
    {
        foreach (var (receiver, _, _) in _registrations.Of(registration))
        {
            var result = _host.RunEvent(receiver, handler, arguments);
            if (result.Completed || result.Reason == VmStopReason.Waiting) Delivered++;
            else Failed++;
        }
    }

    internal void RaiseStart(TimeSkipKind kind, double startDays, double endDays, PapyrusValue bed)
    {
        if (kind == TimeSkipKind.Wait) Raise(TimeSkip.WaitRegistration, "OnPlayerWaitStart", PapyrusValue.FromFloat(startDays), PapyrusValue.FromFloat(endDays));
        else Raise(TimeSkip.SleepRegistration, "OnPlayerSleepStart", PapyrusValue.FromFloat(startDays), PapyrusValue.FromFloat(endDays), bed);
    }

    internal void RaiseStop(TimeSkipKind kind, bool interrupted, PapyrusValue bed)
    {
        if (kind == TimeSkipKind.Wait) Raise(TimeSkip.WaitRegistration, "OnPlayerWaitStop", PapyrusValue.FromBool(interrupted));
        else Raise(TimeSkip.SleepRegistration, "OnPlayerSleepStop", PapyrusValue.FromBool(interrupted), bed);
    }
}

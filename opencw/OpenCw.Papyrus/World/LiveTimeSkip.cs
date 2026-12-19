using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.World;

public static class LiveTimeSkip
{
    public static string? SurvivalRefusal(TimeSkipKind kind, PapyrusValue bed)
    {
        if (!GameDifficulty.IsSurvival) return null;
        if (kind == TimeSkipKind.Wait) return SurvivalGate.WaitRefusal();
        return bed.Reference is null ? "survival sleep requires a bed" : null;
    }

    public static TimeSkip Create(GameCalendar calendar, EventRegistrations registrations, IScriptHost host, Action<string>? onBedSave, Func<string, bool>? saveAtBed = null)
    {
        return new TimeSkip(calendar, registrations, host,
            refusal: kind => kind == TimeSkipKind.Wait ? SurvivalGate.WaitRefusal() : null,
            bedRefusal: SurvivalRefusal,
            bedSaveRequested: () =>
            {
                if (saveAtBed is null || saveAtBed("bed")) onBedSave?.Invoke("bed");
            });
    }

    public static string? Sleep(EventRegistrations registrations, IScriptHost host, double startDays, double hours, PapyrusValue bed, Action passTime)
    {
        if ((TimeSkip.HoursRefusal(hours) ?? SurvivalRefusal(TimeSkipKind.Sleep, bed)) is { } refusal) return refusal;
        var events = new TimeSkipEvents(registrations, host);
        events.RaiseStart(TimeSkipKind.Sleep, startDays, startDays + hours / 24.0, bed);
        passTime();
        events.RaiseStop(TimeSkipKind.Sleep, false, bed);
        return null;
    }

    public static string? BeginAndComplete(TimeSkip skip, TimeSkipKind kind, double hours, PapyrusValue bed, Action<double>? onCompleted)
    {
        var refusal = skip.Begin(kind, hours, bed);
        if (refusal is not null) return refusal;
        skip.HoursPerRealSecond = Math.Max(1.0, hours);
        if (!skip.Step(1.0)) skip.Interrupt();
        onCompleted?.Invoke(skip.EndDays);
        return null;
    }
}

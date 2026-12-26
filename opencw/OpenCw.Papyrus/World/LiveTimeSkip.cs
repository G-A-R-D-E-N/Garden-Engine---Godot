using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.World;

public readonly record struct TimePassage(Action Elapse, Func<string?> Blocked);

public static class LiveTimeSkip
{
    public const string ClockRefusal = "the game date cannot advance that far";

    public static string? SurvivalRefusal(TimeSkipKind kind, PapyrusValue bed)
    {
        return GameDifficulty.IsSurvival && kind == TimeSkipKind.Sleep && bed.Reference is null ? "survival sleep requires a bed" : null;
    }

    public static TimeSkip Create(GameCalendar calendar, EventRegistrations registrations, IScriptHost host, Action<string>? onBedSave, Func<string, bool>? saveAtBed = null)
    {
        return new TimeSkip(calendar, registrations, host,
            bedRefusal: SurvivalRefusal,
            bedSaveRequested: () =>
            {
                if (saveAtBed is null || saveAtBed("bed")) onBedSave?.Invoke("bed");
            });
    }

    public static string? Pass(EventRegistrations registrations, IScriptHost host, TimeSkipKind kind, double startDays, double hours, PapyrusValue bed, Action passTime) =>
        Pass(registrations, host, kind, startDays, hours, bed, new TimePassage(passTime, () => null));

    public static string? Pass(EventRegistrations registrations, IScriptHost host, TimeSkipKind kind, double startDays, double hours, PapyrusValue bed, TimePassage passage)
    {
        if ((TimeSkip.HoursRefusal(hours) ?? SurvivalRefusal(kind, bed)) is { } refusal) return refusal;
        var events = new TimeSkipEvents(registrations, host);
        events.RaiseStart(kind, startDays, startDays + hours / 24.0, bed);
        if ((passage.Blocked() ?? TryPass(passage.Elapse)) is { } passRefusal)
        {
            events.RaiseStop(kind, true, bed);
            return passRefusal;
        }
        events.RaiseStop(kind, false, bed);
        return null;
    }

    public static string? TryPass(Action passTime)
    {
        try { passTime(); return null; }
        catch (ArgumentOutOfRangeException) { return ClockRefusal; }
    }

    public static string? BeginAndComplete(TimeSkip skip, TimeSkipKind kind, double hours, PapyrusValue bed, Action<double>? onCompleted)
    {
        var refusal = skip.Begin(kind, hours, bed);
        if (refusal is not null) return refusal;
        var completed = false;
        skip.Finished += (_, interrupted) => completed = !interrupted;
        skip.HoursPerRealSecond = Math.Max(1.0, hours);
        if (!skip.Step(1.0)) skip.Interrupt();
        if (!completed) return ClockRefusal;
        onCompleted?.Invoke(skip.EndDays);
        return null;
    }
}

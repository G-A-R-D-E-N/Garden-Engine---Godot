using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Combat;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

internal static class RadicleIdleRows
{
    public static IReadOnlyList<KillIdle> Of(RadicleEnvironment env, Func<string, IReadOnlyList<RecordCondition>?> conditions)
    {
        var idles = new List<KillIdle>();
        foreach (var record in env.LiveWinnersOf("IDLE"))
        {
            var idle = env.Idle(record);
            var key = RecordKey.Format(env.Info(record).FormKey);
            idles.Add(new KillIdle(key, KeyOf(idle.Parent), KeyOf(idle.Previous), idle.BehaviorGraph, idle.AnimationEvent, conditions(key)));
        }
        return idles;
    }

    private static string? KeyOf(FormKey? form) => form is { } key ? RecordKey.Format(key) : null;
}

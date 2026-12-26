using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Furniture;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class SandboxRoutine
{
    private static SandboxScheduleRules? _rules;
    private static SandboxStepRules? _steps;
    private static int _session = -1;

    internal static SandboxNow? Now(ulong seed, GameClock? clock) =>
        clock is not null && Rules is { } rules ? new SandboxNow(SandboxSchedule.ActivityAt(rules, seed, clock.TotalHours)) : null;

    private static SandboxScheduleRules? Rules
    {
        get
        {
            Refresh();
            return _rules;
        }
    }

    internal static SandboxStepRules? Steps
    {
        get
        {
            Refresh();
            return _steps;
        }
    }

    private static void Refresh()
    {
        if (!GameLoader.HasLoadOrder || GameLoader.SessionId == _session) return;
        _session = GameLoader.SessionId;
        _rules = PlayRecordAccess.TryReadActiveRecords(Read, out var rules, Warn) ? rules : null;
        _steps = PlayRecordAccess.TryReadActiveRecords(ReadSteps, out var steps, Warn) ? steps : null;
    }

    private static void Warn(Exception ex) => GD.PushWarning($"SandboxRoutine settings read failed: {ex.Message}");

    private static SandboxStepRules? ReadSteps(RecordSource records)
    {
        var steps = SandboxStepRules.Read(new RadicleRecordReader(records), out var missing);
        if (missing.Count > 0)
            GD.PushWarning($"SandboxRoutine: step durations are off; no record or engine default for {string.Join(", ", missing)}");
        return steps;
    }

    private static SandboxScheduleRules? Read(RecordSource records)
    {
        var rules = SandboxScheduleRules.Read(new RadicleRecordReader(records), out var missing);
        if (missing.Count > 0)
            GD.PushWarning($"SandboxRoutine: sleep and meal hours are off; no record or engine default for {string.Join(", ", missing)}");
        return rules;
    }
}

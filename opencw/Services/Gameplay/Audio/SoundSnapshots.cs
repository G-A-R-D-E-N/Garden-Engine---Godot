using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class SoundSnapshots
{
    private const string CategoryPath = @"SCSN\Category";
    private const string MultiplierPath = @"SCSN\Multiplier";
    private const string PriorityPath = @"SCSN\Priority";

    private static readonly SnapshotTransition Transition = new();
    private static int _revision = -1;
    private static int _restores;
    private static int _session = -1;

    public static int Version => Transition.Version;

    public static bool Changing => Transition.Active;

    public static bool Set(string snapshotKey, bool active)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(snapshotKey, out _)) return false;
        var stack = SoundSnapshotStack.Shared;
        stack.SyncSession(GameLoader.SessionId);
        stack.SetActive(snapshotKey, active);
        bool applied = Retarget(stack);
        GD.Print($"[Audio] sound snapshot {snapshotKey} {(active ? "pushed" : "removed")} (active={stack.Active.Count}, applied={applied})");
        return applied;
    }

    public static void Refresh()
    {
        if (!GameLoader.HasLoadOrder) return;
        var stack = SoundSnapshotStack.Shared;
        stack.SyncSession(GameLoader.SessionId);
        if (stack.Revision != _revision || _session != GameLoader.SessionId) Retarget(stack);
    }

    public static void Step(double delta) => Transition.Step(delta, SoundCategoryMix.Shared.SetSnapshotMultiplier);

    private static bool Retarget(SoundSnapshotStack stack)
    {
        SoundDescriptors.SyncSession();
        bool failed = false;
        bool read = PlayRecordAccess.TryReadActiveRecords(records => Targets(records, stack), out var targets, e =>
        {
            failed = true;
            GD.PushWarning($"[Audio] sound snapshot targets unread: {e.Message}");
        });
        if (!read && !failed) return false;
        _revision = stack.Revision;
        if (!read) return false;
        bool newSession = _session != GameLoader.SessionId;
        bool instant = newSession || _restores != stack.Restores;
        _session = GameLoader.SessionId;
        _restores = stack.Restores;
        if (newSession) Transition.Reset();
        Transition.Start(targets, instant ? 0 : TransitionSeconds());
        return true;
    }

    private static double TransitionSeconds() =>
        CategoryVoices.AudioSeconds(Fo4IniService.Instance.LoadLayered(Fo4IniPaths.DefaultDirectory()), "fSnapshotTransitionSecsDefault");

    private static Dictionary<string, double> Targets(RecordSource records, SoundSnapshotStack stack)
    {
        var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (!stack.TrySelectWinner(
            key => GameLoader.TryParseKey(key, out var form) && records.Winner(form) is { } rec ? (true, rec) : (false, default),
            record => SoundDescriptors.Number(records.GetField(record, PriorityPath)) ?? 0,
            out var snapshot))
        {
            if (records.FindEditorId("DefaultCategorySnapshot_DO", "DFOB") is not { } entry
                || records.Link(entry, "DFOB\\Object") is not { } fallback)
                return targets;
            snapshot = fallback;
        }
        for (int i = 0; i < 65535 && records.GetField(snapshot, CategoryPath, i) is { } catText; i++)
        {
            if (GameLoader.TryParseKey(catText, out var category)
                && SoundDescriptors.Number(records.GetField(snapshot, MultiplierPath, i)) is { } volume)
                targets[category.ToString()] = volume;
        }
        return targets;
    }
}

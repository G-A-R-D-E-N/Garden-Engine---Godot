using System;
using Godot;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public static class SoundSnapshots
{
    private const string CategoryPath = @"SCSN\Category";
    private const string MultiplierPath = @"SCSN\Multiplier";
    private const string PriorityPath = @"SCSN\Priority";

    private static readonly SoundSnapshotStack Stack = new();

    public static int Version => Stack.Version;

    public static bool Set(string snapshotKey, bool active)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(snapshotKey, out _)) return false;
        Stack.SyncSession(GameLoader.SessionId);
        Stack.SetActive(snapshotKey, active);
        bool applied = PlayRecordAccess.TryReadActiveRecords(Apply, out _, e => GD.PushWarning($"[Audio] sound snapshot {snapshotKey}: {e.Message}"));
        GD.Print($"[Audio] sound snapshot {snapshotKey} {(active ? "pushed" : "removed")} (active={Stack.ActiveCount}, applied={applied})");
        return applied;
    }

    private static bool Apply(RecordSource records)
    {
        SoundDescriptors.SyncSession();
        var mix = SoundCategoryMix.Shared;
        Stack.ResetApplied(category => mix.SetVolume(category, 1.0));
        if (!Stack.TrySelectWinner(
            key => GameLoader.TryParseKey(key, out var form) && records.Winner(form) is { } rec ? (true, rec) : (false, default),
            record => SoundDescriptors.Number(records.GetField(record, PriorityPath)) ?? 0,
            out var snapshot))
            return true;
        if (!records.TryListSize(snapshot, CategoryPath, out var count)) return true;
        for (int i = 0; i < count; i++)
        {
            if (records.LinkKey(snapshot, CategoryPath, i) is not { } category
                || SoundDescriptors.Number(records.GetField(snapshot, MultiplierPath, i)) is not { } volume) continue;
            string categoryKey = category.ToString();
            mix.SetVolume(categoryKey, volume);
            Stack.RecordApplied(categoryKey);
        }
        return true;
    }
}

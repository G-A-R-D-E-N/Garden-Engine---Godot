using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

public static class DoorBaseLookup
{
    // Requires: main thread only, and the caller holds no GameLoader.EnvLifetime lock; the caches are dropped when GameLoader starts a new load session.
    private static readonly Dictionary<string, DoorBase?> DoorBaseCache = new();
    private static readonly Dictionary<string, DoorSwingPlan> Plans = new();
    private static int _session = -1;

    public static DoorBase? Of(Node3D reference)
    {
        if (!GodotObject.IsInstanceValid(reference) || !reference.HasMeta("fo4_base_form_key") || !GameLoader.HasLoadOrder) return null;
        if (_session != GameLoader.SessionId)
        {
            DoorBaseCache.Clear();
            Plans.Clear();
            _session = GameLoader.SessionId;
        }
        using var keyMeta = reference.GetMeta("fo4_base_form_key");
        var text = keyMeta.AsString();
        if (DoorBaseCache.TryGetValue(text, out var cached)) return cached;
        return DoorBaseCache[text] = ReadBase(text);
    }

    private static DoorBase? ReadBase(string text)
    {
        if (!GameLoader.TryParseKey(text, out var key)) return null;
        using var hold = LoadSession.Hold();
        var records = LoadSession.Records;
        return records.Winner(key) is not null ? DoorBase.Read(new RadicleRecordReader(records), text) : null;
    }

    public static DoorSwingPlan SwingPlanOf(Node3D reference)
    {
        var door = Of(reference);
        if (door is null) return DoorSwingPlan.From([], 0);
        using var keyMeta = reference.GetMeta("fo4_base_form_key");
        var text = keyMeta.AsString();
        if (Plans.TryGetValue(text, out var cached)) return cached;
        return Plans[text] = DoorSwingPlan.From(SequencesOf(text), door.Flags);
    }

    private static IReadOnlyList<DoorSwingSequence> SequencesOf(string baseKey)
    {
        try
        {
            using var hold = LoadSession.Hold();
            var records = LoadSession.Records;
            if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record
                || ModelPathResolver.PrimaryModelPath(records.Environment, record) is not { Length: > 0 } model) return [];
            var clean = model.Replace('/', '\\').TrimStart('\\');
            foreach (var candidate in new[] { "meshes\\" + clean, clean })
                if (records.Locate(candidate) is not null && records.ReadArchive(candidate) is { } bytes) return DoorSwingSequences.Read(bytes);
        }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or ArgumentException or InvalidOperationException or IOException or ObjectDisposedException) { }
        return [];
    }
}

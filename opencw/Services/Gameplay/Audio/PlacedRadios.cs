using System;
using System.Collections.Generic;
using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Interaction;
using Radicle.Interop;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Services.Audio;

internal sealed record PlacedRadioFacts(double Frequency, bool StartsActive, double Volume);

internal static class PlacedRadios
{
    private const ulong FullScanIntervalMsec = 5000;

    private static readonly StringName ActivatorGroup = new("activators");
    private static readonly StringName BaseTypeMeta = new("fo4_base_type");
    private static readonly StringName BaseKeyMeta = new("fo4_base_form_key");
    private static readonly StringName RefKeyMeta = new("fo4_form_key");
    private static readonly SessionRecordCache<string, PlacedRadioFacts> Cache = new("placed radio", StringComparer.OrdinalIgnoreCase);
    private static readonly List<(Node3D Node, string RefKey, PlacedRadioFacts Facts)> CachedRadios = new();
    private static readonly List<(RadioStationFacts Station, double? Distance)> StationScratch = new();
    private static SceneTree? _cachedTree;
    private static int _lastTreeNodeCount = -1;
    private static ulong _nextFullScanMsec;

    public static PlacedRadioFacts? Of(Node3D node)
    {
        if (Meta(node, BaseTypeMeta) != ActivationTexts.BaseType) return null;
        var baseKey = Meta(node, BaseKeyMeta);
        return baseKey.Length == 0 ? null : Cache.Get(baseKey, records => Read(records, baseKey));
    }

    public static bool Toggle(Node3D node)
    {
        var refKey = Meta(node, RefKeyMeta);
        if (refKey.Length == 0 || Of(node) is not { } facts) return false;
        var receiver = Receiver(refKey, facts);
        WorldRadioReceivers.Choose(refKey, RadioLiveHost.ToggleWorldReceiver(node, refKey, receiver));
        _nextFullScanMsec = 0;
        return true;
    }

    public static bool Sync(SceneTree tree, Vector3 listener)
    {
        RefreshCacheIfNeeded(tree);
        Node3D? nearest = null;
        WorldRadioReceiver? heard = null;
        var volume = 0.0;
        var closest = (double)(RadioLiveHost.AudibleMeters * RadioLiveHost.AudibleMeters);
        for (int i = 0; i < CachedRadios.Count; i++)
        {
            var (node, refKey, facts) = CachedRadios[i];
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || !ActorEnableState.IsEnabled(node)) continue;
            var receiver = Receiver(refKey, facts);
            if (!receiver.IsOn || facts.Volume <= 0) continue;
            double distance = listener.DistanceSquaredTo(node.GlobalPosition);
            if (distance >= closest || !Tune(receiver, node.GlobalPosition, facts.Frequency)) continue;
            (nearest, heard, volume, closest) = (node, receiver, facts.Volume, distance);
        }
        if (nearest is null || heard?.TunedTransmitter is not { } tuned) return false;
        var plan = RadioLiveHost.SyncWorld(nearest, heard.RefKey, heard, ReferenceEnable.Find(tuned)?.GlobalPosition, volume);
        WorldRadioReceivers.RememberPlan(heard.RefKey, plan);
        return plan is not null;
    }

    private static void RefreshCacheIfNeeded(SceneTree tree)
    {
        int nodeCount = tree.GetNodeCount();
        ulong now = Time.GetTicksMsec();
        if (ReferenceEquals(tree, _cachedTree) && nodeCount == _lastTreeNodeCount && now < _nextFullScanMsec)
            return;
        _cachedTree = tree;
        _lastTreeNodeCount = nodeCount;
        _nextFullScanMsec = now + FullScanIntervalMsec;
        CachedRadios.Clear();
        var activators = tree.GetNodesInGroup(ActivatorGroup);
        for (int i = 0; i < activators.Count; i++)
        {
            if (activators[i] is not Node3D node || Of(node) is not { } facts) continue;
            var refKey = Meta(node, RefKeyMeta);
            if (refKey.Length == 0) continue;
            CachedRadios.Add((node, refKey, facts));
        }
    }

    private static WorldRadioReceiver Receiver(string refKey, PlacedRadioFacts facts) => WorldRadioReceivers.Placed(refKey, facts.StartsActive);

    private static bool Tune(WorldRadioReceiver receiver, Vector3 at, double frequency)
    {
        StationScratch.Clear();
        foreach (var station in RadioBroadcaster.Shared.Stations)
            StationScratch.Add((station, ReferenceEnable.Find(station.Transmitter) is { } transmitter
                ? at.DistanceTo(transmitter.GlobalPosition) * (double)WorldScale.UnitsPerMeter
                : null));
        var picked = PlacedRadioRules.Pick(StationScratch, frequency);
        StationScratch.Clear();
        if (picked is not null) receiver.AddStation(picked);
        receiver.Tune(picked?.Transmitter);
        return picked is not null;
    }

    private static PlacedRadioFacts? Read(RecordSource records, string baseKey)
    {
        if (!GameLoader.TryParseKey(baseKey, out var key) || records.Winner(key) is not { } record) return null;
        if (!CellAudioDoorway.IsRadioActivator(records, record)) return null;
        if (Number(records, record, "ACTI\\RadioFrequency") is not { } frequency
            || Number(records, record, "ACTI\\RadioStartsActive") is not { } startsActive
            || Number(records, record, "ACTI\\RadioVolume") is not { } volume) return null;
        return new PlacedRadioFacts(frequency, startsActive != 0, volume);
    }

    private static double? Number(RecordSource records, Record record, string path) =>
        double.TryParse(records.GetField(record, path),NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    private static string Meta(Node3D node, StringName name)
    {
        if (!node.HasMeta(name)) return "";
        using var meta = node.GetMeta(name);
        return meta.AsString();
    }
}

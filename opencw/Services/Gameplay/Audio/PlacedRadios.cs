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
    private static int _lastActivatorCount = -1;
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

    public static void Sync(SceneTree tree, Vector3 listener)
    {
        RefreshCacheIfNeeded(tree);
        var audible = (double)(RadioLiveHost.AudibleMeters * RadioLiveHost.AudibleMeters);
        for (int i = 0; i < CachedRadios.Count; i++)
        {
            var (node, refKey, facts) = CachedRadios[i];
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree() || !ActorEnableState.IsEnabled(node)) continue;
            var receiver = Receiver(refKey, facts);
            if (!receiver.IsOn || facts.Volume <= 0) continue;
            if (listener.DistanceSquaredTo(node.GlobalPosition) >= audible || !Tune(receiver, node.GlobalPosition, facts.Frequency)) continue;
            if (receiver.TunedTransmitter is not { } tuned) continue;
            var plan = RadioLiveHost.SyncWorld(node, receiver.RefKey, receiver, ReferenceEnable.Find(tuned)?.GlobalPosition, facts.Volume);
            WorldRadioReceivers.RememberPlan(receiver.RefKey, plan);
        }
    }

    internal static void Invalidate()
    {
        _lastActivatorCount = -1;
        _nextFullScanMsec = 0;
    }

    private static void RefreshCacheIfNeeded(SceneTree tree)
    {
        int activatorCount = tree.GetNodeCountInGroup(ActivatorGroup);
        ulong now = Time.GetTicksMsec();
        if (ReferenceEquals(tree, _cachedTree) && activatorCount == _lastActivatorCount && now < _nextFullScanMsec && CachedRadiosValid())
            return;
        _cachedTree = tree;
        _lastActivatorCount = activatorCount;
        _nextFullScanMsec = now + FullScanIntervalMsec;
        CachedRadios.Clear();
        if (activatorCount == 0) return;
        bool incomplete = false;
        var activators = tree.GetNodesInGroup(ActivatorGroup);
        for (int i = 0; i < activators.Count; i++)
        {
            if (activators[i] is not Node3D node) continue;
            if (Of(node) is not { } facts)
            {
                if (Meta(node, BaseTypeMeta) == ActivationTexts.BaseType)
                {
                    var baseKey = Meta(node, BaseKeyMeta);
                    if (baseKey.Length > 0 && !Cache.HasCached(baseKey)) incomplete = true;
                }
                continue;
            }
            var refKey = Meta(node, RefKeyMeta);
            if (refKey.Length == 0) continue;
            CachedRadios.Add((node, refKey, facts));
        }
        if (incomplete) Invalidate();
    }

    private static bool CachedRadiosValid()
    {
        for (int i = 0; i < CachedRadios.Count; i++)
        {
            var node = CachedRadios[i].Node;
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree()) return false;
        }
        return true;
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
        try
        {
            if (!CellAudioDoorway.IsRadioActivator(records, record)) return null;
        }
        catch (RadicleException ex)
        {
            GD.PushWarning($"[Audio] placed radio {baseKey}: {ex.Message}");
            return null;
        }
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

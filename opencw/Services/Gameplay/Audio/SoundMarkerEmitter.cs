using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public partial class SoundMarkerEmitter : Node3D
{
    public const string NodeName = "SoundMarkerEmitter";
    public const string Group = "sound_markers";
    public const int MaxEmitters = SoundMarkerEmitterRules.DefaultMaxEmitters;
    public const float MaxDistance = SoundMarkerEmitterRules.DefaultMaxDistance;
    internal const int Capacity = SoundMarkerEmitterRules.DefaultCacheCapacity;
    private const string BaseKeyMeta = "fo4_base_form_key";
    private const string BaseTypeMeta = "fo4_base_type";

    private static readonly BoundedLru<string, MarkerFacts?> Known = new(Capacity, StringComparer.OrdinalIgnoreCase);
    private static int _emitters;
    private static bool _capWarned;

    internal sealed record MarkerFacts(SoundShotFacts Facts, SoundMarkerPlan Plan, HearRange? Range, FormKey? Gate);

    private MarkerFacts? _marker;
    private bool _counted;
    private bool _started;
    private AudioStreamPlayer3D? _voice;
    private Godot.Timer? _gap;
    private int _mixSeen = SoundSnapshots.Version;
    private float _shotDb;
    private double _firedVolume = 1.0;
    private bool _occlusionAttached;
    private string? _firedCategory;

    public override void _Ready()
    {
        base._Ready();
        if (_marker is not { } marker) return;
        var config = SoundMarkerEmitterRules.BuildVoiceConfig(
            marker.Range?.MaxMeters,
            marker.Range?.FullMeters,
            marker.Plan.Mode,
            marker.Plan.Stackable,
            marker.Gate is not null);
        _voice = new AudioStreamPlayer3D
        {
            Name = "Voice",
            Bus = MixBuses.Of(MixBuses.Effects),
            MaxDistance = config.MaxDistance,
            UnitSize = config.UnitSize,
            MaxPolyphony = config.MaxPolyphony,
        };
        AddChild(_voice);
        VoiceOcclusion.Attach(_voice, 0f, marker.Range?.Occlusion ?? OcclusionProfile.Default);
        if (config.NeedsGapTimer)
        {
            _gap = new Godot.Timer { Name = "Gap", OneShot = true };
            _gap.Timeout += Fire;
            AddChild(_gap);
        }
        if (marker.Plan.Mode != SoundMarkerMode.Repeat)
        {
            if (CanProcess()) Fire();
            return;
        }
        _gap!.Start(marker.Plan.NextDelay(Random.Shared.NextDouble()));
    }

    public override void _Notification(int what)
    {
        if (what == NotificationUnpaused && _marker is { } marker && SoundMarkerEmitterRules.ShouldStartOnUnpause(_started, marker.Plan.Mode, CanProcess())) Fire();
        if (what == NotificationPredelete)
        {
            if (_gap is not null && GodotObject.IsInstanceValid(_gap))
                _gap.Timeout -= Fire;
            if (_counted)
            {
                _counted = false;
                _emitters--;
            }
        }
        base._Notification(what);
    }

    public override void _Process(double delta)
    {
        if (_mixSeen == SoundSnapshots.Version || _marker is not { } marker || _voice is null) return;
        _mixSeen = SoundSnapshots.Version;
        double volume = SoundCategoryMix.Shared.Volume(_firedCategory ?? marker.Facts.Category);
        var action = SoundMarkerEmitterRules.EvaluateMixUpdate(volume, _voice.Playing, marker.Plan.Mode, CanProcess());
        if (action == SoundMarkerMixAction.Stop) _voice.Stop();
        else if (action == SoundMarkerMixAction.UpdateVolume) _voice.VolumeDb = SoundMarkerEmitterRules.ComputeScaledVolumeDb(_shotDb, volume, _firedVolume, SoundVariationPool.SilentDb);
        else if (action == SoundMarkerMixAction.RestartLoop) Fire();
    }

    private void Fire()
    {
        if (_marker is not { } marker || _voice is null) return;
        if (marker.Gate is { } gate && !SoundDescriptors.GateHolds(gate))
        {
            double repeatDelay = marker.Plan.Mode == SoundMarkerMode.Repeat ? marker.Plan.NextDelay(Random.Shared.NextDouble()) : 0.0;
            _gap?.Start(SoundMarkerEmitterRules.ResolveGateRetryDelay(marker.Plan.Mode, repeatDelay));
            return;
        }
        try
        {
            bool loop = marker.Plan.Mode == SoundMarkerMode.Loop;
            if ((marker.Plan.Stackable || !_voice.Playing) && SoundDescriptors.Plan(marker.Facts) is { } shot
                && GameAudio.Load(shot.File, loop) is { } stream)
            {
                _voice.Stream = stream;
                _voice.VolumeDb = _shotDb = shot.VolumeDb;
                _firedCategory = shot.Category;
                _firedVolume = SoundCategoryMix.Shared.Volume(shot.Category);
                _voice.PitchScale = shot.Pitch;
                _voice.Play();
                _started = true;
                AttachOcclusion();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] sound marker {Name}: {e.Message}");
        }
        if (marker.Plan.Mode == SoundMarkerMode.Repeat) _gap?.Start(marker.Plan.NextDelay(Random.Shared.NextDouble()));
    }

    private void AttachOcclusion()
    {
        if (_occlusionAttached) return;
        _occlusionAttached = true;
        if (_voice is not { } voice || !GodotObject.IsInstanceValid(voice)) return;
        VoiceOcclusion.Attach(voice, 0f, _marker?.Range?.Occlusion ?? OcclusionProfile.Default);
    }

    public static int Bind(Node cellRoot)
    {
        if (Engine.IsEditorHint() || !GameLoader.HasLoadOrder || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        var pending = new List<(Node3D Marker, string Key)>();
        var markers = new List<Marker3D>();
        CollectMarkers(cellRoot, markers);
        foreach (var marker in markers)
        {
            if (!marker.IsInGroup(Group) || !marker.HasMeta(BaseKeyMeta) || marker.HasNode(NodeName)) continue;
            using var keyVar = marker.GetMeta(BaseKeyMeta);
            if (keyVar.AsString() is { Length: > 0 } key) pending.Add((marker, key));
        }
        CollectLoopingObjects(cellRoot, pending);
        if (pending.Count == 0) return 0;
        var resolved = new Dictionary<string, MarkerFacts?>(StringComparer.OrdinalIgnoreCase);
        if (!PlayRecordAccess.TryReadActiveRecords(records => ResolveAll(records, pending.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase), resolved),
                out _, ex => GD.PushWarning($"[Audio] sound markers record read failed: {ex.Message}"))) return 0;
        int added = 0;
        foreach (var (marker, key) in pending)
        {
            if (!resolved.TryGetValue(key, out var facts) || facts is null) continue;
            if (_emitters >= MaxEmitters)
            {
                if (!_capWarned) GD.PushWarning($"[Audio] sound marker cap ({MaxEmitters}) reached; further markers stay silent.");
                _capWarned = true;
                break;
            }
            if (!GodotObject.IsInstanceValid(marker)) continue;
            marker.AddChild(new SoundMarkerEmitter { Name = NodeName, _marker = facts, _counted = true });
            _emitters++;
            added++;
        }
        return added;
    }

    private static void CollectMarkers(Node node, List<Marker3D> output)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Marker3D marker) output.Add(marker);
            CollectMarkers(child, output);
        }
    }

    private static void CollectLoopingObjects(Node node, List<(Node3D Marker, string Key)> pending)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Node3D item && !item.HasNode(NodeName))
            {
                using var typeVar = item.GetMeta(BaseTypeMeta, "");
                if (ObjectLoopSounds.MayLoop(typeVar.AsString()))
                {
                    using var keyVar = item.GetMeta(BaseKeyMeta, "");
                    if (keyVar.AsString() is { Length: > 0 } key) pending.Add((item, key));
                }
            }
            CollectLoopingObjects(child, pending);
        }
    }

    private static bool ResolveAll(RecordSource records, IEnumerable<string> keys, Dictionary<string, MarkerFacts?> resolved)
    {
        int session = GameLoader.SessionId;
        foreach (var text in keys)
        {
            if (Known.TryGet(session, text, out var hit)) { resolved[text] = hit; continue; }
            MarkerFacts? facts = null;
            try
            {
                facts = GameLoader.TryParseKey(text, out var key) ? Read(records, key) : null;
                Known.Set(session, text, facts);
            }
            catch (RadicleException e) { GD.PushWarning($"[Audio] sound marker {text}: {e.Message}"); }
            resolved[text] = facts;
        }
        return true;
    }

    private static MarkerFacts? Read(RecordSource records, FormKey key)
    {
        var env = records.Environment;
        if (records.Winner(key) is not { } soun) return null;
        string signature = env.Info(soun).Signature;
        if (ObjectLoopSounds.FieldPath(signature) is { } loopPath) return ReadLoop(records, records.LinkKey(soun, loopPath));
        if (signature != "SOUN") return null;
        var marker = env.SoundMarker(soun);
        if (marker.Descriptor is not { } descriptorKey || records.Winner(descriptorKey) is not { } sndr) return null;
        if (SoundDescriptors.Read(records, sndr) is not { } facts) return null;
        var repeat = marker.Repeat;
        return new MarkerFacts(facts, SoundMarkerPlan.Of(AnyLooping(facts), repeat?.MinTime, repeat?.MaxTime, repeat?.Stackable),
            SoundDescriptors.Range(records, sndr), env.Conditions(sndr).Count > 0 ? descriptorKey : null);
    }

    private static MarkerFacts? ReadLoop(RecordSource records, FormKey? descriptorKey) =>
        descriptorKey is { } sndrKey && records.Winner(sndrKey) is { } sndr && SoundDescriptors.Read(records, sndr) is { } facts
            ? new MarkerFacts(facts, SoundMarkerPlan.Of(true, null, null, null), SoundDescriptors.Range(records, sndr),
                records.Environment.Conditions(sndr).Count > 0 ? sndrKey : null)
            : null;

    private static bool AnyLooping(SoundShotFacts facts) => facts.Looping || (facts.Children?.Any(AnyLooping) ?? false);
}

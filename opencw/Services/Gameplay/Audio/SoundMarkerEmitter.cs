using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using OpenCommonwealth.Services.Interaction;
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
    private const string BaseEditorIdMeta = "fo4_base_editor_id";
    private const string CellFormKeyMeta = "fo4_cell_form_key";
    private static readonly StringName GroupSn = new(Group);
    private static readonly NodePath NodeNamePath = new(NodeName);
    private static readonly StringName BaseKeyMetaSn = new(BaseKeyMeta);
    private static readonly StringName BaseTypeMetaSn = new(BaseTypeMeta);
    private static readonly StringName BaseEditorIdMetaSn = new(BaseEditorIdMeta);
    private static readonly StringName CellFormKeyMetaSn = new(CellFormKeyMeta);
    private static readonly StringName RefKeyMetaSn = new(CellTscnWriter.FormKeyMeta);
    private static readonly Dictionary<ulong, CellTally> Cells = new();
    private static readonly SemaphoreSlim LoadConcurrency = new(2, 2);
    private static readonly SemaphoreSlim ResolveGate = new(1, 1);

    private static readonly object KnownGate = new();
    private static readonly BoundedLru<string, MarkerFacts?> Known = new(Capacity, StringComparer.OrdinalIgnoreCase);
    private static readonly List<SoundMarkerEmitter> ActiveEmitters = new();
    private static int _externalTickerCount;
    private static bool UseExternalTicker => _externalTickerCount > 0;
    private static int _emitters;
    private static bool _capWarned;

    internal sealed record MarkerFacts(SoundShotFacts Facts, SoundMarkerPlan Plan, HearRange? Range, FormKey? Gate);

    private sealed class CellTally(ulong id, string label)
    {
        public readonly ulong Id = id;
        public readonly string Label = label;
        public int Bound;
        public int Live;
        public int Started;
    }

    private readonly HashSet<string> _missing = new(StringComparer.OrdinalIgnoreCase);
    private MarkerFacts? _marker;
    private CellTally? _tally;
    private string _label = "";
    private string _refKey = "";
    private IReadOnlyList<string>? _firedGates;
    private double _sinceCheck;
    private bool _counted;
    private bool _started;
    private bool _loadingAsync;
    private AudioStreamPlayer3D? _voice;
    private Godot.Timer? _gap;
    private int _mixSeen = SoundSnapshots.Version;
    private double _mixVolume;
    private float _shotDb;
    private double _firedVolume = 1.0;
    private bool _occlusionAttached;
    private string? _firedCategory;

    public static void SetExternalTicker(bool enabled)
    {
        bool wasEnabled = UseExternalTicker;
        _externalTickerCount = enabled ? _externalTickerCount + 1 : Math.Max(0, _externalTickerCount - 1);
        bool nowEnabled = UseExternalTicker;
        if (wasEnabled == nowEnabled) return;
        for (int i = ActiveEmitters.Count - 1; i >= 0; i--)
        {
            var emitter = ActiveEmitters[i];
            if (!GodotObject.IsInstanceValid(emitter))
            {
                ActiveEmitters.RemoveAt(i);
                continue;
            }
            emitter.SetProcess(!nowEnabled);
        }
    }

    public static void TickActiveEmitters(double delta)
    {
        for (int i = ActiveEmitters.Count - 1; i >= 0; i--)
        {
            var emitter = ActiveEmitters[i];
            if (!GodotObject.IsInstanceValid(emitter) || !emitter.IsInsideTree())
            {
                ActiveEmitters.RemoveAt(i);
                continue;
            }
            if (emitter.CanProcess())
                emitter.TickEmitter(delta);
        }
    }

    public override void _Ready()
    {
        base._Ready();
        SetProcess(!UseExternalTicker);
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
            Bus = MixBuses.ForClass(AudioSpatialClass.DiegeticWorld),
            MaxDistance = config.MaxDistance,
            UnitSize = config.UnitSize,
            MaxPolyphony = config.MaxPolyphony,
        };
        AddChild(_voice);
        DistanceFadeNode.Apply(_voice, marker.Range?.Output);
        VoiceOcclusion.Attach(_voice, 0f, marker.Range?.Occlusion ?? OcclusionProfile.Default, AudioRayPriority.Tier3Ambient);
        if (config.NeedsGapTimer)
        {
            _gap = new Godot.Timer { Name = "Gap", OneShot = true };
            _gap.Timeout += Fire;
            AddChild(_gap);
        }
        if (marker.Plan.Mode == SoundMarkerMode.Loop) _voice.Finished += Replay;
        if (marker.Plan.Mode != SoundMarkerMode.Repeat)
        {
            if (CanProcess()) Fire();
            return;
        }
        _gap!.Start(marker.Plan.NextDelay(Random.Shared.NextDouble()));
    }

    public override void _Notification(int what)
    {
        if (what == NotificationEnterTree)
        {
            if (!ActiveEmitters.Contains(this)) ActiveEmitters.Add(this);
            SetProcess(!UseExternalTicker);
        }
        else if (what == NotificationExitTree)
        {
            ActiveEmitters.Remove(this);
        }
        if (what == NotificationUnpaused && _marker is { } marker && SoundMarkerEmitterRules.ShouldStartOnUnpause(_started, marker.Plan.Mode, CanProcess())) Fire();
        if (what == NotificationPredelete)
        {
            ActiveEmitters.Remove(this);
            if (_gap is not null && GodotObject.IsInstanceValid(_gap))
                _gap.Timeout -= Fire;
            if (_marker?.Plan.Mode == SoundMarkerMode.Loop && _voice is not null && GodotObject.IsInstanceValid(_voice))
                _voice.Finished -= Replay;
            if (_counted)
            {
                _counted = false;
                _emitters--;
                NoteFreed(_tally);
            }
        }
        base._Notification(what);
    }

    private static void NoteFreed(CellTally? tally)
    {
        if (tally is null || --tally.Live > 0) return;
        Cells.Remove(tally.Id);
        GD.Print($"[Audio] sound markers stopped: cell={tally.Label} emitters={tally.Bound} started={tally.Started} live={_emitters}/{MaxEmitters}");
    }

    private void NoteStarted(SoundShot shot)
    {
        if (_started || _tally is null || _marker is not { } marker) return;
        _tally.Started++;
        GD.Print($"[Audio] sound marker started: cell={_tally.Label} marker={_label} mode={marker.Plan.Mode} file={shot.File}");
    }

    public override void _Process(double delta) => TickEmitter(delta);

    private void TickEmitter(double delta)
    {
        if (_marker is not { } marker || _voice is null) return;
        if ((_sinceCheck += delta) >= SoundMarkerEmitterRules.GateRetrySeconds) Recheck(marker);
        if (_mixSeen == SoundSnapshots.Version) return;
        _mixSeen = SoundSnapshots.Version;
        double volume = SoundCategoryMix.Shared.Volume(_firedCategory ?? marker.Facts.Category);
        var action = SoundMarkerEmitterRules.EvaluateMixUpdate(volume, _voice.Playing, marker.Plan.Mode, CanProcess());
        bool wasSilent = !(_mixVolume > 0);
        _mixVolume = volume;
        if (action == SoundMarkerMixAction.Stop) _voice.Stop();
        else if (action == SoundMarkerMixAction.UpdateVolume) _voice.VolumeDb = SoundMarkerEmitterRules.ComputeScaledVolumeDb(_shotDb, volume, _firedVolume, SoundVariationPool.SilentDb);
        else if (action == SoundMarkerMixAction.RestartLoop && wasSilent) Fire();
    }

    private void Recheck(MarkerFacts marker)
    {
        _sinceCheck = 0;
        if (_voice!.Playing)
        {
            if (Silenced() || !FiredGatesHold()) _voice.Stop();
        }
        else if (marker.Plan.Mode == SoundMarkerMode.Loop) Fire();
    }

    private bool Silenced() => RefLoopAudio.IsSilenced(_refKey);

    private bool FiredGatesHold() =>
        _firedGates?.All(gate => !GameLoader.TryParseKey(gate, out var key) || SoundDescriptors.GateHolds(key)) != false;

    private void Replay()
    {
        if (CanProcess()) Fire();
    }

    private void Fire()
    {
        if (_marker is not { } marker || _voice is null || (marker.Plan.Mode == SoundMarkerMode.Loop && _voice.StreamPaused)) return;
        if (Silenced() || marker.Gate is { } gate && !SoundDescriptors.GateHolds(gate))
        {
            WaitForGate(marker);
            return;
        }
        if (marker.Plan.Mode != SoundMarkerMode.Repeat) _gap?.Stop();
        try
        {
            StartShot(marker);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"[Audio] sound marker {Name}: {e.Message}");
        }
        if (marker.Plan.Mode == SoundMarkerMode.Repeat) _gap?.Start(marker.Plan.NextDelay(Random.Shared.NextDouble()));
    }

    private void WaitForGate(MarkerFacts marker)
    {
        double repeatDelay = marker.Plan.Mode == SoundMarkerMode.Repeat ? marker.Plan.NextDelay(Random.Shared.NextDouble()) : 0.0;
        _gap?.Start(SoundMarkerEmitterRules.ResolveGateRetryDelay(marker.Plan.Mode, repeatDelay));
    }

    private void StartShot(MarkerFacts marker)
    {
        var playable = _missing.Count == 0 ? marker.Facts : marker.Facts.Without(_missing);
        if ((marker.Plan.Stackable || !_voice!.Playing) && playable is not null && SoundDescriptors.Plan(playable) is { } shot)
            PlayOrLoad(shot, SoundMarkerEmitterRules.StreamLoops(marker.Plan.Mode, shot.Looping, AnyLooping(marker.Facts)));
        else if (marker.Plan.Mode != SoundMarkerMode.Repeat && marker.Gate is not null && !_voice.Playing)
            _gap?.Start(SoundMarkerEmitterRules.GateRetrySeconds);
    }

    private void PlayOrLoad(SoundShot shot, bool loop)
    {
        if (GameAudio.TryGetCached(shot.File, loop, out var cached))
        {
            if (cached is not null) ApplyLoadedShot(shot, cached);
            else _missing.Add(shot.File);
        }
        else if (!_loadingAsync)
        {
            _loadingAsync = true;
            QueueAsyncAudioLoad(shot, loop);
        }
    }

    private void QueueAsyncAudioLoad(SoundShot shot, bool loop)
    {
        _ = Task.Run(() =>
        {
            AudioStreamWav? stream = null;
            LoadConcurrency.Wait();
            try
            {
                stream = GameAudio.Load(shot.File, loop);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PushWarning($"[Audio] async sound marker load failed ({shot.File}): {e.Message}");
            }
            finally
            {
                LoadConcurrency.Release();
            }
            Callable.From(() => CompleteAsyncLoad(shot, stream)).CallDeferred();
        });
    }

    private void CompleteAsyncLoad(SoundShot shot, AudioStreamWav? stream)
    {
        _loadingAsync = false;
        if (!GodotObject.IsInstanceValid(this)) return;
        if (stream is null) _missing.Add(shot.File);
        if (!IsInsideTree() || !CanProcess()) return;
        if (_marker is not { } marker || _voice is null || !GodotObject.IsInstanceValid(_voice)) return;
        if (stream is null || Silenced()) return;
        if (!marker.Plan.Stackable && _voice.Playing) return;
        ApplyLoadedShot(shot, stream);
    }

    private void ApplyLoadedShot(SoundShot shot, AudioStreamWav stream)
    {
        if (_voice is null) return;
        _voice.Stream = stream;
        _voice.VolumeDb = _shotDb = shot.VolumeDb;
        _firedCategory = shot.Category;
        _firedVolume = SoundCategoryMix.Shared.Volume(shot.Category);
        _voice.PitchScale = shot.Pitch;
        _firedGates = shot.Gates;
        _voice.Play();
        NoteStarted(shot);
        _started = true;
        AttachOcclusion();
    }

    private void AttachOcclusion()
    {
        if (_occlusionAttached) return;
        _occlusionAttached = true;
        if (_voice is not { } voice || !GodotObject.IsInstanceValid(voice)) return;
        VoiceOcclusion.Attach(voice, 0f, _marker?.Range?.Occlusion ?? OcclusionProfile.Default, AudioRayPriority.Tier3Ambient);
    }

    public static int Bind(Node cellRoot)
    {
        if (Engine.IsEditorHint() || !GameLoader.HasLoadOrder || !GodotObject.IsInstanceValid(cellRoot)) return 0;
        var pending = new List<(Node3D Marker, string Key)>();
        CollectCandidates(cellRoot, pending);
        if (pending.Count == 0) return 0;
        var cell = (cellRoot.GetInstanceId(), CellLabel(cellRoot));
        int session = GameLoader.SessionId;
        var resolved = new Dictionary<string, MarkerFacts?>(StringComparer.OrdinalIgnoreCase);
        var uncached = new List<string>();
        lock (KnownGate)
        {
            foreach (var key in pending.Select(p => p.Key).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Known.TryGet(session, key, out var hit))
                    resolved[key] = hit;
                else
                    uncached.Add(key);
            }
        }
        if (uncached.Count == 0)
            return AttachResolved(pending, resolved, requireInTree: false, cell);
        bool wasInTree = cellRoot.IsInsideTree();
        _ = Task.Run(() =>
        {
            ResolveGate.Wait();
            bool ok;
            bool resolvedOk;
            try
            {
                ok = PlayRecordAccess.TryReadActiveRecords(
                    records => GameLoader.SessionId == session && ResolveAll(records, session, uncached, resolved),
                    out resolvedOk,
                    ex => GD.PushWarning($"[Audio] sound markers record read failed: {ex.Message}"));
            }
            finally
            {
                ResolveGate.Release();
            }
            if (!ok || !resolvedOk) return;
            Callable.From(() =>
            {
                if (GameLoader.SessionId != session) return;
                AttachResolved(pending, resolved, requireInTree: wasInTree, cell);
            }).CallDeferred();
        });
        return 0;
    }

    private static int AttachResolved(List<(Node3D Marker, string Key)> pending, Dictionary<string, MarkerFacts?> resolved, bool requireInTree, (ulong Id, string Label) cell)
    {
        int added = 0;
        CellTally? tally = null;
        foreach (var (marker, key) in SoundMarkerEmitterRules.MarkersFirst(pending, p => GodotObject.IsInstanceValid(p.Marker) && p.Marker.IsInGroup(GroupSn)))
        {
            if (!resolved.TryGetValue(key, out var facts) || facts is null) continue;
            if (_emitters >= MaxEmitters)
            {
                if (!_capWarned) GD.PushWarning($"[Audio] sound marker cap ({MaxEmitters}) reached; further markers stay silent.");
                _capWarned = true;
                break;
            }
            if (!GodotObject.IsInstanceValid(marker) || marker.IsQueuedForDeletion() || (requireInTree && !marker.IsInsideTree()) || marker.HasNode(NodeNamePath)) continue;
            tally ??= TallyOf(cell);
            tally.Bound++;
            tally.Live++;
            _emitters++;
            added++;
            marker.AddChild(new SoundMarkerEmitter { Name = NodeName, _marker = facts, _counted = true, _tally = tally, _label = MarkerLabel(marker, key), _refKey = RefKeyOf(marker) });
        }
        if (tally is not null) GD.Print($"[Audio] sound markers bound: cell={tally.Label} emitters={added} live={_emitters}/{MaxEmitters}");
        return added;
    }

    private static string RefKeyOf(Node3D marker)
    {
        if (!marker.HasMeta(RefKeyMetaSn)) return "";
        using var meta = marker.GetMeta(RefKeyMetaSn);
        return PlayTravelRouter.NormalizeKey(meta.AsString());
    }

    private static CellTally TallyOf((ulong Id, string Label) cell)
    {
        if (!Cells.TryGetValue(cell.Id, out var tally)) Cells[cell.Id] = tally = new CellTally(cell.Id, cell.Label);
        return tally;
    }

    private static string CellLabel(Node cellRoot)
    {
        string name = cellRoot.Name.ToString();
        if (!cellRoot.HasMeta(CellFormKeyMetaSn)) return name;
        using var key = cellRoot.GetMeta(CellFormKeyMetaSn);
        return $"{name}({key.AsString()})";
    }

    private static string MarkerLabel(Node3D marker, string baseKey)
    {
        string name = marker.Name.ToString();
        if (!marker.HasMeta(BaseEditorIdMetaSn)) return $"{name}[{baseKey}]";
        using var editorId = marker.GetMeta(BaseEditorIdMetaSn);
        return $"{name}[{editorId.AsString()} {baseKey}]";
    }

    private static void CollectCandidates(Node node, List<(Node3D Marker, string Key)> pending)
    {
        if (!GodotObject.IsInstanceValid(node)) return;
        for (int i = 0, count = node.GetChildCount(); i < count; i++)
        {
            var child = node.GetChild(i);
            if (!GodotObject.IsInstanceValid(child)) continue;
            if (child is Node3D item && !item.HasNode(NodeNamePath) && item.HasMeta(BaseKeyMetaSn))
            {
                bool isSoundMarker = item is Marker3D && item.IsInGroup(GroupSn);
                bool mayLoop = false;
                if (!isSoundMarker && item.HasMeta(BaseTypeMetaSn))
                {
                    using var typeVar = item.GetMeta(BaseTypeMetaSn);
                    mayLoop = ObjectLoopSounds.MayLoop(typeVar.AsString());
                }
                if (isSoundMarker || mayLoop)
                {
                    using var keyVar = item.GetMeta(BaseKeyMetaSn);
                    if (keyVar.AsString() is { Length: > 0 } key) pending.Add((item, key));
                }
            }
            CollectCandidates(child, pending);
        }
    }

    private static bool ResolveAll(RecordSource records, int session, IEnumerable<string> keys, Dictionary<string, MarkerFacts?> resolved)
    {
        foreach (var text in keys)
        {
            if (GameLoader.SessionId != session) return false;
            bool hasHit;
            MarkerFacts? hit;
            lock (KnownGate)
                hasHit = Known.TryGet(session, text, out hit);
            if (hasHit) { resolved[text] = hit; continue; }
            MarkerFacts? facts = null;
            try
            {
                facts = GameLoader.TryParseKey(text, out var key) ? Read(records, key) : null;
                lock (KnownGate)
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
        if (ObjectLoopSounds.SoundPath(signature) is { } soundPath)
            return ReadLoop(records, records.LinkKey(soun, soundPath)) is { } hum && AnyLooping(hum.Facts) ? hum : null;
        if (signature != "SOUN") return null;
        var marker = env.SoundMarker(soun);
        if (marker.Descriptor is not { } descriptorKey || records.Winner(descriptorKey) is not { } sndr) return null;
        if (SoundDescriptors.Read(records, sndr) is not { } facts) return null;
        var repeat = marker.Repeat;
        return new MarkerFacts(facts, SoundMarkerPlan.Of(AnyLooping(facts), repeat?.MinTime, repeat?.MaxTime, repeat?.Stackable),
            SoundDescriptors.Range(records, sndr), AmbientSoundRules.HasGate(facts) ? descriptorKey : null);
    }

    private static MarkerFacts? ReadLoop(RecordSource records, FormKey? descriptorKey) =>
        descriptorKey is { } sndrKey && records.Winner(sndrKey) is { } sndr && SoundDescriptors.Read(records, sndr) is { } facts
            ? new MarkerFacts(facts, SoundMarkerPlan.Of(true, null, null, null), SoundDescriptors.Range(records, sndr),
                AmbientSoundRules.HasGate(facts) ? sndrKey : null)
            : null;

    private static bool AnyLooping(SoundShotFacts facts) => facts.Looping || (facts.Children?.Any(AnyLooping) ?? false);
}

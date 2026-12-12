using Godot;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth.Services.Audio;

public partial class VoiceOcclusion : Godot.Timer
{
    public const string NodeName = "VoiceOcclusion";

    private AudioStreamPlayer3D? _voice;
    private float _baseVolumeDb;
    private float _openCutoffHz;
    private float _openFilterDb;
    private float _amount;
    private float _target;
    private float _lift;
    private bool _overridden;
    private OcclusionProfile _profile;
    private readonly Godot.Collections.Array<Rid> _skip = new();

    public static void Attach(AudioStreamPlayer3D voice, float lift = 0f) => Attach(voice, lift, OcclusionProfile.Default);

    public static void Attach(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile)
    {
        if (!GodotObject.IsInstanceValid(voice)) return;
        if (voice.GetNodeOrNull<VoiceOcclusion>(NodeName) is { } existing)
        {
            ApplyProfile(existing, lift, profile);
            return;
        }
        if (SpatialAttacher is not null && SpatialAttacher.GetInvocationList().Length > 0)
        {
            SpatialAttacher.Invoke(voice, lift, profile);
            return;
        }
        AttachDirect(voice, lift, profile);
    }

    public static VoiceOcclusion? AttachDirect(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile)
    {
        if (!GodotObject.IsInstanceValid(voice)) return null;
        if (voice.GetNodeOrNull<VoiceOcclusion>(NodeName) is { } existing)
        {
            ApplyProfile(existing, lift, profile);
            return existing;
        }
        if (!voice.IsInsideTree()) return null;
        var probe = new VoiceOcclusion
        {
            Name = NodeName,
            ProcessCallback = TimerProcessCallback.Physics,
            WaitTime = SoundOcclusionRules.ProbeSeconds,
            OneShot = false,
            _voice = voice,
            _baseVolumeDb = voice.VolumeDb,
            _openCutoffHz = voice.AttenuationFilterCutoffHz,
            _openFilterDb = voice.AttenuationFilterDb,
            _lift = lift,
            _profile = profile,
        };
        voice.AddChild(probe);
        probe.Timeout += probe.Probe;
        probe.SetProcess(false);
        probe.Start();
        probe.Probe();
        probe._amount = probe._target;
        probe.Apply();
        return probe;
    }

    private static void ApplyProfile(VoiceOcclusion probe, float lift, OcclusionProfile profile)
    {
        if (probe._lift == lift && probe._profile == profile) return;
        bool hadStatic = SoundOcclusionRules.ClampAttenuation(probe._profile.StaticAttenuationDb) != 0f;
        probe._lift = lift;
        probe._profile = profile;
        probe.Probe();
        if (probe._amount != 0f || probe._overridden || hadStatic || SoundOcclusionRules.ClampAttenuation(profile.StaticAttenuationDb) != 0f)
            probe.Apply();
    }

    public static System.Action<AudioStreamPlayer3D, float, OcclusionProfile>? SpatialAttacher;

    public static void AttachSpatial(AudioStreamPlayer3D voice, float lift = 0f) => AttachSpatial(voice, lift, OcclusionProfile.Default);

    public static void AttachSpatial(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile)
    {
        if (SpatialAttacher is not null && SpatialAttacher.GetInvocationList().Length > 0)
            SpatialAttacher.Invoke(voice, lift, profile);
        else AttachDirect(voice, lift, profile);
    }

    public override void _Process(double delta)
    {
        var settings = CurrentSettings();
        _amount = SoundOcclusionRules.Step(_amount, _target, (float)delta, settings);
        Apply();
        if (_amount == _target) SetProcess(false);
    }

    private void Probe()
    {
        if (TargetAmount() is not { } target) return;
        if (target == _target) return;
        _target = target;
        SetProcess(true);
    }

    private void Apply()
    {
        if (_voice is not { } voice || !GodotObject.IsInstanceValid(voice)) return;
        if (_amount == 0f && _overridden && SoundOcclusionRules.ClampAttenuation(_profile.StaticAttenuationDb) == 0f)
        {
            _overridden = false;
            voice.AttenuationFilterCutoffHz = _openCutoffHz;
            voice.AttenuationFilterDb = _openFilterDb;
            voice.VolumeDb = _baseVolumeDb;
            return;
        }
        var mix = SoundOcclusionRules.Mix(_amount, _openCutoffHz, _openFilterDb, _profile, CurrentSettings());
        voice.AttenuationFilterCutoffHz = mix.CutoffHz;
        voice.AttenuationFilterDb = mix.FilterDb;
        voice.VolumeDb = _baseVolumeDb + mix.VolumeOffsetDb + ExteriorWeatherDb(_amount);
        _overridden = _amount != 0f || SoundOcclusionRules.ClampAttenuation(_profile.StaticAttenuationDb) != 0f;
    }

    private float? TargetAmount()
    {
        int blockers = CountBlockers();
        int found = blockers < 0 ? -1 : blockers;
        return found < 0 ? null : SoundOcclusionRules.AmountFor(found, CurrentSettings());
    }

    private int CountBlockers()
    {
        if (_voice is not { } voice || !GodotObject.IsInstanceValid(voice) || !voice.IsInsideTree() || !voice.Playing) return -1;
        if (voice.GetViewport()?.GetCamera3D() is not { } listener || voice.GetWorld3D()?.DirectSpaceState is not { } space) return -1;
        return CountBlockers(voice, listener.GlobalPosition, space);
    }

    private int CountBlockers(AudioStreamPlayer3D voice, Vector3 from, PhysicsDirectSpaceState3D space)
    {
        var at = voice.GlobalPosition + Vector3.Up * _lift;
        float distance = (float)from.DistanceTo(at);
        if (distance <= SoundOcclusionRules.SourceClearance) return 0;
        float length = SoundOcclusionRules.ProbeLength(distance, voice.MaxDistance);
        if (length <= 0f) return -1;
        return CountBlockers(from, at, distance, length, space);
    }

    private int CountBlockers(Vector3 from, Vector3 at, float distance, float length, PhysicsDirectSpaceState3D space)
    {
        var query = PhysicsRayQueryParameters3D.Create(from, from + (at - from) / distance * length, PhysicsLayers.PlayerMask);
        _skip.Clear();
        int blockers = 0;
        for (int cast = 0; cast < SoundOcclusionRules.MaxCasts; cast++)
        {
            query.Exclude = _skip;
            var hit = space.IntersectRay(query);
            if (hit.Count == 0) return blockers;
            if (hit["collider"].AsGodotObject() is StaticBody3D) blockers++;
            _skip.Add(hit["rid"].AsRid());
        }
        return blockers;
    }

    private float ExteriorWeatherDb(float amount) =>
        amount == 0f ? 0f : (float)AcousticSpaceState.Shared.ExteriorWeatherAttenuationDb * amount;

    private OcclusionSettings CurrentSettings() => OcclusionSettingsLive.Current;
}

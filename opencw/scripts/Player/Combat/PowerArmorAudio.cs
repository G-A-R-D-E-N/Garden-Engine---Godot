using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using RecordSource = OpenCommonwealth.Services.RecordSource;

namespace OpenCommonwealth;

internal sealed class PowerArmorAudio
{
    private const ulong LoopRetryMilliseconds = 1000;

    // Set by each motion step that thrusts, consumed by the next tick.
    internal static bool JetpackThrusting;

    private static readonly Dictionary<string, (string Key, string EditorId)> Objects = new();
    private static int _objectsSession = -1;
    private static (string Key, int Session)? _snapshot;

    private readonly CharacterBody3D _player;
    private PowerArmorFrame? _frame;
    private int _restores;
    private double _charge;
    private bool _sprinting;
    private Loop _hum;
    private Loop _thrust;

    private struct Loop
    {
        public AudioStreamPlayer? Player;
        public ulong RetryAt;
    }

    public PowerArmorAudio(CharacterBody3D wearer)
    {
        _player = wearer;
        _player.TreeExiting += () => { Muffle(false); RainOnVisor(false); };
    }

    public void Tick(PowerArmorSession session)
    {
        if (!_player.IsInsideTree()) return;
        var frame = session.Occupied;
        var charge = frame is { HasCore: true } ? frame.CoreCharge : 0;
        var steady = frame is not null && ReferenceEquals(frame, _frame) && _restores == session.RestoreCount;
        if (steady)
        {
            var (depleted, reloaded) = Battery(_charge, charge);
            if (depleted) Play("PowerArmorBatteryLevelDepleted_DO");
            if (reloaded)
            {
                Play("PowerArmorBatteryAutoLoadSound_DO");
                Play("PowerArmorBatteryLevelMaximumSound_DO");
            }
        }
        (_frame, _restores, _charge) = (frame, session.RestoreCount, charge);

        var sprinting = frame is not null && !session.PowerLost && _player is PlayerController { IsSprinting: true };
        if (sprinting != _sprinting && frame is not null)
            Play(sprinting ? "PowerArmorBatteryDrainSound_DO" : "PowerArmorBatteryRechargeSound_DO");
        _sprinting = sprinting;

        var thrusting = JetpackThrusting;
        JetpackThrusting = false;
        Hold(ref _thrust, frame is not null && thrusting, "JetpackThrustSound_DO");

        var inside = frame is not null && _player.GetNodeOrNull<CameraRig>("CameraRig")?.Mode is CameraMode.FirstPerson or CameraMode.IronSights;
        Hold(ref _hum, inside, "PowerArmorInteriorHumSound_DO");
        Muffle(inside);
        ToggleVisorImad("IMod_PowerArmorHud_DO", inside);
        RainOnVisor(inside && Lighting.EnvironmentController.Active is { OutdoorPrecipitation: > 0, OutdoorSnow: false } weather
            && weather.PrecipitationExposureAt(_player.GlobalPosition) > 0);
    }

    private static void RainOnVisor(bool wanted) => ToggleVisorImad("IMod_PowerArmorHudRain_DO", wanted);

    private static void ToggleVisorImad(string defaultObject, bool wanted)
    {
        if (Resolve(defaultObject) is not { } modifier) return;
        var blender = PlayImageSpaceHost.Modifiers;
        if (!wanted) blender.Remove(modifier.Key);
        else if (!blender.IsActive(modifier.Key))
        {
            PlayImageSpaceHost.EnsureResolver();
            blender.Apply(modifier.Key);
        }
    }

    // A core only gains charge inside the suit when a spare replaces an emptied one.
    internal static (bool Depleted, bool Reloaded) Battery(double before, double after)
    {
        var reloaded = after > before;
        return (reloaded || (before > 0 && after <= 0), reloaded);
    }

    private void Play(string defaultObject)
    {
        if (Resolve(defaultObject) is { } sound) MenuSounds.PlayEditorId(_player, sound.EditorId);
    }

    private void Hold(ref Loop loop, bool wanted, string defaultObject)
    {
        var playing = GodotObject.IsInstanceValid(loop.Player);
        if (!wanted)
        {
            if (playing) loop.Player!.QueueFree();
            loop = default;
            return;
        }
        if (playing || Time.GetTicksMsec() < loop.RetryAt) return;
        loop.RetryAt = Time.GetTicksMsec() + LoopRetryMilliseconds;
        if (Resolve(defaultObject) is { } sound) loop.Player = MenuSounds.PlayEditorId(_player, sound.EditorId, loop: true);
    }

    private static void Muffle(bool inside)
    {
        // A new record session has already dropped its snapshot stack.
        if (_snapshot is { } old && old.Session != PlayRecordAccess.RecordSessionId) _snapshot = null;
        if (inside == _snapshot.HasValue) return;
        if (_snapshot is { } pushed)
        {
            SoundSnapshots.Set(pushed.Key, false);
            _snapshot = null;
        }
        else if (Resolve("PowerArmorInteriorSoundCategorySnapshot_DO") is { } snapshot)
        {
            SoundSnapshots.Set(snapshot.Key, true);
            _snapshot = (snapshot.Key, PlayRecordAccess.RecordSessionId);
        }
    }

    private static (string Key, string EditorId)? Resolve(string defaultObject)
    {
        if (!PlayRecordAccess.HasRecords) return null;
        if (_objectsSession != PlayRecordAccess.RecordSessionId)
        {
            _objectsSession = PlayRecordAccess.RecordSessionId;
            Objects.Clear();
        }
        if (!Objects.TryGetValue(defaultObject, out var found))
        {
            if (!PlayRecordAccess.TryReadRecords(records => Read(records, defaultObject), out found,
                    ex => GD.PushWarning($"[PowerArmor] sound {defaultObject} unavailable: {ex.Message}"))) return null;
            Objects[defaultObject] = found;
        }
        return found.Key is null ? null : found;
    }

    private static (string Key, string EditorId) Read(RecordSource records, string defaultObject) =>
        NpcPowerArmor.DefaultObject(records, defaultObject) is { } key && records.Winner(key) is { } record
            ? (key.ToString(), records.Info(record).EditorId ?? "")
            : default;
}

using System;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth.Services.Interaction;

public sealed class LiveInputLayerService : IInputLayerService
{
    private readonly PlayerControlLock _controls;
    private readonly FastTravelState _travel;
    private readonly Func<string?>? _eligibilityRefusal;

    public LiveInputLayerService(PlayerControlLock controls, FastTravelState travel, Func<string?>? eligibilityRefusal = null)
    {
        _controls = controls;
        _travel = travel;
        _eligibilityRefusal = eligibilityRefusal;
    }

    private static readonly (InputLayerFlags Core, PlayerControlMask Live)[] Flags =
    [
        (InputLayerFlags.Movement, PlayerControlMask.Movement),
        (InputLayerFlags.Fighting, PlayerControlMask.Fighting),
        (InputLayerFlags.CamSwitch, PlayerControlMask.CamSwitch),
        (InputLayerFlags.Looking, PlayerControlMask.Looking),
        (InputLayerFlags.Sneaking, PlayerControlMask.Sneaking),
        (InputLayerFlags.Menu, PlayerControlMask.Menu),
        (InputLayerFlags.Activate, PlayerControlMask.Activate),
        (InputLayerFlags.JournalTabs, PlayerControlMask.JournalTabs),
        (InputLayerFlags.Vats, PlayerControlMask.Vats),
        (InputLayerFlags.Favorites, PlayerControlMask.Favorites),
        (InputLayerFlags.Running, PlayerControlMask.Running),
        (InputLayerFlags.Sprinting, PlayerControlMask.Sprinting),
        (InputLayerFlags.ZKey, PlayerControlMask.ZKey),
    ];

    private static string Id(int id) => PlayerControlLock.LayerPrefix + id.ToString(CultureInfo.InvariantCulture);

    public int CreateLayer(InputLayerFlags disabledFlags, string ownerTag)
    {
        var name = _controls.AllocateLayerId();
        var id = int.Parse(name.AsSpan(PlayerControlLock.LayerPrefix.Length), CultureInfo.InvariantCulture);
        SetLayerFlags(id, disabledFlags);
        return id;
    }

    public bool ReleaseLayer(int layerId) => _controls.Delete(Id(layerId));

    public bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags)
    {
        var id = Id(layerId);
        if (!_controls.TryGetLayer(id, out _, out _)) return false;
        var mask = PlayerControlMask.None;
        foreach (var flag in Flags)
            if ((disabledFlags & flag.Core) != 0) mask |= flag.Live;
        return _controls.SetLayer(id, mask, (disabledFlags & InputLayerFlags.FastTravel) != 0);
    }

    public InputLayerFlags GetEffectiveDisabledFlags()
    {
        var result = !_travel.Enabled || _controls.FastTravelDisabled ? InputLayerFlags.FastTravel : InputLayerFlags.None;
        foreach (var flag in Flags)
            if (_controls.IsDisabled(flag.Live)) result |= flag.Core;
        return result;
    }

    public bool IsControlEnabled(InputLayerFlags control) => (GetEffectiveDisabledFlags() & control) == 0;
    public bool IsFastTravelEnabled() => IsControlEnabled(InputLayerFlags.FastTravel) && _eligibilityRefusal?.Invoke() is null;
    public bool SetFastTravelEnabled(bool enabled) { _travel.Enabled = enabled; return true; }
    public bool SetCameraSwitchEnabled(int layerId, bool enabled) => SetFlag(layerId, PlayerControlMask.CamSwitch, enabled);
    public bool SetPlayerMovementEnabled(int layerId, bool enabled) => SetFlag(layerId, PlayerControlMask.Movement, enabled);
    public void ClearAllLayers() => _controls.ReleaseAllLayers();

    public bool SetLayerControlEnabled(int layerId, InputLayerFlags control, bool enabled)
    {
        var id = Id(layerId);
        var liveMask = Live(control);
        if (liveMask != PlayerControlMask.None)
            _controls.SetFlag(id, liveMask, enabled);
        if ((control & InputLayerFlags.FastTravel) != 0 && _controls.TryGetLayer(id, out var mask, out _))
            _controls.SetLayer(id, mask, !enabled);
        return true;
    }

    public bool IsLayerControlEnabled(int layerId, InputLayerFlags control)
    {
        var id = Id(layerId);
        if (!_controls.IsLayerFlagEnabled(id, Live(control))) return false;
        if ((control & InputLayerFlags.FastTravel) != 0 && _controls.TryGetLayer(id, out _, out var fastTravelDisabled) && fastTravelDisabled)
            return false;
        return true;
    }

    public bool SetPlayerControlsEnabled(InputLayerFlags control, bool enabled)
    {
        var liveMask = Live(control);
        if (liveMask != PlayerControlMask.None)
            _controls.SetFlag(PlayerControlLock.GameLayerId, liveMask, enabled);
        if ((control & InputLayerFlags.FastTravel) != 0)
            _controls.SetFastTravel(PlayerControlLock.GameLayerId, enabled);
        return true;
    }

    public bool SetFirstPersonGeometryShown(bool shown)
    {
        _controls.ShowFirstPersonGeometry = shown;
        return true;
    }

    public bool ShakeCamera(double strength, double duration)
    {
        _controls.CameraShakeHandler?.Invoke(strength, duration);
        return true;
    }

    public bool ForceFirstPerson()
    {
        _controls.ForceFirstPersonHandler?.Invoke();
        return true;
    }

    public bool ForceThirdPerson()
    {
        _controls.ForceThirdPersonHandler?.Invoke();
        return true;
    }

    private static PlayerControlMask Live(InputLayerFlags control)
    {
        var mask = PlayerControlMask.None;
        foreach (var flag in Flags)
            if ((control & flag.Core) != 0) mask |= flag.Live;
        return mask;
    }

    private bool SetFlag(int layerId, PlayerControlMask flag, bool enabled)
    {
        var id = Id(layerId);
        if (!_controls.TryGetLayer(id, out var mask, out var fastTravelDisabled)) return false;
        return _controls.SetLayer(id, enabled ? mask & ~flag : mask | flag, fastTravelDisabled);
    }
}

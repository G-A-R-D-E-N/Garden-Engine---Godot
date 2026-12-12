using System;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.World;

namespace OpenCommonwealth.Services.Interaction;

public sealed class LiveInputLayerService(PlayerControlLock controls, FastTravelState travel) : IInputLayerService
{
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
        var name = controls.AllocateLayerId();
        var id = int.Parse(name.AsSpan(PlayerControlLock.LayerPrefix.Length), CultureInfo.InvariantCulture);
        SetLayerFlags(id, disabledFlags);
        return id;
    }

    public bool ReleaseLayer(int layerId) => controls.Delete(Id(layerId));

    public bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags)
    {
        var id = Id(layerId);
        if (!controls.TryGetLayer(id, out _, out _)) return false;
        var mask = PlayerControlMask.None;
        foreach (var flag in Flags)
            if ((disabledFlags & flag.Core) != 0) mask |= flag.Live;
        return controls.SetLayer(id, mask, (disabledFlags & InputLayerFlags.FastTravel) != 0);
    }

    public InputLayerFlags GetEffectiveDisabledFlags()
    {
        var result = !travel.Enabled || controls.FastTravelDisabled ? InputLayerFlags.FastTravel : InputLayerFlags.None;
        foreach (var flag in Flags)
            if (controls.IsDisabled(flag.Live)) result |= flag.Core;
        return result;
    }

    public bool IsControlEnabled(InputLayerFlags control) => (GetEffectiveDisabledFlags() & control) == 0;
    public bool IsFastTravelEnabled() => IsControlEnabled(InputLayerFlags.FastTravel);
    public bool SetFastTravelEnabled(bool enabled) { travel.Enabled = enabled; return true; }
    public bool SetCameraSwitchEnabled(int layerId, bool enabled) => SetFlag(layerId, PlayerControlMask.CamSwitch, enabled);
    public bool SetPlayerMovementEnabled(int layerId, bool enabled) => SetFlag(layerId, PlayerControlMask.Movement, enabled);
    public void ClearAllLayers() => controls.ReleaseAllLayers();

    public bool SetLayerControlEnabled(int layerId, InputLayerFlags control, bool enabled)
    {
        controls.SetFlag(Id(layerId), Live(control), enabled);
        return true;
    }

    public bool IsLayerControlEnabled(int layerId, InputLayerFlags control) => controls.IsLayerFlagEnabled(Id(layerId), Live(control));

    public bool SetPlayerControlsEnabled(InputLayerFlags control, bool enabled)
    {
        controls.SetFlag(PlayerControlLock.GameLayerId, Live(control), enabled);
        return true;
    }

    public bool SetFirstPersonGeometryShown(bool shown)
    {
        controls.ShowFirstPersonGeometry = shown;
        return true;
    }

    public bool ShakeCamera(double strength, double duration)
    {
        controls.CameraShakeHandler?.Invoke(strength, duration);
        return true;
    }

    public bool ForceFirstPerson()
    {
        controls.ForceFirstPersonHandler?.Invoke();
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
        if (!controls.TryGetLayer(id, out var mask, out var fastTravelDisabled)) return false;
        return controls.SetLayer(id, enabled ? mask & ~flag : mask | flag, fastTravelDisabled);
    }
}

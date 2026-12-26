using OpenCommonwealth.Core;

namespace OpenCommonwealth.Simulation.Services;

public sealed class InputLayerService : IInputLayerService
{
    private readonly Dictionary<int, InputLayerFlags> _layers = new();
    private int _lastLayerId;
    private bool _fastTravelEnabled = true;

    public (double Strength, double Duration)? LastCameraShake { get; private set; }
    public int ForceFirstPersonCount { get; private set; }
    public int ForceThirdPersonCount { get; private set; }

    public int CreateLayer(InputLayerFlags disabledFlags, string ownerTag)
    {
        var id = checked(++_lastLayerId);
        _layers.Add(id, disabledFlags);
        return id;
    }

    public bool ReleaseLayer(int layerId) => _layers.Remove(layerId);

    public bool SetLayerFlags(int layerId, InputLayerFlags disabledFlags)
    {
        if (!_layers.ContainsKey(layerId)) return false;
        _layers[layerId] = disabledFlags;
        return true;
    }

    public bool IsControlEnabled(InputLayerFlags control) => (GetEffectiveDisabledFlags() & control) == 0;

    public InputLayerFlags GetEffectiveDisabledFlags()
    {
        var disabled = _fastTravelEnabled && !GameDifficulty.IsSurvival ? InputLayerFlags.None : InputLayerFlags.FastTravel;
        foreach (var layer in _layers.Values) disabled |= layer;
        return disabled;
    }

    public bool SetCameraSwitchEnabled(int layerId, bool enabled) => SetFlag(layerId, InputLayerFlags.CamSwitch, enabled);

    public bool SetPlayerMovementEnabled(int layerId, bool enabled) => SetFlag(layerId, InputLayerFlags.Movement, enabled);

    public bool SetLayerControlEnabled(int layerId, InputLayerFlags control, bool enabled)
    {
        if (layerId <= 0) return false;
        if (!_layers.TryGetValue(layerId, out var layer))
        {
            if (enabled || control == InputLayerFlags.None) return true;
            _lastLayerId = Math.Max(_lastLayerId, layerId);
        }
        _layers[layerId] = enabled ? layer & ~control : layer | control;
        return true;
    }

    public bool IsLayerControlEnabled(int layerId, InputLayerFlags control) =>
        !_layers.TryGetValue(layerId, out var layer) || (layer & control) == 0;

    public bool ShakeCamera(double strength, double duration)
    {
        LastCameraShake = (strength, duration);
        return true;
    }

    public bool ForceFirstPerson()
    {
        ForceFirstPersonCount++;
        return true;
    }

    public bool ForceThirdPerson()
    {
        ForceThirdPersonCount++;
        return true;
    }

    public bool SetFastTravelEnabled(bool enabled)
    {
        _fastTravelEnabled = enabled;
        return true;
    }

    public bool IsFastTravelEnabled() => IsControlEnabled(InputLayerFlags.FastTravel);

    public void ClearAllLayers() => _layers.Clear();

    private bool SetFlag(int layerId, InputLayerFlags flag, bool enabled) =>
        _layers.TryGetValue(layerId, out var layer) &&
        SetLayerFlags(layerId, enabled ? layer & ~flag : layer | flag);
}

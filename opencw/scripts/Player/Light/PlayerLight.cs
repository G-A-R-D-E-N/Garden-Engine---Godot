using System;
using Godot;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

internal static class PlayerLightBus
{
    internal static bool On;
    internal static bool InPowerArmor;
    internal static PlayerLightProfile? PipBoy;
    internal static PlayerLightProfile? Headlamp;
    internal static PlayerLightSettings? Settings;
}

internal sealed class PlayerLightHost
{
    private readonly OmniLight3D _omni;
    private readonly SpotLight3D _spot;
    private (PlayerLightProfile PipBoy, PlayerLightProfile Headlamp, PlayerLightSettings Settings) _profiles;
    private object? _for;
    private bool _profileReadFailed;
    private bool _profileReadWarned;
    private float _profileRetryCountdown;
    private bool _on;
    private bool _inPowerArmor;
    private bool _suppressed;
    private bool _appliedOnce;
    private bool _appliedOmni;
    private bool _appliedSpot;
    private OpenCommonwealth.Services.Ui.Hud.HudColor? _appliedUserColor;

    internal PlayerLightHost(Node3D parent)
    {
        _omni = new OmniLight3D { Name = "PipBoyOmniLight", Visible = false };
        _spot = new SpotLight3D { Name = "PowerArmorHeadlamp", Visible = false };
        parent.AddChild(_omni);
        parent.AddChild(_spot);
        _profiles = PlayerLightProfiles.ReadAll(null);
        PlayerLightBus.PipBoy = _profiles.PipBoy;
        PlayerLightBus.Headlamp = _profiles.Headlamp;
        PlayerLightBus.Settings = _profiles.Settings;
    }

    internal bool IsOn => _on;

    internal (PlayerLightProfile PipBoy, PlayerLightProfile Headlamp, PlayerLightSettings Settings) Profiles => _profiles;

    internal string? DebugState()
    {
        var selection = PlayerLightProfiles.Select(_profiles.PipBoy, _profiles.Headlamp, _on, _inPowerArmor);
        return $"{selection.Kind}:{selection.Profile?.EditorId ?? "none"}:{selection.Profile?.RangeMeters ?? 0f:0.###}";
    }

    internal void Toggle() => SetOn(!_on);

    internal void SetOn(bool on)
    {
        _on = on;
        PlayerLightBus.On = on;
        Apply();
    }

    internal void SetInPowerArmor(bool active)
    {
        _inPowerArmor = active;
        PlayerLightBus.InPowerArmor = active;
        Apply();
    }

    internal void SetSuppressed(bool suppressed)
    {
        if (_suppressed == suppressed) return;
        _suppressed = suppressed;
        Apply();
    }

    private void ApplyIfDirty()
    {
        bool wantSuppressed = !_inPowerArmor && GameUI.Current?.Menus.Stack.Top?.Id == "pipboy";
        if (_suppressed != wantSuppressed) { _suppressed = wantSuppressed; Apply(); return; }
        if (!_appliedOnce || (_on && _appliedUserColor != PipboyPrefs.UserColor)) Apply();
    }

    internal void RefreshProfiles()
    {
        var sources = UiRecordSources.Current();
        if (sources is null)
        {
            if (!_profileReadWarned) { _profileReadWarned = true; GD.PushWarning("[PlayerLight] record sources are not ready; light profiles will retry when records are ready"); }
            if (!_appliedOnce || _appliedOmni || _appliedSpot) Apply();
            return;
        }
        bool sameSource = ReferenceEquals(sources, _for);
        if (!sameSource) { _profileReadWarned = false; _profileRetryCountdown = 0f; }
        else if (!_profileReadFailed) { ApplyIfDirty(); return; }
        else if (_profileRetryCountdown > 0f) { _profileRetryCountdown -= 1f / 60f; ApplyIfDirty(); return; }
        try
        {
            var profiles = PlayerLightProfiles.ReadAll(sources.Records);
            _profiles = profiles;
            _for = sources;
            _profileReadFailed = false;
            _profileRetryCountdown = 0f;
            if (!profiles.PipBoy.Present && !profiles.Headlamp.Present)
            {
                if (!_profileReadWarned) { _profileReadWarned = true; GD.PushWarning("[PlayerLight] light profiles are not present in the active load order; player light will stay off until the load order changes"); }
                Apply();
                return;
            }
            _profileReadWarned = false;
            PlayerLightBus.PipBoy = profiles.PipBoy;
            PlayerLightBus.Headlamp = profiles.Headlamp;
            PlayerLightBus.Settings = profiles.Settings;
        }
        catch (Exception ex)
        {
            _for = sources;
            _profileReadFailed = true;
            _profileRetryCountdown = 1f;
            if (!_profileReadWarned) { _profileReadWarned = true; GD.PushError($"[PlayerLight] light profile read failed; will retry when records are ready: {ex.Message}"); }
        }
        Apply();
    }

    internal float StealthLevelAtDistance(float distanceMeters) =>
        PlayerLightProfiles.StealthLevel(_profiles.PipBoy, _profiles.Headlamp, _profiles.Settings, _on, _inPowerArmor, distanceMeters);

    private void Apply()
    {
        bool effectiveOn = _on && !(_suppressed && !_inPowerArmor);
        var selection = PlayerLightProfiles.Select(_profiles.PipBoy, _profiles.Headlamp, effectiveOn, _inPowerArmor);
        bool wantOmni = selection.Kind == PlayerLightKind.Omni;
        bool wantSpot = selection.Kind == PlayerLightKind.Spot;
        if (!_appliedOnce || _appliedOmni != wantOmni) { _omni.Visible = wantOmni; _appliedOmni = wantOmni; }
        if (!_appliedOnce || _appliedSpot != wantSpot) { _spot.Visible = wantSpot; _appliedSpot = wantSpot; }
        _appliedOnce = true;
        _appliedUserColor = PipboyPrefs.UserColor;
        if (!selection.Active) return;
        ApplyProfile(selection.Profile!, selection.Kind);
    }

    private void ApplyProfile(PlayerLightProfile profile, PlayerLightKind kind)
    {
        var color = PlayerLightProfiles.EffectiveColor(profile, _profiles.Settings, kind,
            PipboyPrefs.UserColor is { } user ? ((float)user.R, (float)user.G, (float)user.B) : null);
        Color tint = new(color.R, color.G, color.B);
        float range = profile.RangeMeters;
        float energy = Math.Max(0f, profile.EnergyScale);
        if (kind == PlayerLightKind.Omni)
        {
            _omni.LightColor = tint;
            _omni.OmniRange = range;
            _omni.LightEnergy = energy;
            _omni.OmniAttenuation = profile.Row.Exponent ?? 1f;
            return;
        }
        _spot.LightColor = tint;
        _spot.SpotRange = range;
        _spot.LightEnergy = energy;
        _spot.SpotAngle = profile.SpotAngleDegrees;
        _spot.SpotAngleAttenuation = profile.SpotAttenuation;
        _spot.SpotAttenuation = profile.Row.Exponent ?? 1f;
    }
}

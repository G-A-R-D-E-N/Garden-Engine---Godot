using System.Globalization;
using Godot;
using OpenCommonwealth.Services.Hlod;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth;

internal sealed class TemporalViewportController
{
    private const string ForwardPlus = "forward_plus";

    private TemporalEngineSupport? _temporalSupport;
    private (bool UseTaa, Viewport.Scaling3DModeEnum Mode, float Scale)? _viewportBeforeTemporal;
    private bool _gardenTaaSet;
    private bool _temporalWarned;
    private bool _defaultTemporalSeen;
    private bool _fsr2Noted;

    public TemporalEngineSupport Support => _temporalSupport ??= DetectTemporalSupport();

    public void AdoptDefaultTemporal(
        bool isInsideTree,
        Viewport? viewport,
        Viewport? rootViewport,
        ref bool hlodTemporalModeSet,
        ref HlodTemporalMode hlodTemporalMode)
    {
        if (_defaultTemporalSeen || !isInsideTree) return;
        _defaultTemporalSeen = true;
        if (viewport != rootViewport || !AntiAliasingPlan.Temporal(AntiAliasingDefault.Choice.Mode)
            || AntiAliasingDefault.Replaced is not { } replaced) return;
        _gardenTaaSet = AntiAliasingDefault.Choice.Mode == AntiAliasingMode.Taa;
        if (hlodTemporalModeSet) return;
        _viewportBeforeTemporal = replaced;
        hlodTemporalModeSet = true;
        hlodTemporalMode = HlodTemporalMode.GardenTaa;
    }

    public void ApplyTemporalViewport(Viewport viewport, HlodTemporalMode hlodTemporalMode, float hlodFsr2Scale)
    {
        if (viewport is null || !GodotObject.IsInstanceValid(viewport)) return;
        var support = Support;
        bool off = hlodTemporalMode == HlodTemporalMode.Off;
        if (!off && !support.Reconstructs)
        {
            WarnTemporal($"HlodTemporalMode {hlodTemporalMode} needs the Forward+ renderer; the viewport keeps its anti-aliasing.");
            return;
        }
        if (hlodTemporalMode == HlodTemporalMode.Fsr2) NoteFsr2Off(hlodFsr2Scale);
        var want = HlodTemporal.Viewport(hlodTemporalMode);
        if (off && _viewportBeforeTemporal is { } before)
        {
            viewport.UseTaa = before.UseTaa;
            (viewport.Scaling3DMode, viewport.Scaling3DScale) = WithoutFsr2(before.Mode, before.Scale);
            _viewportBeforeTemporal = null;
        }
        else if (!off)
        {
            var b = _viewportBeforeTemporal ??= (viewport.UseTaa, viewport.Scaling3DMode, viewport.Scaling3DScale);
            viewport.UseTaa = want.UseTaa;
            (viewport.Scaling3DMode, viewport.Scaling3DScale) = WithoutFsr2(b.Mode, b.Scale);
        }
        if (support.TemporalFrame && (want.GardenTaa || _gardenTaaSet))
        {
            ProjectSettings.SetSetting(HlodTemporal.GardenTaaSetting, want.GardenTaa);
            _gardenTaaSet = want.GardenTaa;
        }
        if (!off && support.TemporalFrame && !support.Metadata)
            WarnTemporal($"{HlodTemporal.MetadataSetting} is off (it needs a restart): Garden TAA resolves like stock TAA and FSR 2 gets no transition mask.");
    }

    private (Viewport.Scaling3DModeEnum Mode, float Scale) WithoutFsr2(Viewport.Scaling3DModeEnum mode, float scale)
    {
        if (mode != Viewport.Scaling3DModeEnum.Fsr2) return (mode, scale);
        NoteFsr2Off(scale);
        return (Viewport.Scaling3DModeEnum.Bilinear, 1f);
    }

    private void NoteFsr2Off(float scale)
    {
        if (_fsr2Noted) return;
        _fsr2Noted = true;
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"TEMPORAL fsr2 asked (scale {scale:F2}): FSR 2 is off in runtime, Garden TAA at full resolution instead"));
    }

    private static TemporalEngineSupport DetectTemporalSupport()
    {
        var settings = Engine.GetSingleton("ProjectSettings");
        if (settings is null)
            GD.PushWarning("WorldspaceStreamer: the ProjectSettings singleton is unavailable; Garden TAA temporal support is treated as unregistered.");
        using var revert = settings is not null ? settings.PropertyGetRevert(HlodTemporal.GardenTaaSetting) : default;
        bool registered = revert.VariantType == Variant.Type.Bool;
        using var metadata = registered ? ProjectSettings.GetSetting(HlodTemporal.MetadataSetting, false) : default;
        return new TemporalEngineSupport(
            registered,
            RenderingServer.GetCurrentRenderingMethod() == ForwardPlus,
            registered && metadata.AsBool());
    }

    private void WarnTemporal(string message)
    {
        if (_temporalWarned) return;
        _temporalWarned = true;
        GD.PushWarning($"WorldspaceStreamer: {message}");
    }
}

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
        hlodTemporalMode = AntiAliasingDefault.Choice.Mode == AntiAliasingMode.Taa ? HlodTemporalMode.GardenTaa : HlodTemporalMode.Fsr2;
    }

    public void ApplyTemporalViewport(Viewport viewport, HlodTemporalMode hlodTemporalMode, float hlodFsr2Scale)
    {
        var support = Support;
        bool off = hlodTemporalMode == HlodTemporalMode.Off;
        if (!off && !support.Reconstructs)
        {
            WarnTemporal($"HlodTemporalMode {hlodTemporalMode} needs the Forward+ renderer; the viewport keeps its anti-aliasing.");
            return;
        }
        var want = HlodTemporal.Viewport(hlodTemporalMode, hlodFsr2Scale);
        if (off && _viewportBeforeTemporal is { } before)
        {
            viewport.UseTaa = before.UseTaa;
            viewport.Scaling3DMode = before.Mode;
            viewport.Scaling3DScale = before.Scale;
            _viewportBeforeTemporal = null;
        }
        else if (!off)
        {
            var b = _viewportBeforeTemporal ??= (viewport.UseTaa, viewport.Scaling3DMode, viewport.Scaling3DScale);
            viewport.UseTaa = want.UseTaa;
            viewport.Scaling3DMode = want.Fsr2 ? Viewport.Scaling3DModeEnum.Fsr2 : b.Mode;
            viewport.Scaling3DScale = want.Fsr2 ? want.Fsr2Scale : b.Scale;
        }
        if (support.TemporalFrame && (want.GardenTaa || _gardenTaaSet))
        {
            ProjectSettings.SetSetting(HlodTemporal.GardenTaaSetting, want.GardenTaa);
            _gardenTaaSet = want.GardenTaa;
        }
        if (!off && support.TemporalFrame && !support.Metadata)
            WarnTemporal($"{HlodTemporal.MetadataSetting} is off (it needs a restart): Garden TAA resolves like stock TAA and FSR 2 gets no transition mask.");
    }

    private static TemporalEngineSupport DetectTemporalSupport()
    {
        var settings = Engine.GetSingleton("ProjectSettings");
        bool registered = settings.PropertyGetRevert(HlodTemporal.GardenTaaSetting).VariantType == Variant.Type.Bool;
        return new TemporalEngineSupport(
            registered,
            RenderingServer.GetCurrentRenderingMethod() == ForwardPlus,
            registered && ProjectSettings.GetSetting(HlodTemporal.MetadataSetting, false).AsBool());
    }

    private void WarnTemporal(string message)
    {
        if (_temporalWarned) return;
        _temporalWarned = true;
        GD.PushWarning($"WorldspaceStreamer: {message}");
    }
}

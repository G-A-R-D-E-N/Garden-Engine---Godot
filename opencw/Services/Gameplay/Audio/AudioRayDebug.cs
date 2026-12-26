using System;
using System.Globalization;
using System.Text;
using Godot;

namespace OpenCommonwealth.Services.Audio;

public sealed partial class AudioRayDebug : CanvasLayer
{
    public const string NodeName = "AudioRayDebug";
    private const float RefreshIntervalSeconds = 0.25f;

    private Label? _label;
    private PanelContainer? _panel;
    private float _clock;

    public static AudioRayDebug? Current { get; private set; }

    public override void _Ready()
    {
        Name = NodeName;
        Layer = 95;
        ProcessMode = ProcessModeEnum.Always;
        Current = this;
        BuildOverlay();
        RefreshText();
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(Current, this)) Current = null;
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        _clock += (float)delta;
        if (_clock < RefreshIntervalSeconds) return;
        _clock = 0f;
        RefreshText();
    }

    public static AudioRayDebug AttachOverlay(Node parent, bool initiallyVisible = true)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (parent.GetNodeOrNull<AudioRayDebug>(NodeName) is { } existing && GodotObject.IsInstanceValid(existing))
        {
            existing.Visible = initiallyVisible;
            existing.RefreshText();
            return existing;
        }
        var overlay = new AudioRayDebug { Visible = initiallyVisible };
        parent.AddChild(overlay);
        return overlay;
    }

    public static bool ToggleOverlay(Node parent)
    {
        if (Current is { } existing && GodotObject.IsInstanceValid(existing))
        {
            existing.Visible = !existing.Visible;
            if (existing.Visible) existing.RefreshText();
            return existing.Visible;
        }
        AttachOverlay(parent, true);
        return true;
    }

    public static bool VerifyNonDiegeticBypassClean(out string report)
    {
        var sb = new StringBuilder(160);
        bool clean = true;
        foreach (var bus in AudioBusNames.BypassBuses)
        {
            int count = MixBuses.BusEffectCount(bus);
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(bus).Append('=').Append(count);
            if (count != 0) clean = false;
        }
        report = sb.ToString();
        return clean;
    }

    public static string FormatSummary()
    {
        var snap = AudioRayTelemetry.Shared.Snapshot;
        bool bypassClean = VerifyNonDiegeticBypassClean(out var bypassBuses);
        int fxEffects = MixBuses.BusEffectCount(MixBuses.Effects);
        int voiceEffects = MixBuses.BusEffectCount(MixBuses.Voice);

        var sb = new StringBuilder(640);
        sb.AppendLine(FormattableString.Invariant(
            $"[AudioRayDebug] mode={snap.Mode} quality={snap.Quality} emitters={snap.ActiveTracedEmitters} (T1={snap.Tier1Count} T2={snap.Tier2Count} T3={snap.Tier3Count})"));
        sb.AppendLine(FormattableString.Invariant(
            $"  budget: last={snap.FrameCostMs:F3}ms ema={snap.EmaCostMs:F3}ms peak={snap.PeakCostMs:F3}ms rays/f={snap.RaysCastLastFrame}"));
        sb.AppendLine(FormattableString.Invariant(
            $"  room: sky={snap.OpenSkyRatio:P0} shelter={snap.ShelterFactor:P0} mfp={snap.MeanFreePathMeters:F1}m vol={snap.EstimatedVolumeM3:F0}m3 rt60={snap.EstimatedRt60Seconds:F2}s taps={snap.ActiveReflectionTaps}"));
        sb.AppendLine(FormattableString.Invariant(
            $"  bypass: count={snap.NonDiegeticBypassCount} clean={bypassClean} [{bypassBuses}] | diegetic: Effects={fxEffects}, Voice={voiceEffects}"));

        var rows = RayTracedAudioEngine.Shared.DebugRows;
        int shown = Math.Min(rows.Length, 8);
        for (int i = 0; i < shown; i++)
        {
            ref readonly var r = ref rows[i];
            sb.AppendLine(FormattableString.Invariant(
                $"  [{r.Priority}] {r.Name} d={r.DistanceMeters:F1}m gain={r.VolumeOffsetDb:F1}dB lpf={r.CutoffHz:F0}Hz occ={r.Occlusion01:F2} diff={r.Diffraction01:F2} walls={r.WallHits} mat={r.Material}"));
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatCompactProbeLine()
    {
        var snap = AudioRayTelemetry.Shared.Snapshot;
        bool bypassClean = VerifyNonDiegeticBypassClean(out _);
        return string.Format(
            CultureInfo.InvariantCulture,
            "AUDIO_RAY mode={0} quality={1} emitters={2} bypass={3} bypassClean={4} emaMs={5:F4} peakMs={6:F4} rays={7} sky={8:F3} rt60={9:F3} taps={10}",
            snap.Mode,
            snap.Quality,
            snap.ActiveTracedEmitters,
            snap.NonDiegeticBypassCount,
            bypassClean,
            snap.EmaCostMs,
            snap.PeakCostMs,
            snap.RaysCastLastFrame,
            snap.OpenSkyRatio,
            snap.EstimatedRt60Seconds,
            snap.ActiveReflectionTaps);
    }

    private void BuildOverlay()
    {
        var style = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.06f, 0.05f, 0.82f),
            BorderColor = new Color(0.20f, 0.85f, 0.45f, 0.70f),
            BorderWidthLeft = 1,
            BorderWidthRight = 1,
            BorderWidthTop = 1,
            BorderWidthBottom = 1,
            ContentMarginLeft = 10,
            ContentMarginRight = 10,
            ContentMarginTop = 8,
            ContentMarginBottom = 8,
        };
        _panel = new PanelContainer
        {
            Name = "Panel",
            Position = new Vector2(14, 14),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _panel.AddThemeStyleboxOverride("panel", style);
        _label = new Label
        {
            Name = "Readout",
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _label.AddThemeColorOverride("font_color", new Color(0.75f, 1.0f, 0.82f, 1f));
        _label.AddThemeFontSizeOverride("font_size", 13);
        _panel.AddChild(_label);
        AddChild(_panel);
    }

    private void RefreshText()
    {
        if (_label is not null && GodotObject.IsInstanceValid(_label))
            _label.Text = FormatSummary();
    }
}

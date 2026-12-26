namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;
using System.Globalization;
using System.Linq;

internal sealed class WorkshopBuildMonitor
{
    private readonly IWorkshopWorld _world;
    private WorkshopAim _lastAim;
    private double? _outsideLeft;
    private bool _sawSettlement;
    private bool _wasFull;
    private string _signature;

    internal WorkshopBuildMonitor(IWorkshopWorld world)
    {
        _world = world;
        _lastAim = world.Aim;
        _signature = BuildSignature(world);
        if (world.Settlement is { } strip)
        {
            _sawSettlement = true;
            _wasFull = strip.BuildSize >= 1.0;
        }
    }

    internal string? CountdownMessage =>
        _outsideLeft is { } left
            ? "Build mode closing in " + ((int)Math.Ceiling(left)).ToString(CultureInfo.InvariantCulture) + " s"
            : null;

    internal bool SyncWorld(
        ref WorkshopBuildPanelKind panel,
        string panelTargetId,
        Action clearGhost,
        Action<string> say,
        Action<string> sound)
    {
        var changed = false;
        var aim = _world.Aim;
        if (_lastAim == WorkshopAim.Ghost && aim != WorkshopAim.Ghost) clearGhost();
        _lastAim = aim;
        if (panel != WorkshopBuildPanelKind.None && _world.Target?.Id != panelTargetId)
        {
            panel = WorkshopBuildPanelKind.None;
            changed = true;
        }
        var signature = BuildSignature(_world);
        if (signature != _signature)
        {
            _signature = signature;
            changed = true;
        }
        if (_world.Settlement is { } strip)
        {
            var unlimited = _world.Options?.UnlimitedBuildLimit == true;
            var full = !unlimited && strip.BuildSize >= 1.0;
            if (_sawSettlement && full && !_wasFull)
            {
                say(WorkshopBuildText.LimitText);
                sound("menu.blocked");
            }
            _wasFull = full;
            _sawSettlement = true;
        }
        return changed;
    }

    internal bool TickCountdown(double deltaSeconds, Action<string> say, Action exit)
    {
        if (_world.OutsideBuildArea && _world.Options?.AllowOutsideArea != true)
        {
            if (_outsideLeft is null)
            {
                _outsideLeft = WorkshopBuildText.AutoExitSeconds;
                return true;
            }
            if (double.IsFinite(deltaSeconds) && deltaSeconds > 0) _outsideLeft -= deltaSeconds;
            if (_outsideLeft > 0) return true;
            _outsideLeft = null;
            say("Build mode closed");
            exit();
            return false;
        }
        if (_outsideLeft is null) return false;
        _outsideLeft = null;
        say("Build mode stays open");
        return true;
    }

    internal static string BuildSignature(IWorkshopWorld world)
    {
        var strip = world.Settlement;
        var stripText = strip is null
            ? string.Empty
            : string.Join(',', Enum.GetValues<SettlementStat>()
                  .Select(stat => strip.Values.TryGetValue(stat, out var value) ? value.ToString(CultureInfo.InvariantCulture) : "-"))
              + "|" + string.Join(',', strip.Alerts.OrderBy(stat => stat))
              + "|" + strip.HappinessTrend.ToString(CultureInfo.InvariantCulture)
              + "|" + strip.BuildSize.ToString("R", CultureInfo.InvariantCulture)
              + "|" + strip.ReadoutVisible;
        var transformText = world.GhostTransform is { } tf
            ? tf.Scale.ToString("R", CultureInfo.InvariantCulture) + "|" + tf.HeightOffset.ToString("R", CultureInfo.InvariantCulture)
            : string.Empty;
        return world.Aim + "|" + world.Placement + "|" + world.Target?.Id + "|" + world.Settler?.Id
            + "|" + world.OutsideBuildArea + "|" + world.Options?.Signature() + "|" + transformText + "|" + stripText;
    }
}
}

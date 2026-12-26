using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Swf;

public static class HudCombatIndicatorsArt
{
    public const string DirectionalHitBase = "CenterGroup_mc/DirectionalHitIndicatorBase_mc";
    public const string DirectionalHitTemplate = "dir_hit";
    public const string DirectionalHitSymbol = "DirectionalHitIndicator";
    public const string ExplosiveBase = "CenterGroup_mc/ExplosiveIndicatorBase_mc";
    public const string ExplosiveTemplate = "explosive_ind";
    public const string ExplosiveSymbol = "ExplosiveIndicator";
    public const string GrenadeIcon = "GrenadeIcon_mc";
    public const string MineIcon = "MineIcon_mc";
    public const string CarIcon = "CarIcon_mc";
    public const double DefaultTickRadius = HudCrosshairSpread.DefaultRadius;
    public const double DirectionalHitBaseAngleOffset = -Math.PI / 2;
    public const double ExplosiveBaseAngleOffset = Math.PI;

    private static readonly IReadOnlyDictionary<string, SwfCloneSet> GrenadeOverrides = new Dictionary<string, SwfCloneSet>
    {
        [MineIcon] = new(Alpha: 0),
        [CarIcon] = new(Alpha: 0),
    };

    private static readonly IReadOnlyDictionary<string, SwfCloneSet> MineOverrides = new Dictionary<string, SwfCloneSet>
    {
        [GrenadeIcon] = new(Alpha: 0),
        [CarIcon] = new(Alpha: 0),
    };

    private static readonly IReadOnlyDictionary<string, SwfCloneSet> CarOverrides = new Dictionary<string, SwfCloneSet>
    {
        [GrenadeIcon] = new(Alpha: 0),
        [MineIcon] = new(Alpha: 0),
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(DirectionalHitTemplate, DirectionalHitSymbol, null, 0);
        yield return new SwfTemplate(ExplosiveTemplate, ExplosiveSymbol, null, 0);
    }

    public static void ApplyCrosshairSpread(SwfBindings b, double radius, IReadOnlyList<string> tickArmPaths)
    {
        if (tickArmPaths.Count < 4 || !double.IsFinite(radius))
            return;
        double delta = radius - DefaultTickRadius;
        if (Math.Abs(delta) < 0.05)
            return;
        b.Place[tickArmPaths[0]] = new SwfPlace(1, -delta, 0);
        b.Place[tickArmPaths[1]] = new SwfPlace(1, 0, -delta);
        b.Place[tickArmPaths[2]] = new SwfPlace(1, delta, 0);
        b.Place[tickArmPaths[3]] = new SwfPlace(1, 0, delta);
    }

    public static void AddDirectionalHits(SwfBindings b, HudState s)
    {
        if (s.CharGenLimited || !s.Instruments.IsGroupVisible(HudGroup.Centre) || s.DirectionalHits.Arcs.Count == 0)
            return;
        b.Hide.Remove(DirectionalHitBase);
        b.Show.Add(DirectionalHitBase);
        var arcs = s.DirectionalHits.Arcs;
        for (int i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            double alpha = arc.DurationSeconds > 0 ? Math.Clamp(arc.RemainingSeconds / arc.DurationSeconds, 0, 1) : 0;
            if (alpha <= 0)
                continue;
            b.Sprites.Add(new SwfSprite(DirectionalHitTemplate, DirectionalHitBase, 0, 0, alpha, Rotation: arc.RelativeBearingRadians + DirectionalHitBaseAngleOffset));
        }
    }

    public static void AddExplosives(SwfBindings b, HudState s)
    {
        if (s.CharGenLimited || !s.Instruments.IsGroupVisible(HudGroup.Centre) || s.Explosives.Entries.Count == 0)
            return;
        b.Hide.Remove(ExplosiveBase);
        b.Show.Add(ExplosiveBase);
        var entries = s.Explosives.Entries;
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var overrides = entry.Kind switch
            {
                ExplosiveIndicatorKind.Mine => MineOverrides,
                ExplosiveIndicatorKind.Car => CarOverrides,
                _ => GrenadeOverrides,
            };
            b.Sprites.Add(new SwfSprite(ExplosiveTemplate, ExplosiveBase, 0, 0, entry.Alpha, Overrides: overrides, Rotation: entry.RelativeBearingRadians + ExplosiveBaseAngleOffset));
        }
    }
}

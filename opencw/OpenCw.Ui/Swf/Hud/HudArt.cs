namespace OpenCommonwealth.Services.Ui.Swf
{
public static class FadeArt
{
    public const string Movie = "Interface/FaderMenu.swf";
    public const string Rect = "Menu_mc/FadeRect_mc";
    public const string Spinner = "Menu_mc/SpinnerIcon_mc";
    public const string SpinnerClip = Spinner + "/#12";

    public static IEnumerable<SwfTemplate> Templates() => SpinnerArt.Templates(SpinnerClip);

    public static SwfBindings Build(double alpha, bool spinner, int? spinnerFrame = null)
    {
        var b = new SwfBindings();
        b.Hide.Add(Rect);
        if (spinner && alpha > 0)
        {
            b.Alpha[Spinner] = Math.Clamp(alpha, 0, 1);
            if (spinnerFrame is { } frame)
                SpinnerArt.Drive(b, SpinnerClip, frame);
        }
        else
            b.Hide.Add(Spinner);
        return b;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Hud;

public static class HudArt
{
    public const string Movie = "Interface/HUDMenu.swf";

    public const string Health = "LeftMeters_mc/HPMeter_mc";
    public const string RadsBar = Health + "/RadsBar_mc";
    public const string ActionPoints = "RightMeters_mc/ActionPointMeter_mc";
    public const string Ammo = "RightMeters_mc/AmmoCount_mc";
    public const string Explosive = "RightMeters_mc/ExplosiveAmmoCount_mc";
    public const string Enemy = "TopCenterGroup_mc/EnemyHealthMeter_mc";
    public const string Stealth = "TopCenterGroup_mc/StealthMeter_mc";
    public const string StealthText = Stealth + "/StealthTextInstance";
    public static uint WarningRed(HudState s) => HudPalette.For(s.Settings.Palette).Critical >> 8;
    public static uint HostileRed(HudState s) => HudPalette.For(s.Settings.Palette).Hostile >> 8;
    public const string CrosshairBase = "CenterGroup_mc/HUDCrosshair_mc/CrosshairBase_mc";
    public const string Rollover = "CenterGroup_mc/RolloverWidget_mc";
    private const double RolloverTextX = -160;
    private const double RolloverTextWidth = 320;
    private const double RolloverDetailY = 98;
    private const double RolloverDetailHeight = 24;
    private const double RolloverNoticeHeight = 28;
    private const double RolloverDetailPitch = 22;
    private const int RolloverDetailFont = 16;
    private const int RolloverNoticeFont = 18;
    public const string Notifications = "HUDNotificationsGroup_mc";
    public const string Experience = Notifications + "/XPMeter_mc";
    public const string Messages = Notifications + "/Messages_mc";
    public const string Location = "LeftMeters_mc/LocationText_mc";
    public const string Effects = "RightMeters_mc/HUDActiveEffectsWidget_mc";
    public const string Crit = "BottomCenterGroup_mc/CritMeter_mc";
    public const string PowerArmorWarning = "RightMeters_mc/PowerArmorLowBatteryWarning_mc";
    public const string PowerArmorHealthDial = "LeftMeters_mc/HPMeter_mc";
    public const string PowerArmorActionPointsDial = "RightMeters_mc/ActionPointMeter_mc";
    public const string PowerArmorCoreDial = "RightMeters_mc/PowerArmorCore_mc";
    public const string PowerArmorRadMeter = RadsMeter;
    public const string PowerArmorPartPrefix = "RightMeters_mc/PowerArmorPart_";
    public const string CritFullTemplate = "crit_star_full";
    public const string CritEmptyTemplate = "crit_star_empty";
    public const string EffectTemplate = "fx_icon";
    public const ushort EffectIconCharacter = 388;
    public const double ApPreviewDim = 0.45;
    public const double ToastPitch = 26;
    public const double ToastWidth = 330;
    public const int ToastFontSize = 19;
    public const double ToastCharWidth = 0.45 * ToastFontSize * SwfTextScale.Factor;
    public const double CritStarSpacing = 22;
    public const double EffectPitch = 25.66;
    public const double EffectScale = 0.6;
    public const double EffectOrigin = 11.52;
    public const string HitIndicator = "CenterGroup_mc/HitIndicator_mc";
    public const string HitTemplate = "hit_marker";
    public const string RadsMeter = "LeftMeters_mc/RadsMeter_mc";
    public const string ActivateTemplate = "crosshair_activate";
    public const string DotTemplate = "crosshair_dot";
    public const string CommandTemplate = "crosshair_command";
    public const double CrosshairFps = 30.0;
    public const double RadsBarWidth = 200;
    public const double ActionPointsBarWidth = 200;
    public const double EnemyNameCharWidth = 10;
    public const double EnemyIconGap = 6;
    public const double EnemyLegendaryIconWidth = 20;

    private static readonly (CrosshairState From, CrosshairState To, string Clip, int Frames)[] CrosshairTransitions =
    {
        (CrosshairState.Default, CrosshairState.Interactable, "Standard_Activate", 12),
        (CrosshairState.Interactable, CrosshairState.Default, "Activate_Standard", 12),
        (CrosshairState.Default, CrosshairState.Sneaking, "Standard_Dot", 7),
        (CrosshairState.Sneaking, CrosshairState.Default, "Dot_Standard", 8),
        (CrosshairState.Sneaking, CrosshairState.Interactable, "Dot_Activate", 8),
        (CrosshairState.Interactable, CrosshairState.Sneaking, "Activate_Dot", 7),
        (CrosshairState.Hidden, CrosshairState.Default, "None_Standard", 6),
        (CrosshairState.Default, CrosshairState.Hidden, "Standard_None", 7),
        (CrosshairState.Hidden, CrosshairState.Interactable, "None_Activate", 7),
        (CrosshairState.Interactable, CrosshairState.Hidden, "Activate_None", 8),
        (CrosshairState.Hidden, CrosshairState.Sneaking, "None_Dot", 7),
        (CrosshairState.Sneaking, CrosshairState.Hidden, "Dot_None", 8),
        (CrosshairState.Default, CrosshairState.Command, "Standard_Command", 8),
        (CrosshairState.Command, CrosshairState.Default, "Command_Standard", 8),
        (CrosshairState.Sneaking, CrosshairState.Command, "Dot_Command", 8),
        (CrosshairState.Command, CrosshairState.Sneaking, "Command_Dot", 8),
        (CrosshairState.Hidden, CrosshairState.Command, "None_Command", 7),
        (CrosshairState.Command, CrosshairState.Hidden, "Command_None", 8),
    };

    private static string CrosshairTransitionTemplate(string clip, int frame) => "xhair_" + clip + "_" + frame;

    private const string SubtitleGroup = "BottomCenterGroup_mc";

    private static readonly string[] Groups =
    {
        "LeftMeters_mc", "RightMeters_mc", "BottomCenterGroup_mc", "CenterGroup_mc", "TopCenterGroup_mc", "HUDNotificationsGroup_mc",
    };

    private static readonly string[] CrosshairTickArmPaths =
    {
        CrosshairBase + "/CrosshairTicks_mc/Left",
        CrosshairBase + "/CrosshairTicks_mc/Up",
        CrosshairBase + "/CrosshairTicks_mc/Right",
        CrosshairBase + "/CrosshairTicks_mc/Down",
    };

    private static readonly string[] RolloverPartPaths =
    {
        Rollover,
        Rollover + "/ButtonHintBar_mc",
        Rollover + "/RolloverName_tf",
    };

    private static readonly string[] Hidden =
    {
        "RightMeters_mc/FlashLightWidget_mc", "RightMeters_mc/FatigueWarning_mc",
        ActionPoints + "/ActionPointSegments_mc",
        "BottomCenterGroup_mc/PerkVaultBoy_mc",
        "CenterGroup_mc/DirectionalHitIndicatorBase_mc", "CenterGroup_mc/ExplosiveIndicatorBase_mc",
        "CenterGroup_mc/HUDCrosshair_mc/CrosshairBase_mc/CrosshairClips_mc",
        Rollover + "/LegendaryIcon_mc", Rollover + "/TaggedForSearchIcon_mc",
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        foreach (var t in HudCompassArt.Templates())
            yield return t;
        yield return new SwfTemplate(ActivateTemplate, null, CrosshairBase + "/CrosshairClips_mc/Activate_Activate", 1);
        yield return new SwfTemplate(DotTemplate, null, CrosshairBase + "/CrosshairClips_mc/Dot_Dot", 1);
        yield return new SwfTemplate(CommandTemplate, null, CrosshairBase + "/CrosshairClips_mc/Command_Command", 1);
        foreach (var (_, _, clip, frameCount) in CrosshairTransitions)
            for (var frame = 0; frame < frameCount; frame++)
                yield return new SwfTemplate(CrosshairTransitionTemplate(clip, frame), null, CrosshairBase + "/CrosshairClips_mc/" + clip, frame);
        for (var frame = HudHitMarker.FirstFrame; frame <= HudHitMarker.LastFrame; frame++)
            yield return new SwfTemplate(HitTemplate + frame, null, HitIndicator, frame);
        yield return new SwfTemplate(CritEmptyTemplate, "CritMeterStar", null, 0);
        yield return new SwfTemplate(CritFullTemplate, "CritMeterStar", null, 1);
        foreach (var frame in HudEffectIcon.Used)
            yield return new SwfTemplate(EffectTemplate + frame, null, null, frame - 1, EffectIconCharacter);
        foreach (var t in HudCombatIndicatorsArt.Templates())
            yield return t;
    }

    public static SwfBindings Build(HudState s) => Build(s, HudStagePlacement.StageWidth, HudStagePlacement.StageHeight, null);

    public static SwfBindings Build(HudState s, double areaWidth, double areaHeight, CompassModel? compass) =>
        BuildInto(new SwfBindings(), s, areaWidth, areaHeight, compass);

    public static SwfBindings BuildInto(SwfBindings b, HudState s, double areaWidth, double areaHeight, CompassModel? compass)
    {
        b.Clear();
        if (s.Hidden)
        {
            var subtitled = SubtitleArt.Active(s);
            foreach (var g in Groups)
                if (!subtitled || g != SubtitleGroup)
                    b.Hide.Add(g);
            if (subtitled)
            {
                foreach (var sibling in SubtitleArt.Siblings)
                    b.Hide.Add(sibling);
                SubtitleArt.Add(b, s, areaWidth, areaHeight);
            }
            return b;
        }
        foreach (var p in Hidden)
            b.Hide.Add(p);
        bool paDashReplacesBars = s.PowerArmorDashReady && s.PowerArmorDash.Active && s.PowerArmorDash.VisorFrameVisible;
        foreach (var (element, entry) in HudStagePlacement.ElementMap)
        {
            bool hiddenByPaDash = paDashReplacesBars && element is HudElement.Health or HudElement.ActionPoints;
            if (!s.IsShown(element) || hiddenByPaDash)
                b.Hide.Add(entry.Path);
            else if (HudStagePlacement.Compute(element, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
                b.Place[entry.Path] = place;
        }
        if (HudStagePlacement.ComputeTop(s.Settings, areaWidth, areaHeight) is { IsIdentity: false } top)
            b.Place[HudStagePlacement.TopPath] = top;
        if (paDashReplacesBars)
            AddApPreviewOnly(b, s, areaWidth, areaHeight);
        else
            AddVitals(b, s);
        AddRads(b, s, areaWidth, areaHeight);
        AddHit(b, s, areaWidth, areaHeight);
        HudCombatIndicatorsArt.AddDirectionalHits(b, s);
        HudCombatIndicatorsArt.AddExplosives(b, s);
        AddAmmo(b, s, areaWidth, areaHeight);
        AddCompass(b, s, compass);
        AddCrosshair(b, s);
        AddInteraction(b, s);
        AddTop(b, s);
        AddCritical(b, s, areaWidth, areaHeight);
        AddLocation(b, s, areaWidth, areaHeight);
        AddEffects(b, s, areaWidth, areaHeight);
        HudNotificationsArt.Add(b, s);
        AddPowerArmor(b, s, areaWidth, areaHeight);
        SubtitleArt.Add(b, s, areaWidth, areaHeight);
        QuickContainerArt.Add(b, s.QuickContainer);
        if (s.QuickContainer is not null)
        {
            b.Hide.Add(Rollover);
            Follow(b, s, QuickContainerArt.Widget, HudElement.Crosshair, areaWidth, areaHeight);
        }
        return b;
    }

    private static void Follow(SwfBindings b, HudState s, string path, HudElement element, double areaWidth, double areaHeight)
    {
        if (HudStagePlacement.Compute(element, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
            b.Place[path] = place;
    }

    private static void AddApPreviewOnly(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        if (!s.IsShown(HudElement.ActionPoints) || s.Instruments.ActionPointPreview is not { } projected || s.ActionPointsMax <= 0)
            return;
        var preview = ActionPoints + "/Optional_mc";
        b.Hide.Remove(ActionPoints);
        b.Show.Add(ActionPoints);
        b.Hide.Add(ActionPoints + "/MeterBar_mc");
        b.Show.Add(preview);
        b.FillRight[preview + "/MeterBarInternal_mc"] = new SwfFill(Math.Clamp(projected / s.ActionPointsMax, 0, 1), ActionPointsBarWidth);
        Follow(b, s, ActionPoints, HudElement.ActionPoints, areaWidth, areaHeight);
    }

    private static void AddVitals(SwfBindings b, HudState s)
    {
        var rads = s.Instruments.Radiation;
        var radsBar = RadsBar;
        if (s.IsShown(HudElement.Health) && rads > 0)
        {
            b.Show.Add(radsBar);
            b.SpeechTint[radsBar] = WarningRed(s);
            b.FillRight[radsBar + "/MeterBarInternal_mc"] = new SwfFill(Math.Clamp(rads, 0, 1), RadsBarWidth);
        }
        else
            b.Hide.Add(radsBar);
        b.FillX[Health + "/MeterBar_mc/MeterBarInternal_mc"] = s.HealthFraction;
        var hpOptional = Health + "/Optional_mc";
        if (s.IsShown(HudElement.Health) && s.Instruments.HealthRegenPreview > 0)
        {
            b.Show.Add(hpOptional);
            b.FillX[hpOptional + "/MeterBarInternal_mc"] = Math.Clamp(s.HealthFraction + s.Instruments.HealthRegenPreview, 0, 1);
        }
        else
            b.Hide.Add(hpOptional);
        b.FillRight[ActionPoints + "/MeterBar_mc/MeterBarInternal_mc"] = new SwfFill(s.ActionPointsFraction, ActionPointsBarWidth);
        b.Alpha[ActionPoints] = s.ActionPointsAlpha;
        var preview = ActionPoints + "/Optional_mc";
        if (s.Instruments.ActionPointPreview is { } projected && s.ActionPointsMax > 0)
        {
            b.Show.Add(preview);
            b.FillRight[preview + "/MeterBarInternal_mc"] = new SwfFill(Math.Clamp(projected / s.ActionPointsMax, 0, 1), ActionPointsBarWidth);
            b.Alpha[ActionPoints + "/MeterBar_mc"] = ApPreviewDim;
        }
        else
            b.Hide.Add(preview);
    }

    private static readonly string[] RadsPartPaths = [RadsMeter + "/RadsIcon_mc", RadsMeter + "/RADS_tf", RadsMeter + "/RadsNumber_tf"];

    private static void AddRads(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var rate = s.Instruments.RadiationRate;
        if (!s.IsShown(HudElement.Health) || rate <= 0)
        {
            b.Hide.Add(RadsMeter);
            return;
        }
        b.Show.Add(RadsMeter);
        for (int i = 0; i < RadsPartPaths.Length; i++)
            b.Show.Add(RadsPartPaths[i]);
        b.Text[RadsMeter + "/RadsNumber_tf"] = "+" + SwfBindings.Number(Math.Max(1, (int)Math.Round(rate)));
        Follow(b, s, RadsMeter, HudElement.Health, areaWidth, areaHeight);
    }

    private static void AddHit(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        // The hit marker stays in the ScopeMenu HUD mode, so the scope hiding the Centre group does not apply.
        if (s.Hit.Frame is not { } frame || s.CharGenLimited || s.Hidden || !s.Settings.IsEnabled(HudElement.Crosshair))
            return;
        b.Show.Add(HitIndicator);
        b.Sprites.Add(new SwfSprite(HitTemplate + frame, HitIndicator, 0, 0, s.Hit.Scale));
        Follow(b, s, HitIndicator, HudElement.Crosshair, areaWidth, areaHeight);
    }

    private static void AddAmmo(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var ammo = s.Ammo;
        if (!s.IsShown(HudElement.Ammo))
            b.Hide.Add(Ammo);
        b.Text[Ammo + "/ClipCount_tf"] = SwfBindings.Number(ammo.Clip, 3);
        b.Text[Ammo + "/ReserveCount_tf"] = ammo.Infinite ? "--" : SwfBindings.Number(ammo.Reserve);
        if (s.Instruments.SecondaryCount is { } count && !s.CharGenLimited && s.Instruments.IsGroupVisible(HudGroup.Ammo))
        {
            b.Show.Add(Explosive);
            b.Text[Explosive + "/AvailableCount_tf"] = SwfBindings.Number(count, 2);
            if (HudStagePlacement.Compute(HudElement.Ammo, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
                b.Place[Explosive] = place;
        }
        else
            b.Hide.Add(Explosive);
    }

    private static void AddCompass(SwfBindings b, HudState s, CompassModel? compass)
    {
        if (!s.IsShown(HudElement.Compass))
            return;
        compass ??= new CompassModel();
        compass.Update(s.CompassHeading, s.Markers);
        HudCompassArt.Add(b, compass, s.PowerArmorActive, HostileRed(s));
    }

    private static void AddCrosshair(SwfBindings b, HudState s)
    {
        if (!s.IsShown(HudElement.Crosshair))
            return;
        if (s.Scope.Aiming)
        {
            if (s.FirstPerson)
            {
                b.Hide.Add(HudStagePlacement.Elements[HudElement.Crosshair].Path);
                return;
            }
            b.Hide.Add(CrosshairBase + "/CrosshairTicks_mc");
            b.Sprites.Add(new SwfSprite(DotTemplate, CrosshairBase, 0, 0, 1));
            return;
        }
        var ticks = CrosshairBase + "/CrosshairTicks_mc";
        if (s.TryGetCrosshairTransition(out var from, out var to, out var elapsed))
        {
            foreach (var (trFrom, trTo, clip, frameCount) in CrosshairTransitions)
            {
                if (trFrom == from && trTo == to)
                {
                    var frame = (int)(elapsed * CrosshairFps);
                    if (frame >= 0 && frame < frameCount)
                    {
                        b.Hide.Add(ticks);
                        b.Sprites.Add(new SwfSprite(CrosshairTransitionTemplate(clip, frame), CrosshairBase, 0, 0, 1));
                        return;
                    }
                    break;
                }
            }
        }
        switch (s.Crosshair)
        {
            case CrosshairState.Interactable:
                b.Hide.Add(ticks);
                b.Sprites.Add(new SwfSprite(ActivateTemplate, CrosshairBase, 0, 0, 1));
                break;
            case CrosshairState.Sneaking:
                b.Hide.Add(ticks);
                b.Sprites.Add(new SwfSprite(DotTemplate, CrosshairBase, 0, 0, 1));
                break;
            case CrosshairState.Command:
                b.Hide.Add(ticks);
                b.Sprites.Add(new SwfSprite(CommandTemplate, CrosshairBase, 0, 0, 1));
                break;
            default:
                b.Show.Add(ticks);
                for (int i = 0; i < CrosshairTickArmPaths.Length; i++)
                    b.Show.Add(CrosshairTickArmPaths[i]);
                HudCombatIndicatorsArt.ApplyCrosshairSpread(b, s.CrosshairSpread.CurrentRadius, CrosshairTickArmPaths);
                break;
        }
    }

    private static void AddInteraction(SwfBindings b, HudState s)
    {
        if (!s.IsShown(HudElement.Interaction) || s.Interaction is not { } prompt)
            return;
        for (int i = 0; i < RolloverPartPaths.Length; i++)
            b.Show.Add(RolloverPartPaths[i]);
        b.Hide.Add(Rollover + "/ButtonHintBar_mc/ButtonBracket_Left_mc");
        b.Hide.Add(Rollover + "/ButtonHintBar_mc/ButtonBracket_Right_mc");
        b.Text[Rollover + "/RolloverName_tf"] = prompt.Target.Length > 0 ? prompt.Target : prompt.Verb;
        var verb = prompt.Target.Length > 0 ? prompt.Verb.ToUpperInvariant() : "";
        if (prompt.KeyLabel.Length > 0)
        {
            var key = prompt.KeyLabel.EndsWith(")", StringComparison.Ordinal) ? prompt.KeyLabel : prompt.KeyLabel + ")";
            b.HintBars.Add(new SwfHintBar(Rollover + "/ButtonHintBar_mc", [new SwfBarHint(key, SwfHintBars.NoGlyph, verb)]));
        }
        else if (verb.Length > 0)
            b.Sprites.Add(new SwfSprite("", Rollover, 0, 0, 1, new SwfSpriteText(verb, -150, 62, 300, 28, 20, false)));
        if (prompt.HoldProgress > 0)
            b.Sprites.Add(new SwfSprite("", Rollover, 0, 0, 1, null, new SwfSpriteBar(-80, 92, 160, 4, prompt.HoldProgress)));
        if (prompt.Detail.Length > 0)
            b.Sprites.Add(new SwfSprite("", Rollover, 0, 0, 1, new SwfSpriteText(prompt.Detail, RolloverTextX, RolloverDetailY, RolloverTextWidth, RolloverDetailHeight, RolloverDetailFont, false)));
        if (prompt.Notice.Length > 0)
            b.Sprites.Add(new SwfSprite("", Rollover, 0, 0, 1, new SwfSpriteText(prompt.Notice, RolloverTextX, RolloverDetailY + (prompt.Detail.Length > 0 ? RolloverDetailPitch : 0), RolloverTextWidth, RolloverNoticeHeight, RolloverNoticeFont, false)));
    }

    private static void AddTop(SwfBindings b, HudState s)
    {
        var src = s.Instruments;
        var centre = !s.CharGenLimited && src.IsGroupVisible(HudGroup.Centre);
        if (centre && src.EnemyAlpha > 0)
        {
            var upperName = src.EnemyName.ToUpperInvariant();
            b.Show.Add(Enemy);
            b.Alpha[Enemy] = src.EnemyAlpha;
            b.Text[Enemy + "/DisplayText_tf"] = upperName;
            b.FillX[Enemy + "/MeterBar_mc/MeterBarInternal_mc"] = Math.Clamp(src.EnemyHealth, 0, 1);
            if (!src.EnemyHostile) b.SpeechTint[Enemy + "/DisplayText_tf"] = HudColorRgb(s.Settings.Tint);
            var enemyOptional = Enemy + "/Optional_mc";
            if (src.EffectiveEnemyHealthBackground is { } bg && bg > src.EnemyHealth) { b.Show.Add(enemyOptional); b.FillX[enemyOptional + "/MeterBarInternal_mc"] = Math.Clamp(bg, 0, 1); }
            else b.Hide.Add(enemyOptional);
            b.Show.Add(HudStagePlacement.TopPath);
            PlaceEnemyIcons(b, src, upperName);
        }
        else { b.Hide.Add(Enemy); b.Hide.Add(Enemy + "/Optional_mc"); }
        if (centre && src.SneakText.Length > 0)
        {
            var upper = src.SneakText.ToUpperInvariant();
            b.Show.Add(HudStagePlacement.TopPath);
            b.Show.Add(Stealth);
            b.Text[StealthText] = upper;
            if (string.Equals(upper, "DANGER", StringComparison.Ordinal))
                b.SpeechTint[StealthText] = WarningRed(s);
            var gap = Math.Clamp(src.SneakGap, 0, HudInstruments.MaxSneakGap);
            b.Place[Stealth + "/BracketLeftInstance"] = new SwfPlace(1, -gap, 0);
            b.Place[Stealth + "/BracketRightInstance"] = new SwfPlace(1, gap, 0);
        }
        else
            b.Hide.Add(Stealth);
    }

    private static void PlaceEnemyIcons(SwfBindings b, HudInstruments src, string upperName)
    {
        double iconX = upperName.Length * EnemyNameCharWidth + EnemyIconGap;
        if (src.EnemyLegendary) { b.Show.Add(Enemy + "/LegendaryIcon_mc"); b.Place[Enemy + "/LegendaryIcon_mc"] = new SwfPlace(1, iconX, 0); iconX += EnemyIconGap + EnemyLegendaryIconWidth; }
        else b.Hide.Add(Enemy + "/LegendaryIcon_mc");
        if (src.EnemySkull) { b.Show.Add(Enemy + "/SkullIcon_mc"); b.Place[Enemy + "/SkullIcon_mc"] = new SwfPlace(1, iconX, 0); }
        else b.Hide.Add(Enemy + "/SkullIcon_mc");
    }

    private static uint HudColorRgb(HudColor c) =>
        ((uint)Math.Clamp((int)Math.Round(c.R * 255), 0, 255) << 16) | ((uint)Math.Clamp((int)Math.Round(c.G * 255), 0, 255) << 8) | (uint)Math.Clamp((int)Math.Round(c.B * 255), 0, 255);

    private static void AddCritical(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var src = s.Instruments;
        if (s.CharGenLimited || !src.IsGroupVisible(HudGroup.Centre) || !s.IsShown(HudElement.Compass) || !src.CriticalVisible)
        {
            b.Hide.Add(Crit);
            return;
        }
        b.Show.Add(Crit);
        b.Alpha[Crit] = src.CriticalAlpha;
        b.FillX[Crit + "/MeterBar_mc/MeterBarInternal_mc"] = src.CriticalFraction;
        Follow(b, s, Crit, HudElement.Compass, areaWidth, areaHeight);
        for (var i = 0; i < HudInstruments.MaxCharges; i++)
            b.Sprites.Add(new SwfSprite(i < src.CriticalCharges ? CritFullTemplate : CritEmptyTemplate, Crit + "/CritMeterStars_mc", i * CritStarSpacing, 0, 1));
    }

    private static void AddLocation(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        if (s.CharGenLimited || !s.Instruments.IsGroupVisible(HudGroup.Vitals) || s.Location.Alpha <= 0)
        {
            b.Hide.Add(Location);
            return;
        }
        b.Show.Add(Location);
        b.Alpha[Location] = s.Location.Alpha;
        b.Text[Location + "/RegionText"] = s.Location.Name;
        Follow(b, s, Location, HudElement.Health, areaWidth, areaHeight);
    }

    private static void AddEffects(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var icons = s.Instruments.EffectIcons;
        if (s.CharGenLimited || !s.Instruments.IsGroupVisible(HudGroup.Effects) || !s.IsShown(HudElement.ActionPoints) || icons.Count == 0)
            return;
        b.Show.Add(Effects);
        Follow(b, s, Effects, HudElement.ActionPoints, areaWidth, areaHeight);
        var count = Math.Min(icons.Count, HudInstruments.MaxEffects);
        for (var i = 0; i < count; i++)
            b.Sprites.Add(new SwfSprite(EffectTemplate + icons[i], Effects, s.EffectsOffsetX + EffectOrigin, s.EffectsOffsetY + EffectOrigin + i * EffectPitch, 1, null, null, EffectScale));
    }

    public static int ToastLines(string text) => WrapLines(text, ToastWidth, ToastCharWidth);

    public static int WrapLines(string text, double width, double charWidth)
    {
        var per = Math.Max(1, (int)(width / charWidth));
        var lines = 0;
        foreach (var line in text.Split('\n'))
        {
            lines++;
            var used = 0;
            foreach (var word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                for (var rest = word.Length; rest > 0; rest -= per)
                {
                    var piece = Math.Min(rest, per);
                    var need = used == 0 ? piece : used + 1 + piece;
                    if (need > per)
                    {
                        lines++;
                        need = piece;
                    }
                    used = need;
                }
            }
        }
        return lines;
    }

    private static void AddPowerArmor(SwfBindings b, HudState s, double areaWidth, double areaHeight) =>
        PowerArmorHudArt.Apply(b, s, areaWidth, areaHeight);
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Layout;

public static class HudStagePlacement
{
    public const double StageWidth = 1280;
    public const double StageHeight = 720;

    internal static readonly Dictionary<HudElement, (string Path, LayoutRect Slot)> ElementMap = new()
    {
        [HudElement.Health] = ("LeftMeters_mc/HPMeter_mc", new LayoutRect(61, 644, 237, 37)),
        [HudElement.ActionPoints] = ("RightMeters_mc/ActionPointMeter_mc", new LayoutRect(982, 644, 238, 37)),
        [HudElement.Ammo] = ("RightMeters_mc/AmmoCount_mc", new LayoutRect(1167, 560, 52, 84.2)),
        [HudElement.Compass] = ("BottomCenterGroup_mc/CompassWidget_mc", new LayoutRect(488, 652, 304, 32)),
        [HudElement.Crosshair] = ("CenterGroup_mc/HUDCrosshair_mc", new LayoutRect(626, 345.4, 28, 29)),
        [HudElement.Interaction] = ("CenterGroup_mc/RolloverWidget_mc", new LayoutRect(731, 284, 325, 118)),
        [HudElement.Toasts] = ("HUDNotificationsGroup_mc", new LayoutRect(61, 36, 340, 337)),
        [HudElement.Subtitles] = (SubtitleArt.Clip, new LayoutRect(SubtitleArt.SlotX, SubtitleArt.SlotY, SubtitleArt.SlotWidth, SubtitleArt.SlotHeight)),
    };

    public static readonly IReadOnlyDictionary<HudElement, (string Path, LayoutRect Slot)> Elements = ElementMap;

    public const string TopPath = "TopCenterGroup_mc";
    public static readonly LayoutRect TopSlot = new(538, 30, 204, 130.1);

    public static SwfPlace Compute(HudElement element, HudSettings settings, double areaWidth, double areaHeight)
    {
        if (!Elements.TryGetValue(element, out var entry))
            return SwfPlace.Identity;
        var user = settings.PlacementOf(element);
        return element == HudElement.Interaction && !user.Anchor.HasValue
            ? FitCentered(entry.Slot, user, settings, areaWidth, areaHeight)
            : Fit(entry.Slot, user, settings, areaWidth, areaHeight);
    }

    public static SwfPlace ComputeTop(HudSettings settings, double areaWidth, double areaHeight) =>
        Fit(TopSlot, default, settings, areaWidth, areaHeight);

    private static SwfPlace Fit(LayoutRect slot, HudElementPlacement user, HudSettings settings, double areaWidth, double areaHeight)
    {
        if (!(areaWidth > 0) || !(areaHeight > 0))
            return SwfPlace.Identity;
        var area = new LayoutRect(0, 0, areaWidth, areaHeight);
        double fit = Math.Min(areaWidth / StageWidth, areaHeight / StageHeight);
        var placed = HudPlacement.Place(slot, StageWidth, StageHeight, area, settings.SafeMargin, settings.Scale, user);
        double scale = placed.Scale / fit;
        return new SwfPlace(scale, placed.Rect.X / fit - slot.X * scale, placed.Rect.Y / fit - slot.Y * scale);
    }

    private static SwfPlace FitCentered(LayoutRect slot, HudElementPlacement user, HudSettings settings, double areaWidth, double areaHeight)
    {
        if (!(areaWidth > 0) || !(areaHeight > 0))
            return SwfPlace.Identity;
        double fit = Math.Min(areaWidth / StageWidth, areaHeight / StageHeight);
        double scale = settings.Scale;
        double margin = Math.Min(settings.SafeMargin * fit, Math.Min(areaWidth, areaHeight) / 2);
        double safeW = areaWidth - 2 * margin;
        double safeH = areaHeight - 2 * margin;
        double w = slot.Width * fit * scale;
        double h = slot.Height * fit * scale;
        double x = Math.Clamp(margin + safeW / 2 + (slot.X + slot.Width / 2 - StageWidth / 2 + user.OffsetX) * fit - w / 2, margin, Math.Max(margin, margin + safeW - w));
        double y = Math.Clamp(margin + safeH / 2 + (slot.Y + slot.Height / 2 - StageHeight / 2 + user.OffsetY) * fit - h / 2, margin, Math.Max(margin, margin + safeH - h));
        return new SwfPlace(scale, x / fit - slot.X * scale, y / fit - slot.Y * scale);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Hud;

public static class SubtitleArt
{
    public const string Clip = DialogueArt.Subtitle;
    public const double WrapWidth = SlotWidth;
    public const int FontSize = 21;
    public const double AnchorX = 640;
    public const double AnchorY = 696.5;
    public const double SlotX = 365;
    public const double SlotY = 534;
    public const double SlotWidth = 550;
    public const double SlotHeight = 162.5;

    public static readonly string[] Siblings =
    [
        "BottomCenterGroup_mc/CompassWidget_mc", "BottomCenterGroup_mc/CritMeter_mc", "BottomCenterGroup_mc/PerkVaultBoy_mc",
    ];

    public static bool Active(HudState s) => s.IsShown(HudElement.Subtitles) && s.Subtitles is { Visible.Count: > 0 };

    public static SwfPlace Zoom(SwfPlace place, double factor, double anchorX, double anchorY)
    {
        if (!double.IsFinite(factor) || factor <= 0 || factor == 1)
            return place;
        var px = place.Scale * anchorX + place.Tx;
        var py = place.Scale * anchorY + place.Ty;
        return new SwfPlace(place.Scale * factor, factor * place.Tx + (1 - factor) * px, factor * place.Ty + (1 - factor) * py);
    }

    public static void Add(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        if (!Active(s))
        {
            b.Hide.Add(Clip);
            return;
        }
        var view = s.Subtitles!.Visible[0];
        foreach (var path in DialogueArt.SubtitleFields)
            b.Show.Add(path);
        b.Text[Clip + "/SpeakerName_tf"] = view.Speaker;
        b.Text[Clip + "/SubtitleText_tf"] = string.Join('\n', view.Lines);
        b.Alpha[Clip] = view.Alpha;
        var place = Zoom(HudStagePlacement.Compute(HudElement.Subtitles, s.Settings, areaWidth, areaHeight), s.SubtitleSize, AnchorX, AnchorY);
        if (!place.IsIdentity)
            b.Place[Clip] = place;
    }
}
}

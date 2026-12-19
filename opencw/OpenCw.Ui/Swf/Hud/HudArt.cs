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
    public const string ActionPoints = "RightMeters_mc/ActionPointMeter_mc";
    public const string Ammo = "RightMeters_mc/AmmoCount_mc";
    public const string Explosive = "RightMeters_mc/ExplosiveAmmoCount_mc";
    public const string Enemy = "TopCenterGroup_mc/EnemyHealthMeter_mc";
    public const string Stealth = "TopCenterGroup_mc/StealthMeter_mc";
    public const string CrosshairBase = "CenterGroup_mc/HUDCrosshair_mc/CrosshairBase_mc";
    public const string Rollover = "CenterGroup_mc/RolloverWidget_mc";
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
    public const double ToastWidth = 420;
    public const int ToastFontSize = 20;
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
    public const double CrosshairFps = 30.0;
    public const double RadsBarWidth = 200;
    public const double ActionPointsBarWidth = 200;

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
    };

    private static string CrosshairTransitionTemplate(string clip, int frame) => "xhair_" + clip + "_" + frame;

    private const string SubtitleGroup = "BottomCenterGroup_mc";

    private static readonly string[] Groups =
    {
        "LeftMeters_mc", "RightMeters_mc", "BottomCenterGroup_mc", "CenterGroup_mc", "TopCenterGroup_mc", "HUDNotificationsGroup_mc",
    };

    private static readonly string[] NotificationChildren =
    {
        "/ObjectiveUpdates_mc", "/PromptMessageHolder_mc", "/QuestUpdates_mc", "/QuestVaultBoy_mc", "/TutorialText_mc",
    };

    private static readonly string[] ExperienceParts =
    {
        "", "/LevelUPBar", "/LevelUpBracket", "/NumberText", "/PlusSign", "/xptext",
    };

    private static readonly string[] Hidden =
    {
        "RightMeters_mc/FlashLightWidget_mc", "RightMeters_mc/FatigueWarning_mc",
        ActionPoints + "/ActionPointSegments_mc",
        "BottomCenterGroup_mc/PerkVaultBoy_mc",
        "LeftMeters_mc/HPMeter_mc/Optional_mc",
        "CenterGroup_mc/DirectionalHitIndicatorBase_mc", "CenterGroup_mc/ExplosiveIndicatorBase_mc",
        "CenterGroup_mc/HUDCrosshair_mc/CrosshairBase_mc/CrosshairClips_mc",
        Enemy + "/Optional_mc",
        Rollover + "/LegendaryIcon_mc", Rollover + "/TaggedForSearchIcon_mc",
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        foreach (var t in HudCompassArt.Templates())
            yield return t;
        yield return new SwfTemplate(ActivateTemplate, null, CrosshairBase + "/CrosshairClips_mc/Activate_Activate", 1);
        yield return new SwfTemplate(DotTemplate, null, CrosshairBase + "/CrosshairClips_mc/Dot_Dot", 1);
        foreach (var (_, _, clip, frameCount) in CrosshairTransitions)
            for (var frame = 0; frame < frameCount; frame++)
                yield return new SwfTemplate(CrosshairTransitionTemplate(clip, frame), null, CrosshairBase + "/CrosshairClips_mc/" + clip, frame);
        for (var frame = HudHitMarker.FirstFrame; frame <= HudHitMarker.LastFrame; frame++)
            yield return new SwfTemplate(HitTemplate + frame, null, HitIndicator, frame);
        yield return new SwfTemplate(CritEmptyTemplate, "CritMeterStar", null, 0);
        yield return new SwfTemplate(CritFullTemplate, "CritMeterStar", null, 1);
        foreach (var frame in HudEffectIcon.Used)
            yield return new SwfTemplate(EffectTemplate + frame, null, null, frame - 1, EffectIconCharacter);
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
        foreach (var (element, entry) in HudStagePlacement.Elements)
        {
            if (!s.IsShown(element))
                b.Hide.Add(entry.Path);
            else if (HudStagePlacement.Compute(element, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
                b.Place[entry.Path] = place;
        }
        if (HudStagePlacement.ComputeTop(s.Settings, areaWidth, areaHeight) is { IsIdentity: false } top)
            b.Place[HudStagePlacement.TopPath] = top;
        AddVitals(b, s);
        AddRads(b, s, areaWidth, areaHeight);
        AddHit(b, s, areaWidth, areaHeight);
        AddAmmo(b, s, areaWidth, areaHeight);
        AddCompass(b, s, compass);
        AddCrosshair(b, s);
        AddInteraction(b, s);
        AddTop(b, s);
        AddCritical(b, s, areaWidth, areaHeight);
        AddLocation(b, s, areaWidth, areaHeight);
        AddEffects(b, s, areaWidth, areaHeight);
        AddNotifications(b, s);
        AddPowerArmor(b, s, areaWidth, areaHeight);
        SubtitleArt.Add(b, s, areaWidth, areaHeight);
        QuickContainerArt.Add(b, s.QuickContainer);
        if (s.QuickContainer is not null)
            b.Hide.Add(Rollover);
        return b;
    }

    private static void Follow(SwfBindings b, HudState s, string path, HudElement element, double areaWidth, double areaHeight)
    {
        if (HudStagePlacement.Compute(element, s.Settings, areaWidth, areaHeight) is { IsIdentity: false } place)
            b.Place[path] = place;
    }

    private static void AddVitals(SwfBindings b, HudState s)
    {
        var rads = s.Instruments.Radiation;
        var radsBar = Health + "/RadsBar_mc";
        if (s.IsShown(HudElement.Health) && rads > 0)
        {
            b.Show.Add(radsBar);
            b.FillRight[radsBar + "/MeterBarInternal_mc"] = new SwfFill(Math.Clamp(rads, 0, 1), RadsBarWidth);
        }
        else
            b.Hide.Add(radsBar);
        b.FillX[Health + "/MeterBar_mc/MeterBarInternal_mc"] = s.HealthFraction;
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

    private static readonly string[] RadsParts = ["/RadsIcon_mc", "/RADS_tf", "/RadsNumber_tf"];

    private static void AddRads(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var rate = s.Instruments.RadiationRate;
        if (!s.IsShown(HudElement.Health) || rate <= 0)
        {
            b.Hide.Add(RadsMeter);
            return;
        }
        b.Show.Add(RadsMeter);
        foreach (var part in RadsParts)
            b.Show.Add(RadsMeter + part);
        b.Text[RadsMeter + "/RadsNumber_tf"] = "+" + SwfBindings.Number(Math.Max(1, (int)Math.Round(rate)));
        Follow(b, s, RadsMeter, HudElement.Health, areaWidth, areaHeight);
    }

    private static void AddHit(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        if (s.Hit.Frame is not { } frame || s.CharGenLimited || !s.IsShown(HudElement.Crosshair))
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
        HudCompassArt.Add(b, compass);
    }

    private static void AddCrosshair(SwfBindings b, HudState s)
    {
        if (!s.IsShown(HudElement.Crosshair))
            return;
        if (s.Scope.Aiming)
        {
            b.Hide.Add(HudStagePlacement.Elements[HudElement.Crosshair].Path);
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
            default:
                b.Show.Add(ticks);
                foreach (var arm in new[] { "Left", "Up", "Right", "Down" })
                    b.Show.Add(ticks + "/" + arm);
                break;
        }
    }

    private static void AddInteraction(SwfBindings b, HudState s)
    {
        if (!s.IsShown(HudElement.Interaction) || s.Interaction is not { } prompt)
            return;
        foreach (var part in new[] { "", "/ButtonHintBar_mc", "/RolloverName_tf" })
            b.Show.Add(Rollover + part);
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
        if (prompt.Notice.Length > 0)
            b.Sprites.Add(new SwfSprite("", Rollover, 0, 0, 1, new SwfSpriteText(prompt.Notice, -160, 98, 320, 28, 18, false)));
    }

    private static void AddTop(SwfBindings b, HudState s)
    {
        var src = s.Instruments;
        var centre = !s.CharGenLimited && src.IsGroupVisible(HudGroup.Centre);
        if (centre && src.EnemyAlpha > 0)
        {
            b.Show.Add(Enemy);
            b.Alpha[Enemy] = src.EnemyAlpha;
            b.Text[Enemy + "/DisplayText_tf"] = src.EnemyName.ToUpperInvariant();
            b.FillX[Enemy + "/MeterBar_mc/MeterBarInternal_mc"] = Math.Clamp(src.EnemyHealth, 0, 1);
            b.Show.Add(HudStagePlacement.TopPath);
            if (src.EnemyLegendary)
                b.Show.Add(Enemy + "/LegendaryIcon_mc");
            else
                b.Hide.Add(Enemy + "/LegendaryIcon_mc");
            if (src.EnemySkull)
                b.Show.Add(Enemy + "/SkullIcon_mc");
            else
                b.Hide.Add(Enemy + "/SkullIcon_mc");
        }
        else
            b.Hide.Add(Enemy);
        if (centre && src.SneakText.Length > 0)
        {
            b.Show.Add(HudStagePlacement.TopPath);
            b.Show.Add(Stealth);
            b.Text[Stealth + "/StealthTextInstance"] = src.SneakText.ToUpperInvariant();
            var gap = Math.Clamp(src.SneakGap, 0, HudInstruments.MaxSneakGap);
            b.Place[Stealth + "/BracketLeftInstance"] = new SwfPlace(1, -gap, 0);
            b.Place[Stealth + "/BracketRightInstance"] = new SwfPlace(1, gap, 0);
        }
        else
            b.Hide.Add(Stealth);
    }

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
        for (var i = 0; i < icons.Count; i++)
            b.Sprites.Add(new SwfSprite(EffectTemplate + icons[i], Effects, s.EffectsOffsetX + EffectOrigin, s.EffectsOffsetY + EffectOrigin + i * EffectPitch, 1, null, null, EffectScale));
    }

    private static void AddNotifications(SwfBindings b, HudState s)
    {
        foreach (var child in NotificationChildren)
            b.Hide.Add(Notifications + child);
        var xp = s.Experience;
        var toasts = s.Toasts?.Visible ?? Array.Empty<ToastView>();
        var showXp = xp.Active && !s.CharGenLimited;
        if (s.ToastsOverMenu || !s.IsShown(HudElement.Toasts) || !showXp && toasts.Count == 0)
        {
            b.Hide.Add(Notifications);
            return;
        }
        b.Show.Add(Notifications);
        if (showXp)
        {
            foreach (var part in ExperienceParts)
                b.Show.Add(Experience + part);
            b.Alpha[Experience] = xp.Alpha;
            b.Text[Experience + "/NumberText"] = xp.LastGain.ToString(System.Globalization.CultureInfo.InvariantCulture);
            b.FillX[Experience + "/LevelUPBar/MeterBarInternal_mc"] = xp.Progress;
            if (xp.LevelUp)
            {
                b.Show.Add(Experience + "/LeveUpTextClip");
                b.Text[Experience + "/LeveUpTextClip/textField"] = "LEVEL " + xp.Level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            else
                b.Hide.Add(Experience + "/LeveUpTextClip");
        }
        else
            b.Hide.Add(Experience);
        b.Show.Add(Messages);
        var row = 0.0;
        for (var i = 0; i < toasts.Count; i++)
        {
            var text = toasts[i].DisplayText;
            var lines = ToastLines(text);
            b.Sprites.Add(new SwfSprite("", Messages, 0, row, toasts[i].Alpha, new SwfSpriteText(text, 0, 0, ToastWidth, lines * ToastPitch + 2, ToastFontSize, false, Align: SwfAlign.Left, Wrap: true)));
            row += lines * ToastPitch;
        }
    }

    public static int ToastLines(string text)
    {
        var per = Math.Max(1, (int)(ToastWidth / ToastCharWidth));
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

    private static void AddPowerArmor(SwfBindings b, HudState s, double areaWidth, double areaHeight)
    {
        var pa = s.PowerArmor;
        var holder = PowerArmorWarning + "/WarningTextHolder_mc";
        var active = !s.CharGenLimited && s.Instruments.IsGroupVisible(HudGroup.PowerArmor) && s.PowerArmorDialMode;
        if (!active)
        {
            b.Hide.Add(PowerArmorWarning);
            b.Hide.Add(PowerArmorCoreDial);
            foreach (var part in pa.Parts) b.Hide.Add(PowerArmorPartPrefix + part.Id);
            return;
        }
        b.Show.Add(PowerArmorCoreDial);
        b.Alpha[PowerArmorCoreDial] = pa.Alpha;
        b.FillX[PowerArmorCoreDial + "/MeterBarInternal_mc"] = pa.CoreFill;
        b.Text[PowerArmorCoreDial + "/CorePercent_tf"] = pa.CorePercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var part in pa.Parts)
        {
            var path = PowerArmorPartPrefix + part.Id;
            if (part.Present) { b.Show.Add(path); b.Alpha[path] = pa.Alpha; b.FillX[path + "/MeterBarInternal_mc"] = part.Fill; }
            else b.Hide.Add(path);
        }
        if (!pa.WarningVisible) { b.Hide.Add(PowerArmorWarning); return; }
        b.Show.Add(PowerArmorWarning);
        b.Show.Add(holder);
        b.Alpha[PowerArmorWarning] = pa.WarningAlpha;
        b.Text[holder + "/PowerArmorLowBatteryWarning_tf"] = pa.WarningText;
        Follow(b, s, PowerArmorWarning, HudElement.Ammo, areaWidth, areaHeight);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Swf
{
using OpenCommonwealth.Services.Ui.Hud;

public static class HudCompassArt
{
    public const string Parent = "BottomCenterGroup_mc/CompassWidget_mc";
    public const double HalfWidth = 152;
    public const string DirectionSymbol = "DirectionMarkerWidget";
    public const string MarkerSymbol = "CompassMarkerWidget";
    public const string DirectionTemplate = "compass_dir";
    public const double MarkerY = 0;

    public static readonly SwfSpriteText EmptyLabel = new("", -30, 5.75, 64, 24, 19, true);

    public static string MarkerTemplate(CompassMarkerKind kind) => "compass_mark" + (int)kind;

    public const string LocationSymbol = "LandmarkMarker";

    public static int MarkerFrame(CompassMarkerKind kind) => kind switch
    {
        CompassMarkerKind.Objective => 0,
        CompassMarkerKind.Custom => 2,
        CompassMarkerKind.Friendly => 3,
        CompassMarkerKind.Hostile => 5,
        CompassMarkerKind.LocationUndiscovered => 1,
        CompassMarkerKind.QuestDoor => 1,
        _ => 0,
    };

    public static IEnumerable<SwfTemplate> Templates()
    {
        yield return new SwfTemplate(DirectionTemplate, DirectionSymbol, null, 0);
        foreach (var kind in Enum.GetValues<CompassMarkerKind>())
            yield return new SwfTemplate(MarkerTemplate(kind), kind is CompassMarkerKind.Location or CompassMarkerKind.LocationUndiscovered ? LocationSymbol : MarkerSymbol, null, MarkerFrame(kind));
    }

    public static double PixelOffset(double position) => Math.Clamp(position, -1, 1) * HalfWidth;

    public static string MarkerTemplate(CompassMarkerView view) => MarkerTemplate(view.Kind);

    public static void Add(SwfBindings bindings, CompassModel model)
    {
        foreach (var tick in model.Ticks)
        {
            if (tick.Label is not ("N" or "E" or "S" or "W")) continue;
            bindings.Sprites.Add(new SwfSprite(DirectionTemplate, Parent, PixelOffset(tick.Position), -0.5, tick.Alpha, EmptyLabel with { Text = tick.Label }));
        }
        foreach (var marker in model.Markers)
            bindings.Sprites.Add(new SwfSprite(MarkerTemplate(marker), Parent, PixelOffset(marker.Position), MarkerY, marker.Alpha));
    }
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

    public static readonly IReadOnlyDictionary<HudElement, (string Path, LayoutRect Slot)> Elements = new Dictionary<HudElement, (string, LayoutRect)>
    {
        [HudElement.Health] = ("LeftMeters_mc/HPMeter_mc", new LayoutRect(62, 640, 290, 24)),
        [HudElement.ActionPoints] = ("RightMeters_mc/ActionPointMeter_mc", new LayoutRect(984, 640, 234, 24)),
        [HudElement.Ammo] = ("RightMeters_mc/AmmoCount_mc", new LayoutRect(1120, 556, 98, 86)),
        [HudElement.Compass] = ("BottomCenterGroup_mc/CompassWidget_mc", new LayoutRect(488, 650, 304, 44)),
        [HudElement.Crosshair] = ("CenterGroup_mc/HUDCrosshair_mc", new LayoutRect(621, 341, 38, 38)),
        [HudElement.Interaction] = ("CenterGroup_mc/RolloverWidget_mc", new LayoutRect(733, 286, 320, 120)),
        [HudElement.Toasts] = ("HUDNotificationsGroup_mc", new LayoutRect(62, 36, 340, 316)),
        [HudElement.Subtitles] = (SubtitleArt.Clip, new LayoutRect(SubtitleArt.SlotX, SubtitleArt.SlotY, SubtitleArt.SlotWidth, SubtitleArt.SlotHeight)),
    };

    public const string TopPath = "TopCenterGroup_mc";
    public static readonly LayoutRect TopSlot = new(540, 32, 200, 140);

    public static SwfPlace Compute(HudElement element, HudSettings settings, double areaWidth, double areaHeight) =>
        Elements.TryGetValue(element, out var entry) ? Fit(entry.Slot, settings.PlacementOf(element), settings, areaWidth, areaHeight) : SwfPlace.Identity;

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
    public const double AnchorY = 695;
    public const double SlotX = 367;
    public const double SlotY = 536;
    public const double SlotWidth = 546;
    public const double SlotHeight = 159;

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

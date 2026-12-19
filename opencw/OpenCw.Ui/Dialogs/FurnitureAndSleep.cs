namespace OpenCommonwealth.Services.Ui.Dialogs
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;

public sealed class SleepWaitSettings
{
    public const string WaitMinHoursSetting = "iMinWaitHours";
    public const string WaitMinHoursSettingAlt = "iWaitMinHours";
    public const string WaitMaxHoursSetting = "iMaxWaitHours";
    public const string WaitMaxHoursSettingAlt = "iWaitMaxHours";
    public const string WellRestedHoursSetting = "iHoursToWellRested";
    public const string WellRestedHoursSettingAlt = "iWellRestedHours";
    public const string MinSleepWellRestedSetting = "iMinSleepForWellRested";
    public const string SleepHealFractionSetting = "fSleepHealFractionPerHour";
    public const string SleepHealFractionSettingAlt = "fSleepHealPerHour";
    public const string WellRestedSpellEditorId = "WellRested";
    public const string LoversEmbraceSpellEditorId = "LoversEmbrace";
    public const string LoversEmbraceSpellEditorIdAlt = "LoverEmbrace";
    public const string SleepFurnitureKeywordEditorId = "IsSleepFurniture";
    public const int FallbackMinHours = 1;
    public const int FallbackMaxHours = 24;

    public SleepWaitSettings(int minHours, int maxHours, int wellRestedHours, double healFractionPerHour, string? wellRestedSpell, string? loversEmbraceSpell)
    {
        MinHours = Math.Max(1, minHours);
        MaxHours = Math.Max(MinHours, maxHours);
        WellRestedHours = Math.Max(0, wellRestedHours);
        HealFractionPerHour = double.IsFinite(healFractionPerHour) && healFractionPerHour > 0 ? healFractionPerHour : 0;
        WellRestedSpell = wellRestedSpell;
        LoversEmbraceSpell = loversEmbraceSpell;
    }

    public int MinHours { get; }
    public int MaxHours { get; }
    public int WellRestedHours { get; }
    public double HealFractionPerHour { get; }
    public string? WellRestedSpell { get; }
    public string? LoversEmbraceSpell { get; }

    public static SleepWaitSettings Read(IRecordReader? reader)
    {
        if (reader is null) return Fallback(null);
        var min = FirstInt(reader, WaitMinHoursSetting, WaitMinHoursSettingAlt) ?? FallbackMinHours;
        var max = FirstInt(reader, WaitMaxHoursSetting, WaitMaxHoursSettingAlt) ?? FallbackMaxHours;
        var rested = FirstInt(reader, WellRestedHoursSetting, WellRestedHoursSettingAlt, MinSleepWellRestedSetting) ?? 0;
        var heal = FirstFloat(reader, SleepHealFractionSetting, SleepHealFractionSettingAlt) ?? 0;
        var well = reader.FindEditorId(WellRestedSpellEditorId, "SPEL");
        var lover = reader.FindEditorId(LoversEmbraceSpellEditorId, "SPEL") ?? reader.FindEditorId(LoversEmbraceSpellEditorIdAlt, "SPEL");
        return new SleepWaitSettings(min, max, rested, heal, well, lover);
    }

    private static SleepWaitSettings Fallback(IRecordReader? reader) => new(FallbackMinHours, FallbackMaxHours, 0, 0, null, null);

    private static int? FirstInt(IRecordReader reader, params string[] editorIds)
    {
        foreach (var editorId in editorIds)
            if (GmstSettings.Int(reader, editorId) is { } value) return value;
        return null;
    }

    private static double? FirstFloat(IRecordReader reader, params string[] editorIds)
    {
        foreach (var editorId in editorIds)
            if (GmstSettings.FloatOrNull(reader, editorId) is { } value) return value;
        return null;
    }

    public WaitOptions ToWaitOptions(IReadOnlyList<ModeBlock> blocks) => new()
    {
        MinHours = MinHours,
        MaxHours = MaxHours,
        DefaultHours = MinHours,
        Blocks = blocks,
    };

    public double HealFractionFor(int hours)
    {
        if (HealFractionPerHour > 0) return Math.Min(1, HealFractionPerHour * Math.Max(0, hours));
        if (WellRestedHours > 0) return Math.Clamp(hours / (double)WellRestedHours, 0, 1);
        return hours > 0 ? 1 : 0;
    }

    public bool GrantsWellRested(int hours, bool onOwnedBed) =>
        onOwnedBed && WellRestedHours > 0 && hours >= WellRestedHours;
}

public sealed class SleepWaitContext
{
    public WaitMode Mode { get; init; } = WaitMode.Wait;
    public int Hours { get; init; } = 1;
    public bool EnemiesNearby { get; init; }
    public bool Airborne { get; init; }
    public bool Swimming { get; init; }
    public double RadiationRate { get; init; }
    public string? BedKey { get; init; }
    public bool BedIsSleepFurniture { get; init; }
    public bool BedOwned { get; init; }
    public bool SpousePresent { get; init; }
    public bool Survival { get; init; }
}

public sealed class SleepWaitOutcome
{
    public SleepWaitOutcome(GameClock newClock, string? blockMessage, double healAmount, bool wellRested, bool loversEmbrace, IReadOnlyList<string> spellIds)
    {
        NewClock = newClock;
        BlockMessage = blockMessage;
        HealAmount = healAmount;
        WellRested = wellRested;
        LoversEmbrace = loversEmbrace;
        SpellIds = spellIds;
    }

    public GameClock NewClock { get; }
    public string? BlockMessage { get; }
    public bool Blocked => BlockMessage is not null;
    public double HealAmount { get; }
    public bool WellRested { get; }
    public bool LoversEmbrace { get; }
    public IReadOnlyList<string> SpellIds { get; }
}

public static class SleepWaitGate
{
    public const string EnemiesState = "enemies_nearby";
    public const string AirborneState = "airborne";
    public const string SwimmingState = "swimming";
    public const string RadiationState = "radiation";
    public const string EnemiesMessage = "You can't rest while enemies are nearby.";
    public const string AirborneMessage = "You can't rest while airborne.";
    public const string SwimmingMessage = "You can't rest while swimming.";
    public const string RadiationMessage = "You can't sleep in radiation.";

    public static string? BlockMessageFor(SleepWaitContext context, WaitMode mode)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.EnemiesNearby) return MessageFor(EnemiesState, mode);
        if (context.Airborne) return MessageFor(AirborneState, mode);
        if (context.Swimming) return MessageFor(SwimmingState, mode);
        if (mode == WaitMode.Sleep && context.RadiationRate > 0) return MessageFor(RadiationState, mode);
        return null;
    }

    private static string MessageFor(string state, WaitMode mode)
    {
        var sleep = mode == WaitMode.Sleep;
        return state switch
        {
            EnemiesState => GameText.Of(sleep ? "sNoSleepHostileActorsNear" : "sNoWaitHostileActorsNear", EnemiesMessage),
            AirborneState => GameText.Of(sleep ? "sNoSleepInAir" : "sNoWaitInAir", AirborneMessage),
            RadiationState => GameText.Of("sNoSleepTakingRadDamage", RadiationMessage),
            _ => SwimmingMessage,
        };
    }

    public static IReadOnlyList<ModeBlock> BlocksFor(SleepWaitContext context, bool includeWait = true, bool includeSleep = true)
    {
        var blocks = new List<ModeBlock>();
        Add(blocks, context, EnemiesState, includeWait, includeSleep);
        Add(blocks, context, AirborneState, includeWait, includeSleep);
        Add(blocks, context, SwimmingState, includeWait, includeSleep);
        if (context.RadiationRate > 0 && includeSleep) blocks.Add(new ModeBlock(WaitMode.Sleep, RadiationState, MessageFor(RadiationState, WaitMode.Sleep)));
        return blocks;
    }

    public static IReadOnlyList<string> ActiveStatesFor(SleepWaitContext context)
    {
        var states = new List<string>();
        if (context.EnemiesNearby) states.Add(EnemiesState);
        if (context.Airborne) states.Add(AirborneState);
        if (context.Swimming) states.Add(SwimmingState);
        if (context.RadiationRate > 0) states.Add(RadiationState);
        return states;
    }

    private static void Add(List<ModeBlock> blocks, SleepWaitContext context, string state, bool wait, bool sleep)
    {
        var active = state switch
        {
            EnemiesState => context.EnemiesNearby,
            AirborneState => context.Airborne,
            SwimmingState => context.Swimming,
            _ => false,
        };
        if (!active) return;
        if (wait) blocks.Add(new ModeBlock(WaitMode.Wait, state, MessageFor(state, WaitMode.Wait)));
        if (sleep) blocks.Add(new ModeBlock(WaitMode.Sleep, state, MessageFor(state, WaitMode.Sleep)));
    }
}

public static class FurnitureSleepFacts
{
    public const string WorkshopBedKeywordEditorId = "WorkshopBedObject";
    public const string FurnitureSignature = "FURN";

    public static bool IsSleepFurniture(IRecordReader? reader, string? furnitureKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(furnitureKey)) return false;
        if (reader.Signature(furnitureKey) != FurnitureSignature) return false;
        var keyword = reader.FindEditorId(SleepWaitSettings.SleepFurnitureKeywordEditorId, "KYWD");
        return keyword is not null && reader.KeywordsOf(furnitureKey).Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    public static bool HasWorkshopBedKeyword(IRecordReader? reader, string? furnitureKey)
    {
        if (reader is null || string.IsNullOrWhiteSpace(furnitureKey)) return false;
        var keyword = reader.FindEditorId(WorkshopBedKeywordEditorId, "KYWD");
        return keyword is not null && reader.KeywordsOf(furnitureKey).Contains(keyword, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsOwnedBed(IRecordReader? reader, string? furnitureKey, Func<string, bool>? playerOwns)
    {
        if (!IsSleepFurniture(reader, furnitureKey)) return false;
        if (HasWorkshopBedKeyword(reader, furnitureKey)) return true;
        return furnitureKey is not null && playerOwns?.Invoke(furnitureKey) == true;
    }
}

public static class SleepWaitService
{
    public static SleepWaitOutcome Apply(SleepWaitContext context, SleepWaitSettings settings, GameClock now, double currentHealth, double maxHealth)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        var hours = Math.Clamp(context.Hours, settings.MinHours, settings.MaxHours);
        var scoped = new SleepWaitContext
        {
            Mode = context.Mode,
            Hours = hours,
            EnemiesNearby = context.EnemiesNearby,
            Airborne = context.Airborne,
            Swimming = context.Swimming,
            RadiationRate = context.RadiationRate,
            BedKey = context.BedKey,
            BedIsSleepFurniture = context.BedIsSleepFurniture,
            BedOwned = context.BedOwned,
            SpousePresent = context.SpousePresent,
        };
        if (SleepWaitGate.BlockMessageFor(scoped, context.Mode) is { } block)
            return new SleepWaitOutcome(now, block, 0, false, false, Array.Empty<string>());
        var next = now.AddHours(hours);
        var heal = 0d;
        var well = false;
        var lover = false;
        var spells = new List<string>();
        if (context.Mode == WaitMode.Sleep && context.BedIsSleepFurniture)
        {
            var missing = double.IsFinite(maxHealth) && double.IsFinite(currentHealth) && maxHealth > 0
                ? Math.Max(0, maxHealth - currentHealth)
                : 0;
            heal = context.Survival ? 0 : missing * settings.HealFractionFor(hours);
            well = settings.GrantsWellRested(hours, context.BedOwned);
            lover = well && context.SpousePresent;
            if (well && settings.WellRestedSpell is { Length: > 0 } wellSpell) spells.Add(wellSpell);
            if (lover && settings.LoversEmbraceSpell is { Length: > 0 } loverSpell) spells.Add(loverSpell);
        }
        return new SleepWaitOutcome(next, null, heal, well, lover, spells);
    }
}
}

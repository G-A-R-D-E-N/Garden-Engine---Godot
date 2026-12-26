using global::OpenCommonwealth.Services.Ui.Lockpick;
using global::OpenCommonwealth.Services.Ui.Trade;
using global::OpenCommonwealth.Services.Ui.Workbench;
using global::OpenCommonwealth.Services.Ui.Workshop;
using global::OpenCommonwealth.Core;
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;

namespace OpenCommonwealth.Services.Ui.Records;

// Requires: every answer is "unknown" (no faction, value 0, no multiplier) when the sources or a record cannot be read; a crime report must never throw into a pickup.
public sealed class RecordCrimeFacts(Func<UiDataSources?> sources, Func<string, string?>? npcFaction = null, Func<string, string, bool>? isMember = null, Func<string, string, bool>? isAlly = null, Func<string, int?>? relationship = null, Func<string, bool>? isGuard = null) : ICrimeFacts
{
    public const string FactionSignature = "FACT";
    public const string StealSetting = "fCrimeGoldSteal";
    public const string EnemyCoolDownSetting = "iCrimeEnemyCoolDownTimer";
    public const string KillWitnessSetting = "fKillWitnessesTimerSetting";
    public const string YieldSetting = "fCombatYieldTime";
    public const string YieldRetrySetting = "fCombatYieldRetryTime";
    public const string MaxGuardPursuitSetting = "iNumberGuardsCrimeResponse";
    public const string CrimeGoldPerJailDaySetting = "iCrimeDaysInPrisonMod";
    public const string IntegerPath = "GMST\\IntegerValue";
    public const string FactionFlagsPath = "FACT\\Flags";
    public const string FactionStealPath = "FACT\\CrimeStealMultiplier";
    public const string FactionPickpocketPath = "FACT\\CrimePickpocket";
    public const string FactionMurderPath = "FACT\\CrimeMurder";
    public const string FactionAssaultPath = "FACT\\CrimeAssault";
    public const string FactionTrespassPath = "FACT\\CrimeTrespass";
    public const string FactionEscapePath = "FACT\\CrimeEscape";
    public const string FactionAttackOnSightPath = "FACT\\CrimeAttackOnSight";

    static uint? FlagBit(string name)
    {
        try { return Radicle.Interop.RecordFieldSchemaEx.ValueOf(FactionSignature, FactionFlagsPath, name) is { } bit ? (uint)bit : null; }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or Radicle.Interop.RadicleAbiMismatchException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or MissingMethodException)
        {
            GardenLog.Warn($"RecordCrimeFacts flag bit for {name} is unknown: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    static bool HasFlag(IRecordReader reader, string faction, string name) =>
        FlagBit(name) is { } bit && uint.TryParse(reader.Scalar(faction, FactionFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var flags) && (flags & bit) != 0;

    static bool? FlagOrNull(IRecordReader reader, string faction, string name) =>
        FlagBit(name) is not { } bit || !uint.TryParse(reader.Scalar(faction, FactionFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var flags)
            ? null : (flags & bit) != 0;

    static int? CrimeValue(IRecordReader reader, string faction, string path) =>
        ushort.TryParse(reader.Scalar(faction, path), NumberStyles.None, CultureInfo.InvariantCulture, out var gold) ? gold : null;

    static readonly Dictionary<CrimeKind, string> IgnoreFlags = new()
    {
        [CrimeKind.Theft] = "Ignore Crimes: Stealing",
        [CrimeKind.Pickpocket] = "Ignore Crimes: Pickpocket",
        [CrimeKind.Trespass] = "Ignore Crimes: Trespass",
        [CrimeKind.Attack] = "Ignore Crimes: Assault",
        [CrimeKind.Murder] = "Ignore Crimes: Murder",
    };

    // Requires: set once at start-up by the host; true when the actor key holds rank 0 or higher in the faction.
    public static Func<string, string, bool>? DefaultMembership { get; set; }

    // Requires: set once at start-up by the host; true when the two factions' reaction is ally.
    public static Func<string, string, bool>? DefaultAlliance { get; set; }

    // Requires: set once at start-up by the host that can resolve an NPC_ base key or an actor reference key to its crime faction; null means NPC owners have no faction.
    public static Func<string, string?>? DefaultNpcFaction { get; set; }

    // Requires: set once at start-up by the host; a unique actor's relationship rank with the player on the script scale, null for any other actor.
    public static Func<string, int?>? DefaultUniqueRank { get; set; }

    // Requires: set once at start-up by the host; true when the actor acts as a guard in Radicle data.
    public static Func<string, bool>? DefaultIsGuard { get; set; }

    public bool IsGuard(string actorRef)
    {
        try { return (isGuard ?? DefaultIsGuard)?.Invoke(actorRef) ?? true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public bool Forgives(string judge, CrimeKind kind, string victim, int amount, string target)
    {
        try
        {
            if (kind == CrimeKind.Pickpocket || kind is CrimeKind.Attack or CrimeKind.Murder && string.Equals(judge, victim, StringComparison.OrdinalIgnoreCase)) return false;
            if ((relationship ?? DefaultUniqueRank)?.Invoke(judge) is not { } rank || sources() is not { } held) return false;
            if (GmstSettings.FloatOrNull(held.Records, CrimeForgiveness.FavorMultSetting) is not { } mult
                || GmstSettings.Int(held.Records, CrimeForgiveness.FavorBaseSetting) is not { } favorBase) return false;
            var signature = held.Records.Signature(target);
            var cost = IRecordReader.IsPlacedSignature(signature)
                && float.TryParse(held.Records.Scalar(target, signature + "\\FavorCost"), NumberStyles.Float, CultureInfo.InvariantCulture, out var favor) && float.IsFinite(favor)
                ? (int)favor : 0;
            return CrimeForgiveness.Forgives(rank, amount, cost, mult, favorBase);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public bool Allied(string witnessFaction, string faction)
    {
        try { return (isAlly ?? DefaultAlliance)?.Invoke(witnessFaction, faction) == true; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public int? CommentLimit => Count("iCrimeCommentNumber");

    public int? AngryDays => Count("iAINumberDaysToStayAngryforCrime");

    public int? MaxGuardPursuit => Count(MaxGuardPursuitSetting);

    public int? CrimeGoldPerJailDay => Count(CrimeGoldPerJailDaySetting);

    int? Count(string editorId)
    {
        try { return sources() is { } held ? Integer(held.Records, editorId) : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public string? FactionOf(string owner)
    {
        try
        {
            if (sources()?.Records.Signature(owner) == FactionSignature) return owner;
            return (npcFaction ?? DefaultNpcFaction)?.Invoke(owner);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public int ValueOf(string item)
    {
        try { return Math.Max(sources()?.Items.Find(item)?.Value ?? 0, 0); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return 0; }
    }

    public double? StealMultiplier
    {
        get
        {
            try
            {
                if (sources() is not { } held) return null;
                var value = PickpocketSettings.Value(held.Records, StealSetting, float.NaN);
                return float.IsFinite(value) ? value : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
    }

    // Invariant: UNVERIFIED; a faction whose "Crime Gold - Use Defaults" flag is set takes the game setting, any other takes its own CRVA steal multiplier, and unreadable rows answer unknown.
    public double? StealMultiplierFor(string faction)
    {
        try
        {
            if (sources() is not { } held) return null;
            if (!uint.TryParse(held.Records.Scalar(faction, FactionFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var flags)) return null;
            if (HasFlag(held.Records, faction, "Crime Gold - Use Defaults")) return StealMultiplier;
            return float.TryParse(held.Records.Scalar(faction, FactionStealPath), NumberStyles.Float, CultureInfo.InvariantCulture, out var own) && float.IsFinite(own) ? own : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public int? PickpocketCrimeGold(string faction)
    {
        try
        {
            if (sources() is not { } held || HasFlag(held.Records, faction, "Crime Gold - Use Defaults")) return null;
            return ushort.TryParse(held.Records.Scalar(faction, FactionPickpocketPath), NumberStyles.None, CultureInfo.InvariantCulture, out var gold) ? gold : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public bool SidesWith(string witnessFaction, string victim)
    {
        try
        {
            return FactionOf(victim) is { } own
                && (string.Equals(own, witnessFaction, StringComparison.OrdinalIgnoreCase) || (isAlly ?? DefaultAlliance)?.Invoke(witnessFaction, own) == true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    // Invariant: an unreadable flags row reads as not ignoring, so the witness still counts.
    public bool FactionDismisses(string faction, CrimeKind kind, string victim)
    {
        try
        {
            if (sources() is not { } held) return false;
            if (held.Records.Signature(victim) != FactionSignature && (isMember ?? DefaultMembership)?.Invoke(victim, faction) == true)
                return HasFlag(held.Records, faction, "Do Not Report Crimes Against Members");
            return !string.Equals(victim, faction, StringComparison.OrdinalIgnoreCase) && HasFlag(held.Records, faction, IgnoreFlags[kind]);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public bool? TracksCrime(string faction)
    {
        try { return sources() is { } held ? FlagOrNull(held.Records, faction, "Track Crime") : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public CrimeFactionValues? FactionValues(string faction)
    {
        try
        {
            if (sources() is not { } held) return null;
            if (HasFlag(held.Records, faction, "Crime Gold - Use Defaults")) return null;
            var values = new CrimeFactionValues(
                CrimeValue(held.Records, faction, FactionAssaultPath), CrimeValue(held.Records, faction, FactionMurderPath),
                CrimeValue(held.Records, faction, FactionPickpocketPath), CrimeValue(held.Records, faction, FactionTrespassPath));
            return values.Attack is null && values.Murder is null && values.Pickpocket is null && values.Trespass is null ? null : values;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public int? EscapeCrimeGold(string faction)
    {
        try
        {
            if (sources() is not { } held || HasFlag(held.Records, faction, "Crime Gold - Use Defaults")) return Settings?.Escape;
            return CrimeValue(held.Records, faction, FactionEscapePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public bool AttackOnSight(string faction)
    {
        try { return sources() is { } held && byte.TryParse(held.Records.Scalar(faction, FactionAttackOnSightPath), NumberStyles.None, CultureInfo.InvariantCulture, out var onSight) && onSight != 0; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    public double? KillWitnessSeconds => Seconds(KillWitnessSetting);

    public double? YieldSeconds => Seconds(YieldSetting);

    public double? YieldRetrySeconds => Seconds(YieldRetrySetting);

    double? Seconds(string editorId)
    {
        try { return sources() is { } held ? GmstSettings.FloatOrNull(held.Records, editorId) : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    public int? EnemyCoolDownHours
    {
        get
        {
            try { return sources() is { } held ? Integer(held.Records, EnemyCoolDownSetting) : null; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
    }

    public CrimeSettings? Settings
    {
        get
        {
            try
            {
                if (sources() is not { } held) return null;
                var reader = held.Records;
                return new CrimeSettings(Integer(reader, "iCrimeGoldAttack"), Integer(reader, "iCrimeGoldMurder"), Integer(reader, "iCrimeGoldPickpocket"),
                    Integer(reader, "iCrimeGoldTrespass"), Integer(reader, "iCrimeGoldStealHorse"), Integer(reader, "iCrimeGoldMinValue"), Integer(reader, "iCrimeGoldEscape"));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        }
    }

    // Invariant: an unparsable record, or a setting neither a plugin nor the exe defines, is null; there is no typed number.
    internal static int? Integer(IRecordReader reader, string editorId) => GmstSettings.Int(reader, editorId);
}

public sealed class UiDataSources
{
    public static readonly IReadOnlyList<string> WorkbenchKeywordEditorIds =
    [
        "WorkshopWorkbenchTypeSettlement", "WorkshopWorkbenchTypeFurniture", "WorkshopWorkbenchTypeExterior",
        "WorkshopWorkbenchTypePower", "WorkshopWorkbenchTypeDecorations", "WorkshopWorkbenchTypeCrafting",
        "WorkshopWorkbenchTypeInteriorOnly", "WorkshopWorkbenchTypeWire",
    ];

    private readonly TradeHeadings _headings;

    public UiDataSources(IRecordReader records)
    {
        ArgumentNullException.ThrowIfNull(records);
        Records = records;
        Items = new RecordItems(records);
        _headings = new TradeHeadings(records);
    }

    public IRecordReader Records { get; }

    public IItemRecords Items { get; }

    public IReadOnlyCollection<string> WorkbenchKeywords() =>
        WorkbenchKeywordEditorIds.Select(name => Records.FindEditorId(name, "KYWD")).OfType<string>().ToArray();

    public IReadOnlyCollection<string> WorkbenchKeywordsFor(string? benchBaseKey)
    {
        var result = new HashSet<string>(WorkbenchKeywords(), StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(benchBaseKey))
        {
            foreach (var kw in Records.FormLinks(benchBaseKey, "KWDA"))
                if (!string.IsNullOrWhiteSpace(kw))
                    result.Add(kw);
        }
        return result.ToArray();
    }

    public IWorkshopCatalog Workshop(IItemStock stock, bool freeBuild = false, IRecipeFacts? facts = null, WorkshopBudget? budget = null, PlayerItems? stored = null, IWorkshopFormListSource? formLists = null, string? benchBaseKey = null) =>
        new RecordWorkshopCatalog(Records, stock, WorkbenchKeywordsFor(benchBaseKey), new WorkshopCatalogOptions(freeBuild, facts, budget: budget, stored: stored, formLists: formLists));

    public IContainerRules Container(IContainerInventory inventory, Func<string?>? playerListHeader = null, Action<ContainerSide, string, int>? moved = null) =>
        new RecordContainerRules(inventory, Items, playerListHeader ?? _headings.Source(TradeHeading.ContainerPlayer), moved: moved);

    public IBarterRules Barter(IBarterLedger ledger, Func<string?>? playerListHeader = null, Func<string?>? vendorListHeader = null) =>
        new RecordBarterRules(ledger, Items, playerListHeader ?? _headings.Source(TradeHeading.BarterPlayer),
            vendorListHeader ?? _headings.Source(TradeHeading.BarterVendor),
            () => GmstSettings.Text(Records, BarterController.InvestConfirmSetting));

    public ILockpickRules Lockpicking(ILockpickSessions sessions, LockpickOptions? options = null) =>
        new RecordLockpickRules(Records, sessions, options);

    // Requires: main thread only, under the caller's load-session hold; every value comes from a live GMST row, and a missing row stays null so the session keeps its existing rule.
    public Lockpick.LockpickTuning LockpickTuning() => Lockpick.LockpickTuning.Read(Records);

    public Terminals.HackingTuning HackingTuning() => Terminals.HackingTuning.Read(Records);
}

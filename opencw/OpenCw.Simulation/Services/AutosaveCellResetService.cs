using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Simulation;

public enum AutosaveTrigger
{
    Rest,
    Wait,
    Travel,
    PipBoy,
    CellTransition,
    Script,
    LevelUp,
    Workshop,
}

public sealed record CellResetHours(int? RespawnHours, int? RespawnClearedHours);

public sealed record CellVisit(string CellKey, double DepartedAtHours, string? EncounterZoneKey, bool Cleared, double? EnteredAtHours);

public sealed record CellResetEvaluation(bool ShouldReset, int? RespawnHoursUsed, double ElapsedHours, bool NeverResets, bool Tracked);

public sealed record AutosavePreferences(
    bool Enabled,
    int IntervalMinutes,
    bool SaveOnRest,
    bool SaveOnWait,
    bool SaveOnTravel,
    bool SaveOnPipBoy,
    bool SaveOnCellTransition)
{
    public static AutosavePreferences Default { get; } = new(true, 10, true, true, true, true, true);
}

public sealed record AutosaveDecision(bool ShouldSave, string? Slot, AutosaveTrigger Trigger, string Reason);

public interface IAutosaveCellResetService
{
    CellResetHours Hours { get; }

    int TrackedCells { get; }

    bool NeverResets(string? encounterZoneKey);

    string? EncounterZoneOf(string? cellKey);

    CellVisit? VisitOf(string? cellKey);

    double? LastEnteredAtHours(string? cellKey);

    CellResetEvaluation EvaluateCellReset(string? cellKey, double nowGameHours);

    bool RecordCellEntered(string? cellKey, double nowGameHours);

    bool RecordCellDeparted(string? cellKey, double nowGameHours, string? encounterZoneKey = null, bool cleared = false);

    bool ForgetCell(string? cellKey);

    bool ResetsReference(string? refKey);

    bool RestoresReference(string? refKey);

    bool FlaggedNoRespawn(string? refKey);

    bool ZoneNeverResets(string? refKey, string? cellKey = null);

    bool ClearsSpawnPins(string? cellKey, string refKey, Func<string, bool> ledgerKeeps);

    IReadOnlySet<string>? PendingResets(string? cellKey);

    void SetPendingResets(string? cellKey, IReadOnlyCollection<string> unfinished);

    IReadOnlyList<string> ResetCellObjects(string cellKey, ContainerLedger ledger);

    bool SendsReset(string? refKey, bool holdsContents);

    IReadOnlyDictionary<string, byte[]> Sections();

    void Apply(IReadOnlyDictionary<string, byte[]> sections);

    void Clear();

    string PeekNextAutosaveSlot();

    string NextAutosaveSlot();

    IDisposable BeginCellTransition();

    AutosaveDecision EvaluateAutosave(AutosaveTrigger trigger, AutosavePreferences preferences, bool inCombat, bool playerDead);

    AutosaveDecision TryExecuteAutosave(
        AutosaveTrigger trigger,
        AutosavePreferences preferences,
        bool inCombat,
        bool playerDead,
        Func<string, bool> saveSlot);

    AutosaveDecision TryExecuteScriptAutosave(
        AutosavePreferences preferences,
        bool inCombat,
        bool playerDead,
        bool hasCellRoot,
        Func<string, bool> saveSlot,
        Action? fallbackAutosave = null);
}

public sealed class AutosaveCellResetService : IAutosaveCellResetService
{
    public const int MaxTrackedCells = 16384;
    private const int MaxTemplateDepth = 8;
    public const string SectionName = "cell.visits.json";
    public const string PendingSectionName = "cell.pending-resets.json";
    public const int DefaultHoursToClearCorpses = 24;

    private const int SlotsWithoutGame = 3;

    private readonly IRecordReader? _reader;
    private readonly Func<string, DateTimeOffset?>? _slotWrittenAt;
    private readonly Func<string, int?> _setting;
    private readonly Func<double> _realSeconds;
    private readonly Func<float?>? _respawnMult;
    private readonly Func<bool, float?>? _respawnMultByCleared;
    private double? _pipBoySavedAt;
    private readonly Dictionary<string, CellVisit> _visits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _enteredAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _neverResets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _workshopZone = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _listRespawns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _pendingResets = new(StringComparer.OrdinalIgnoreCase);
    private CellResetHours _hours = new(null, null);
    private int _hoursToClearCorpses = DefaultHoursToClearCorpses;
    private bool _hoursLoaded;
    private bool _depthCutoff;
    private int _nextSlot;
    private int _transitionDepth;
    private bool _transitionSaved;

    public AutosaveCellResetService(IRecordReader? reader, Func<string, DateTimeOffset?>? slotWrittenAt = null,
        Func<string, int?>? setting = null, Func<double>? realSeconds = null, Func<float?>? respawnMult = null,
        Func<bool, float?>? respawnMultByCleared = null)
    {
        _reader = reader;
        _slotWrittenAt = slotWrittenAt;
        _setting = setting ?? EngineSettingDefaults.Whole;
        _realSeconds = realSeconds ?? (static () => Environment.TickCount64 / 1000.0);
        _respawnMult = respawnMult;
        _respawnMultByCleared = respawnMultByCleared;
    }

    public int HoursToClearCorpses
    {
        get
        {
            EnsureHours();
            return _hoursToClearCorpses;
        }
    }

    public bool ShouldClearCorpse(double? deathTimeHours, double nowGameHours, bool isPersistentOrAlias = false)
    {
        if (isPersistentOrAlias || deathTimeHours is not { } died || !double.IsFinite(died) || !double.IsFinite(nowGameHours) || nowGameHours < died)
            return false;
        var threshold = HoursToClearCorpses;
        return threshold > 0 && (nowGameHours - died) >= threshold;
    }

    public static IReadOnlyList<string> CleanupOrphanPiles(
        IEnumerable<(string PileRef, string? LinkedActorRef)> piles,
        Func<string, bool> actorExistsAndReferencesPile)
    {
        ArgumentNullException.ThrowIfNull(piles);
        ArgumentNullException.ThrowIfNull(actorExistsAndReferencesPile);
        var removed = new List<string>();
        foreach (var (pileRef, linkedActorRef) in piles)
        {
            if (string.IsNullOrWhiteSpace(pileRef)) continue;
            if (string.IsNullOrWhiteSpace(linkedActorRef) || !actorExistsAndReferencesPile(linkedActorRef))
                removed.Add(pileRef);
        }
        return removed;
    }

    public bool IsWorkshopZone(string? encounterZoneKey)
    {
        if (string.IsNullOrWhiteSpace(encounterZoneKey)) return false;
        var key = encounterZoneKey.Trim();
        if (_workshopZone.TryGetValue(key, out var cached)) return cached;
        var resolved = ReadWorkshopZone(key);
        _workshopZone[key] = resolved;
        return resolved;
    }

    public bool IsPersistentReference(string? refKey)
    {
        if (_reader is null || Normalize(refKey) is not { } key
            || _reader.Signature(key) is not ("REFR" or "ACHR")
            || _reader.RecordFlags(key) is not { } raw
            || _reader.FormLinks(key, "NAME").FirstOrDefault() is not { } baseKey)
            return false;
        return PlacedRefFlags.Decode(raw, _reader.Signature(key)!, _reader.Signature(baseKey)).Contains(PlacedRefFlags.Persistent);
    }

    public static Func<string, DateTimeOffset?>? DefaultSlotWrittenAt { get; set; }

    public CellResetHours Hours
    {
        get
        {
            EnsureHours();
            return _hours;
        }
    }

    public int TrackedCells => _visits.Count;

    public bool NeverResets(string? encounterZoneKey)
    {
        if (string.IsNullOrWhiteSpace(encounterZoneKey)) return false;
        var key = encounterZoneKey.Trim();
        if (_neverResets.TryGetValue(key, out var cached)) return cached;
        var resolved = ReadNeverResets(key);
        _neverResets[key] = resolved;
        return resolved;
    }

    public string? EncounterZoneOf(string? cellKey) =>
        _reader is null || string.IsNullOrWhiteSpace(cellKey) ? null : _reader.EncounterZoneOf(cellKey.Trim());

    public CellVisit? VisitOf(string? cellKey) =>
        Normalize(cellKey) is { } key && _visits.TryGetValue(key, out var visit) ? visit : null;

    public double? LastEnteredAtHours(string? cellKey) =>
        Normalize(cellKey) is { } key && _enteredAt.TryGetValue(key, out var at) ? at : null;

    public CellResetEvaluation EvaluateCellReset(string? cellKey, double nowGameHours)
    {
        if (Normalize(cellKey) is not { } key || !double.IsFinite(nowGameHours) || nowGameHours < 0)
            return new CellResetEvaluation(false, null, 0, false, false);
        if (!_visits.TryGetValue(key, out var visit))
            return new CellResetEvaluation(false, null, 0, false, false);
        var never = NeverResets(visit.EncounterZoneKey) || IsWorkshopZone(visit.EncounterZoneKey);
        var hours = RespawnHoursFor(visit.Cleared);
        var elapsed = nowGameHours - visit.DepartedAtHours;
        var should = !never && hours is > 0 && EncounterZoneRuntime.RespawnDue(visit.DepartedAtHours, nowGameHours, hours.Value);
        return new CellResetEvaluation(should, hours, elapsed, never, true);
    }

    public bool RecordCellEntered(string? cellKey, double nowGameHours)
    {
        if (Normalize(cellKey) is not { } key || !double.IsFinite(nowGameHours) || nowGameHours < 0) return false;
        _enteredAt[key] = nowGameHours;
        var due = EvaluateCellReset(key, nowGameHours).ShouldReset;
        _visits.Remove(key);
        return due;
    }

    public bool RecordCellDeparted(string? cellKey, double nowGameHours, string? encounterZoneKey = null, bool cleared = false)
    {
        if (Normalize(cellKey) is not { } key || !double.IsFinite(nowGameHours) || nowGameHours < 0) return false;
        if (!_visits.ContainsKey(key) && _visits.Count >= MaxTrackedCells) return false;
        var zone = string.IsNullOrWhiteSpace(encounterZoneKey) ? EncounterZoneOf(key) : encounterZoneKey.Trim();
        double? enteredAt = _enteredAt.TryGetValue(key, out var entered) ? entered : null;
        _visits[key] = new CellVisit(key, nowGameHours, zone, cleared, enteredAt);
        return true;
    }

    public bool ForgetCell(string? cellKey)
    {
        if (Normalize(cellKey) is not { } key) return false;
        var removed = _visits.Remove(key);
        _enteredAt.Remove(key);
        return removed;
    }

    public bool ResetsReference(string? refKey)
    {
        if (_reader is null || Normalize(refKey) is not { } key) return false;
        var (placed, baseSignature, path, flag) = _reader.Signature(key) switch
        {
            "ACHR" => ("ACHR", "NPC_", "NPC_\\ConfigurationFlags", "Respawn"),
            "REFR" => ("REFR", "CONT", "CONT\\Flags", "Respawns"),
            _ => default,
        };
        if (placed is null || ZoneNeverResets(key) || _reader.RecordFlags(key) is not { } raw) return false;
        if (PlacedRefFlags.Decode(raw, placed, baseSignature).Contains(PlacedRefFlags.StartsDead)) return false;
        if (_reader.FormLinks(key, "NAME").FirstOrDefault() is not { } baseKey || _reader.Signature(baseKey) != baseSignature) return false;
        var mask = SchemaRecordFlags.MaskOf(baseSignature, path, flag);
        return placed == "ACHR" ? ActorRespawns(baseKey, path, mask, 0) : HasFlag(baseKey, path, mask);
    }

    public bool RestoresReference(string? refKey) =>
        _reader is not null && Normalize(refKey) is { } key && _reader.Signature(key) == "REFR"
        && _reader.FormLinks(key, "NAME").FirstOrDefault() is { } baseKey && _reader.Signature(baseKey) is "DOOR" or "TERM"
        && !ZoneNeverResets(key) && !FlaggedNoRespawn(key);

    public bool FlaggedNoRespawn(string? refKey)
    {
        if (_reader is null || Normalize(refKey) is not { } key || _reader.RecordFlags(key) is not { } raw) return false;
        var bit = PlacedRefFlags.Applicable("REFR", "DOOR").First(flag => flag.Name == PlacedRefFlags.NoRespawn).Bit;
        return (raw & (1u << bit)) != 0;
    }

    public bool ZoneNeverResets(string? refKey, string? cellKey = null)
    {
        if (_reader is null || Normalize(refKey) is not { } key) return false;
        var zone = EncounterZoneOf(_reader.Signature(key) is null ? cellKey : key);
        return NeverResets(zone) || IsWorkshopZone(zone);
    }

    public bool ClearsSpawnPins(string? cellKey, string refKey, Func<string, bool> ledgerKeeps)
    {
        var zone = EncounterZoneOf(cellKey);
        return (!NeverResets(zone) && !IsWorkshopZone(zone)) || ResetsReference(refKey) && !ledgerKeeps(refKey);
    }

    public IReadOnlySet<string>? PendingResets(string? cellKey) =>
        Normalize(cellKey) is { } key && _pendingResets.TryGetValue(key, out var pending)
            ? pending.Where(refKey => !ZoneNeverResets(refKey, key)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

    public void SetPendingResets(string? cellKey, IReadOnlyCollection<string> unfinished)
    {
        if (Normalize(cellKey) is not { } key) return;
        if (unfinished.Count == 0) _pendingResets.Remove(key);
        else _pendingResets[key] = new HashSet<string>(unfinished, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> ResetCellObjects(string cellKey, ContainerLedger ledger)
    {
        var reset = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in ledger.Taken.Where(key => !ledger.HeldReferences.ContainsKey(key) && ReturnsToRecord(key, cellKey)).ToArray())
        {
            ledger.ReturnTaken(key);
            reset.Add(key);
        }
        foreach (var row in MovedReferences.Current.All.Where(row => ReturnsToRecord(row.Ref, cellKey)).ToArray())
        {
            MovedReferences.Forget(row.Ref);
            reset.Add(row.Ref);
        }
        var locks = ledger.Unlocked.Concat(ledger.Locked).Concat(ledger.Lockouts.Select(pair => pair.Key))
            .Concat(ScriptedLockLevels.Current.References);
        foreach (var key in locks.Where(key => InCell(key, cellKey) && ResetsReference(key) && !ledger.HoldsTrackedReference(key)).ToArray())
        {
            ledger.ForgetLockChange(key);
            ScriptedLockLevels.Current.Clear(key);
            reset.Add(key);
        }
        var zone = EncounterZoneOf(cellKey);
        if (!NeverResets(zone) && !IsWorkshopZone(zone))
        {
            foreach (var mine in PlacedRows.Mines.All.Where(row => PlayTravelRouter.KeysEqual(row.Cell, cellKey)).ToArray())
            {
                PlacedRows.Mines.Remove(mine.Token);
                reset.Add(mine.Token);
            }
        }
        return reset.ToArray();
    }

    public bool SendsReset(string? refKey, bool holdsContents)
    {
        if (_reader is null || Normalize(refKey) is not { } key || _reader.Signature(key) != "REFR" || ZoneNeverResets(key)
            || _reader.RecordFlags(key) is not { } raw || _reader.FormLinks(key, "NAME").FirstOrDefault() is not { } baseKey) return false;
        return _reader.Signature(baseKey) switch
        {
            "FURN" => false,
            "CONT" => holdsContents && ResetsReference(key),
            var signature => !PlacedRefFlags.Decode(raw, "REFR", signature).Contains(PlacedRefFlags.NoRespawn),
        };
    }

    private bool InCell(string refKey, string cellKey) =>
        _reader?.CellOf(refKey) is { } home && PlayTravelRouter.KeysEqual(home, cellKey);

    private bool ReturnsToRecord(string refKey, string cellKey)
    {
        if (_reader is null || !InCell(refKey, cellKey) || _reader.Signature(refKey) != "REFR" || ZoneNeverResets(refKey, cellKey)
            || _reader.RecordFlags(refKey) is not { } raw || _reader.FormLinks(refKey, "NAME").FirstOrDefault() is not { } baseKey) return false;
        var signature = _reader.Signature(baseKey);
        var flags = PlacedRefFlags.Decode(raw, "REFR", signature);
        if (flags.Contains(PlacedRefFlags.Persistent)) return false;
        return signature == "CONT" ? ResetsReference(refKey) : !flags.Contains(PlacedRefFlags.NoRespawn);
    }

    private bool ActorRespawns(string key, string path, uint mask, int depth)
    {
        if (depth > MaxTemplateDepth)
        {
            _depthCutoff = true;
            return false;
        }
        if (_reader!.Signature(key) != "LVLN")
        {
            if (_reader.NpcTemplateOwner(key, "BaseData") is { } owner) return HasFlag(owner, path, mask);
            return _reader.NpcTemplateList(key, "BaseData") is { } list && ActorRespawns(list, path, mask, depth + 1);
        }
        if (_listRespawns.TryGetValue(key, out var cached)) return cached;
        var entries = _reader.FormLinks(key, "LVLO");
        var outerCutoff = _depthCutoff;
        _depthCutoff = false;
        var result = entries.Count > 0 && entries.All(entry => ActorRespawns(entry, path, mask, depth + 1));
        if (!_depthCutoff) _listRespawns[key] = result;
        _depthCutoff |= outerCutoff;
        return result;
    }

    private bool HasFlag(string key, string path, uint mask) =>
        ParseInt(_reader!.Scalar(key, path)) is { } flags && ((uint)flags & mask) != 0;

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        var sections = new Dictionary<string, byte[]>();
        var rows = _visits.Values.OrderBy(visit => visit.CellKey, StringComparer.Ordinal).ToArray();
        if (rows.Length > 0) sections[SectionName] = JsonSerializer.SerializeToUtf8Bytes(rows);
        if (_pendingResets.Count > 0) sections[PendingSectionName] = JsonSerializer.SerializeToUtf8Bytes(_pendingResets);
        return sections;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        CellVisit[] rows = [];
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try { rows = JsonSerializer.Deserialize<CellVisit[]>(payload) ?? []; }
            catch (JsonException ex) { throw new FormatException("cell visit state is malformed: " + ex.Message, ex); }
        }
        if (rows.Any(row => row is null || Normalize(row.CellKey) is null || !double.IsFinite(row.DepartedAtHours)))
            throw new FormatException("cell visit row is malformed");
        var pending = ReadPendingResets(sections);
        _visits.Clear();
        _enteredAt.Clear();
        _pendingResets.Clear();
        foreach (var row in rows)
        {
            _visits[row.CellKey] = row;
            if (row.EnteredAtHours is { } entered) _enteredAt[row.CellKey] = entered;
        }
        foreach (var (cell, unfinished) in pending) SetPendingResets(cell, unfinished);
    }

    private static Dictionary<string, string[]> ReadPendingResets(IReadOnlyDictionary<string, byte[]> sections)
    {
        if (!sections.TryGetValue(PendingSectionName, out var payload)) return [];
        Dictionary<string, string[]> cells;
        try { cells = JsonSerializer.Deserialize<Dictionary<string, string[]>>(payload) ?? []; }
        catch (JsonException ex) { throw new FormatException("pending cell reset state is malformed: " + ex.Message, ex); }
        if (cells.Any(cell => Normalize(cell.Key) is null || cell.Value is null || cell.Value.Any(key => Normalize(key) is null)))
            throw new FormatException("pending cell reset row is malformed");
        return cells;
    }

    public void Clear()
    {
        _visits.Clear();
        _enteredAt.Clear();
        _pendingResets.Clear();
        _nextSlot = 0;
        _pipBoySavedAt = null;
        _transitionDepth = 0;
        _transitionSaved = false;
    }

    public IReadOnlyList<string> Slots =>
        Enumerable.Range(0, _setting("iAutoSaveCount:SaveGame") is int count && count > 0 ? count : SlotsWithoutGame)
            .Select(index => index == 0 ? "autosave" : "autosave_" + index.ToString(CultureInfo.InvariantCulture))
            .ToArray();

    public string PeekNextAutosaveSlot()
    {
        var slots = Slots;
        return (_slotWrittenAt ?? DefaultSlotWrittenAt) is { } writtenAt
            ? slots.MinBy(slot => writtenAt(slot) ?? DateTimeOffset.MinValue)!
            : slots[_nextSlot % slots.Count];
    }

    public string NextAutosaveSlot()
    {
        var slot = PeekNextAutosaveSlot();
        _nextSlot++;
        return slot;
    }

    public IDisposable BeginCellTransition()
    {
        _transitionDepth++;
        return new TransitionScope(this);
    }

    public AutosaveDecision EvaluateAutosave(AutosaveTrigger trigger, AutosavePreferences preferences, bool inCombat, bool playerDead)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (playerDead) return Denied(trigger, "player-dead");
        if (inCombat && trigger == AutosaveTrigger.PipBoy) return Denied(trigger, "in-combat");
        if (!preferences.Enabled || _setting("bDisableAutoSave:SaveGame") is > 0) return Denied(trigger, "autosave-disabled");
        if (!TriggerEnabled(trigger, preferences) || trigger == AutosaveTrigger.Script && _setting("bAllowScriptedAutosave:SaveGame") == 0
            || trigger == AutosaveTrigger.Workshop && _setting("bWorkshopAutoSaveOnExit:Workshop") == 0)
            return Denied(trigger, "trigger-disabled");
        if (trigger == AutosaveTrigger.PipBoy && _pipBoySavedAt is { } savedAt && _realSeconds() - savedAt <= preferences.IntervalMinutes * 60.0)
            return Denied(trigger, "interval-not-due");
        if (trigger == AutosaveTrigger.CellTransition && _transitionDepth > 0 && _transitionSaved)
            return Denied(trigger, "transition-already-saved");
        return new AutosaveDecision(true, PeekNextAutosaveSlot(), trigger, "allowed");
    }

    public AutosaveDecision TryExecuteAutosave(
        AutosaveTrigger trigger,
        AutosavePreferences preferences,
        bool inCombat,
        bool playerDead,
        Func<string, bool> saveSlot)
    {
        ArgumentNullException.ThrowIfNull(saveSlot);
        var decision = EvaluateAutosave(trigger, preferences, inCombat, playerDead);
        if (!decision.ShouldSave || decision.Slot is null) return decision;
        if (!saveSlot(decision.Slot)) return Denied(trigger, "save-failed");
        NextAutosaveSlot();
        if (trigger == AutosaveTrigger.PipBoy) _pipBoySavedAt = _realSeconds();
        if (trigger == AutosaveTrigger.CellTransition && _transitionDepth > 0)
            _transitionSaved = true;
        return decision;
    }

    public AutosaveDecision TryExecuteScriptAutosave(
        AutosavePreferences preferences,
        bool inCombat,
        bool playerDead,
        bool hasCellRoot,
        Func<string, bool> saveSlot,
        Action? fallbackAutosave = null)
    {
        if (hasCellRoot)
            return TryExecuteAutosave(AutosaveTrigger.Script, preferences, inCombat, playerDead, saveSlot);
        var decision = EvaluateAutosave(AutosaveTrigger.Script, preferences, inCombat, playerDead);
        if (!decision.ShouldSave) return decision;
        if (fallbackAutosave is null) return Denied(AutosaveTrigger.Script, "no-cell-root");
        fallbackAutosave();
        return decision;
    }

    private void EndCellTransition()
    {
        if (_transitionDepth <= 0) return;
        _transitionDepth--;
        if (_transitionDepth == 0) _transitionSaved = false;
    }

    private sealed class TransitionScope : IDisposable
    {
        private AutosaveCellResetService? _owner;

        public TransitionScope(AutosaveCellResetService owner) => _owner = owner;

        public void Dispose()
        {
            var owner = _owner;
            if (owner is null) return;
            _owner = null;
            owner.EndCellTransition();
        }
    }

    public static AutosaveDecision Denied(AutosaveTrigger trigger, string reason) =>
        new(false, null, trigger, reason);

    private static string? Normalize(string? key) => string.IsNullOrWhiteSpace(key) ? null : key.Trim();

    private static bool TriggerEnabled(AutosaveTrigger trigger, AutosavePreferences preferences) => trigger switch
    {
        AutosaveTrigger.Rest => preferences.SaveOnRest,
        AutosaveTrigger.Wait => preferences.SaveOnWait,
        AutosaveTrigger.Travel => preferences.SaveOnTravel,
        AutosaveTrigger.PipBoy => preferences.SaveOnPipBoy,
        AutosaveTrigger.CellTransition => preferences.SaveOnCellTransition,
        _ => true,
    };

    private int? RespawnHoursFor(bool cleared)
    {
        var hours = Hours;
        var baseHours = cleared ? hours.RespawnClearedHours ?? hours.RespawnHours : hours.RespawnHours;
        if (baseHours is not { } h || h <= 0) return baseHours;
        var mult = _respawnMultByCleared?.Invoke(cleared) ?? _respawnMult?.Invoke();
        if (mult is not { } scale || !float.IsFinite(scale) || scale <= 0f) return h;
        return (int)Math.Clamp(Math.Round(h * (double)scale), 1, int.MaxValue);
    }

    private void EnsureHours()
    {
        if (_hoursLoaded) return;
        _hoursLoaded = true;
        _hours = new CellResetHours(ReadGameSetting("iHoursToRespawnCell"), ReadGameSetting("iHoursToRespawnCellCleared"));
        var clearCorpses = ReadGameSetting("iHoursToClearCorpses");
        if (clearCorpses is { } parsed && parsed > 0) _hoursToClearCorpses = parsed;
    }

    private int? ReadGameSetting(string editorId)
    {
        if (_reader is null) return null;
        var id = _reader.FindEditorId(editorId, "GMST");
        return id is null ? null : ParseInt(_reader.Scalar(id, "GMST\\IntegerValue"));
    }

    private bool ReadNeverResets(string zoneKey)
    {
        if (_reader is null) return false;
        return ParseNeverResets(_reader.Scalar(zoneKey, "ECZN\\Flags"));
    }

    private bool ReadWorkshopZone(string zoneKey)
    {
        if (_reader is null) return false;
        return ParseWorkshopZone(_reader.Scalar(zoneKey, "ECZN\\Flags"));
    }

    private static bool ParseWorkshopZone(string? text)
    {
        if (ParseInt(text) is { } bits) return (bits & 0x08) != 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var part in text.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (string.Equals(part, "Workshop", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool ParseNeverResets(string? text)
    {
        if (ParseInt(text) is { } bits) return (bits & 1) != 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var part in text.Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (string.Equals(part, "Never Resets", StringComparison.OrdinalIgnoreCase)
                || string.Equals(part, "NeverResets", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static int? ParseInt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(trimmed.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}

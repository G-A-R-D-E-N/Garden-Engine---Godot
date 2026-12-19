using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Simulation;

public enum AutosaveTrigger
{
    Rest,
    Wait,
    Travel,
    PipBoy,
    CellTransition,
    Timer,
    Script,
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

    IReadOnlySet<string>? PendingResets(string? cellKey);

    void SetPendingResets(string? cellKey, IReadOnlyCollection<string> unfinished);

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

    AutosaveDecision EvaluateTimerAutosave(double elapsedRealSeconds, AutosavePreferences preferences, bool inCombat, bool playerDead);

    double AdvanceTimer(double seconds, double delta, AutosavePreferences preferences, Func<bool> blocked, Func<bool> attempt);
}

public sealed class AutosaveCellResetService : IAutosaveCellResetService
{
    public const int MaxTrackedCells = 16384;
    public const double TimerRetrySeconds = 30;
    private const int MaxTemplateDepth = 8;
    public const string SectionName = "cell.visits.json";
    public const string PendingSectionName = "cell.pending-resets.json";

    public static readonly IReadOnlyList<string> RollingAutosaveSlots = new[] { "autosave", "autosave_1", "autosave_2" };

    private readonly IRecordReader? _reader;
    private readonly Func<string, DateTimeOffset?>? _slotWrittenAt;
    private readonly Dictionary<string, CellVisit> _visits = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _enteredAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _neverResets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _listRespawns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _pendingResets = new(StringComparer.OrdinalIgnoreCase);
    private CellResetHours _hours = new(null, null);
    private bool _hoursLoaded;
    private bool _depthCutoff;
    private int _nextSlot;
    private int _transitionDepth;
    private bool _transitionSaved;

    public AutosaveCellResetService(IRecordReader? reader, Func<string, DateTimeOffset?>? slotWrittenAt = null)
    {
        _reader = reader;
        _slotWrittenAt = slotWrittenAt;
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

    public string? EncounterZoneOf(string? cellKey)
    {
        if (_reader is null || string.IsNullOrWhiteSpace(cellKey)) return null;
        var zone = _reader.Scalar(cellKey.Trim(), "CELL\\EncounterZone");
        return string.IsNullOrWhiteSpace(zone) ? null : zone.Trim();
    }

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
        var never = NeverResets(visit.EncounterZoneKey);
        var hours = RespawnHoursFor(visit.Cleared);
        var elapsed = nowGameHours - visit.DepartedAtHours;
        var should = !never && hours is > 0 && elapsed >= hours.Value;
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
        if (placed is null || _reader.RecordFlags(key) is not { } raw) return false;
        if (PlacedRefFlags.Decode(raw, placed, baseSignature).Contains(PlacedRefFlags.StartsDead)) return false;
        if (_reader.FormLinks(key, "NAME").FirstOrDefault() is not { } baseKey || _reader.Signature(baseKey) != baseSignature) return false;
        var mask = SchemaRecordFlags.MaskOf(baseSignature, path, flag);
        return placed == "ACHR" ? ActorRespawns(baseKey, path, mask, 0) : HasFlag(baseKey, path, mask);
    }

    public IReadOnlySet<string>? PendingResets(string? cellKey) =>
        Normalize(cellKey) is { } key && _pendingResets.TryGetValue(key, out var pending) ? pending : null;

    public void SetPendingResets(string? cellKey, IReadOnlyCollection<string> unfinished)
    {
        if (Normalize(cellKey) is not { } key) return;
        if (unfinished.Count == 0) _pendingResets.Remove(key);
        else _pendingResets[key] = new HashSet<string>(unfinished, StringComparer.OrdinalIgnoreCase);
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
        _transitionDepth = 0;
        _transitionSaved = false;
    }

    public string PeekNextAutosaveSlot() =>
        (_slotWrittenAt ?? DefaultSlotWrittenAt) is { } writtenAt
            ? RollingAutosaveSlots.MinBy(slot => writtenAt(slot) ?? DateTimeOffset.MinValue)!
            : RollingAutosaveSlots[_nextSlot % RollingAutosaveSlots.Count];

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
        if (inCombat) return Denied(trigger, "in-combat");
        if (!preferences.Enabled) return Denied(trigger, "autosave-disabled");
        if (!TriggerEnabled(trigger, preferences)) return Denied(trigger, "trigger-disabled");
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

    public AutosaveDecision EvaluateTimerAutosave(double elapsedRealSeconds, AutosavePreferences preferences, bool inCombat, bool playerDead)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!double.IsFinite(elapsedRealSeconds) || elapsedRealSeconds < 0 || preferences.IntervalMinutes <= 0)
            return Denied(AutosaveTrigger.Timer, "timer-not-due");
        if (elapsedRealSeconds < preferences.IntervalMinutes * 60.0)
            return Denied(AutosaveTrigger.Timer, "timer-not-due");
        return EvaluateAutosave(AutosaveTrigger.Timer, preferences, inCombat, playerDead);
    }

    public double AdvanceTimer(double seconds, double delta, AutosavePreferences preferences, Func<bool> blocked, Func<bool> attempt)
    {
        var elapsed = seconds + delta;
        if (!EvaluateTimerAutosave(elapsed, preferences, false, false).ShouldSave || blocked()) return elapsed;
        return TimerAfterAttempt(attempt(), preferences);
    }

    public static double TimerAfterAttempt(bool saved, AutosavePreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return saved ? 0 : Math.Max(0, preferences.IntervalMinutes * 60.0 - TimerRetrySeconds);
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
        AutosaveTrigger.Timer => preferences.IntervalMinutes > 0,
        _ => true,
    };

    private int? RespawnHoursFor(bool cleared)
    {
        var hours = Hours;
        return cleared ? hours.RespawnClearedHours ?? hours.RespawnHours : hours.RespawnHours;
    }

    private void EnsureHours()
    {
        if (_hoursLoaded) return;
        _hoursLoaded = true;
        _hours = new CellResetHours(ReadGameSetting("iHoursToRespawnCell"), ReadGameSetting("iHoursToRespawnCellCleared"));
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

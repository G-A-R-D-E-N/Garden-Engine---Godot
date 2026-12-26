using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class CrimeLedger : IPlayerEnemyFactions
{
    public const string SectionName = "crime.ledger.json";
    public const int SectionVersion = 1;
    public const int MaxEvents = 256;

    public const int MaxViolentEvents = 64;

    private readonly List<CrimeEvent> _events = [];
    private readonly Dictionary<string, FactionCrime> _factions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, int>> _stolen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Nonviolent, int Violent)> _owed = new(StringComparer.OrdinalIgnoreCase);
    private int? _coolDownHours;
    private readonly List<(CrimeEvent Crime, double At, HashSet<string> Knowers)> _silenceable = [];
    private readonly List<(CrimeEvent Crime, double At)> _committed = [];
    private double _yieldReadyAt;
    private readonly List<CrimeEvent> _unpriced = [];

    public static CrimeLedger Current { get; } = new();

    public ICrimeFacts? Facts { get; set; }

    public IWitnessSource? Witnesses { get; set; }

    public CrimeFactionOverrides CrimeFactions { get; } = new();

    private readonly Dictionary<(string Faction, CrimeKind Kind, string Owner, string Ref), int> _comments = new();

    public Func<int, double?, int>? Formula { get; set; }

    public CrimeStanding Standing { get; } = new();

    public Func<double?>? GameHours { get; set; }

    public Func<double>? RealSeconds { get; set; }

    public IReadOnlyList<CrimeEvent> Events => _events;

    public event Action<CrimeEvent, bool, int>? Reported;

    public IReadOnlyDictionary<string, FactionCrime> Factions => _factions;

    public bool IsEmpty => _events.Count == 0 && _factions.Count == 0 && _stolen.Count == 0 && CrimeFactions.IsEmpty && Standing.Count == 0;

    public int Bounty(string faction) => _factions.TryGetValue(faction, out var crime) ? crime.Bounty : 0;

    public int CrimeGold(string faction, bool violent) =>
        _factions.TryGetValue(faction, out var crime) ? violent ? crime.Violent : crime.Nonviolent : 0;

    public bool ModifyCrimeGold(string faction, int delta, bool violent)
    {
        if (string.IsNullOrWhiteSpace(faction)) return false;
        var held = _factions.GetValueOrDefault(faction) ?? new FactionCrime(0, 0, 0, 0);
        var amount = (int)Math.Clamp((long)(violent ? held.Violent : held.Nonviolent) + delta, 0, int.MaxValue);
        _factions[faction] = violent ? held with { Violent = amount } : held with { Nonviolent = amount };
        ClampOwed(faction);
        return true;
    }

    private void ClampOwed(string faction)
    {
        if (!_owed.TryGetValue(faction, out var owed)) return;
        _owed[faction] = (Math.Min(owed.Nonviolent, CrimeGold(faction, false)), Math.Min(owed.Violent, CrimeGold(faction, true)));
    }

    private void Refund(string faction, int gold, bool violent)
    {
        if (!_owed.TryGetValue(faction, out var owed)) return;
        var taken = Math.Min(gold, violent ? owed.Violent : owed.Nonviolent);
        if (taken <= 0) return;
        _owed[faction] = violent ? owed with { Violent = owed.Violent - taken } : owed with { Nonviolent = owed.Nonviolent - taken };
        ModifyCrimeGold(faction, -taken, violent);
    }

    public bool IsEnemy(string faction)
    {
        CoolDown();
        return Standing.IsFlagged(faction);
    }

    public void FlagEnemy(string faction, bool enemy)
    {
        if (enemy)
        {
            Standing.FlagScript(faction);
            return;
        }
        Standing.Lift(faction);
        DropCrimes(faction);
    }

    public void Provoke(string faction) => Standing.FlagCrime(faction, Now());

    public void CoolDown()
    {
        if (Standing.Count == 0 || Now() is not { } now) return;
        if ((_coolDownHours ??= Guarded<int?>(() => Facts?.EnemyCoolDownHours)) is not { } hours) return;
        foreach (var faction in Standing.Cooled(now, hours))
        {
            Standing.Lift(faction);
            DropCrimes(faction);
        }
    }

    private double? Now() => GameHours is { } clock && Guarded(clock) is { } hours && double.IsFinite(hours) ? hours : null;

    private int? Today() => Now() is { } hours ? (int)Math.Floor(hours / 24) : null;

    public IReadOnlyList<CrimeEvent> Expire()
    {
        if (_events.Count == 0 || Today() is not { } today || Guarded<int?>(() => Facts?.AngryDays) is not { } days) return [];
        var expired = new List<CrimeEvent>();
        for (var i = _events.Count - 1; i >= 0; i--)
        {
            var crime = _events[i];
            if (!crime.Witnessed) continue;
            if (crime.Day is not { } day) _events[i] = crime with { Day = today };
            else if (day + days <= today)
            {
                expired.Add(crime);
                if (crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket) _events[i] = crime with { Witnessed = false, Gold = 0 };
                else _events.RemoveAt(i);
            }
        }
        foreach (var crime in expired) Lapse(crime);
        return expired;
    }

    private void Lapse(CrimeEvent crime)
    {
        _silenceable.RemoveAll(entry => SameCrime(entry.Crime, crime));
        _committed.RemoveAll(entry => SameCrime(entry.Crime, crime));
        _unpriced.RemoveAll(held => SameCrime(held, crime));
        if (crime.Faction is not { } faction) return;
        bool Same(string? other) => string.Equals(other, faction, StringComparison.OrdinalIgnoreCase);
        Refund(faction, crime.Gold, IsViolent(crime.Kind));
        if (!Standing.CoversByScript(Same) && !_events.Any(held => held.Witnessed && Same(held.Faction))) Standing.Lift(faction);
    }

    private void DropCrimes(string faction)
    {
        ForgetRecent(faction);
        _unpriced.RemoveAll(crime => string.Equals(crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
        Refund(faction, int.MaxValue, violent: false);
        Refund(faction, int.MaxValue, violent: true);
        _events.RemoveAll(crime => crime.Witnessed && string.Equals(crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
    }

    public void SilenceWitness(string witness)
    {
        ForgetOldWitnesses();
        for (var i = _silenceable.Count - 1; i >= 0; i--)
        {
            var (crime, _, knowers) = _silenceable[i];
            if (!knowers.Remove(witness) || knowers.Count > 0) continue;
            _silenceable.RemoveAt(i);
            Unwitness(crime);
        }
    }

    private void ForgetOldWitnesses()
    {
        if (_silenceable.Count == 0) return;
        if (RealSeconds is { } clock && Guarded<double?>(() => Facts?.KillWitnessSeconds) is { } window)
        {
            var now = clock();
            _silenceable.RemoveAll(entry => now - entry.At > window);
        }
        else _silenceable.Clear();
    }

    private void ForgetRecent(string faction)
    {
        _silenceable.RemoveAll(entry => string.Equals(entry.Crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
        _committed.RemoveAll(entry => string.Equals(entry.Crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<CrimeEvent> Yield(Func<string, bool> isActor)
    {
        ArgumentNullException.ThrowIfNull(isActor);
        if (RealSeconds is not { } clock || Guarded<double?>(() => Facts?.YieldSeconds) is not { } window) return [];
        var now = clock();
        if (now < _yieldReadyAt) return [];
        var taken = _committed.Where(entry => now - entry.At <= window && entry.Crime.Kind != CrimeKind.Trespass && isActor(entry.Crime.Owner))
            .Select(entry => entry.Crime).ToList();
        if (taken.Count == 0) return [];
        foreach (var crime in taken) Withdraw(crime);
        _yieldReadyAt = now + (Guarded<double?>(() => Facts?.YieldRetrySeconds) ?? 0);
        return taken;
    }

    public bool TryYieldBounty(Func<string, bool> acceptFaction)
    {
        ArgumentNullException.ThrowIfNull(acceptFaction);
        var now = RealSeconds is { } clock ? clock() : (double?)null;
        if (now is { } current && current < _yieldReadyAt) return false;
        var lifted = _factions
            .Where(pair => pair.Value.Bounty > 0
                && Standing.IsFlagged(pair.Key)
                && !Standing.CoversByScript(other => string.Equals(other, pair.Key, StringComparison.OrdinalIgnoreCase))
                && acceptFaction(pair.Key))
            .Select(pair => pair.Key)
            .ToList();
        if (lifted.Count == 0) return false;
        foreach (var faction in lifted) Standing.Lift(faction);
        if (now is { } stamp)
            _yieldReadyAt = stamp + (Guarded<double?>(() => Facts?.YieldRetrySeconds) ?? 0);
        return true;
    }

    private void Withdraw(CrimeEvent crime)
    {
        _committed.RemoveAll(entry => SameCrime(entry.Crime, crime));
        _silenceable.RemoveAll(entry => SameCrime(entry.Crime, crime));
        _events.RemoveAll(held => SameCrime(held, crime));
        _comments.Remove((crime.Faction ?? "", crime.Kind, crime.Owner, crime.Ref));
        if (crime.Faction is { } faction && crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket)
            RemoveStolen(faction, crime.Item, crime.Count);
        if (crime.Faction is { } lifted && !Standing.CoversByScript(other => string.Equals(other, lifted, StringComparison.OrdinalIgnoreCase)))
            Standing.Lift(lifted);
    }

    private static bool SameCrime(CrimeEvent held, CrimeEvent crime) =>
        held.Kind == crime.Kind
        && string.Equals(held.Faction, crime.Faction, StringComparison.OrdinalIgnoreCase)
        && string.Equals(held.Owner, crime.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(held.Ref, crime.Ref, StringComparison.OrdinalIgnoreCase);

    private void Unwitness(CrimeEvent crime)
    {
        if (crime.Faction is not { } faction) return;
        _committed.RemoveAll(entry => SameCrime(entry.Crime, crime));
        bool Same(string? other) => string.Equals(other, faction, StringComparison.OrdinalIgnoreCase);
        Refund(faction, crime.Gold, IsViolent(crime.Kind));
        var at = _events.LastIndexOf(crime);
        if (at < 0)
            at = _events.FindLastIndex(held => held.Witnessed && held.Kind == crime.Kind && Same(held.Faction)
                && string.Equals(held.Ref, crime.Ref, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            var left = _events[at].Gold - crime.Gold;
            _events[at] = left > 0 ? _events[at] with { Gold = left } : _events[at] with { Gold = 0, Witnessed = false };
        }
        if (crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket && _factions.TryGetValue(faction, out var tally))
        {
            var moved = Math.Min(tally.WitnessedValue, crime.Value);
            _factions[faction] = tally with { WitnessedValue = tally.WitnessedValue - moved, UnwitnessedValue = Saturate(tally.UnwitnessedValue, moved) };
        }
        _unpriced.Remove(crime);
        if (Bounty(faction) == 0 && !Standing.CoversByScript(Same) && !_unpriced.Exists(held => Same(held.Faction))) Standing.Lift(faction);
    }

    private static bool IsViolent(CrimeKind kind) => kind is CrimeKind.Attack or CrimeKind.Murder;

    public int StolenValue(string faction, bool witnessed) =>
        _factions.TryGetValue(faction, out var crime) ? witnessed ? crime.WitnessedValue : crime.UnwitnessedValue : 0;

    public CrimeEvent Report(CrimeKind kind, string owner, string item, int count, string refKey, bool witnessed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(item);
        var n = Math.Max(count, 1);
        var facts = Facts;
        var faction = Guarded<string>(() => facts?.FactionOf(owner));
        var unit = Math.Max(Guarded<int?>(() => facts?.ValueOf(item)) ?? 0, 0);
        var value = (int)Math.Min((long)unit * n, int.MaxValue);
        var crime = new CrimeEvent(kind, owner, string.IsNullOrWhiteSpace(faction) ? null : faction, item, n, value, witnessed, refKey ?? "") { Day = Today() };
        IReadOnlyList<string> knowers = kind == CrimeKind.Pickpocket
            ? witnessed && !string.IsNullOrEmpty(refKey) ? [refKey] : []
            : witnessed ? [] : Seers(kind, owner, crime).Select(seer => seer.Ref).ToList();
        crime = crime with { Witnessed = witnessed || knowers.Count > 0 };
        var (recorded, bounty) = Add(crime, knowers);
        if (recorded || bounty > 0) Reported?.Invoke(crime, recorded, bounty);
        return crime;
    }

    public bool IsStolen(string faction, string item, int count) =>
        count > 0 && (Guarded<int?>(() => Facts?.MinValueGold) ?? 0) <= (long)Math.Max(Guarded<int?>(() => Facts?.ValueOf(item)) ?? 0, 0) * count;

    public bool HasStolen(string faction, string item) =>
        !string.IsNullOrWhiteSpace(faction) && !string.IsNullOrWhiteSpace(item)
        && _stolen.TryGetValue(faction, out var items) && items.GetValueOrDefault(item) > 0;

    public GuardAlarmPlan GuardAlarm(string faction, CrimeKind kind = CrimeKind.Attack, string? victim = null)
    {
        var crime = Latest(kind, victim);
        var witnesses = Seers(kind, victim, crime);
        var witnessGuards = witnesses.Where(w => Joins(w.CrimeFaction!, faction)).ToList();
        var alarmed = witnessGuards.Select(w => w.Ref).ToList();
        var helperCandidates = alarmed.Count > 0 ? HelperCandidates(faction, alarmed[0], kind, victim, crime) : [];
        foreach (var helper in helperCandidates)
            if (!alarmed.Contains(helper.Ref, StringComparer.OrdinalIgnoreCase)) alarmed.Add(helper.Ref);

        var allActors = witnessGuards.Concat(helperCandidates)
            .GroupBy(c => c.Ref, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(c => c.Distance)
            .ToList();
        bool IsGuardActor(WitnessCandidate c) => c.IsGuard && (Facts is null || Guarded(() => Facts.IsGuard(c.Ref)));
        var maxGuards = Guarded<int?>(() => Facts?.MaxGuardPursuit);
        var guards = allActors.Where(IsGuardActor).Select(c => c.Ref).ToList();
        var pursuing = maxGuards is > 0 && guards.Count > maxGuards.Value ? guards.Take(maxGuards.Value).ToList() : guards;
        var fleeing = allActors.Where(c => !IsGuardActor(c)).Select(c => c.Ref).ToList();
        var attackOnSight = Guarded<bool?>(() => Facts?.AttackOnSight(faction)) == true;
        var confronting = !attackOnSight && pursuing.Count > 0 ? pursuing[0] : null;
        var transferred = alarmed.Count > 0 && witnesses.Any(w => !string.Equals(w.CrimeFaction, faction, StringComparison.OrdinalIgnoreCase));
        return new GuardAlarmPlan(faction, alarmed, witnesses.Select(w => w.Ref).ToList(), attackOnSight, Bounty(faction))
        {
            PursuingGuards = pursuing,
            FleeingCivilians = fleeing,
            ConfrontingGuard = confronting,
            TransferredToFaction = transferred,
        };
    }

    public IReadOnlyList<WitnessCandidate> Seers(CrimeKind kind, string? victim = null) => Seers(kind, victim, Latest(kind, victim));

    private CrimeEvent? Latest(CrimeKind kind, string? victim) =>
        _events.LastOrDefault(crime => crime.Kind == kind && string.Equals(crime.Owner, victim, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<WitnessCandidate> Seers(CrimeKind kind, string? victim, CrimeEvent? crime)
    {
        var source = Witnesses;
        if (source is null) return [];
        try
        {
            var amount = AmountOf(crime);
            return source.Candidates().Where(c => WitnessRules.Sees(c, kind) && Cares(c, kind, victim, crime, amount)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    private int AmountOf(CrimeEvent? crime) =>
        crime is null ? 0
        : crime.Kind == CrimeKind.Theft ? crime.Value
        : crime.Faction is { } faction ? AddedBounty(crime with { Witnessed = true }, faction) : 0;

    private List<WitnessCandidate> HelperCandidates(string faction, string raiser, CrimeKind kind, string? victim, CrimeEvent? crime)
    {
        try
        {
            var amount = AmountOf(crime);
            return Witnesses?.Helpers(raiser)
                .Where(c => c.Alive && !c.Asleep && c.Factions.Append(c.CrimeFaction).Any(own => own is not null && Joins(own, faction))
                    && Cares(c, kind, victim, crime, amount))
                .ToList() ?? [];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    private bool Joins(string own, string faction) =>
        string.Equals(own, faction, StringComparison.OrdinalIgnoreCase) || Guarded(() => Facts?.Allied(own, faction) == true);

    public IReadOnlyList<string> Forgivers(CrimeEvent crime)
    {
        try
        {
            var amount = AmountOf(crime);
            return Witnesses?.Candidates()
                .Where(c => WitnessRules.Sees(c, crime.Kind) && Guarded(() => Facts?.Forgives(c.Ref, crime.Kind, crime.Owner, amount, crime.Ref) == true))
                .Select(c => c.Ref).ToList() ?? [];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    public bool TakeComment(CrimeEvent crime)
    {
        var key = (crime.Faction ?? "", crime.Kind, crime.Owner, crime.Ref);
        var said = _comments.GetValueOrDefault(key);
        if (said >= (Guarded<int?>(() => Facts?.CommentLimit) ?? 0)) return false;
        _comments[key] = said + 1;
        return true;
    }

    private bool Cares(WitnessCandidate witness, CrimeKind kind, string? victim, CrimeEvent? crime, int amount) =>
        victim is null || Facts is not { } facts
        || (kind != CrimeKind.Murder || witness.CrimeFaction is null || Guarded(() => facts.SidesWith(witness.CrimeFaction, victim)))
        && !witness.Factions.Append(witness.CrimeFaction).Any(faction => faction is not null && Guarded(() => facts.FactionDismisses(faction, kind, victim)))
        && !(crime is not null && Guarded(() => facts.Forgives(witness.Ref, kind, victim, amount, crime.Ref)));

    public BountySettlement PayBounty(string faction, int availableCaps, bool escaped = false)
    {
        var due = Bounty(faction);
        if (due <= 0) return new(BountyOutcome.NoBounty, 0, 0);
        if (escaped && Guarded<int?>(() => Facts?.EscapeCrimeGold(faction)) is { } escape && escape <= due)
            return Settle(faction, escape, BountyOutcome.Escaped);
        if (availableCaps < due) return new(BountyOutcome.Insufficient, 0, due);
        return Settle(faction, due, BountyOutcome.Paid);
    }

    public IReadOnlyList<(string Item, int Count)> StolenItems(string faction)
    {
        if (string.IsNullOrWhiteSpace(faction) || !_stolen.TryGetValue(faction, out var items) || items.Count == 0) return [];
        return items.Select(pair => (pair.Key, pair.Value)).ToList();
    }

    public (int Total, IReadOnlyList<(string Item, int Count)> Items) SnapshotStolen(string faction)
    {
        if (string.IsNullOrWhiteSpace(faction)) return (0, []);
        var total = _factions.TryGetValue(faction, out var held)
            ? Saturate(held.WitnessedValue, held.UnwitnessedValue)
            : 0;
        return (total, StolenItems(faction));
    }

    public int ConfiscateStolen(string faction, int? snapshotTotal = null)
    {
        if (string.IsNullOrWhiteSpace(faction)) return 0;
        var hasHeld = _factions.TryGetValue(faction, out var held);
        var total = hasHeld ? Saturate(held!.WitnessedValue, held.UnwitnessedValue) : Math.Max(0, snapshotTotal ?? 0);
        if (hasHeld && total > 0)
            _factions[faction] = held! with { WitnessedValue = 0, UnwitnessedValue = 0 };
        _stolen.Remove(faction);
        _events.RemoveAll(crime => crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket
            && string.Equals(crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
        return total;
    }

    public CrimeJailSentence ServeJail(string faction, bool removeInventory = true, bool realJail = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(faction);
        var bounty = Bounty(faction);
        var goldPerDay = Guarded<int?>(() => Facts?.CrimeGoldPerJailDay);
        var days = bounty > 0 && goldPerDay is > 0 ? Math.Max(1, (int)Math.Ceiling((double)bounty / goldPerDay.Value)) : 0;
        var confiscated = removeInventory ? ConfiscateStolen(faction) : 0;
        _factions.Remove(faction);
        Forgive(faction);
        return new CrimeJailSentence(faction, bounty, days, confiscated, realJail);
    }

    private BountySettlement Settle(string faction, int paid, BountyOutcome outcome)
    {
        var held = _factions.GetValueOrDefault(faction);
        if (held is null) return new(BountyOutcome.NoBounty, 0, 0);
        var remaining = Math.Max(0, held.Bounty - paid);
        var scaled = ScaleBuckets(held, remaining);
        _factions[faction] = scaled;
        if (remaining == 0)
        {
            _factions.Remove(faction);
            Forgive(faction);
        }
        ClampOwed(faction);
        return new(outcome, paid, remaining);
    }

    private void Forgive(string faction)
    {
        _owed.Remove(faction);
        if (!Standing.CoversByScript(other => string.Equals(other, faction, StringComparison.OrdinalIgnoreCase))) Standing.Lift(faction);
        ForgetRecent(faction);
        _unpriced.RemoveAll(crime => string.Equals(crime.Faction, faction, StringComparison.OrdinalIgnoreCase));
        foreach (var key in _comments.Keys.Where(key => string.Equals(key.Faction, faction, StringComparison.OrdinalIgnoreCase)).ToList()) _comments.Remove(key);
        for (var i = 0; i < _events.Count; i++)
            if (string.Equals(_events[i].Faction, faction, StringComparison.OrdinalIgnoreCase)) _events[i] = _events[i] with { Gold = 0 };
    }

    private static FactionCrime ScaleBuckets(FactionCrime held, int remaining)
    {
        var bounty = Distribute(new[] { held.Nonviolent, held.Violent }, remaining, (long)held.Nonviolent + held.Violent);
        var valueTotal = (long)held.WitnessedValue + held.UnwitnessedValue;
        long valueTarget = 0;
        if (held.Bounty > 0)
        {
            var numerator = (BigInteger)valueTotal * remaining;
            valueTarget = (long)(numerator / held.Bounty);
            if (2 * (numerator % held.Bounty) >= held.Bounty) valueTarget++;
        }
        var values = Distribute(new[] { held.WitnessedValue, held.UnwitnessedValue }, valueTarget, valueTotal);
        return new FactionCrime(bounty[0], bounty[1], values[0], values[1]);
    }

    private static int[] Distribute(int[] values, long target, long total)
    {
        var scaled = new int[values.Length];
        if (total <= 0 || target <= 0) return scaled;
        var remainders = new BigInteger[values.Length];
        long assigned = 0;
        for (var i = 0; i < values.Length; i++)
        {
            var exact = (BigInteger)values[i] * target;
            scaled[i] = (int)(exact / total);
            remainders[i] = exact % total;
            assigned += scaled[i];
        }
        var order = Enumerable.Range(0, values.Length).OrderByDescending(i => remainders[i]).ThenBy(i => i).ToArray();
        for (long k = 0; k < target - assigned; k++) scaled[order[k]]++;
        return scaled;
    }

    public bool Seen(CrimeKind kind, string? victim = null) => kind != CrimeKind.Pickpocket && Seers(kind, victim).Count > 0;

    public void Clear()
    {
        _events.Clear();
        _factions.Clear();
        _stolen.Clear();
        _owed.Clear();
        CrimeFactions.Clear();
        Standing.Clear();
        _comments.Clear();
        ForgetAllRecent();
        _unpriced.Clear();
        _coolDownHours = null;
    }

    private void ForgetAllRecent()
    {
        _silenceable.Clear();
        _committed.Clear();
        _yieldReadyAt = 0;
    }

    private (bool Recorded, int Bounty) Add(CrimeEvent crime, IReadOnlyList<string> knowers)
    {
        if (crime.Faction is not { } faction) return (RecordEvent(crime), 0);
        var added = AddedBounty(crime, faction);
        var recorded = RecordEvent(crime with { Gold = added });
        if (crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket)
            AddStolen(faction, crime.Item, crime.Count);
        var bounty = TallyFaction(crime, faction, added);
        ForgetOldWitnesses();
        if (RealSeconds is { } stamp)
        {
            if (_committed.Count >= MaxEvents) _committed.RemoveAt(0);
            _committed.Add((crime with { Gold = added }, stamp()));
        }
        if (knowers.Count > 0 && RealSeconds is { } clock)
            _silenceable.Add((crime with { Gold = added }, clock(), new(knowers, StringComparer.OrdinalIgnoreCase)));
        if (Provokes(crime, faction, added))
        {
            if (added == 0) _unpriced.Add(crime with { Gold = 0 });
            Provoke(faction);
        }
        return (recorded, bounty);
    }

    private bool Provokes(CrimeEvent crime, string faction, int added) =>
        crime.Witnessed && (added > 0 || crime.Kind != CrimeKind.Trespass
            && !Guarded(() => Facts?.FactionDismisses(faction, crime.Kind, crime.Owner) == true));

    private bool RecordEvent(CrimeEvent crime)
    {
        var last = _events.Count == 0 ? null : _events[^1];
        if (crime.Kind == CrimeKind.Attack && last is { Kind: CrimeKind.Attack } && Matches(last, crime))
        {
            _events[^1] = last with { Count = Saturate(last.Count, crime.Count), Value = Saturate(last.Value, crime.Value), Gold = Saturate(last.Gold, crime.Gold) };
            return false;
        }
        _events.Add(crime);
        if (IsViolent(crime.Kind))
        {
            var overflow = _events.Count(e => IsViolent(e.Kind)) - MaxViolentEvents;
            for (var i = 0; overflow > 0 && i < _events.Count - 1; i++)
                if (IsViolent(_events[i].Kind)) { _events.RemoveAt(i); overflow--; i--; }
        }
        if (_events.Count > MaxEvents) _events.RemoveRange(0, _events.Count - MaxEvents);
        return true;
    }

    private static bool Matches(CrimeEvent last, CrimeEvent crime) =>
        string.Equals(last.Owner, crime.Owner, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Faction, crime.Faction, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Item, crime.Item, StringComparison.OrdinalIgnoreCase)
        && string.Equals(last.Ref, crime.Ref, StringComparison.OrdinalIgnoreCase)
        && last.Witnessed == crime.Witnessed
        && last.Day == crime.Day;

    private int TallyFaction(CrimeEvent crime, string faction, int added)
    {
        var isViolent = IsViolent(crime.Kind);
        var isTallying = crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket;
        if (!isTallying && added == 0) return 0;
        var held = _factions.GetValueOrDefault(faction) ?? new FactionCrime(0, 0, 0, 0);
        var next = held with
        {
            Nonviolent = isViolent ? held.Nonviolent : Saturate(held.Nonviolent, added),
            Violent = isViolent ? Saturate(held.Violent, added) : held.Violent,
            WitnessedValue = isTallying && crime.Witnessed ? Saturate(held.WitnessedValue, crime.Value) : held.WitnessedValue,
            UnwitnessedValue = isTallying && !crime.Witnessed ? Saturate(held.UnwitnessedValue, crime.Value) : held.UnwitnessedValue,
        };
        _factions[faction] = next;
        var owed = _owed.GetValueOrDefault(faction);
        _owed[faction] = isViolent ? (owed.Nonviolent, Saturate(owed.Violent, added)) : (Saturate(owed.Nonviolent, added), owed.Violent);
        return next.Bounty - held.Bounty;
    }

    private int AddedBounty(CrimeEvent crime, string faction)
    {
        if (!crime.Witnessed) return 0;
        var facts = Facts;
        if (facts is not null && Guarded(() => facts.TracksCrime(faction)) == false) return 0;
        if (facts is not null && Guarded(() => facts.FactionDismisses(faction, crime.Kind, crime.Owner))) return 0;
        if (crime.Kind == CrimeKind.Theft) return TheftBounty(facts, crime, faction);
        var flat = facts is null ? null : FlatAmount(crime.Kind, Guarded(() => facts.Settings),
            Guarded(() => facts.PickpocketCrimeGold(faction)), Guarded(() => facts.FactionValues(faction)));
        return Math.Max(flat.GetValueOrDefault(), 0);
    }

    private int TheftBounty(ICrimeFacts? facts, CrimeEvent crime, string faction)
    {
        if (Formula is not { } formula) return 0;
        var minValue = facts is null ? 0 : Guarded(() => facts.Settings)?.MinValue ?? 0;
        if (crime.Value < minValue) return 0;
        var multiplier = facts is null ? null : Guarded(() => facts.StealMultiplierFor(faction));
        return Math.Max(formula(crime.Value, multiplier), 0);
    }

    private static readonly Dictionary<CrimeKind, Func<CrimeSettings?, CrimeFactionValues?, int?>> FlatAmounts = new()
    {
        [CrimeKind.Pickpocket] = static (_, values) => values?.Pickpocket,
        [CrimeKind.Trespass] = static (settings, values) => values?.Trespass ?? settings?.Trespass,
        [CrimeKind.Attack] = static (settings, values) => values?.Attack ?? settings?.Attack,
        [CrimeKind.Murder] = static (settings, values) => values?.Murder ?? settings?.Murder,
    };

    public static int? FlatAmount(CrimeKind kind, CrimeSettings? settings, int? factionPickpocket = null, CrimeFactionValues? factionValues = null)
    {
        if (!FlatAmounts.TryGetValue(kind, out var amount)) return null;
        var resolved = amount(settings, factionValues);
        if (kind != CrimeKind.Pickpocket) return resolved;
        return resolved ?? (factionPickpocket is > 0 ? factionPickpocket : settings?.Pickpocket);
    }

    public static int BountyFor(int totalValue, double? multiplier) =>
        multiplier is { } m && double.IsFinite(m) && m > 0 ? (int)Math.Clamp(Math.Truncate(totalValue * m), 1, int.MaxValue) : 0;

    private void AddStolen(string faction, string item, int count)
    {
        if (string.IsNullOrWhiteSpace(faction) || string.IsNullOrWhiteSpace(item) || count <= 0) return;
        if (!_stolen.TryGetValue(faction, out var items))
            _stolen[faction] = items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        items[item] = Saturate(items.GetValueOrDefault(item), count);
    }

    private void RemoveStolen(string faction, string item, int count)
    {
        if (string.IsNullOrWhiteSpace(faction) || string.IsNullOrWhiteSpace(item) || count <= 0) return;
        if (!_stolen.TryGetValue(faction, out var items) || !items.TryGetValue(item, out var held)) return;
        var remaining = held - count;
        if (remaining > 0) items[item] = remaining;
        else
        {
            items.Remove(item);
            if (items.Count == 0) _stolen.Remove(faction);
        }
    }

    private static int Saturate(int held, int added) => (int)Math.Min((long)held + added, int.MaxValue);

    private static T? Guarded<T>(Func<T?> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return default; }
    }

    public IReadOnlyDictionary<string, byte[]> Sections()
    {
        if (IsEmpty) return new Dictionary<string, byte[]>();
        return new Dictionary<string, byte[]> { [SectionName] = Encoding.UTF8.GetBytes(ToJson().ToJsonString()) };
    }

    private JsonObject ToJson()
    {
        var events = new JsonArray();
        foreach (var crime in _events) events.Add((JsonNode)EventRow(crime));
        var factions = new JsonArray();
        foreach (var pair in _factions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var owed = _owed.GetValueOrDefault(pair.Key);
            factions.Add(new JsonObject
            {
                ["owedNonviolent"] = owed.Nonviolent, ["owedViolent"] = owed.Violent,
                ["faction"] = pair.Key, ["bounty"] = pair.Value.Bounty, ["nonviolent"] = pair.Value.Nonviolent, ["violent"] = pair.Value.Violent, ["witnessed"] = pair.Value.WitnessedValue, ["unwitnessed"] = pair.Value.UnwitnessedValue,
            });
        }
        var root = new JsonObject { ["version"] = SectionVersion, ["events"] = events, ["factions"] = factions };
        if (!CrimeFactions.IsEmpty) root["crimeFactions"] = CrimeFactions.ToJson();
        if (Standing.Count > 0) root["standing"] = Standing.ToJson();
        if (_silenceable.Count > 0 && RealSeconds is { } clock)
            root["knowers"] = new JsonArray(_silenceable.Select(entry => (JsonNode)new JsonObject
            {
                ["crime"] = EventRow(entry.Crime), ["age"] = clock() - entry.At,
                ["refs"] = new JsonArray(entry.Knowers.Select(knower => (JsonNode?)JsonValue.Create(knower)).ToArray()),
            }).ToArray());
        if (_unpriced.Count > 0) root["unpriced"] = new JsonArray(_unpriced.Select(crime => (JsonNode)EventRow(crime)).ToArray());
        if (_stolen.Count > 0)
        {
            var stolen = new JsonArray();
            foreach (var factionPair in _stolen.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                foreach (var itemPair in factionPair.Value.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    stolen.Add(new JsonObject { ["faction"] = factionPair.Key, ["item"] = itemPair.Key, ["count"] = itemPair.Value });
            root["stolen"] = stolen;
        }
        return root;
    }

    private static JsonObject EventRow(CrimeEvent crime)
    {
        var row = new JsonObject
        {
            ["kind"] = crime.Kind.ToString(), ["owner"] = crime.Owner, ["item"] = crime.Item, ["count"] = crime.Count,
            ["value"] = crime.Value, ["witnessed"] = crime.Witnessed, ["ref"] = crime.Ref,
        };
        if (crime.Faction is { } faction) row["faction"] = faction;
        if (crime.Gold > 0) row["gold"] = crime.Gold;
        if (crime.Day is { } day) row["day"] = day;
        return row;
    }

    public void Apply(IReadOnlyDictionary<string, byte[]> sections)
    {
        var events = new List<CrimeEvent>();
        var factions = new Dictionary<string, FactionCrime>(StringComparer.OrdinalIgnoreCase);
        var owed = new Dictionary<string, (int Nonviolent, int Violent)>(StringComparer.OrdinalIgnoreCase);
        var overrides = new CrimeFactionOverrides();
        var standing = new CrimeStanding();
        var knowers = new List<(CrimeEvent Crime, double At, HashSet<string> Knowers)>();
        var unpriced = new List<CrimeEvent>();
        Dictionary<string, Dictionary<string, int>>? stolen = null;
        if (sections.TryGetValue(SectionName, out var payload))
        {
            try
            {
                var root = ParseRoot(payload);
                events = ReadEvents(root);
                factions = ReadFactions(root);
                owed = ReadOwed(root, events);
                if (root["crimeFactions"] is { } rows) overrides.LoadJson(rows);
                if (root["standing"] is { } flags) standing.LoadJson(flags);
                if (root["knowers"] is JsonArray known && RealSeconds is { } clock)
                    foreach (var row in known)
                        knowers.Add((ReadEvent(row?["crime"]), clock() - ((double?)row?["age"] ?? 0),
                            new((row?["refs"] as JsonArray)?.Select(knower => (string?)knower).OfType<string>() ?? [], StringComparer.OrdinalIgnoreCase)));
                if (root["unpriced"] is JsonArray pending) unpriced = pending.Select(ReadEvent).ToList();
                if (root["stolen"] is JsonArray stolenRows) stolen = ReadStolen(stolenRows);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { throw new FormatException("crime ledger is malformed", ex); }
        }
        ForgetAllRecent();
        _silenceable.AddRange(knowers);
        _unpriced.Clear();
        _unpriced.AddRange(unpriced);
        _events.Clear();
        _events.AddRange(events.Count > MaxEvents ? events.Skip(events.Count - MaxEvents) : events);
        _stolen.Clear();
        if (stolen is not null)
        {
            foreach (var (faction, items) in stolen) _stolen[faction] = items;
        }
        else
        {
            foreach (var crime in _events)
                if (crime.Kind is CrimeKind.Theft or CrimeKind.Pickpocket && crime.Faction is { } faction)
                    AddStolen(faction, crime.Item, crime.Count);
        }
        _factions.Clear();
        foreach (var (faction, crime) in factions) _factions[faction] = crime;
        _owed.Clear();
        foreach (var (faction, gold) in owed) _owed[faction] = gold;
        foreach (var faction in factions.Keys) ClampOwed(faction);
        CrimeFactions.ReplaceWith(overrides);
        Standing.ReplaceWith(standing);
        _coolDownHours = null;
    }

    private static JsonObject ParseRoot(byte[] payload)
    {
        var root = JsonNode.Parse(Encoding.UTF8.GetString(payload)) as JsonObject ?? throw new FormatException("crime ledger is not an object");
        if ((int?)root["version"] != SectionVersion) throw new FormatException("unsupported crime ledger version");
        return root;
    }

    private static CrimeEvent ReadEvent(JsonNode? node)
    {
        if (node is not JsonObject obj) throw new FormatException("crime event row is malformed");
        var owner = (string?)obj["owner"];
        var item = (string?)obj["item"];
        var count = (int?)obj["count"];
        var value = (int?)obj["value"];
        var witnessed = (bool?)obj["witnessed"];
        if (!Enum.TryParse<CrimeKind>((string?)obj["kind"], out var kind) || !Enum.IsDefined(kind)
            || string.IsNullOrWhiteSpace(owner) || string.IsNullOrWhiteSpace(item)
            || count is not > 0 || value is not >= 0 || witnessed is null)
            throw new FormatException("crime event row is malformed");
        var faction = (string?)obj["faction"];
        var gold = (int?)obj["gold"] ?? 0;
        if (gold < 0) throw new FormatException("crime event row is malformed");
        return new CrimeEvent(kind, owner, string.IsNullOrWhiteSpace(faction) ? null : faction,
            item, count.Value, value.Value, witnessed.Value, (string?)obj["ref"] ?? "") { Gold = gold, Day = (int?)obj["day"] };
    }

    private static Dictionary<string, Dictionary<string, int>> ReadStolen(JsonArray rows)
    {
        var stolen = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in rows)
        {
            if (node is not JsonObject obj) throw new FormatException("crime stolen row is malformed");
            var faction = (string?)obj["faction"];
            var item = (string?)obj["item"];
            var count = (int?)obj["count"];
            if (string.IsNullOrWhiteSpace(faction) || string.IsNullOrWhiteSpace(item) || count is not > 0)
                throw new FormatException("crime stolen row is malformed");
            if (!stolen.TryGetValue(faction, out var items))
                stolen[faction] = items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            items[item] = Saturate(items.GetValueOrDefault(item), count.Value);
        }
        return stolen;
    }

    private static List<CrimeEvent> ReadEvents(JsonObject root) =>
        (root["events"] as JsonArray ?? throw new FormatException("crime ledger has no events"))
        .Select(ReadEvent).ToList();

    private static (string Key, FactionCrime Value) ReadFaction(JsonNode? node)
    {
        if (node is not JsonObject obj) throw new FormatException("crime faction row is malformed");
        var name = (string?)obj["faction"];
        var bounty = (int?)obj["bounty"];
        var nonviolent = (int?)obj["nonviolent"];
        var violent = (int?)obj["violent"];
        var witnessed = (int?)obj["witnessed"];
        var unwitnessed = (int?)obj["unwitnessed"];
        var bucketsBad = nonviolent.HasValue != violent.HasValue
            || (nonviolent.HasValue && (nonviolent.Value < 0 || violent.Value < 0
                || Saturate(nonviolent.Value, violent.Value) != bounty));
        if (string.IsNullOrWhiteSpace(name) || bucketsBad
            || bounty is not >= 0 || witnessed is not >= 0 || unwitnessed is not >= 0)
            throw new FormatException("crime faction row is malformed");
        return (name, new FactionCrime(nonviolent ?? bounty.Value, violent ?? 0, witnessed.Value, unwitnessed.Value));
    }

    private static Dictionary<string, (int Nonviolent, int Violent)> ReadOwed(JsonObject root, List<CrimeEvent> events)
    {
        var owed = new Dictionary<string, (int Nonviolent, int Violent)>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in (JsonArray)root["factions"]!)
        {
            var name = (string)node!["faction"]!;
            int Held(string key, bool violent) => (int?)node[key] ?? events
                .Where(crime => crime.Witnessed && IsViolent(crime.Kind) == violent && string.Equals(crime.Faction, name, StringComparison.OrdinalIgnoreCase))
                .Aggregate(0, (sum, crime) => Saturate(sum, crime.Gold));
            var held = (Held("owedNonviolent", false), Held("owedViolent", true));
            if (held.Item1 < 0 || held.Item2 < 0) throw new FormatException("crime faction row is malformed");
            owed[name] = held;
        }
        return owed;
    }

    private static Dictionary<string, FactionCrime> ReadFactions(JsonObject root)
    {
        var array = root["factions"] as JsonArray ?? throw new FormatException("crime ledger has no factions");
        var factions = new Dictionary<string, FactionCrime>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in array)
        {
            var (key, value) = ReadFaction(node);
            factions[key] = value;
        }
        return factions;
    }
}

public static class CrimeAlarm
{
    public static string? NearestMember(CrimeLedger ledger, Func<string, bool> isMember)
    {
        try { return ledger.Witnesses?.Candidates().Where(c => c.Alive && c.Distance <= c.SightRange && isMember(c.Ref)).MinBy(c => c.Distance)?.Ref; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GardenLog.Warn($"[Crime] faction alarm could not pick a witness: {ex.Message}");
            return null;
        }
    }

    public static GuardAlarmPlan Alarm(CrimeLedger ledger, string faction, string playerRefKey, CrimeKind kind, Action<string> engage, string? victim = null) =>
        Alarm(ledger, faction, playerRefKey, kind, engage, flee: null, victim: victim);

    public static GuardAlarmPlan Alarm(CrimeLedger ledger, string faction, string playerRefKey, CrimeKind kind, Action<string> engage, Action<string>? flee, string? victim = null)
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNullOrWhiteSpace(faction);
        ArgumentNullException.ThrowIfNull(engage);
        var plan = ledger.GuardAlarm(faction, kind, victim);
        foreach (var refKey in plan.PursuingGuards)
            if (!string.Equals(refKey, playerRefKey, StringComparison.OrdinalIgnoreCase)) engage(refKey);
        if (flee is not null)
            foreach (var refKey in plan.FleeingCivilians)
                if (!string.Equals(refKey, playerRefKey, StringComparison.OrdinalIgnoreCase)) flee(refKey);
        return plan;
    }
}

public static class TrespassReports
{
    public static CrimeEvent? Report(CrimeLedger ledger, ActivationTarget target, Func<ActivationTarget, bool> allows) =>
        Report(ledger, target, allows, out _);

    public static CrimeEvent? Report(CrimeLedger ledger, ActivationTarget target, Func<ActivationTarget, bool> allows, out bool witnessed)
    {
        witnessed = false;
        if (string.IsNullOrWhiteSpace(target.Owner) || target.OwnerNoCrime || string.IsNullOrWhiteSpace(target.BaseKey)) return null;
        var prior = ledger.Events.Where(crime => crime.Kind == CrimeKind.Trespass && string.Equals(crime.Ref, target.RefKey, StringComparison.OrdinalIgnoreCase)).ToList();
        if (prior.Any(crime => crime.Witnessed))
        {
            witnessed = !allows(target) && ledger.Seen(CrimeKind.Trespass, target.Owner);
            return null;
        }
        if (allows(target)) return null;
        if (prior.Count > 0 && !ledger.Seen(CrimeKind.Trespass, target.Owner)) return null;
        var crime = ledger.Report(CrimeKind.Trespass, target.Owner, target.BaseKey, 1, target.RefKey, witnessed: false);
        witnessed = crime.Witnessed;
        return crime;
    }
}

namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;

public sealed record ActorFacts(FormKey? Base, FormKey? Race, IReadOnlyDictionary<FormKey, int>? Factions, IReadOnlySet<FormKey>? Keywords,
    double? Level, bool? Dead, FormKey? Voice = null, IReadOnlyDictionary<FormKey, double?>? Values = null,
    int? Sex = null, FormKey? Ref = null, Func<FormKey, int?>? Items = null, FormKey? Cell = null, int? CombatState = null);

public delegate int CrimeGoldReader(FormKey faction, bool violent);

public sealed class LiveStateStore
{
    public const string PlayerKey = "player";

    private static readonly AsyncLocal<IQuestState?> BuildQuests = new();
    private static readonly AsyncLocal<IAliasState?> BuildAliases = new();

    internal static IQuestState? PinnedQuests => BuildQuests.Value;

    internal static IAliasState? PinnedAliases => BuildAliases.Value;

    public static IDisposable? BeginBuild(IQuestState? quests, IAliasState? aliases)
    {
        if (quests is null && aliases is null)
            return null;
        var priorQuests = BuildQuests.Value;
        var priorAliases = BuildAliases.Value;
        BuildQuests.Value = quests;
        BuildAliases.Value = aliases;
        return new BuildRelease(priorQuests, priorAliases);
    }

    private readonly ConcurrentDictionary<string, ActorFacts> _actors = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<FormKey, double?> _baseline = new();
    private readonly ConcurrentDictionary<string, int> _combat = new(StringComparer.Ordinal);

    public IQuestState? Quests { get; set; }

    public IQuestState? CurrentQuests => PinnedQuests ?? Quests;

    public IAliasState? Aliases { get; set; }

    public IAliasState? CurrentAliases => PinnedAliases ?? Aliases;

    public IRefLocks? Locks { get; set; }

    public CrimeGoldReader? CrimeGold { get; set; }

    public void ClearQuestsIf(IQuestState? owned)
    {
        if (owned is not null && ReferenceEquals(Quests, owned)) Quests = null;
    }

    public Func<FormKey, double?>? GlobalOverlay { get; set; }

    public Func<FormKey, FormKey, int?>? FactionOverlay { get; set; }

    public Natives.KeywordOverlay? Keywords { get; set; }

    public double? HourOfDay { get; set; }

    public RuntimeTrace Trace { get; } = new();

    public Func<string, bool>? IsTeammate { get; set; }

    public Func<int>? TeammateCount { get; set; }

    public void PutActor(string key, ActorFacts facts) => _actors[key] = facts;

    public ActorFacts? Actor(string? key) => key is not null && _actors.TryGetValue(key, out var facts) ? facts : null;

    public void PutCombatState(string actorKey, int state)
    {
        if (state == 0) _combat.TryRemove(actorKey, out _);
        else _combat[actorKey] = state;
        if (Actor(actorKey) is { } facts) _actors[actorKey] = facts with { CombatState = state };
    }

    // Invariant: an actor with no entry is not in combat; it mirrors the live combat brains, so Reset keeps it.
    public int CombatState(string actorKey) => _combat.GetValueOrDefault(actorKey);

    internal int ActorsInCombat => _combat.Count;

    public void PrimeGlobals(IEnumerable<FormKey> globals, Func<FormKey, double?> read)
    {
        foreach (var global in globals) _baseline[global] = read(global);
    }

    public void SetGlobal(FormKey global, double value)
    {
        if (double.IsFinite(value)) _baseline[global] = value;
    }

    public void InvalidateGlobal(FormKey global) => _baseline.TryRemove(global, out _);

    public double? GlobalValue(FormKey global) => GlobalOverlay?.Invoke(global) ?? (_baseline.TryGetValue(global, out var value) ? value : null);

    public void Reset()
    {
        _actors.Clear();
        _baseline.Clear();
        HourOfDay = null;
    }

    private sealed class BuildRelease(IQuestState? quests, IAliasState? aliases) : IDisposable
    {
        public void Dispose()
        {
            BuildQuests.Value = quests;
            BuildAliases.Value = aliases;
        }
    }
}

// The references whose looping sound Garden is playing or has been told to play. A sound marker's Enable/Disable and a
// radio receiver's SetRadioOn both land here, so a script that reads the state back sees what it last asked for even
// when no audio could be resolved for that reference.
public sealed class LoopingRefs
{
    private readonly HashSet<string> _on = new(StringComparer.OrdinalIgnoreCase);

    public static LoopingRefs Shared { get; } = new();

    public event Action<string, bool>? Changed;

    // Requires: an empty key is never on.
    public bool IsOn(string refKey) =>
        !string.IsNullOrWhiteSpace(refKey) && (OpenCommonwealth.Services.Audio.WorldRadioReceivers.ChoiceOf(refKey) ?? (_on.Contains(refKey) || OpenCommonwealth.Services.Audio.WorldRadioReceivers.IsOn(refKey)));

    // Invariant: one key is one receiver, so switching a key on twice raises one change.
    public bool Set(string refKey, bool on)
    {
        if (string.IsNullOrWhiteSpace(refKey)) return false;
        var changed = on ? _on.Add(refKey) : _on.Remove(refKey);
        if (changed) Changed?.Invoke(refKey, on);
        return changed;
    }

    // Invariant: a load session cannot answer for a receiver the previous one switched on, so a session change clears
    // every key and observers hear the off transition for each key that was on.
    public void Clear()
    {
        foreach (var refKey in _on.ToArray())
        {
            _on.Remove(refKey);
            Changed?.Invoke(refKey, false);
        }
    }
}

// Which form an actor is carrying. MQ101 raises this from the spouse's EquipItem of the bundled baby; the state is
// kept apart from the animation so scenes, saves and the renderer can ask later whether the spouse still holds Shaun.
public sealed class CarryState
{
    private readonly Dictionary<string, string> _carried = new(StringComparer.OrdinalIgnoreCase);

    public event Action<string, string?>? Changed;

    public string? Carried(string actorKey) =>
        !string.IsNullOrWhiteSpace(actorKey) && _carried.TryGetValue(actorKey, out var formKey) ? formKey : null;

    public bool Carries(string actorKey, string formKey) =>
        Carried(actorKey) is { } carried && string.Equals(carried, formKey, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> Carriers(string formKey) =>
        _carried.Where(pair => string.Equals(pair.Value, formKey, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // Requires: an empty form key clears the actor's carried form; an empty actor key is ignored.
    public bool Set(string actorKey, string? formKey)
    {
        if (string.IsNullOrWhiteSpace(actorKey)) return false;
        var wanted = string.IsNullOrWhiteSpace(formKey) ? null : formKey;
        var current = Carried(actorKey);
        if (string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return false;
        if (wanted is null) _carried.Remove(actorKey);
        else _carried[actorKey] = wanted;
        Changed?.Invoke(actorKey, wanted);
        return true;
    }

    public bool Clear(string actorKey) => Set(actorKey, null);
}
}

namespace OpenCommonwealth.Services.Dialogue
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using Radicle.Interop;

public interface IQuestState
{
    QuestState StateOf(FormKey quest);

    int StageOf(FormKey quest);

    bool StageDone(FormKey quest, int stage);

    bool IsKnown(FormKey quest) => true;

    double? Variable(FormKey quest, string name) => null;
}

public interface IAliasState
{
    bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm);

    FormKey? ReferenceIn(FormKey quest, int alias) => null;

    void Prime() { }
}

public sealed class LiveAliasState(Func<string, int, string?> filled, IQuestState quests, IAliasState fallback) : IAliasState
{
    public FormKey? ReferenceIn(FormKey quest, int alias) =>
        quests.StateOf(quest) == QuestState.Running && filled(quest.ToString(), alias) is { } text
            && OpenCommonwealth.Services.Papyrus.Scenes.FormKeyComparer.TryParseKey(text, out var key) ? key : null;

    public bool? IsAliasRef(FormKey quest, int alias, FormKey reference, FormKey? baseForm) =>
        ReferenceIn(quest, alias) is { } held ? held == reference : fallback.IsAliasRef(quest, alias, reference, baseForm);

    public void Prime() => fallback.Prime();
}

public static class DialogueBuildScope
{
    public static IDisposable? Pin(IQuestState? quests, IAliasState? aliases) => LiveStateStore.BeginBuild(quests, aliases);

    internal static IQuestState? PinnedQuests => LiveStateStore.PinnedQuests;

    internal static IAliasState? PinnedAliases => LiveStateStore.PinnedAliases;
}

// Requires: At wraps one synchronous line selection, and a null target hides any outer one.
public static class DialogueAim
{
    [ThreadStatic] private static string? _target;

    public static string? Target => _target;

    public static IDisposable At(string? target)
    {
        var outer = _target;
        _target = target;
        return new Restore(outer);
    }

    private sealed class Restore(string? outer) : IDisposable
    {
        public void Dispose() => _target = outer;
    }
}

public sealed class FrozenQuestState(QuestStateSnapshot snapshot, QuestScriptVariables? variables = null) : IQuestState
{
    private readonly Dictionary<string, QuestStateEntry> _entries = snapshot.Quests.ToDictionary(entry => entry.Quest, StringComparer.Ordinal);

    public QuestState StateOf(FormKey quest) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.State is { } state ? state : QuestState.NotStarted;

    public int StageOf(FormKey quest) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.Stage is { } stage ? stage : 0;

    public bool StageDone(FormKey quest, int stage) =>
        _entries.TryGetValue(quest.ToString(), out var entry) && entry.Done.Contains(stage);

    public bool IsKnown(FormKey quest) => _entries.ContainsKey(quest.ToString());

    public double? Variable(FormKey quest, string name) => variables?.Value(quest, name);
}
}

namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;
using System.Collections.Generic;
using System.Linq;

public enum Subsystem
{
    Actors,
    Vm,
    Quests,
    Nav,
    Audio,
    Animation,
    Dialogue,
    Scenes,
}

public enum ReadyState
{
    NotStarted,
    Pending,
    Ready,
    Failed,
}

public sealed record SubsystemStatus(ReadyState State, Exception? Error, int Failures);

public sealed class ReadinessGate(RuntimeTrace? trace = null)
{
    private static readonly SubsystemStatus Initial = new(ReadyState.NotStarted, null, 0);

    private readonly object _lock = new();
    private readonly Dictionary<Subsystem, SubsystemStatus> _status = new();
    private readonly List<Exception> _observerErrors = new();

    public event Action<Subsystem, SubsystemStatus>? Changed;

    public SubsystemStatus StatusOf(Subsystem subsystem)
    {
        lock (_lock) return _status.GetValueOrDefault(subsystem, Initial);
    }

    public IReadOnlyList<Exception> ObserverErrors
    {
        get { lock (_lock) return _observerErrors.ToArray(); }
    }

    public bool AllReady => Enum.GetValues<Subsystem>().All(subsystem => StatusOf(subsystem).State == ReadyState.Ready);

    public IReadOnlyList<Subsystem> NotReady => Enum.GetValues<Subsystem>().Where(subsystem => StatusOf(subsystem).State != ReadyState.Ready).ToArray();

    public void Pending(Subsystem subsystem) => Set(subsystem, current => new SubsystemStatus(ReadyState.Pending, null, current.Failures));

    public void Ready(Subsystem subsystem) => Set(subsystem, current => new SubsystemStatus(ReadyState.Ready, null, current.Failures));

    public void Fail(Subsystem subsystem, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        Set(subsystem, current => new SubsystemStatus(ReadyState.Failed, error, current.Failures + 1));
    }

    public string Describe() => string.Join("; ", Enum.GetValues<Subsystem>().Select(subsystem =>
    {
        var status = StatusOf(subsystem);
        return status.Error is { } error ? $"{subsystem}=Failed ({error.GetType().Name}: {error.Message})" : $"{subsystem}={status.State}";
    }));

    private void Set(Subsystem subsystem, Func<SubsystemStatus, SubsystemStatus> next)
    {
        SubsystemStatus status;
        lock (_lock)
        {
            status = next(_status.GetValueOrDefault(subsystem, Initial));
            _status[subsystem] = status;
        }
        if (trace?.Enabled == true)
            trace.Emit("Readiness", $"{subsystem} -> {status.State}{(status.Error is { } error ? $" ({error.GetType().Name}: {error.Message})" : "")}");
        if (Changed is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<Subsystem, SubsystemStatus>>())
        {
            try { handler(subsystem, status); }
            catch (Exception error)
            {
                lock (_lock) _observerErrors.Add(error);
            }
        }
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;

public sealed class RuntimeTrace
{
    public Action<string, string>? Sink { get; set; }

    public bool Enabled => Sink is not null;

    public Exception? SinkFailure { get; private set; }

    public void Emit(string category, string message)
    {
        try { Sink?.Invoke(category, message); }
        catch (Exception error) { SinkFailure = error; }
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.LiveState
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using Radicle.Interop;
using QuestState = OpenCommonwealth.Services.Papyrus.Quest.QuestState;

public sealed class StoreLiveState : IConditionLiveState
{
    private readonly LiveStateStore store;
    private readonly Func<LiveSubject, string?> actorOf;
    private readonly IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists;
    private readonly bool knownQuestsOnly;
    private readonly FormKey? contextQuest;

    public StoreLiveState(LiveStateStore store, Func<LiveSubject, string?> actorOf,
        IReadOnlyDictionary<FormKey, IReadOnlyList<FormKey>>? lists = null, bool knownQuestsOnly = false, FormKey? contextQuest = null)
    {
        this.store = store;
        this.actorOf = actorOf;
        this.lists = lists;
        this.knownQuestsOnly = knownQuestsOnly;
        this.contextQuest = contextQuest;
    }
    public static Func<LiveSubject, string?> PackageSubjects(string? actorKey, Func<int, string?> alias, Func<int, string?>? data = null) => who =>
    {
        var key = (ConditionRunOn)who.RunOn switch
        {
            ConditionRunOn.Subject => actorKey,
            ConditionRunOn.Reference => who.Reference?.ToString(),
            ConditionRunOn.QuestAlias => alias(who.Param3),
            ConditionRunOn.PackageData => data?.Invoke(who.Param3),
            _ => null,
        };
        return string.Equals(key, Scenes.SceneRuntime.PlayerRefKey, StringComparison.OrdinalIgnoreCase) ? LiveStateStore.PlayerKey : key;
    };

    private IQuestState? QuestsOf(FormKey quest)
    {
        var quests = LiveStateStore.PinnedQuests ?? store.Quests;
        return quests is not null && (!knownQuestsOnly || quests.IsKnown(quest)) ? quests : null;
    }

    private ActorFacts? Facts(LiveSubject who) => store.Actor(actorOf(who));

    public string? RefOf(LiveSubject who) => actorOf(who);

    private T Seen<T>(string fact, T answer, LiveSubject? who = null, FormKey? form = null, int? extra = null)
    {
        if (store.Trace.Enabled)
            store.Trace.Emit("Condition", $"{fact}{(who is { } w ? $" runOn={w.RunOn} actor={actorOf(w) ?? "none"}" : "")}{(form is { } f ? $" form={f}" : "")}{(extra is { } x ? $" arg={x}" : "")} -> {(object?)answer ?? "unknown"}");
        return answer;
    }

    private bool? AnyOf(FormKey form, Func<FormKey, bool?> test)
    {
        if (lists is null || !lists.TryGetValue(form, out var members)) return test(form);
        var results = members.Select(test).ToList();
        if (results.Contains(true)) return true;
        return results.Count > 0 && results.All(r => r is not null) ? false : null;
    }

    public double? CurrentTime() => Seen(nameof(CurrentTime), store.HourOfDay);

    public bool? IsDead(LiveSubject who) => Seen(nameof(IsDead), Facts(who)?.Dead, who);

    public double? Level(LiveSubject who) => Seen(nameof(Level), Facts(who)?.Level, who);

    public bool? IsId(LiveSubject who, FormKey form) =>
        Seen(nameof(IsId), Facts(who) is { } facts ? AnyOf(form, member => facts.Base is { } own ? own == member : null) : null, who, form);

    public bool? IsRace(LiveSubject who, FormKey race) =>
        Seen(nameof(IsRace), Facts(who) is { } facts ? AnyOf(race, member => facts.Race is { } own ? own == member : null) : null, who, race);

    public bool? InFaction(LiveSubject who, FormKey faction) =>
        Seen(nameof(InFaction),
            ScriptRank(who, faction) is { } now
                ? now >= 0
                : Facts(who)?.Factions is { } factions
                    ? factions.TryGetValue(faction, out var rank) && rank >= 0
                    : (bool?)null,
            who, faction);

    public int? FactionRank(LiveSubject who, FormKey faction) =>
        Seen(nameof(FactionRank), ScriptRank(who, faction) ?? (Facts(who)?.Factions is { } factions ? (factions.TryGetValue(faction, out var rank) ? rank : -1) : (int?)null), who, faction);

    private int? ScriptRank(LiveSubject who, FormKey faction) =>
        Facts(who)?.Ref is { } actor ? store.FactionOverlay?.Invoke(actor, faction) : null;

    public bool? HasKeyword(LiveSubject who, FormKey keyword)
    {
        var key = actorOf(who);
        var facts = store.Actor(key);
        var form = key == LiveStateStore.PlayerKey ? Scenes.SceneRuntime.PlayerRefKey : facts?.Ref?.ToString();
        var changed = form is null ? null : store.Keywords?.Changed(form, keyword.ToString());
        return Seen(nameof(HasKeyword), changed ?? facts?.Keywords?.Contains(keyword), who, keyword);
    }

    public double? GlobalValue(FormKey global) => Seen(nameof(GlobalValue), store.GlobalValue(global), null, global);

    public double? ActorValue(LiveSubject who, FormKey actorValue) =>
        Seen(nameof(ActorValue), Facts(who)?.Values is { } values && values.TryGetValue(actorValue, out var value) ? value : null, who, actorValue);

    public int? QuestStage(FormKey quest) => Seen(nameof(QuestStage), QuestsOf(quest) is { } quests ? quests.StageOf(quest) : (int?)null, null, quest);

    public bool? QuestStageDone(FormKey quest, int stage) =>
        Seen(nameof(QuestStageDone), QuestsOf(quest) is { } quests ? quests.StageDone(quest, stage) : (bool?)null, null, quest, stage);

    public bool? QuestRunning(FormKey quest) =>
        Seen(nameof(QuestRunning), QuestsOf(quest) is { } quests ? quests.StateOf(quest) == QuestState.Running : (bool?)null, null, quest);

    public bool? QuestCompleted(FormKey quest) =>
        Seen(nameof(QuestCompleted), QuestsOf(quest) is { } quests ? quests.StateOf(quest) == QuestState.Completed : (bool?)null, null, quest);

    public bool? IsVoiceType(LiveSubject who, FormKey voiceType) =>
        Seen(nameof(IsVoiceType), Facts(who) is { } facts ? AnyOf(voiceType, member => facts.Voice is { } own ? own == member : null) : null, who, voiceType);

    public int? SexOf(LiveSubject who) => Seen(nameof(SexOf), Facts(who)?.Sex, who);

    public int? ItemCount(LiveSubject who, FormKey item) => Seen(nameof(ItemCount), Facts(who)?.Items?.Invoke(item), who, item);

    public bool? IsAliasRef(LiveSubject who, FormKey? quest, int alias)
    {
        var aliases = store.CurrentAliases;
        return Seen(nameof(IsAliasRef), (quest ?? contextQuest) is { } q && alias >= 0 && aliases is not null && Facts(who) is { Ref: { } reference } facts
            ? aliases.IsAliasRef(q, alias, reference, facts.Base) : null, who, quest ?? contextQuest, alias);
    }

    public bool? InCell(LiveSubject who, FormKey cell) =>
        Seen(nameof(InCell), Facts(who)?.Cell is { } own ? own == cell : (bool?)null, who, cell);

    public bool? SameSexAsPc(LiveSubject who) =>
        Seen(nameof(SameSexAsPc),
            Facts(who)?.Sex is { } subjectSex && store.Actor(LiveStateStore.PlayerKey)?.Sex is { } playerSex
                ? subjectSex == playerSex
                : (bool?)null,
            who);

    public FormKey? CellOf(LiveSubject who) => Facts(who)?.Cell;

    public int? CombatStateOf(LiveSubject who) => Facts(who)?.CombatState;
}
}

namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vmad;

public enum SceneActionKind
{
    Dialogue,
    Package,
    Timer,
    PlayerDialogue,
    StartScene,
    Radio,
}

[Flags]
public enum ScenePauseReason
{
    None = 0,
    Script = 1 << 0,
    Dialogue = 1 << 1,
    Combat = 1 << 2,
    Freeze = 1 << 3,
    ObserveCombat = 1 << 4,
}

public sealed record SceneStartEntryDef(string Scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> Conditions, int Phase = 0);

public sealed record SceneActionDef(string Name, SceneActionKind Kind, int Alias, int StartPhase, int EndPhase, bool IgnoreForCompletion, string? Target, double Seconds, int? QuestStage = null, string? Sound = null, IReadOnlyList<SceneStartEntryDef>? StartEntries = null, IReadOnlyList<string?>? Replies = null, (double Min, double Max)? Loop = null);

public sealed record SceneCompletionCondition(global::Radicle.Interop.DialogueCondition Rule, string? Quest, string? Action, bool Percent = false,
    ((string? Key, int Alias) From, (string? Key, int Alias) To)? Distance = null, bool Loaded = false, string? Reference = null, bool Unfillable = false, bool Live = false, string? ComparisonGlobal = null);

public sealed record ScenePhaseDef(int Index, string Name, int? StartStage, int? CompletionStage, IReadOnlyList<global::Radicle.Interop.DialogueCondition>? StartConditions = null,
    IReadOnlyList<SceneCompletionCondition>? CompletionConditions = null, IReadOnlyList<SceneCompletionCondition>? StartRules = null, ushort Flags = 0)
{
    private const ushort WalkAwayFlag = 0x1;

    public bool IsWalkAway => (Flags & WalkAwayFlag) != 0;
}

public sealed record SceneFragmentCall(string Script, string Function);

public sealed record ScenePhaseFragmentDef(int PhaseIndex, bool OnEnd, string Script, string Function);

public sealed record SceneFragmentProperty(VmadValueShape Shape, short? Alias = null, IReadOnlyList<(string? ObjectKey, short Alias)>? AliasElements = null);

public sealed record SceneFragmentsDef(
    string? Script,
    IReadOnlyList<SceneFragmentProperty> Properties,
    SceneFragmentCall? OnBegin,
    SceneFragmentCall? OnEnd,
    IReadOnlyList<ScenePhaseFragmentDef> Phases);

public delegate (bool Completed, string Detail) SceneFragmentRunner(string scene, string quest, SceneFragmentsDef fragments, string script, string function);

public sealed record SceneDef(string Key, string Quest, IReadOnlyList<ScenePhaseDef> Phases, IReadOnlyList<SceneActionDef> Actions,
    int? BeginStage, int? EndStage, string? Refusal = null, string? ConditionRefusal = null, string? HostRefusal = null, bool PhaseConditionsOnly = false,
    bool BeginOnQuestStart = false, SceneFragmentsDef? Fragments = null, string? Notes = null, uint Flags = 0,
    IReadOnlyList<SceneCompletionCondition>? RepeatConditions = null, double? DialogueDistance = null)
{
    private const uint PlayerDialogueFlag = 0x20;
    private const uint NoWalkAwayFlag = 0x40;
    private const uint StopQuestOnEndFlag = 0x2;
    private const uint RepeatFlag = 0x8;

    public bool StopsQuestOnEnd => (Flags & StopQuestOnEndFlag) != 0;

    public bool Repeats => (Flags & RepeatFlag) != 0;

    public bool CanWalkAway => (Flags & PlayerDialogueFlag) != 0 && (Flags & NoWalkAwayFlag) == 0;
}

public enum SpeechStatus
{
    Spoken,
    NoLine,
    MissingAudio,
    ActorAbsent,
}

public sealed record SpeechResult(SpeechStatus Status, double Seconds, string Detail, SpeechCompletion? Completion = null, bool EndsScene = false);

public sealed class SpeechCompletion
{
    public bool Completed { get; private set; }

    public int? Choice { get; set; }

    public bool EndsScene { get; set; }

    public void Complete() => Completed = true;
}

public sealed class SpeechQueue<T>
{
    // Constraint: a freed or detached audio player never signals "finished", so a voiced line may only overrun this long.
    public const double LostPlaybackSeconds = 30;

    private readonly Queue<(T Item, double Fallback)> _items = new();
    private bool _active;
    private bool _voiced;
    private double _remaining;
    private int _generation;

    public SpeechCompletion Completion { get; } = new();

    public void Enqueue(T item, double fallback) => _items.Enqueue((item, fallback));

    public void Tick(double delta, Func<T, Action, bool> play)
    {
        if (Completion.Completed) return;
        if (_active)
        {
            _remaining -= Math.Max(0, delta);
            if (_remaining <= (_voiced ? -LostPlaybackSeconds : 0)) _active = false;
        }
        if (_active) return;
        if (!_items.TryDequeue(out var next)) { Completion.Complete(); return; }
        _active = true;
        _remaining = Math.Max(0.1, next.Fallback);
        var generation = ++_generation;
        _voiced = play(next.Item, () => { if (_generation == generation) _active = false; });
    }

    public void Cancel()
    {
        _generation++;
        _items.Clear();
        _active = false;
        Completion.Complete();
    }
}

public sealed record PackageResult(bool Applied, string Detail, object? Invocation = null);

public enum PackageMotion { Settled, NotStarted, Moving, HeldForPlayer }

public interface ISceneWorld
{
    string? ResolveActor(string quest, int alias);

    SpeechResult Speak(string context, string topic, string? actor);

    SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead) => Speak(context, topic, actor);

    SpeechResult SpeakSceneLine(string context, string topic, string? actor) => Speak(context, topic, actor);

    SpeechCompletion? AskPlayer(string scene, int phase, string? actor) => null;

    SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false) =>
        new(SpeechStatus.NoLine, 0, "SayCustom is not wired on this world");

    SpeechResult PlaySound(string context, string sound) =>
        new(SpeechStatus.NoLine, 0, "direct sound playback is not wired on this world");

    SpeechResult PlayRadioSound(string context, string sound, string? radioQuest) => PlaySound(context, sound);

    bool IsUntunedRadioQuest(string? quest) => false;

    bool IsRadioQuestTuned(string? quest) => false;

    bool StartConditionsHold(string scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> conditions) => false;

    OpenCommonwealth.Services.Conditions.CtdaOutcome JudgeStartConditions(string scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> conditions) =>
        new(StartConditionsHold(scene, conditions) ? OpenCommonwealth.Services.Conditions.CtdaVerdict.True : OpenCommonwealth.Services.Conditions.CtdaVerdict.False, 0, 0, (ulong)conditions.Count);

    void StopSpeech(string context, string actor);

    void PauseSpeech(string context, string actor, bool paused) { }

    PackageResult BeginPackage(string context, string package, string? actor);

    void EndPackage(string package, string? actor, object? invocation);

    void PausePackage(string package, string? actor, object? invocation, bool paused) { }

    bool? IsQuestEnabledForScene(string quest) => null;

    bool? IsTimeFrozen => null;

    bool? IsSceneActorInPlayerDialogue(string scene, IReadOnlyList<string> actors) => null;

    bool? AreSceneActorsInCombat(string scene, IReadOnlyList<string> actors) => null;

    bool? AreSceneActorsObservingCombat(string scene, IReadOnlyList<string> actors) => null;

    PackageMotion MotionOf(object? invocation) => PackageMotion.Settled;

    bool SetStage(string quest, int stage);

    void StopQuest(string quest) { }

    double? MaxDialogueDistance => null;

    double? GlobalValue(string global) => null;

    bool? StageDone(string quest, int stage) => null;

    string? ResolveReference(string quest, int alias) => ResolveActor(quest, alias);

    double? Distance(string from, string to) => null;

    bool? Is3DLoaded(string reference) => null;

    IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> conditions) => null;
}

internal sealed class FormKeyComparer : IEqualityComparer<string>
{
    public static readonly FormKeyComparer Instance = new();

    public static bool TryParseKey(string key, out global::Radicle.Interop.FormKey form)
    {
        form = default;
        var split = key.IndexOf(':');
        if (split <= 0 || split == key.Length - 1 || !uint.TryParse(key.AsSpan(0, split), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var local))
            return false;
        form = new global::Radicle.Interop.FormKey(key[(split + 1)..], local);
        return true;
    }

    private static bool TrySplit(string key, out uint local, out ReadOnlySpan<char> plugin)
    {
        plugin = default;
        local = 0;
        var split = key.IndexOf(':');
        if (split <= 0 || split == key.Length - 1 || !uint.TryParse(key.AsSpan(0, split), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out local))
            return false;
        plugin = key.AsSpan(split + 1);
        return true;
    }

    public bool Equals(string? a, string? b) =>
        a == b || a is not null && b is not null && TrySplit(a, out var leftId, out var left) && TrySplit(b, out var rightId, out var right)
            && leftId == rightId && left.Equals(right, StringComparison.OrdinalIgnoreCase);

    public int GetHashCode(string key) =>
        TrySplit(key, out var local, out var plugin) ? HashCode.Combine(local, string.GetHashCode(plugin, StringComparison.OrdinalIgnoreCase)) : key.GetHashCode();
}
}

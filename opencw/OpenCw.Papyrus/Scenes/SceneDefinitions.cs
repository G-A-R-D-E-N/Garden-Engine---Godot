namespace OpenCommonwealth.Services.Papyrus.Scenes
{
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

public sealed record SceneStartEntryDef(string Scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> Conditions);

public sealed record SceneActionDef(string Name, SceneActionKind Kind, int Alias, int StartPhase, int EndPhase, bool IgnoreForCompletion, string? Target, double Seconds, int? QuestStage = null, string? Sound = null, IReadOnlyList<SceneStartEntryDef>? StartEntries = null);

public sealed record ScenePhaseDef(int Index, string Name, int? StartStage, int? CompletionStage);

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
    bool BeginOnQuestStart = false, SceneFragmentsDef? Fragments = null, string? Notes = null);

public enum SpeechStatus
{
    Spoken,
    NoLine,
    MissingAudio,
    ActorAbsent,
}

public sealed record SpeechResult(SpeechStatus Status, double Seconds, string Detail, SpeechCompletion? Completion = null);

public sealed class SpeechCompletion
{
    public bool Completed { get; private set; }

    public void Complete() => Completed = true;
}

public sealed class SpeechQueue<T>
{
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
        if (_active && !_voiced)
        {
            _remaining -= Math.Max(0, delta);
            if (_remaining <= 0) _active = false;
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

public interface ISceneWorld
{
    string? ResolveActor(string quest, int alias);

    SpeechResult Speak(string context, string topic, string? actor);

    SpeechResult Speak(string context, string topic, string? actor, bool inPlayersHead) => Speak(context, topic, actor);

    SpeechResult SpeakSceneLine(string context, string topic, string? actor) => Speak(context, topic, actor);

    SpeechResult SpeakCustom(string context, string keyword, string? actor, bool inPlayersHead = false) =>
        new(SpeechStatus.NoLine, 0, "SayCustom is not wired on this world");

    SpeechResult PlaySound(string context, string sound) =>
        new(SpeechStatus.NoLine, 0, "direct sound playback is not wired on this world");

    bool StartConditionsHold(string scene, IReadOnlyList<global::Radicle.Interop.DialogueCondition> conditions) => false;

    void StopSpeech(string context, string actor);

    PackageResult BeginPackage(string context, string package, string? actor);

    void EndPackage(string package, string? actor, object? invocation);

    bool SetStage(string quest, int stage);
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

    public bool Equals(string? a, string? b) =>
        a == b || a is not null && b is not null && TryParseKey(a, out var left) && TryParseKey(b, out var right) && left == right;

    public int GetHashCode(string key) => TryParseKey(key, out var form) ? form.GetHashCode() : key.GetHashCode();
}
}

namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Globalization;

public enum SceneStartOutcome
{
    Started,
    AlreadyPlaying,
    Unknown,
    Refused,
}

public sealed record SceneStartResult(SceneStartOutcome Outcome, string Detail, object? Run = null);

public sealed record SceneEvent(double At, string Scene, int Phase, string Kind, string Detail)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"t={At:F2}s {Scene} phase={Phase} {Kind} {Detail}");
}

public sealed record SceneRunState(string Scene, int Phase, bool WalkAway = false);

public sealed class SceneRunReport
{
    public bool Completed { get; internal set; }

    public bool Stopped { get; internal set; }

    public bool Failed { get; internal set; }

    public bool EndStageSet { get; internal set; }

    public int Spoken { get; internal set; }

    public int NoLine { get; internal set; }

    public int MissingAudio { get; internal set; }

    public int ActorAbsent { get; internal set; }

    public int PackagesApplied { get; internal set; }

    public int PackagesNotApplied { get; internal set; }

    public override string ToString() =>
        $"completed={Completed} stopped={Stopped} failed={Failed} endStageSet={EndStageSet} spoken={Spoken} noLine={NoLine} missingAudio={MissingAudio} actorAbsent={ActorAbsent} packagesApplied={PackagesApplied} packagesNotApplied={PackagesNotApplied}";
}

internal sealed class SceneActionState(SceneActionDef def, string? actor)
{
    internal SceneActionDef Def { get; } = def;

    internal string? Actor { get; } = actor;

    internal double EndsAt { get; set; }

    internal double Length { get; set; }

    internal SpeechCompletion? SpeechCompletion { get; set; }

    internal bool AwaitingPrompt { get; set; }

    internal bool PackageActive { get; set; }

    internal object? PackageInvocation { get; set; }

    internal bool Moved { get; set; }

    internal double? MotionWaitSince { get; set; }

    internal double? NextLineAt { get; set; }

    internal bool EndsScene { get; set; }
}

internal sealed class SceneRun(SceneDef def, SceneRunReport report)
{
    internal const int EndMove = -1;

    internal SceneDef Def { get; } = def;

    internal SceneRunReport Report { get; } = report;

    internal int Phase { get; set; } = -1;

    internal int? Jump { get; set; }

    internal bool Resuming { get; set; }

    internal bool Hosted { get; set; }

    internal string? HostActor { get; set; }

    internal bool WalkingAway { get; set; }

    internal bool WalkAwayRequested { get; set; }

    internal bool PartnerWasNear { get; set; }

    internal ScenePauseReason PauseReasons { get; set; }

    internal bool Paused => PauseReasons != ScenePauseReason.None;

    internal bool Parked { get; set; }

    internal double NextWakeCheckAt { get; set; }

    internal bool PassHadWait { get; set; }

    internal int PassSpokenBefore { get; set; }

    internal double RepeatHoldUntil { get; set; }

    internal bool Began { get; set; }

    internal Queue<int> Moves { get; } = new();

    internal string? Action { get; set; }

    internal SpeechCompletion? PlayerReply { get; set; }

    internal List<SceneActionState> Actions { get; } = new();

    internal List<SceneActionState> Trailing { get; } = new();

    internal string? LastBlock { get; set; }

    internal SceneBlockKind LastBlockKind { get; set; }

    internal List<(SceneActionState State, double EndsAt)> Blockers { get; } = new();

    internal OpenCommonwealth.Services.Conditions.CtdaRule[] CompletionRules { get; set; } = [];

    internal OpenCommonwealth.Services.Conditions.CtdaInput[] CompletionInputs { get; set; } = [];

    internal List<global::Radicle.Interop.DialogueCondition> LiveRules { get; } = new();

    internal List<string> ActorsScratch { get; } = new();

    internal List<string> NonHostActorsScratch { get; } = new();

    internal bool PauseActorsDirty { get; set; } = true;
}

internal enum SceneBlockKind
{
    Actions,
    Conditions,
    Speaker,
}

internal sealed class SceneRunInterrupted : Exception { }
}

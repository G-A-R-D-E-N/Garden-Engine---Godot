using OpenCommonwealth.Services.Papyrus.Records;
namespace OpenCw.Papyrus.Tests
{
using System.Globalization;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Tests;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using DialogueCondition = Radicle.Interop.DialogueCondition;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using Record = Radicle.Interop.Record;

internal sealed record QuestWalkActions(string Quest, PapyrusOwnerId Player, Func<string, PapyrusOwnerId?, string> Enter, Func<int, PapyrusOwnerId?> AliasOwner,
    Func<int, string> ActivateAlias, Func<int, string> OpenAlias, Func<string, string> SpeakInfo, Func<string> WalkToWaitedPlace, Func<int, string> SetStage);

internal static class HeadlessQuestWalk
{
    private const double StallSeconds = 300;
    private const string Player = HeadlessGameRunner.PlayerRef, PlayerBase = "000007:Fallout4.esm";

    public static void RunAndAssert(string questEditorId, IReadOnlyList<string> related, Func<QuestWalkActions, IReadOnlyList<TimelineStep>> plan, string outputVariable, string defaultFileName)
    {
        var output = Environment.GetEnvironmentVariable(outputVariable);
        if (string.IsNullOrEmpty(output)) output = Path.Combine(AppContext.BaseDirectory, defaultFileName);
        var lines = new List<string>();
        (string? Stall, long Lost) result;
        try { result = Run(questEditorId, related, plan, lines); }
        catch (Exception failure)
        {
            try { File.WriteAllLines(output, lines); }
            catch (Exception writeFailure) when (writeFailure is IOException or UnauthorizedAccessException) { throw new AggregateException(failure, writeFailure); }
            throw;
        }
        File.WriteAllLines(output, lines);

        Assert.True(result.Stall is null, result.Stall);
        Assert.Equal(0L, result.Lost);
    }

    public static (string? Stall, long Lost) Run(string questEditorId, IReadOnlyList<string> related, Func<QuestWalkActions, IReadOnlyList<TimelineStep>> plan, List<string> lines, double maxSeconds = 3600)
    {
        var data = RegistryCorpusRealTests.DataDirectory!;
        using var environment = RadicleEnvironment.Load(new[] { Path.Combine(data, "Fallout4.esm") });
        var record = environment.FindEditorId(questEditorId, "QUST") ?? throw new InvalidOperationException($"{questEditorId} is not in Fallout4.esm");
        var questKey = environment.Info(record).FormKey;
        var walked = questKey.ToString();
        var input = RadicleQuestStartup.Build(environment, new HashSet<string> { walked }).SingleOrDefault(row => row.Quest == walked)
            ?? throw new InvalidOperationException($"{questEditorId} ({walked}) has no quest startup row");
        input = input with { StartGameEnabled = true };

        using var scripts = OpenedScriptSet.Open(new[] { data }, Fo4Data.Archives(data));
        using var cache = new TempCache();
        ScriptCacheBuilder.Build(scripts, data, cache.Store, new[] { input });
        using var session = GameSessionLoader.Load(cache.Store);
        session.DecodeQuest = quest => RadicleQuestStartup.BuildOne(environment, quest);
        session.DecodeQuests = quests => RadicleQuestStartup.BuildFor(environment, quests);
        session.QuestStages.LogEntrySelector = (quest, stage) => Mq101ProofRealTests.Parse(quest) is { } key ? QuestLogEntries.Passing(RecordEnvironmentAdapter.Of(environment), key, stage, global => Mq101ProofRealTests.GlobalValue(environment, global)) : null;
        session.BindQuestNatives(session.QuestStartup.Select(row => row.Quest));
        var globals = new Dictionary<string, double>();
        new FormLookupNativeAdapters(session.Host, session.Gate, form => Mq101ProofRealTests.Resolve(environment, form),
            form => globals.TryGetValue(form, out var set) ? set : Mq101ProofRealTests.Parse(form) is { } global ? Mq101ProofRealTests.GlobalValue(environment, global) : null,
            (form, value) => globals[form] = value).Bind();
        new CoreNativeAdapters(session.Host, session.Gate, () => null, () => Player, _ => { }).Bind();

        var now = 0.0;
        void Log(string text) => lines.Add(TimelineTracker.At(now, text));
        var aliases = new QuestAliasResolver(quest => RadicleSceneSource.ReadAliasFills(RecordEnvironmentAdapter.Of(environment), quest), fill => fill.Target);
        session.ResolveQuestAlias = aliases.Resolve;
        new AliasNativeAdapters(session.Host, session.Gate, aliases, reference => new EngineObjectReference(reference) { ScriptType = "Actor" }).Bind();
        var world = new HeadlessSceneWorld(environment, session, aliases, Log);
        var runtime = new SceneRuntime(key => RadicleSceneSource.Read(RecordEnvironmentAdapter.Of(environment), key), world, text => Log("scene log: " + text),
            quest => RadicleSceneSource.ReadBeginOnQuestStartScenes(RecordEnvironmentAdapter.Of(environment), quest), session.RunSceneFragment);
        world.StartScene = runtime.LineStartsScene;
        session.QuestStages.QuestStarted += quest => { Log($"quest started {quest}"); runtime.StartQuestScenes(quest); };
        var sceneBinding = new SceneNativeAdapters(session.Host, session.Gate, runtime, world, text => Log("scene native: " + text), aliases.Resolve).Bind();

        var player = PapyrusOwnerId.ForPlacedReference(PlayerBase, Player);
        var places = new HeadlessPlaces(reference =>
        {
            try { return Mq101ProofRealTests.Parse(reference) is { } key && environment.Winner(key) is { } placed && environment.PlacedReference(placed).Position is { } at ? (at.X, at.Y, at.Z) : null; }
            catch (RadicleException) { return null; }
        });
        var owners = new Dictionary<string, PapyrusOwnerId>();
        var undelivered = new List<string>();
        PapyrusOwnerId? Attach(string reference)
        {
            if (owners.TryGetValue(reference, out var known)) return known;
            try
            {
                if (Mq101ProofRealTests.Parse(reference) is not { } key || environment.Winner(key) is not { } placedRecord) { Log($"attach {reference}: no record"); return null; }
                var placed = environment.PlacedReference(placedRecord);
                var owner = PapyrusOwnerId.ForPlacedReference(placed.Base is { } baseKey ? RecordKey.Format(baseKey) : reference, reference);
                var json = ScriptAttachments.ToMetadataJson(placed.Scripts.Select(script => new ScriptAttachment(script.Name, script.Properties.Select(ValueOf).ToList())).ToList());
                var attached = session.AttachReference("cell", owner, json);
                Log($"attach {reference} scripts [{string.Join(", ", placed.Scripts.Select(script => script.Name))}]: instances {attached.Instances.Count}, refusal {attached.Refusal}, {attached.Detail}");
                return owners[reference] = owner;
            }
            catch (RadicleException e) { Log($"attach {reference}: {e.Message}"); return null; }
        }
        string Sent(EventBatch batch)
        {
            if (batch.Delivered == 0) undelivered.Add(batch.Name);
            return $"{batch.Name}: delivered {batch.Delivered}, refused {batch.Refused}, parked {batch.SkippedParked}, no handler {batch.NoHandler}, unknown owner {batch.UnknownOwner}, pending {batch.Pending}";
        }
        string Enter(string trigger, PapyrusOwnerId? actor)
        {
            if (actor == player) places.Move(Player, trigger);
            return Attach(trigger) is not { } area ? $"trigger {trigger} not attached" : actor is not { } who ? "no actor" : Sent(session.Trigger(area, who, true, "Actor"));
        }
        PapyrusOwnerId? AliasOwner(int alias) => aliases.Resolve(walked, alias) is { } reference ? Attach(reference) : null;
        string ActivateAlias(int alias) => AliasOwner(alias) is { } owner ? Sent(session.Activate(owner, player, "Actor")) : $"alias {alias} has no reference";
        string OpenAlias(int alias) => AliasOwner(alias) is { } owner ? Sent(session.OpenStateChanged(owner, true, player, "Actor")) : $"alias {alias} has no reference";
        var steps = plan(new QuestWalkActions(walked, player, Enter, AliasOwner, ActivateAlias, OpenAlias, info => world.SpeakInfo(info, walked),
            () => places.WaitedFor(Player) is { } target && places.Move(Player, target) ? $"player walks to {target}" : "no distance event waits for the player",
            stage => $"stand-in sets stage {stage}: {world.SetStage(walked, stage)}"));
        var tracker = new TimelineTracker(steps, session.QuestStages.StageDone, StallSeconds, lines.Add);

        var watched = related.Prepend(questEditorId)
            .Select(name => (Name: name, Record: environment.FindEditorId(name, "QUST")))
            .Where(quest => { if (quest.Record is null) Log($"quest {quest.Name} is not in Fallout4.esm"); return quest.Record is not null; })
            .Select(quest => (quest.Name, Key: environment.Info(quest.Record!.Value).FormKey))
            .Select(quest => (quest.Name, Quest: quest.Key.ToString(), Stages: QuestStructure.ReadEnv(environment, quest.Key)?.Structure.Stages.Select(stage => (int)stage.Index).ToArray() ?? Array.Empty<int>()))
            .ToList();
        var order = watched.ToDictionary(quest => quest.Name, _ => new List<int>());
        var seenStages = new HashSet<(string, int)>();
        long seenTrace = 0, lost = 0;
        int fragments = 0, changes = -1;

        lines.Add($"{questEditorId} headless timeline, quest {walked}, step {HeadlessGameRunner.StepSeconds:F4}s, stall after {StallSeconds}s, cap {maxSeconds}s");
        lines.Add("Headless stand-ins: packages settle at once; a line lasts 2 s; the first INFO whose conditions hold is spoken, an unevaluable condition counts as true and is logged;");
        lines.Add("player replies pick the first reply without a spoken line; steps marked as stand-ins speak their named INFO only when the stage is still missing;");
        lines.Add("positions are record positions, moved by MoveTo and by the player entering a trigger; packages do not move actors;");
        lines.Add("no emitters for animation events or furniture events. Simulated time only, no console commands.");
        foreach (var native in sceneBinding.Natives.Where(native => native.State != AdapterState.Bound)) lines.Add($"scene native not bound {native.Family.Native}: {native.Reason}");

        bool Step(double t)
        {
            now = t;
            runtime.Tick(HeadlessGameRunner.StepSeconds);
            world.Tick(t);
            var total = runtime.Trace.Count + runtime.TraceDropped;
            var fresh = total - seenTrace;
            if (fresh > runtime.Trace.Count) { lost += fresh - runtime.Trace.Count; fresh = runtime.Trace.Count; }
            foreach (var sceneEvent in runtime.Trace.Skip(runtime.Trace.Count - (int)fresh)) lines.Add("scene " + sceneEvent);
            seenTrace = total;
            var runs = session.FragmentRuns;
            var freshRuns = session.FragmentsRun - fragments;
            if (freshRuns > runs.Count) { lost += freshRuns - runs.Count; freshRuns = runs.Count; }
            foreach (var ran in runs.Skip(runs.Count - freshRuns)) Log($"fragment {ran.Quest} stage {ran.Stage} {ran.Script}.{ran.Function}");
            fragments = session.FragmentsRun;
            if (session.QuestStages.StageChanges != changes)
            {
                changes = session.QuestStages.StageChanges;
                foreach (var quest in watched)
                foreach (var stage in quest.Stages.Where(stage => session.QuestStages.StageDone(quest.Quest, stage) && seenStages.Add((quest.Quest, stage))))
                {
                    order[quest.Name].Add(stage);
                    Log($"stage set {quest.Name} {stage}");
                }
            }
            return tracker.Advance(t);
        }

        var run = HeadlessGameRunner.Run(session, maxSeconds, Step, places);

        lines.Add("");
        lines.Add(run.Describe());
        foreach (var quest in watched) lines.Add($"stage order {quest.Name}: {string.Join(" ", order[quest.Name])}");
        lines.Add($"missed expected {questEditorId} stages: {string.Join(" ", tracker.Missed.Select(step => step.Stage))}");
        var stall = tracker.Stalled is { } missing ? $"stage {missing.Stage} never came ({missing.Setter})" : tracker.Finished ? null : $"time cap {maxSeconds}s reached";
        lines.Add($"first stage that never came: {stall ?? "none, every expected stage came"}");
        lines.Add($"unevaluable condition checks {world.Unevaluable}; packages settled at once {world.Packages}; scene trace events or fragment runs lost {lost}");
        lines.Add($"events with no delivery: {string.Join(", ", undelivered)}");
        foreach (var failure in session.FragmentFailures) lines.Add($"fragment refused: stage {failure.Stage} {failure.Function}: {failure.Reason}");
        foreach (var line in run.Log) lines.Add("runner: " + line);

        return (stall, lost);
    }

    private static ScriptValue ValueOf(global::Radicle.Interop.ScriptProperty property) =>
        property.Alias is { } alias && alias != -1 ? new(property.Name, ScriptValueKind.Unsupported, null, "alias-bound object properties are unproven")
        : property.Object is { } form ? new(property.Name, ScriptValueKind.Object, RecordKey.Format(form), null)
        : property.Type == 1 ? new(property.Name, ScriptValueKind.Unsupported, null, ScriptAttachments.UnsupportedEmptyObject)
        : property.Text is { } text ? new(property.Name, ScriptValueKind.String, text, null)
        : property.Integer is { } integer ? new(property.Name, ScriptValueKind.Int, integer.ToString(CultureInfo.InvariantCulture), null)
        : property.Real is { } real ? new(property.Name, ScriptValueKind.Float, real.ToString("R", CultureInfo.InvariantCulture), null)
        : property.Boolean is { } flag ? new(property.Name, ScriptValueKind.Bool, flag ? "true" : "false", null)
        : new(property.Name, ScriptValueKind.Unsupported, null, "headless: arrays and structs are not read");
}
}

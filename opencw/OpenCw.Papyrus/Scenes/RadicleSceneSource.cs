namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vmad;
using Radicle.Interop;

public static class RadicleSceneSource
{
    private const uint BeginOnQuestStartFlag = 1u << 0;
    private const uint LoopingFlag = 1u << 16;
    private const uint IgnoreForCompletionFlag = 1u << 19;
    private const ushort ActionDialogue = (ushort)SceneActionType.Dialogue;
    private const ushort ActionPackage = (ushort)SceneActionType.Package;
    private const ushort ActionTimer = (ushort)SceneActionType.Timer;
    private const ushort ActionStartScene = (ushort)SceneActionType.StartScene;
    private const ushort ActionRadio = (ushort)SceneActionType.Radio;
    private const ushort ActionPlayerDialogue = (ushort)SceneActionType.PlayerDialogue;
    private const ushort ActionNpcResponse = (ushort)SceneActionType.NpcResponseDialogue;
    private static readonly SceneActionFlags[] ReplyBySubtype =
    {
        SceneActionFlags.PlayerPositiveUseDialogueSubtype, SceneActionFlags.PlayerNegativeUseDialogueSubtype,
        SceneActionFlags.PlayerNeutralUseDialogueSubtype, SceneActionFlags.PlayerQuestionUseDialogueSubtype,
    };
    private static readonly ConditionalWeakTable<IRecordEnvironment, Dictionary<FormKey, IReadOnlyList<string>>> s_questStartScenes = new();

    public static bool TryParseKey(string key, out FormKey form) => FormKeyComparer.TryParseKey(key, out form);

    public static IReadOnlyList<string> ReadBeginOnQuestStartScenes(IRecordEnvironment env, string questKey)
    {
        if (!TryParseKey(questKey, out var questForm)) return Array.Empty<string>();
        var map = s_questStartScenes.GetValue(env, BuildQuestStartSceneMap);
        return map.TryGetValue(questForm, out var scenes) ? scenes : Array.Empty<string>();
    }

    private static Dictionary<FormKey, IReadOnlyList<string>> BuildQuestStartSceneMap(IRecordEnvironment env)
    {
        var grouped = new Dictionary<FormKey, List<string>>();
        foreach (var record in env.LiveWinnersOf("SCEN"))
        {
            var scene = env.SceneRecord(record);
            if (((scene.Flags ?? 0) & BeginOnQuestStartFlag) == 0 || scene.ParentQuest is not { } parent) continue;
            if (!grouped.TryGetValue(parent, out var list)) grouped[parent] = list = new List<string>();
            list.Add(env.Info(record).FormKey.ToString());
        }
        return grouped.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value);
    }

    public static SceneDef? Read(IRecordEnvironment env, string sceneKey)
    {
        if (!TryParseKey(sceneKey, out var form) || env.Winner(form) is not { } record || env.Info(record).Signature != "SCEN") return null;
        var scene = env.SceneRecord(record);
        var quest = scene.ParentQuest?.ToString() ?? "";
        var actions = new List<SceneActionDef>();
        var refusals = new List<string>();
        var hostRefusals = new List<string>();
        var notes = new List<string>();
        foreach (var action in scene.Actions)
            if (ReadAction(action, refusals, hostRefusals, notes, form.ToString(), env) is { } def) actions.Add(def);
        var phases = scene.Phases.Select((phase, index) => new ScenePhaseDef(index, phase.Name ?? "", Stage(phase.QuestStages?.Start), Stage(phase.QuestStages?.Completion), Listed(phase.StartConditions), CompletionGate(env, record, form, scene.Actions, phase.CompletionConditions, quest),
            StartRules(env, record, form, scene.Actions, phase.StartConditions, quest), phase.Flags ?? 0)).ToList();
        var condition = FormatSceneConditions(scene);
        var phaseOnly = scene.Conditions.Count == 0 && scene.Phases.All(phase => phase.CompletionConditions.Count == 0);
        var beginOnQuestStart = ((scene.Flags ?? 0) & BeginOnQuestStartFlag) != 0;
        var fragments = TryReadSceneFragments(env, record, refusals);
        return new SceneDef(sceneKey, quest, phases, actions, Stage(scene.QuestStages?.OnBegin), Stage(scene.QuestStages?.OnEnd),
            JoinOrNull(refusals), condition, JoinOrNull(hostRefusals), phaseOnly,
            beginOnQuestStart, fragments, JoinOrNull(notes), scene.Flags ?? 0,
            CompletionGate(env, record, form, scene.Actions, scene.Conditions, quest), DialogueDistance(env, record));
    }

    private static double? DialogueDistance(IRecordEnvironment env, Record record) =>
        double.TryParse(env.GetField(record, "SCEN\\DialogueDistanceOverride"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var distance) && distance > 0
            ? distance
            : null;

    private static string? JoinOrNull(List<string> items) => items.Count == 0 ? null : string.Join("; ", items);

    private static IReadOnlyList<DialogueCondition>? Listed(IReadOnlyList<DialogueCondition> conditions) => conditions.Count > 0 ? conditions : null;

    internal static IReadOnlyList<SceneCompletionCondition>? StartRules(IRecordEnvironment env, Record record, FormKey self, IReadOnlyList<SceneAction> actions,
        IReadOnlyList<DialogueCondition> conditions, string? owner = null) =>
        CompletionGate(env, record, self, actions, conditions, owner, playerSubject: true) is { } rules
            && rules.Any(rule => rule.Distance is not null || rule.Loaded || rule.Action is not null)
            ? rules : null;

    private static string? FormatSceneConditions(Scene scene)
    {
        var conditions = new List<string>();
        conditions.AddRange(scene.Conditions.Select((ctda, index) => DescribeCondition("scene start", index, ctda)));
        for (var index = 0; index < scene.Phases.Count; index++)
        {
            var phase = scene.Phases[index];
            conditions.AddRange(phase.StartConditions.Select((ctda, i) => DescribeCondition($"phase {index} start", i, ctda)));
            conditions.AddRange(phase.CompletionConditions.Select((ctda, i) => DescribeCondition($"phase {index} completion", i, ctda)));
        }
        return conditions.Count > 0 ? $"conditions are not evaluated when started directly: {string.Join("; ", conditions)}" : null;
    }

    private static SceneFragmentsDef? TryReadSceneFragments(IRecordEnvironment env, Record record, List<string> refusals)
    {
        try { return ReadSceneFragments(env, record); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            refusals.Add($"{error.Message}: {error.GetBaseException().Message}");
            return null;
        }
    }

    internal static IReadOnlyList<DialogueCondition>? StageGate(IReadOnlyList<DialogueCondition> conditions)
    {
        var stageDone = global::Radicle.Interop.ConditionFunctions.Id("GetStageDone");
        var questVariable = global::Radicle.Interop.ConditionFunctions.Id("GetVMQuestVariable");
        return conditions.Count > 0
            && (conditions.All(ctda => ctda.Function == stageDone)
                || conditions.All(ctda => ctda.Function == questVariable && ctda.Parameter2String?.StartsWith("::", StringComparison.Ordinal) == true))
            ? conditions : null;
    }

    private readonly record struct CompletionFunctions(ushort? StageDone, ushort? ActionDone, ushort? ActionPercent, ushort? Distance, ushort? Loaded);

    internal static IReadOnlyList<SceneCompletionCondition>? CompletionGate(IRecordEnvironment env, Record record, FormKey self, IReadOnlyList<SceneAction> actions,
        IReadOnlyList<DialogueCondition> conditions, string? owner = null, bool playerSubject = false)
    {
        if (conditions.Count == 0) return null;
        var fns = new CompletionFunctions(
            global::Radicle.Interop.ConditionFunctions.Id("GetStageDone"),
            global::Radicle.Interop.ConditionFunctions.Id("IsSceneActionComplete"),
            global::Radicle.Interop.ConditionFunctions.Id("GetSceneActionPercent"),
            global::Radicle.Interop.ConditionFunctions.Id("GetDistance"),
            global::Radicle.Interop.ConditionFunctions.Id("HasLoaded3D"));
        var gate = new List<SceneCompletionCondition>(conditions.Count);
        foreach (var condition in conditions)
            gate.Add(ClassifyCompletionCondition(env, record, self, actions, condition, owner, fns, playerSubject)
                with { ComparisonGlobal = ComparisonGlobalOf(env, record, condition) });
        return gate;
    }

    private static string? ComparisonGlobalOf(IRecordEnvironment env, Record record, DialogueCondition condition) =>
        (condition.FlagsByte & 0x04) != 0 ? env.ResolveFormId(record, condition.ComparisonRaw)?.ToString() : null;

    private static SceneCompletionCondition ClassifyCompletionCondition(
        IRecordEnvironment env,
        Record record,
        FormKey self,
        IReadOnlyList<SceneAction> actions,
        DialogueCondition condition,
        string? owner,
        CompletionFunctions fns,
        bool playerSubject)
    {
        if (condition.Function == fns.Distance && DistanceEnds(env, record, condition, playerSubject) is { } ends)
            return new SceneCompletionCondition(condition with { FlagsByte = (byte)(condition.FlagsByte & ~0x02) }, null, null, Distance: ends);
        if (condition.Function == fns.StageDone && env.ResolveFormId(record, unchecked((uint)condition.Param1)) is { } quest)
            return new SceneCompletionCondition(condition, quest.ToString(), null);
        if ((condition.Function == fns.ActionDone || condition.Function == fns.ActionPercent)
            && env.ResolveFormId(record, unchecked((uint)condition.Param1)) == self
            && actions.FirstOrDefault(action => action.Index == (uint)condition.Param2) is { } action)
            return new SceneCompletionCondition(condition, null, $"{env.SceneActionTypeName(action.Type)}#{action.Index}", condition.Function == fns.ActionPercent);
        if (condition.Function == fns.Loaded && (condition.FlagsByte & 0x1a) == 0)
            return ClassifyLoadedCondition(env, record, condition, owner);
        return new SceneCompletionCondition(condition, null, null, Live: true);
    }

    private static SceneCompletionCondition ClassifyLoadedCondition(IRecordEnvironment env, Record record, DialogueCondition condition, string? owner)
    {
        if (condition.RunOn == 2 && env.ResolveFormId(record, condition.Reference) is { } subject)
            return new SceneCompletionCondition(condition, null, null, Loaded: true, Reference: subject.ToString());
        if (condition.RunOn == 5 && condition.Unknown3 >= 0)
        {
            var unfillable = !string.IsNullOrEmpty(owner) && ReadAliasFillsReport(env, owner).Failures.Any(failure => failure.AliasId == condition.Unknown3
                && failure.FillType != nameof(Radicle.Interop.Native.QuestFillType.MatchingReferenceEvent));
            return new SceneCompletionCondition(condition, null, null, Loaded: true, Unfillable: unfillable);
        }
        return new SceneCompletionCondition(condition, null, null, Live: true);
    }

    private static ((string? Key, int Alias) From, (string? Key, int Alias) To)? DistanceEnds(IRecordEnvironment env, Record record, DialogueCondition condition, bool playerSubject)
    {
        (string? Key, int Alias)? Form(uint raw) => env.ResolveFormId(record, raw) is { } key ? (key.ToString(), 0) : null;
        (string? Key, int Alias)? from = (ConditionRunOn)condition.RunOn switch
        {
            ConditionRunOn.Reference => Form(condition.Reference),
            ConditionRunOn.QuestAlias => (null, condition.Unknown3),
            ConditionRunOn.Subject when playerSubject => (SceneRuntime.PlayerRefKey, 0),
            _ => null,
        };
        (string? Key, int Alias)? to = (condition.FlagsByte & 0x02) != 0 ? (null, condition.Param1) : Form(unchecked((uint)condition.Param1));
        return from is { } start && to is { } end ? (start, end) : null;
    }

    internal static string DescribeCondition(string location, int index, DialogueCondition condition) =>
        $"{location} CTDA[{index}] function={condition.Function} flags=0x{condition.FlagsByte:X2} comparison=0x{condition.ComparisonRaw:X8} param1={condition.Param1} param2={condition.Param2} runOn={condition.RunOn} reference=0x{condition.Reference:X8} unknown2={condition.Unknown2} unknown3={condition.Unknown3} param1String={condition.Parameter1String ?? "-"} param2String={condition.Parameter2String ?? "-"}";

    private static SceneFragmentsDef? ReadSceneFragments(IRecordEnvironment env, Record record)
    {
        try { return FragmentsOf(env.SceneFragments(record), raw => env.ResolveFormId(record, raw)?.ToString()); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"Failed to read scene VMAD fragments for {env.Info(record).FormKey}", error);
        }
    }

    internal static SceneFragmentsDef? FragmentsOf(SceneFragmentsResult result, VmadFormIdResolver resolveFormId)
    {
        if (result.State == global::Radicle.Interop.Native.SceneFragmentState.Unreadable)
            throw new InvalidOperationException(result.Failure ?? "the SCEN fragment section is unreadable");
        if (result.State != global::Radicle.Interop.Native.SceneFragmentState.Present) return null;
        var properties = new List<SceneFragmentProperty>();
        if (result.FragmentScript is { } script)
        {
            if (script.Stop is { } stop)
                throw new InvalidOperationException($"the SCEN fragment script {script.Name} stopped at property {stop.Property} (type {stop.PropertyType})");
            foreach (var property in script.Properties)
            {
                if (property.Type == 0) continue;
                if (InfoVmad.Property(property, script.Unsupported, resolveFormId, out var shape) is { } failure) throw new InvalidOperationException(failure);
                properties.Add(new SceneFragmentProperty(shape, AliasOf(property), AliasElementsOf(property, resolveFormId)));
            }
        }
        var onBegin = result.OnBegin is { } begin ? new SceneFragmentCall(begin.Script, begin.Function) : null;
        var onEnd = result.OnEnd is { } end ? new SceneFragmentCall(end.Script, end.Function) : null;
        var phases = result.Phases.Select(phase => new ScenePhaseFragmentDef((int)phase.PhaseIndex, phase.OnEnd, phase.Script, phase.Function)).ToList();
        if (onBegin is null && onEnd is null && phases.Count == 0 && string.IsNullOrEmpty(result.ScriptName)) return null;
        return new SceneFragmentsDef(string.IsNullOrEmpty(result.ScriptName) ? null : result.ScriptName, properties, onBegin, onEnd, phases);
    }

    private static short? AliasOf(VmadPropertyInfo property) =>
        property.Type == 1 && property.Value.Alias != -1 ? property.Value.Alias : null;

    private static IReadOnlyList<(string? ObjectKey, short Alias)>? AliasElementsOf(VmadPropertyInfo property, VmadFormIdResolver resolveFormId)
    {
        if (property.Type != 11 || property.Elements.Count == 0 || property.Elements.Count != (int)property.DeclaredElementCount
            || property.Elements.Any(element => element.Value.Alias == -1)) return null;
        var aliases = new List<(string? ObjectKey, short Alias)>(property.Elements.Count);
        foreach (var element in property.Elements)
            aliases.Add((element.Value.ObjectFormId == 0 ? null : resolveFormId(element.Value.ObjectFormId), element.Value.Alias));
        return aliases;
    }

    private readonly record struct ActionTargetInfo(string? Target, string? Sound, List<SceneStartEntryDef>? Entries, double Seconds, int? TimerStage, (double, double)? Loop);

    internal static SceneActionDef? ReadAction(SceneAction action, List<string> refusals, List<string>? hostRefusals = null, List<string>? notes = null, string? self = null, IRecordEnvironment? env = null)
    {
        hostRefusals ??= new List<string>();
        notes ??= new List<string>();
        var typeName = env?.SceneActionTypeName(action.Type) ?? ((SceneActionType)action.Type).ToString().ToLowerInvariant();
        var name = $"{typeName}#{action.Index}";
        var kind = ClassifyActionKind(action.Type);
        if (kind is null)
        {
            notes.Add($"action {name} has an unsupported type {action.Type} and was skipped");
            return null;
        }
        var flags = action.Flags ?? 0;
        var looping = (flags & LoopingFlag) != 0;
        var ignore = (flags & IgnoreForCompletionFlag) != 0 || looping;
        var start = (int)(action.StartPhase ?? 0);
        var end = (int)(action.EndPhase ?? action.StartPhase ?? 0);
        if (kind == SceneActionKind.PlayerDialogue)
        {
            hostRefusals.Add($"action {name} is a player dialogue action, which only the dialogue menu runs");
            return new SceneActionDef(name, kind.Value, action.ActorAlias ?? -1, start, end, true, null, 0);
        }
        if (action.Type == ActionNpcResponse)
            return ReadNpcResponseAction(action, name, flags, start, end, ignore, notes);
        var resolved = ResolveActionTarget(action, kind.Value, name, start, looping, self, refusals);
        if (kind != SceneActionKind.Timer && resolved.Target is null && resolved.Sound is null)
        {
            refusals.Add($"action {name} has no resolvable target");
            return null;
        }
        if (action.Target is PackageActionTarget { Packages.Count: > 1 })
            notes.Add($"action {name} has multiple packages; only the first can run");
        if (kind == SceneActionKind.Package && !ignore && end != start)
            hostRefusals.Add($"package action {name} spans phases without ignoring completion, and only the dialogue menu decides when its phases end");
        return new SceneActionDef(name, kind.Value, action.ActorAlias ?? -1, start, end, ignore, resolved.Target, resolved.Seconds, resolved.TimerStage, resolved.Sound, resolved.Entries, Loop: resolved.Loop);
    }

    private static SceneActionKind? ClassifyActionKind(ushort actionType) => actionType switch
    {
        ActionDialogue or ActionNpcResponse => SceneActionKind.Dialogue,
        ActionPackage => SceneActionKind.Package,
        ActionTimer => SceneActionKind.Timer,
        ActionPlayerDialogue => SceneActionKind.PlayerDialogue,
        ActionStartScene => SceneActionKind.StartScene,
        ActionRadio => SceneActionKind.Radio,
        _ => null,
    };

    private static SceneActionDef? ReadNpcResponseAction(SceneAction action, string name, uint flags, int start, int end, bool ignore, List<string> notes)
    {
        var links = (action.Target as NpcResponseActionTarget)?.PlayerResponses;
        var replies = new[] { links?.Positive, links?.Negative, links?.Neutral, links?.Question }
            .Select((topic, tone) => (flags & (uint)ReplyBySubtype[tone]) == 0 ? topic?.ToString() : null).ToList();
        if (ReplyBySubtype.Any(flag => (flags & (uint)flag) != 0))
            notes.Add($"action {name} picks a reply by dialogue subtype, which is not run");
        if (replies.All(topic => topic is null))
        {
            notes.Add($"action {name} has no reply topic and was skipped");
            return null;
        }
        return new SceneActionDef(name, SceneActionKind.Dialogue, action.ActorAlias ?? -1, start, end, ignore, null, 0, Replies: replies);
    }

    private static ActionTargetInfo ResolveActionTarget(SceneAction action, SceneActionKind kind, string name, int start, bool looping, string? self, List<string> refusals)
    {
        if (kind == SceneActionKind.Timer)
        {
            var timer = action.Target as TimerActionTarget;
            return new ActionTargetInfo(null, null, null, timer?.MaxSeconds ?? 0.0, timer is null ? null : Stage(timer.QuestStage), null);
        }
        if (action.Target is DialogueActionTarget dialogue)
        {
            (double, double)? loop = looping ? (dialogue.LoopingMinSeconds ?? 1, dialogue.LoopingMaxSeconds ?? 10) : null;
            return new ActionTargetInfo(dialogue.Topic?.ToString(), null, null, 0.0, null, loop);
        }
        if (action.Target is RadioActionTarget radio)
        {
            var topic = radio.Topic?.ToString();
            return new ActionTargetInfo(topic, topic is null ? radio.Sound?.ToString() : null, null, radio.LoopingMaxSeconds ?? 0, null, null);
        }
        if (action.Target is StartSceneActionTarget startScene)
            return ResolveStartSceneTarget(startScene, name, start, self, refusals);
        if (action.Target is PackageActionTarget { Packages.Count: > 0 } package)
            return new ActionTargetInfo(package.Packages[0].ToString(), null, null, 0.0, null, null);
        return default;
    }

    private static ActionTargetInfo ResolveStartSceneTarget(StartSceneActionTarget startScene, string name, int start, string? self, List<string> refusals)
    {
        bool Supported(SceneStartSceneEntry entry) => entry.Scene is not null
            && (entry.PhaseIndex == 0 || entry.PhaseIndex > start && string.Equals($"{entry.Scene}", self, StringComparison.OrdinalIgnoreCase));
        if (startScene.Entries.Count > 0 && startScene.Entries.All(Supported))
        {
            var all = startScene.Entries.Select(entry => new SceneStartEntryDef($"{entry.Scene}", entry.Conditions, entry.PhaseIndex)).ToList();
            var entries = all.Count > 1 || all[0].Conditions.Count > 0 || all[0].Phase > 0 ? all : null;
            return new ActionTargetInfo(all[0].Scene, null, entries, 0.0, null, null);
        }
        refusals.Add($"action {name} has nonzero-phase or unresolvable scene entries");
        return default;
    }

    public static IReadOnlyList<AliasFillDef> ReadAliasFills(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasFills(env, questKey);

    public static IReadOnlyList<string> EmptyReferenceAliases(IRecordEnvironment env, string questKey, QuestAliasResolver resolver) =>
        RadicleSceneAliasReader.EmptyReferenceAliases(env, questKey, resolver);

    public static IReadOnlyList<AliasLinks> ReadAliasLinks(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasLinks(env, questKey);

    public static IReadOnlyList<AliasCreateDef> ReadAliasCreates(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasCreates(env, questKey);

    public static IReadOnlyList<CollectionFillDef> ReadCollectionFills(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadCollectionFills(env, questKey);

    public static IReadOnlyList<string>? CollectionMembers(IRecordEnvironment env, CollectionFillDef fill) =>
        CollectionAliasFills.Members(env, fill);

    public static IReadOnlyList<string>? RefTypeMembers(IRecordEnvironment env, CollectionFillDef fill, string location) =>
        CollectionAliasFills.OfRefType(env, fill, location);

    public static AliasFillReport ReadAliasFillsReport(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasFillsReport(env, questKey);

    public static IReadOnlyDictionary<int, string> ReadEventFills(IRecordEnvironment env, string questKey, StoryEventData data, QuestConditionContext context) =>
        RadicleSceneAliasReader.ReadEventFills(env, questKey, data, context);

    public static IReadOnlyList<RequiredAlias>? ReadRequiredAliases(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadRequiredAliases(env, questKey);

    public static bool TryReadLocationAlias(IRecordEnvironment env, string questKey, int aliasId, out string? location)
    {
        var read = RadicleSceneAliasReader.TryReadLocationAlias(env, questKey, aliasId, out var found);
        location = found?.ToString();
        return read;
    }

    public static FormKey? FindLocationRefTypeTarget(IRecordEnvironment env, FormKey locationKey, FormKey refTypeKey) =>
        RadicleSceneAliasReader.FindLocationRefTypeTarget(env, locationKey, refTypeKey);

    public static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(IRecordEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasDisplayNames(env, questKey);

    private static int? Stage(short? stage) => stage is >= 0 ? stage : null;
}
}

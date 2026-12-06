namespace OpenCommonwealth.Services.Papyrus.Scenes
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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
    private static readonly ConditionalWeakTable<RadicleEnvironment, Dictionary<FormKey, IReadOnlyList<string>>> s_questStartScenes = new();

    public static bool TryParseKey(string key, out FormKey form) => FormKeyComparer.TryParseKey(key, out form);

    public static IReadOnlyList<string> ReadBeginOnQuestStartScenes(RadicleEnvironment env, string questKey)
    {
        if (!TryParseKey(questKey, out var questForm)) return Array.Empty<string>();
        var map = s_questStartScenes.GetValue(env, BuildQuestStartSceneMap);
        return map.TryGetValue(questForm, out var scenes) ? scenes : Array.Empty<string>();
    }

    private static Dictionary<FormKey, IReadOnlyList<string>> BuildQuestStartSceneMap(RadicleEnvironment env)
    {
        var grouped = new Dictionary<FormKey, List<string>>();
        foreach (var record in env.LiveWinnersOf("SCEN"))
        {
            var scene = env.Scene(record);
            if (((scene.Flags ?? 0) & BeginOnQuestStartFlag) == 0 || scene.ParentQuest is not { } parent) continue;
            if (!grouped.TryGetValue(parent, out var list)) grouped[parent] = list = new List<string>();
            list.Add(env.Info(record).FormKey.ToString());
        }
        return grouped.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value);
    }

    public static SceneDef? Read(RadicleEnvironment env, string sceneKey)
    {
        if (!TryParseKey(sceneKey, out var form) || env.Winner(form) is not { } record || env.Info(record).Signature != "SCEN") return null;
        var scene = env.Scene(record);
        var quest = scene.ParentQuest?.ToString() ?? "";
        var actions = new List<SceneActionDef>();
        var refusals = new List<string>();
        var hostRefusals = new List<string>();
        var notes = new List<string>();
        foreach (var action in scene.Actions)
            if (ReadAction(action, refusals, hostRefusals, notes) is { } def) actions.Add(def);
        var phases = scene.Phases.Select((phase, index) => new ScenePhaseDef(index, phase.Name ?? "", Stage(phase.QuestStages?.Start), Stage(phase.QuestStages?.Completion))).ToList();
        string? condition = null;
        var conditions = new List<string>();
        conditions.AddRange(scene.Conditions.Select((ctda, index) => DescribeCondition("scene start", index, ctda)));
        foreach (var (phase, index) in scene.Phases.Select((phase, index) => (phase, index)))
        {
            conditions.AddRange(phase.StartConditions.Select((ctda, i) => DescribeCondition($"phase {index} start", i, ctda)));
            conditions.AddRange(phase.CompletionConditions.Select((ctda, i) => DescribeCondition($"phase {index} completion", i, ctda)));
        }
        if (conditions.Count > 0) condition = $"conditions are not evaluated when started directly: {string.Join("; ", conditions)}";
        var phaseOnly = scene.Conditions.Count == 0 && scene.Phases.All(phase => phase.CompletionConditions.Count == 0);
        var beginOnQuestStart = ((scene.Flags ?? 0) & BeginOnQuestStartFlag) != 0;
        SceneFragmentsDef? fragments = null;
        try { fragments = ReadSceneFragments(env, record); }
        catch (Exception error) when (error is not OutOfMemoryException) { refusals.Add($"{error.Message}: {error.GetBaseException().Message}"); }
        return new SceneDef(sceneKey, quest, phases, actions, Stage(scene.QuestStages?.OnBegin), Stage(scene.QuestStages?.OnEnd),
            refusals.Count == 0 ? null : string.Join("; ", refusals), condition, hostRefusals.Count == 0 ? null : string.Join("; ", hostRefusals), phaseOnly,
            beginOnQuestStart, fragments, notes.Count == 0 ? null : string.Join("; ", notes));
    }

    internal static string DescribeCondition(string location, int index, DialogueCondition condition) =>
        $"{location} CTDA[{index}] function={condition.Function} flags=0x{condition.FlagsByte:X2} comparison=0x{condition.ComparisonRaw:X8} param1={condition.Param1} param2={condition.Param2} runOn={condition.RunOn} reference=0x{condition.Reference:X8} unknown2={condition.Unknown2} unknown3={condition.Unknown3} param1String={condition.Parameter1String ?? "-"} param2String={condition.Parameter2String ?? "-"}";

    private static SceneFragmentsDef? ReadSceneFragments(RadicleEnvironment env, Record record)
    {
        try
        {
            var payload = env.ReadPayload(record);
            foreach (var sub in payload.Subrecords)
            {
                if (sub.Signature == "VMAD")
                    return ReadVmadFragments(sub.Bytes, raw => env.ResolveFormId(record, raw)?.ToString());
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"Failed to read scene VMAD fragments for {env.Info(record).FormKey}", error);
        }
        return null;
    }

    internal static SceneFragmentsDef? ReadVmadFragments(byte[] vmad, VmadFormIdResolver resolveFormId) =>
        SceneVmadReader.Read(vmad, resolveFormId);

    internal static SceneActionDef? ReadAction(SceneAction action, List<string> refusals, List<string>? hostRefusals = null, List<string>? notes = null)
    {
        hostRefusals ??= new List<string>();
        notes ??= new List<string>();
        var typeName = RadicleEnvironment.SceneActionTypeName(action.Type);
        var name = $"{typeName}#{action.Index}";
        var flags = action.Flags ?? 0;
        var kind = action.Type switch { ActionDialogue => SceneActionKind.Dialogue, ActionPackage => SceneActionKind.Package, ActionTimer => SceneActionKind.Timer, ActionPlayerDialogue => SceneActionKind.PlayerDialogue, ActionStartScene => SceneActionKind.StartScene, ActionRadio => SceneActionKind.Radio, _ => (SceneActionKind?)null };
        if (kind is null)
        {
            notes.Add($"action {name} has an unsupported type {action.Type} and was skipped");
            return null;
        }
        var looping = (flags & LoopingFlag) != 0;
        var ignore = (flags & IgnoreForCompletionFlag) != 0 || looping;
        var start = (int)(action.StartPhase ?? 0);
        var end = (int)(action.EndPhase ?? action.StartPhase ?? 0);
        if (kind == SceneActionKind.PlayerDialogue)
        {
            hostRefusals.Add($"action {name} is a player dialogue action, which only the dialogue menu runs");
            return new SceneActionDef(name, kind.Value, action.ActorAlias ?? -1, start, end, true, null, 0);
        }
        string? target = null;
        string? sound = null;
        List<SceneStartEntryDef>? entries = null;
        var seconds = 0.0;
        int? timerStage = null;
        if (kind == SceneActionKind.Timer)
        {
            if (action.Target is TimerActionTarget timer)
            {
                if (timer.MaxSeconds is { } max) seconds = max;
                timerStage = Stage(timer.QuestStage);
            }
        }
        else if (action.Target is DialogueActionTarget dialogue)
            target = dialogue.Topic?.ToString();
        else if (action.Target is RadioActionTarget radio)
        {
            target = radio.Topic?.ToString();
            seconds = radio.LoopingMaxSeconds ?? 0;
            if (target is null) sound = radio.Sound?.ToString();
        }
        else if (action.Target is StartSceneActionTarget startScene)
        {
            if (startScene.Entries.Count > 0 && startScene.Entries.All(entry => entry.Scene is not null && entry.PhaseIndex == 0))
            {
                var all = startScene.Entries.Select(entry => new SceneStartEntryDef($"{entry.Scene}", entry.Conditions)).ToList();
                target = all[0].Scene;
                if (all.Count > 1 || all[0].Conditions.Count > 0) entries = all;
            }
            else
                refusals.Add($"action {name} has nonzero-phase or unresolvable scene entries");
        }
        else if (action.Target is PackageActionTarget { Packages.Count: > 0 } package)
            target = package.Packages[0].ToString();
        if (kind != SceneActionKind.Timer && target is null && sound is null)
        {
            refusals.Add($"action {name} has no resolvable target");
            return null;
        }
        if (action.Target is PackageActionTarget { Packages.Count: > 1 })
            notes.Add($"action {name} has multiple packages; only the first can run");
        if (kind == SceneActionKind.Package && !ignore)
        {
            if (end == start) ignore = true;
            else hostRefusals.Add($"package action {name} spans phases without ignoring completion, and only the dialogue menu decides when its phases end");
        }
        return new SceneActionDef(name, kind.Value, action.ActorAlias ?? -1, start, end, ignore, target, seconds, timerStage, sound, entries);
    }

    public static IReadOnlyList<AliasFillDef> ReadAliasFills(RadicleEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasFills(env, questKey);

    public static IReadOnlyList<string> EmptyReferenceAliases(RadicleEnvironment env, string questKey, QuestAliasResolver resolver) =>
        RadicleSceneAliasReader.EmptyReferenceAliases(env, questKey, resolver);

    public static AliasFillReport ReadAliasFillsReport(RadicleEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasFillsReport(env, questKey);

    public static bool TryReadLocationAlias(RadicleEnvironment env, string questKey, int aliasId, out string? location)
    {
        var read = RadicleSceneAliasReader.TryReadLocationAlias(env, questKey, aliasId, out var found);
        location = found?.ToString();
        return read;
    }

    public static FormKey? FindLocationRefTypeTarget(RadicleEnvironment env, FormKey locationKey, FormKey refTypeKey) =>
        RadicleSceneAliasReader.FindLocationRefTypeTarget(env, locationKey, refTypeKey);

    public static IReadOnlyDictionary<int, FormKey> ReadAliasDisplayNames(RadicleEnvironment env, string questKey) =>
        RadicleSceneAliasReader.ReadAliasDisplayNames(env, questKey);

    private static int? Stage(short? stage) => stage is >= 0 ? stage : null;
}
}

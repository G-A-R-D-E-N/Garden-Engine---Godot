using OpenCommonwealth.Services.Papyrus.Records;
namespace OpenCw.Papyrus.Tests
{
using System.Globalization;
using OpenCommonwealth;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vmad;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;
using DialogueCondition = Radicle.Interop.DialogueCondition;
using FormKey = Radicle.Interop.FormKey;
using RadicleEnvironment = Radicle.Interop.RadicleEnvironment;
using Record = Radicle.Interop.Record;

internal sealed class HeadlessSceneWorld(RadicleEnvironment env, GameSession session, QuestAliasResolver aliases, Action<string> log) : ISceneWorld
{
    private const string Player = HeadlessGameRunner.PlayerRef, PlayerBase = "000007:Fallout4.esm";
    private const double LineSeconds = 2;
    private static readonly FormKey PlayerRef = Mq101ProofRealTests.Parse(Player)!.Value;
    private readonly List<(double Due, SpeechCompletion Done, Action Finished)> _lines = new();
    private readonly LiveStateStore _store = new() { Quests = SessionQuestState.From(session) };
    private double _now;

    public Action<string, string?>? StartScene { get; set; }

    public int Packages { get; private set; }

    public int Unevaluable { get; private set; }

    public void Tick(double now)
    {
        _now = now;
        foreach (var line in _lines.Where(line => line.Due <= now).ToList())
        {
            _lines.Remove(line);
            line.Finished();
            line.Done.Complete();
        }
    }

    public string? ResolveActor(string quest, int alias) => aliases.Resolve(quest, alias);

    public SpeechResult Speak(string context, string topic, string? actor) => SpeakTopic(context, topic, actor);

    public SpeechCompletion? AskPlayer(string scene, int phase, string? actor)
    {
        log($"player reply auto-chosen in {scene} phase {phase}: choice 0 (choice lines are not spoken headless)");
        var done = new SpeechCompletion { Choice = 0 };
        done.Complete();
        return done;
    }

    public SpeechResult PlaySound(string context, string sound) => new(SpeechStatus.Spoken, 0, "headless: sound counted as played");

    public bool StartConditionsHold(string scene, IReadOnlyList<DialogueCondition> conditions)
    {
        if (conditions.Count == 0) return true;
        if (Mq101ProofRealTests.Parse(scene) is not { } key || env.Winner(key) is not { } record) return false;
        return Holds($"scene {scene} start", Conditions(record, conditions), null, null, env.Scene(record).ParentQuest) != false;
    }

    public void StopSpeech(string context, string actor) { }

    public PackageResult BeginPackage(string context, string package, string? actor)
    {
        Packages++;
        return new PackageResult(true, "headless: package settled at once");
    }

    public void EndPackage(string package, string? actor, object? invocation) { }

    public bool SetStage(string quest, int stage) => session.QuestStages.Apply(quest, QuestNative.SetStage, stage);

    public bool? StageDone(string quest, int stage) => session.QuestStages.StageDone(quest, stage);

    public IReadOnlyList<OpenCommonwealth.Services.Conditions.CtdaInput>? ConditionInputs(string scene, IReadOnlyList<DialogueCondition> conditions)
    {
        if (Mq101ProofRealTests.Parse(scene) is not { } key || env.Winner(key) is not { } record) return null;
        var rows = Conditions(record, conditions);
        if (rows.Count == 0) return Array.Empty<OpenCommonwealth.Services.Conditions.CtdaInput>();
        var parent = env.Scene(record).ParentQuest;
        var player = new ActorFacts(Mq101ProofRealTests.Parse(PlayerBase), null, null, null, null, false, Sex: 0, Ref: PlayerRef);
        var source = new DialogueSource(new ActorFacts(null, null, null, null, null, false), 12.0, () => player, PlayerRef,
            global => Mq101ProofRealTests.GlobalValue(env, global), NpcRef: null, Quest: parent, PlayerSex: () => 0,
            Alias: parent is { } owner ? alias => AliasFacts(owner, alias) : null);
        var values = DialogueConditionValues.Values(RecordEnvironmentAdapter.Of(env), _store, rows, false, source).ToArray();
        for (int i = 0; i < values.Length; i++)
            if (conditions[i].RunOn == (uint)ConditionRunOn.Target) values[i] = OpenCommonwealth.Services.Papyrus.RadicleCtdaAdapter.Unknown;
        FillVmVariables(record, conditions, values);
        return values.Select(RadicleCtdaAdapter.ToInput).ToList();
    }

    private void FillVmVariables(Record record, IReadOnlyList<DialogueCondition> conditions, Radicle.Interop.ConditionInput[] values)
    {
        if (session.Host is not OpenCommonwealth.Services.Papyrus.Host.RadicleScriptHost host) return;
        var rows = conditions.Select(row => ConditionFunctions.ToRadicle(row)).ToArray();
        var rules = rows.Select(row => new Radicle.Interop.ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        for (int i = 0; i < rows.Length && i < values.Length; i++)
        {
            if (values[i].Known || rows[i].Function != ConditionFunctions.GetVMQuestVariable) continue;
            var typed = env.ConditionParameters(record, [rows[i]]);
            if (typed.Count == 0 || ConditionFunctions.FormOf(typed[0].Param1) is not { } questForm) continue;
            var rawName = rows[i].Parameter2String;
            if (string.IsNullOrWhiteSpace(rawName) || VmQuestValue(host, questForm, rawName) is not { } value) continue;
            values[i] = RadicleCtdaAdapter.Input(rules[i], value, () => (rules[i].FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 ? ComparisonGlobal(typed[0]) : null);
        }
    }

    private double? ComparisonGlobal(RadicleTypedCondition typed) =>
        ConditionFunctions.FormOf(typed.Comparison) is { } global ? Mq101ProofRealTests.GlobalValue(env, global) : null;

    private static double? VmQuestValue(OpenCommonwealth.Services.Papyrus.Host.RadicleScriptHost host, FormKey questForm, string rawName)
    {
        var propName = NormalizeVmVariableName(rawName);
        foreach (var instance in host.Instances)
        {
            if (instance.Owner is not { Kind: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerKind.Form } owner) continue;
            if (!RadicleSceneSource.TryParseKey(owner.BaseFormKey, out var ownerForm) || ownerForm != questForm) continue;
            if (host.TryReadScalarProperty(instance, propName, out var val)
                || (!string.Equals(propName, rawName, StringComparison.OrdinalIgnoreCase) && host.TryReadScalarProperty(instance, rawName, out val)))
                return val switch { int iv => iv, float fv => fv, double dv => dv, bool bv => bv ? 1.0 : 0.0, _ => null };
        }
        return null;
    }

    private static string NormalizeVmVariableName(string rawName)
    {
        var s = rawName.Trim();
        if (s.StartsWith("::", StringComparison.Ordinal)) s = s[2..];
        if (s.EndsWith("_var", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s;
    }

    private ActorFacts? AliasFacts(FormKey quest, int alias)
    {
        var reference = aliases.Resolve(RecordKey.Format(quest), alias);
        return reference is null ? null : new ActorFacts(null, null, null, null, null, false, Ref: Mq101ProofRealTests.Parse(reference));
    }

    public string SpeakInfo(string info, string quest)
    {
        if (Mq101ProofRealTests.Parse(info) is not { } key || env.Winner(key) is not { } record) return $"INFO {info} has no record";
        return Say("stand-in", record, Mq101ProofRealTests.Parse(quest), null).Detail;
    }

    private SpeechResult SpeakTopic(string context, string topic, string? actor)
    {
        if (Mq101ProofRealTests.Parse(topic) is not { } key || env.Winner(key) is not { } record)
            return new SpeechResult(SpeechStatus.NoLine, 0, $"topic {topic} has no record");
        var quest = env.DialogueTopic(record).Quest;
        var npcRef = actor is null ? null : Mq101ProofRealTests.Parse(actor);
        var npc = BaseOf(npcRef);
        Record? fallback = null;
        foreach (var info in env.TopicChildren(record))
        {
            var holds = Holds($"line {RecordKey.Format(env.Info(info).FormKey)}", Conditions(info, env.DialogueInfo(info).Conditions), npc, npcRef, quest);
            if (holds == true) return Say(context, info, quest, actor);
            if (holds is null) fallback ??= info;
        }
        return fallback is { } picked ? Say(context, picked, quest, actor)
            : new SpeechResult(SpeechStatus.NoLine, 0, $"topic {topic}: no INFO's conditions hold");
    }

    private SpeechResult Say(string context, Record info, FormKey? quest, string? speaker)
    {
        var infoKey = RecordKey.Format(env.Info(info).FormKey);
        var decoded = env.DialogueInfo(info);
        var result = env.DialogueInfoResult(info);
        var parse = InfoVmad.Of(result, raw => env.ResolveFormId(info, raw) is { } resolved ? RecordKey.Format(resolved) : null);
        var questKey = quest is { } owner ? RecordKey.Format(owner) : null;
        var startScene = decoded.StartScene is { } target ? RecordKey.Format(target) : null;
        var phase = result.StartScenePhase is { Length: > 0 } name ? name : null;
        var finished = SceneLineEffects.Begin(session.QuestStages, questKey, result.OnBeginStage, result.OnEndStage, parse,
            row => session.RunInfoFragment(infoKey, parse, row, speaker, questKey),
            startScene is null ? null : () => StartScene?.Invoke(startScene, phase),
            ((decoded.Flags ?? 0) & 0x1) != 0,
            warning => log($"line {infoKey}: {warning}"));
        log($"line {infoKey} in {context} by {speaker ?? "nobody"}");
        var done = new SpeechCompletion();
        _lines.Add((_now + LineSeconds, done, finished));
        return new SpeechResult(SpeechStatus.Spoken, LineSeconds, "headless line " + infoKey, done);
    }

    private IReadOnlyList<InfoCondition> Conditions(Record record, IReadOnlyList<DialogueCondition> rows) => rows.Count == 0
        ? Array.Empty<InfoCondition>()
        : env.ConditionParameters(record, rows.Select(row => ConditionFunctions.ToRadicle(row)).ToArray())
            .Select((typed, i) => DialogueRules.ConditionFrom(rows[i], typed, _ => null, record)).ToList();

    private bool? Holds(string what, IReadOnlyList<InfoCondition> rows, FormKey? npc, FormKey? npcRef, FormKey? quest)
    {
        var player = new ActorFacts(Mq101ProofRealTests.Parse(PlayerBase), null, null, null, null, false, Sex: 0, Ref: PlayerRef);
        var source = new DialogueSource(new ActorFacts(npc, null, null, null, null, false), 12.0, () => player, PlayerRef,
            global => Mq101ProofRealTests.GlobalValue(env, global), NpcRef: npcRef, Quest: quest, PlayerSex: () => 0);
        var (eligible, unevaluable) = DialogueConditionValues.Verdict(RecordEnvironmentAdapter.Of(env), _store, rows, false, source);
        if (unevaluable is not { } function) return eligible;
        Unevaluable++;
        var named = global::Radicle.Interop.ConditionFunctions.Info(function)?.Name ?? function.ToString(CultureInfo.InvariantCulture);
        log($"UNEVALUABLE {what}: condition {named} (assumed true)");
        return null;
    }

    private FormKey? BaseOf(FormKey? reference)
    {
        try { return reference is { } key && env.Winner(key) is { } record ? env.PlacedReference(record).Base : null; }
        catch (RadicleException) { return null; }
    }
}
}

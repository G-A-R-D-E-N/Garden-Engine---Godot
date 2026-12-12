using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;
using ActorFactions = OpenCommonwealth.Services.Ui.Character.ActorFactions;

namespace OpenCommonwealth;

public sealed class RadiclePackageSource : IPackageSource
{
    public static readonly RadiclePackageSource Instance = new();

    private sealed class PackageSourceRecord
    {
        internal PackageSourceRecord(FormKey key, Record record, Package data)
        {
            Key = key;
            Record = record;
            Data = data;
        }

        public FormKey Key { get; }
        public Record Record { get; }
        public Package Data { get; }
    }

    private sealed class PackageCandidate
    {
        internal PackageCandidate(PackageCandidateInput input, RadicleCondition[] rows, FormKey[] globals)
        {
            Input = input;
            Rows = rows;
            Globals = globals;
        }

        public PackageCandidateInput Input { get; }
        public RadicleCondition[] Rows { get; }
        public FormKey[] Globals { get; }
    }

    private sealed class PackageProcedureBundle
    {
        internal PackageProcedureBundle(PackageProcedureTree tree, string procedure)
        {
            Tree = tree;
            Procedure = procedure;
        }

        public PackageProcedureTree Tree { get; }
        public string Procedure { get; }
    }

    private sealed class PackageEntry
    {
        internal PackageEntry(PackageSourceRecord source, PackageProcedureBundle procedure, PackageCandidate candidate)
        {
            Source = source;
            ProcedureBundle = procedure;
            Candidate = candidate;
        }

        public PackageSourceRecord Source { get; }
        public PackageProcedureBundle ProcedureBundle { get; }
        public PackageCandidate Candidate { get; }
        public FormKey Key => Source.Key;
        public Record PackRecord => Source.Record;
        public Package PackData => Source.Data;
        public PackageCandidateInput Input => Candidate.Input;
        public PackageProcedureTree ProcTree => ProcedureBundle.Tree;
        public string Procedure => ProcedureBundle.Procedure;
        public RadicleCondition[] CondRows => Candidate.Rows;
        public FormKey[] Globals => Candidate.Globals;
    }

    private static readonly Dictionary<FormKey, PackageEntry?> Entries = new();
    private static readonly Dictionary<FormKey, List<PackageEntry>> EntriesByNpc = new();
    private static readonly Dictionary<(FormKey Quest, int Alias), IReadOnlyList<FormKey>> AliasPackages = new();
    private static readonly HashSet<string> Noted = new();
    private static readonly LoadSession.EnvStamp EnvStamp = new();

    public ActivePackage? Active(ActorIdentity actor, GameClock clock) => Active(actor, clock, null);

    public ActivePackage? Active(ActorIdentity actor, GameClock clock, string? excludedPackageId)
    {
        if (!GameLoader.HasLoadOrder) return null;
        RadicleEnvironment env;
        try { env = GameLoader.Records.Environment; }
        catch (InvalidOperationException e) when (e is not RadicleException) { return null; }
        if (!GameLoader.TryParseKey(actor.Node.GetMeta(NpcPuppetMeta.ResolvedMeta, actor.BaseKey).AsString(), out var npc)) return null;
        var runtime = GodotObject.IsInstanceValid(actor.Node) ? ScriptRuntimeAccess.Of(actor.Node) : null;
        return LoadSession.TryRead(env, () => SelectActive(env, runtime, actor, npc, clock, excludedPackageId), out var active) ? active : null;
    }

    public ActivePackage? Forced(string package, string actor)
    {
        if (!GameLoader.HasLoadOrder || !GameLoader.TryParseKey(package, out var key)) return null;
        RadicleEnvironment env;
        try { env = GameLoader.Records.Environment; }
        catch (InvalidOperationException e) when (e is not RadicleException) { return null; }
        return LoadSession.TryRead(env, () =>
        {
            Refresh(env);
            if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(env, key);
            if (entry is null) return null;
            var node = ActorRegistry.Find(actor)?.Node;
            var runtime = node is not null && GodotObject.IsInstanceValid(node) ? ScriptRuntimeAccess.Of(node) : null;
            RuleVerdict Evaluate(IReadOnlyList<BehaviorCondition> conditions) => EvaluateNode(env, runtime, entry, actor, conditions);
            return ResolveGuarded(entry, PackageTreeConditions.SelectLeaf(entry.ProcTree, forced: true, Evaluate).Leaf, Evaluate);
        }, out var active) ? active : null;
    }

    private static void Refresh(RadicleEnvironment env)
    {
        if (!EnvStamp.Changed(env)) return;
        Entries.Clear();
        EntriesByNpc.Clear();
        AliasPackages.Clear();
        Noted.Clear();
    }

    private static ActivePackage? SelectActive(RadicleEnvironment env, IScriptRuntime? runtime, ActorIdentity actor, FormKey npc, GameClock clock, string? excludedPackageId)
    {
        Refresh(env);
        var all = CandidatesWithAliases(env, runtime, actor.RefKey, npc);
        var list = all.Where(e => excludedPackageId is null || !string.Equals(e.Key.ToString(), excludedPackageId, StringComparison.Ordinal)).ToList();
        if (list.Count == 0)
        {
            Note($"{actor.RefKey}|empty", () => $"{actor.RefKey}: no package candidates for {npc} (empty or unreadable AI package list); nothing selected.");
            return null;
        }
        Prime(env, actor, npc, clock);
        var inputs = list.Select(e => WithValues(env, runtime, e, actor.RefKey)).ToArray();
        var choice = RadicleCtdaAdapter.SelectPackage(inputs, PackageRecordMap.ClockOf(clock));
        var outcomes = string.Join(", ", Enumerable.Range(0, list.Count).Select(i => $"{list[i].Key}={choice.Reasons[i]}"));
        Note($"{actor.RefKey}|outcomes|{choice.State}|{outcomes}", () => $"{actor.RefKey}: condition outcome {choice.State}: {outcomes}.");
        if (choice.State == SelectionState.Undecided)
        {
            NoteUndecided(actor, list[choice.BlockingIndex], inputs[choice.BlockingIndex], choice.Reasons[choice.BlockingIndex]);
            return null;
        }
        if (choice.State != SelectionState.Selected)
        {
            Note($"{actor.RefKey}|state|{choice.State}", () => $"{actor.RefKey}: selection state {choice.State} among {list.Count} candidate(s); nothing selected.");
            return null;
        }
        var entry = list[choice.SelectedIndex];
        return ResolveForActor(env, runtime, entry, actor.RefKey);
    }

    private static List<PackageEntry> CandidatesWithAliases(RadicleEnvironment env, IScriptRuntime? runtime, string actorRefKey, FormKey npc)
    {
        var baseList = CandidatesOf(env, npc, new RadicleRecordReader(GameLoader.Records));
        if (runtime?.QuestAliases is not { } aliases) return baseList;
        var quests = LiveStateStore.PinnedQuests ?? EngineLiveState.Store.Quests;
        List<PackageEntry>? combined = null;
        HashSet<FormKey>? seen = null;
        foreach (var (questKey, aliasId) in aliases.ActiveSlotsFor(actorRefKey))
        {
            if (!GameLoader.TryParseKey(questKey, out var questForm)) continue;
            if (quests is not null && quests.StateOf(questForm) != QuestState.Running) continue;
            var aliasKeys = AliasPackagesOf(env, questForm, aliasId);
            if (aliasKeys.Count == 0) continue;
            combined ??= new List<PackageEntry>();
            seen ??= new HashSet<FormKey>();
            foreach (var pkgKey in aliasKeys)
            {
                if (!seen.Add(pkgKey)) continue;
                Add(env, combined, pkgKey);
            }
        }
        if (combined is null) return baseList;
        foreach (var entry in baseList)
        {
            if (seen!.Add(entry.Key)) combined.Add(entry);
        }
        return combined;
    }

    private static IReadOnlyList<FormKey> AliasPackagesOf(RadicleEnvironment env, FormKey questForm, int aliasId)
    {
        var cacheKey = (questForm, aliasId);
        if (AliasPackages.TryGetValue(cacheKey, out var cached)) return cached;
        IReadOnlyList<FormKey> result = Array.Empty<FormKey>();
        try
        {
            if (QuestStructure.ReadEnv(env, questForm) is { } read)
            {
                foreach (var alias in read.Structure.Aliases)
                {
                    if (alias.Id == (uint)aliasId && alias.Packages.Count > 0)
                    {
                        result = alias.Packages;
                        break;
                    }
                }
            }
        }
        catch (RadicleException ex)
        {
            GD.PushWarning($"[Package] Quest alias package read failed for {questForm}: {ex.Message}");
        }
        AliasPackages[cacheKey] = result;
        return result;
    }

    private static ActivePackage ResolveForActor(RadicleEnvironment env, IScriptRuntime? runtime, PackageEntry entry, string actorKey)
    {
        RuleVerdict Evaluate(IReadOnlyList<BehaviorCondition> conditions) => EvaluateNode(env, runtime, entry, actorKey, conditions);
        var selection = PackageTreeConditions.SelectLeaf(entry.ProcTree, forced: false, Evaluate);
        if (selection.Legacy) return ResolveEntry(entry, null);
        if (selection.Leaf is not { } leaf) return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        var package = ResolveGuarded(entry, leaf, Evaluate);
        return PackageTreeConditions.StepAfter(entry.ProcTree, leaf, Evaluate) is { } next
            ? package with { Then = ResolveEntry(entry, next) with { Guard = package.Guard } }
            : package;
    }

    private static ActivePackage ResolveGuarded(PackageEntry entry, PackageProcedureNode? leaf, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        var package = ResolveEntry(entry, leaf);
        return leaf is not null && PackageTreeConditions.GuardBeside(entry.ProcTree, leaf, evaluate) is { } guard
            ? package with { Guard = PackageRecordMap.GuardOf(entry.ProcTree, guard) }
            : package;
    }

    private static RuleVerdict EvaluateNode(RadicleEnvironment env, IScriptRuntime? runtime, PackageEntry entry, string actorKey, IReadOnlyList<BehaviorCondition> conditions)
    {
        try
        {
            var record = entry.ProcTree.ResolvedFromTemplate && entry.ProcTree.TemplatePackage is { } template ? env.Winner(template) : entry.PackRecord;
            if (record is null) return RuleVerdict.Unevaluable;
            var rows = PackageDataConditions.Readable(conditions.Select(ConditionFunctions.ToRadicle));
            var typed = env.ConditionParameters(record.Value, rows);
            var globals = Enumerable.Range(0, rows.Length).SelectMany(i => GlobalsOf(rows[i], typed[i])).Distinct().ToArray();
            var store = EngineLiveState.Store;
            store.PrimeGlobals(globals, GlobalOf);
            var state = StateFor(store, runtime, entry, actorKey);
            var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
            var inputs = env.ConditionInputs(record.Value, rows, state).ToArray();
            FillVmQuestVariables(runtime?.Session?.Host, rows, typed, rules, inputs);
            PackageLocationConditions.Fill(entry.ProcTree, rows, rules, inputs,
                (i, location) => PackageAnchorResolver.OffsetUnits(actorKey, entry.ProcTree, rows[i], typed[i], location));
            PackageStateConditions.Fill(entry.ProcTree, rows, rules, inputs, i => ScenePlaying(runtime, typed[i]),
                i => NpcPowerArmor.Wears(actorKey, ConditionFunctions.FormOf(typed[i].Param1)));
            CurrentLocationConditions.Fill(rules, inputs, i => LocationAsked(state, rows[i], typed[i]), (cell, location) => CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), cell, location));
            CombatStateConditions.Fill(rules, inputs, i => state.CombatStateOf(SubjectOf(rows[i], typed[i])));
            LockConditions.Fill(rules, inputs, store.Locks, i => state.RefOf(SubjectOf(rows[i], typed[i])), i => ComparisonOf(store, typed[i]));
            PackageDataConditions.Fill(rows, rules, inputs, i => IsActor(state.RefOf(SubjectOf(rows[i], typed[i]))),
                i => PackageAnchorResolver.HasLinkedRef(state.RefOf(SubjectOf(rows[i], typed[i]))));
            return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
        }
        catch (Exception ex)
        {
            Note($"{entry.Key}:node-conditions", () => $"{entry.Key}: procedure conditions unavailable ({ex.GetType().Name}: {ex.Message}).");
            return RuleVerdict.Unevaluable;
        }
    }

    private static PackageCandidateInput WithValues(RadicleEnvironment env, IScriptRuntime? runtime, PackageEntry entry, string actorKey)
    {
        if (entry.CondRows.Length == 0) return entry.Input;
        try
        {
            var store = EngineLiveState.Store;
            store.PrimeGlobals(entry.Globals, GlobalOf);
            var state = StateFor(store, runtime, entry, actorKey);
            var inputs = env.ConditionInputs(entry.PackRecord, entry.CondRows, state).ToArray();
            if (entry.CondRows.Any(r => r.Function == ConditionFunctions.GetVMQuestVariable || r.Function == ConditionFunctions.GetWithinPackageLocation
                || PackageStateConditions.Answers(r.Function) || CurrentLocationConditions.Answers(r.Function) || CombatStateConditions.Answers(r.Function) || LockConditions.Answers(r.Function)))
            {
                var typed = env.ConditionParameters(entry.PackRecord, entry.CondRows);
                FillVmQuestVariables(runtime?.Session?.Host, entry.CondRows, typed, entry.Input.Conditions, inputs);
                PackageLocationConditions.Fill(entry.ProcTree, entry.CondRows, entry.Input.Conditions, inputs,
                    (i, location) => PackageAnchorResolver.OffsetUnits(actorKey, entry.ProcTree, entry.CondRows[i], typed[i], location));
                PackageStateConditions.Fill(entry.ProcTree, entry.CondRows, entry.Input.Conditions, inputs, i => ScenePlaying(runtime, typed[i]),
                    i => NpcPowerArmor.Wears(actorKey, ConditionFunctions.FormOf(typed[i].Param1)));
                CurrentLocationConditions.Fill(entry.Input.Conditions, inputs, i => LocationAsked(state, entry.CondRows[i], typed[i]),
                    (cell, location) => CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), cell, location));
                CombatStateConditions.Fill(entry.Input.Conditions, inputs, i => state.CombatStateOf(SubjectOf(entry.CondRows[i], typed[i])));
                LockConditions.Fill(entry.Input.Conditions, inputs, store.Locks,
                    i => state.RefOf(SubjectOf(entry.CondRows[i], typed[i])), i => ComparisonOf(store, typed[i]));
            }
            return entry.Input with { Values = inputs };
        }
        catch (RadicleException ex)
        {
            if (Noted.Add($"{entry.Key}|values")) GD.PrintErr($"[Package] {entry.Key}: condition values unavailable ({ex.GetType().Name}: {ex.Message}).");
            return entry.Input;
        }
    }

    private static LiveSubject SubjectOf(RadicleCondition row, RadicleTypedCondition typed) =>
        new(row.RunOn, ConditionFunctions.FormOf(typed.Reference), row.Reference, row.Unknown3);

    private static double? ComparisonOf(LiveStateStore store, RadicleTypedCondition typed) =>
        ConditionFunctions.FormOf(typed.Comparison) is { } global ? store.GlobalValue(global) : null;

    private static bool? ScenePlaying(IScriptRuntime? runtime, RadicleTypedCondition condition) =>
        ConditionFunctions.FormOf(condition.Param1) is { } scene ? runtime?.Scenes?.IsPlaying(scene.ToString()) : null;

    private static (FormKey Cell, FormKey Location)? LocationAsked(StoreLiveState state, RadicleCondition row, RadicleTypedCondition typed) =>
        ConditionFunctions.FormOf(typed.Param1) is { } location && state.CellOf(SubjectOf(row, typed)) is { } cell
            ? (cell, location) : null;

    private static StoreLiveState StateFor(LiveStateStore store, IScriptRuntime? runtime, PackageEntry entry, string actorKey) =>
        new(store, StoreLiveState.PackageSubjects(actorKey, alias => AliasOf(runtime, entry, alias),
            index => PackageDataConditions.SubjectKey(entry.ProcTree, index, actorKey, target => PackageRecordMap.TargetAnchorOf(target) switch
            {
                { AliasId: { } alias } => AliasOf(runtime, entry, alias),
                { LinkedRef: true } link => PackageAnchorResolver.ResolveLinkedRef(actorKey, link.LinkedKeyword),
                var anchor => anchor?.RefKey,
            })), knownQuestsOnly: true);

    private static string? AliasOf(IScriptRuntime? runtime, PackageEntry entry, int alias) =>
        entry.PackData.OwnerQuest is { } quest ? runtime?.QuestAliases?.Inspect(quest.ToString(), alias) : null;

    private static bool? IsActor(string? key) =>
        key == LiveStateStore.PlayerKey || (key is not null && ActorRegistry.Find(key) is not null) ? true : null;

    internal static bool VmQuestConditionsHold(RadicleEnvironment env, IScriptHost scripts, Record record, IReadOnlyList<DialogueCondition> conditions)
    {
        var rows = conditions.Select(ConditionFunctions.ToRadicle).ToArray();
        var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var state = new StoreLiveState(EngineLiveState.Store, _ => null, knownQuestsOnly: true);
        var inputs = env.ConditionInputs(record, rows, state).ToArray();
        FillVmQuestVariables(scripts, rows, env.ConditionParameters(record, rows), rules, inputs);
        return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict == RuleVerdict.True;
    }

    internal static void FillVmQuestVariables(
        IScriptHost? scripts,
        RadicleCondition[] rows,
        IReadOnlyList<RadicleTypedCondition> typed,
        IReadOnlyList<ConditionRule> rules,
        ConditionInput[] inputs)
    {
        for (int i = 0; i < rows.Length && i < inputs.Length && i < typed.Count && i < rules.Count; i++)
        {
            if (inputs[i].Known || rows[i].Function != ConditionFunctions.GetVMQuestVariable) continue;
            if (ConditionFunctions.FormOf(typed[i].Param1) is not { } questForm) continue;
            var rawName = rows[i].Parameter2String;
            if (string.IsNullOrWhiteSpace(rawName)) continue;
            if (QuestScriptVariables.Live(scripts, questForm, rawName) is { } value)
            {
                var rule = rules[i];
                Func<double?> cmpGlobal = () => (rule.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && ConditionFunctions.FormOf(typed[i].Comparison) is { } g ? GlobalOf(g) : null;
                inputs[i] = RadicleCtdaAdapter.Input(rule, value, cmpGlobal);
            }
        }
    }

    private static void Prime(RadicleEnvironment env, ActorIdentity actor, FormKey npc, GameClock clock)
    {
        var facts = FactsOf(npc);
        var state = GodotObject.IsInstanceValid(actor.Node) ? ActorCombat.Of(actor.Node)?.State : null;
        var actorRef = GameLoader.TryParseKey(actor.RefKey, out var parsedRef) ? parsedRef : (FormKey?)null;
        var store = EngineLiveState.Store;
        store.HourOfDay = clock.HourOfDay;
        var factions = facts.Factions is { } own ? ActorFactions.Current.Merge(actor.RefKey, own) : null;
        store.PutActor(actor.RefKey, new ActorFacts(npc, facts.Race, factions, facts.Keywords,
            state is { LevelUnresolved: null } ? state.StateLevel : null, state?.IsDead,
            Sex: SexOf(env, npc), Ref: actorRef, Cell: CellOf(actor.Node), CombatState: store.CombatState(actor.RefKey)));
        PrimePlayer(env, store);
    }

    internal static void PrimePlayer(RadicleEnvironment env, LiveStateStore store)
    {
        var playerSex = LivePlayerSex(env);
        var playerCell = CellOf(ActorRegistry.Player?.Node);
        var existingPlayer = store.Actor(LiveStateStore.PlayerKey);
        store.PutActor(LiveStateStore.PlayerKey, existingPlayer is not null
            ? existingPlayer with { Sex = playerSex ?? existingPlayer.Sex, Cell = playerCell ?? existingPlayer.Cell }
            : new ActorFacts(null, null, null, null, null, null, Sex: playerSex, Cell: playerCell));
    }

    internal static FormKey? CellOf(Node3D? node) => PackageHostPort.Current.ResolveCellKey(node);

    internal static int? LivePlayerSex(RadicleEnvironment env) =>
        PackageHostPort.Current.CaptureLivePlayerSex()
        ?? (RadicleNpcRecords.PlayerBaseKey(env) is { } playerKey ? SexOf(env, playerKey) : null);

    private static int? SexOf(RadicleEnvironment env, FormKey npc)
    {
        try { return env.Winner(npc) is { } record ? (env.NpcVisual(record, 1, 0).Female ? 1 : 0) : null; }
        catch (RadicleException) { return null; }
    }

    private static RadicleNpcRecords Npcs => RadicleNpcRecords.For(GameLoader.Records);

    private static List<PackageEntry> CandidatesOf(RadicleEnvironment env, FormKey npc, IRecordReader reader)
    {
        if (EntriesByNpc.TryGetValue(npc, out var cached)) return cached;
        var list = new List<PackageEntry>();
        if (PackageRecordRows.HasRecord(reader, npc.ToString()))
        {
            var keys = Npcs.PackageKeys(npc);
            if (keys == null) Note($"{npc}:package-template", () => Npcs.TemplateFlags(npc) == null
                ? $"{npc}: stub, the NPC_ template flags are unreadable; the list is undecided and no package is selected."
                : $"{npc}: stub, the package list comes from an NPC_ template (AI Packages or Def Pack List flag) that cannot be followed (no link, not an NPC_, a leveled list, or deeper than 8 hops); the list is undecided and no package is selected.");
            else foreach (var key in keys) Add(env, list, key);
        }
        EntriesByNpc[npc] = list;
        return list;
    }

    private static void Add(RadicleEnvironment env, List<PackageEntry> list, FormKey key)
    {
        if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(env, key);
        if (entry != null) list.Add(entry);
    }

    private static PackageEntry? LoadEntry(RadicleEnvironment env, FormKey key)
    {
        try
        {
            var reader = new RadicleRecordReader(GameLoader.Records);
            if (!PackageRecordRows.IsPackage(reader, key.ToString()) || env.Winner(key) is not { } record) return null;
            var package = env.Package(record);
            var rules = package.Conditions.Select(c => new ConditionRule(c.FlagsByte, c.ComparisonRaw, c.Function, c.RunOn, c.Reference)).ToArray();
            var values = rules.Select(_ => PackageConditionValues.Unknown).ToArray();
            var rows = package.Conditions.Select(c => ConditionFunctions.ToRadicle(c)).ToArray();
            var doorwayRows = PackageRecordRows.PackageConditions(reader, key.ToString());
            var globals = doorwayRows is null ? Array.Empty<FormKey>() : PackageRecordRows.ConditionGlobals(doorwayRows);
            var tree = PackageTemplateRouting.Resolve(key, env.PackageProcedure(record), template =>
            {
                if (env.Winner(template) is not { } source || env.Info(source).Signature != "PACK"
                    || env.Package(source).Data?.Type != 0x13) return null;
                return (true, env.PackageProcedure(source));
            });
            return new PackageEntry(
                new PackageSourceRecord(key, record, package),
                new PackageProcedureBundle(tree, PackageRecordMap.ProcedureOf(tree)),
                new PackageCandidate(new PackageCandidateInput(package.Schedule ?? PackageRules.NoSchedule, rules, values), rows, globals));
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Package] {key}: skipped, the PACK did not decode ({ex.GetType().Name}: {ex.Message}).");
            return null;
        }
    }

    private static IEnumerable<FormKey> GlobalsOf(RadicleCondition row, RadicleTypedCondition typed)
    {
        if (row.Function == ConditionFunctions.GetGlobalValue && ConditionFunctions.FormOf(typed.Param1) is { } glob) yield return glob;
        if ((row.FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && ConditionFunctions.FormOf(typed.Comparison) is { } comparison) yield return comparison;
    }

    private static ActivePackage ResolveEntry(PackageEntry entry, PackageProcedureNode? leaf) =>
        ResolveProcedure(entry, leaf) with
        {
            Run = PackageRecordMap.PrefersRun(entry.PackData.Data),
            Greets = leaf is not null && PackageTreeConditions.GreetsOnArrival(entry.ProcTree, leaf),
        };

    private static ActivePackage ResolveProcedure(PackageEntry entry, PackageProcedureNode? leaf)
    {
        var activeLeaf = leaf ?? PackageRecordMap.ActiveLeafOf(entry.ProcTree);
        var kind = PackageRecordMap.KindOf(PackageTreeConditions.ProcedureOf(activeLeaf));
        return ResolveKind(entry, leaf, activeLeaf, kind) ?? ResolveAnchored(entry, leaf, activeLeaf, kind);
    }

    private static ActivePackage? ResolveKind(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode? activeLeaf, PackageProcedureKind kind)
    {
        if (kind == PackageProcedureKind.Escort && activeLeaf is not null) return EscortPackage(entry, kind, activeLeaf);
        if (kind == PackageProcedureKind.Activate && activeLeaf is not null) return ActivatePackage(entry, kind, activeLeaf);
        if (IsFlightKind(kind) && activeLeaf is not null) return FlightPackage(entry, leaf, activeLeaf, kind);
        if (kind == PackageProcedureKind.UseWeapon) return PackageRecordMap.WeaponPackageOf(entry.Key.ToString(), entry.Procedure, entry.ProcTree, leaf);
        if (kind == PackageProcedureKind.Flee && activeLeaf is not null) return FleePackage(entry, leaf, activeLeaf, kind);
        return null;
    }

    private static bool IsFlightKind(PackageProcedureKind kind) =>
        kind is PackageProcedureKind.Hover or PackageProcedureKind.Orbit;

    private static ActivePackage EscortPackage(PackageEntry entry, PackageProcedureKind kind, PackageProcedureNode activeLeaf)
    {
        var escort = PackageRecordMap.EscortOf(entry.ProcTree, activeLeaf);
        return new ActivePackage(entry.Key.ToString(), kind, escort.Destination, escort.RadiusMeters, entry.Procedure, escort.Escortee, escort.WaitMeters);
    }

    private static ActivePackage ActivatePackage(PackageEntry entry, PackageProcedureKind kind, PackageProcedureNode activeLeaf)
    {
        var self = PackageRecordMap.TargetsSelf(entry.ProcTree, activeLeaf);
        var (target, reach, _) = self ? default : PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
        return new ActivePackage(entry.Key.ToString(), kind, target, reach, entry.Procedure, OnSelf: self);
    }

    private static ActivePackage FlightPackage(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode activeLeaf, PackageProcedureKind kind)
    {
        if (leaf is null && activeLeaf.Conditions.Count > 0)
            return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        var (center, reach) = PackageTreeConditions.InputAt(entry.ProcTree, activeLeaf, 0)?.Location is { } place
            ? PackageRecordMap.LocationOf(place)
            : default;
        return new ActivePackage(entry.Key.ToString(), kind, center, reach, entry.Procedure,
            Flight: PackageTreeConditions.FlightOf(entry.ProcTree, activeLeaf));
    }

    private static ActivePackage FleePackage(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode activeLeaf, PackageProcedureKind kind)
    {
        if (leaf is null && activeLeaf.Conditions.Count > 0)
            return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        var flee = PackageRecordMap.FleeOf(entry.ProcTree, activeLeaf);
        var anchor = flee?.Area ?? (flee?.Threat is null ? PackageRecordMap.LocationOf(entry.PackData).Anchor : null);
        return new ActivePackage(entry.Key.ToString(), kind, anchor, flee?.RadiusMeters ?? 0f, entry.Procedure,
            Flee: flee);
    }

    private static ActivePackage ResolveAnchored(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode? activeLeaf, PackageProcedureKind kind)
    {
        NoteMissingSandbox(entry, activeLeaf, kind);
        if (TryRoamPackage(entry, activeLeaf, kind, out var roam)) return roam;
        if (TryTravelPackage(entry, leaf, out var travel)) return travel;
        if (TryTreePackage(entry, activeLeaf, kind, out var tree)) return tree;
        return PackDataPackage(entry, activeLeaf, kind);
    }

    private static void NoteMissingSandbox(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind)
    {
        if (kind == PackageProcedureKind.Sandbox && activeLeaf is not null
            && PackageTreeConditions.SandboxOf(entry.ProcTree, activeLeaf) is null)
            Note($"{entry.Key}:sandbox", () => $"stub, sandbox package {entry.Key} binds no location with a radius; the actor's own position stands in and no roam is taken.");
    }

    private static bool TryRoamPackage(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind, out ActivePackage package)
    {
        package = null!;
        if (!IsRoamKind(kind) || activeLeaf is null) return false;
        var (boundAnchor, boundRadius, boundOwn) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
        if (boundAnchor is null && !boundOwn) return false;
        package = new ActivePackage(entry.Key.ToString(), kind, boundAnchor, boundRadius, entry.Procedure,
            StaysPut: boundOwn, Sandbox: kind == PackageProcedureKind.Sandbox ? PackageTreeConditions.SandboxOf(entry.ProcTree, activeLeaf) : null);
        return true;
    }

    private static bool IsRoamKind(PackageProcedureKind kind) =>
        kind is PackageProcedureKind.Sandbox or PackageProcedureKind.Wander;

    private static bool TryTravelPackage(PackageEntry entry, PackageProcedureNode? leaf, out ActivePackage package)
    {
        package = null!;
        var destination = leaf is null ? PackageTreeTravel.Destination(entry.ProcTree) : PackageTreeTravel.Destination(entry.ProcTree, leaf);
        bool resolved = destination is not null && DestinationResolves(destination);
        if (PackageTreeConditions.MissingConditionalTravelDestination(leaf, resolved))
        {
            package = new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
            return true;
        }
        if (destination is null || !DestinationResolves(destination)) return false;
        var (boundAnchor, boundRadius) = PackageRecordMap.LocationOf(destination);
        package = new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Travel, boundAnchor, boundRadius, entry.Procedure, StaysPut: boundAnchor is null);
        return true;
    }

    private static bool DestinationResolves(PackageLocation destination) =>
        PackageRecordMap.LocationOf(destination).Anchor is not null || PackageRecordMap.IsOwnPosition(destination);

    private static bool TryTreePackage(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind, out ActivePackage package)
    {
        package = null!;
        var (treeAnchor, treeRadius, treeOwnPos) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
        if (treeAnchor is null && !treeOwnPos) return false;
        package = new ActivePackage(entry.Key.ToString(), kind, treeAnchor, treeRadius, entry.Procedure, StaysPut: treeOwnPos,
            Patrol: PatrolFor(entry, activeLeaf, kind), Follow: FollowFor(entry, activeLeaf, kind), Sit: SitFor(entry, activeLeaf, kind));
        return true;
    }

    private static PackagePatrolData? PatrolFor(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind) =>
        kind == PackageProcedureKind.Patrol && activeLeaf is not null ? PackageTreeConditions.PatrolOf(entry.ProcTree, activeLeaf) : null;

    private static PackageFollowData? FollowFor(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind) =>
        kind == PackageProcedureKind.Follow && activeLeaf is not null ? PackageTreeConditions.FollowOf(entry.ProcTree, activeLeaf) : null;

    private static PackageSitData? SitFor(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind) =>
        kind == PackageProcedureKind.Sit && activeLeaf is not null ? PackageTreeConditions.SitOf(entry.ProcTree, activeLeaf) : null;

    private static ActivePackage PackDataPackage(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind)
    {
        var (anchor, radius) = PackageRecordMap.LocationOf(entry.PackData);
        var staysPut = anchor == null && entry.PackData.Locations.Count > 0 && PackageRecordMap.IsOwnPosition(entry.PackData.Locations[0]);
        NoteUnresolvedLocation(entry, anchor, staysPut);
        return new ActivePackage(entry.Key.ToString(), kind, anchor, radius, entry.Procedure, StaysPut: staysPut,
            Patrol: PatrolFor(entry, activeLeaf, kind), Follow: FollowFor(entry, activeLeaf, kind), Sit: SitFor(entry, activeLeaf, kind));
    }

    private static void NoteUnresolvedLocation(PackageEntry entry, PackageAnchor? anchor, bool staysPut)
    {
        if (anchor == null && entry.PackData.Locations.Count > 0 && !staysPut)
            Note($"{entry.Key}:location", () => $"stub, location type {RadicleEnvironment.PackageLocationTypeName(entry.PackData.Locations[0].Type) ?? entry.PackData.Locations[0].Type.ToString()} of {entry.Key} is not resolved; the actor's own position stands in.");
    }

    private static NpcFacts FactsOf(FormKey npc)
    {
        Note("facts:base-keywords", () => "stub, HasKeyword sees base-record keywords and script changes; perk keywords and equipped-item keywords are not seen.");
        try { return Npcs.FactsOf(npc); }
        catch (Exception ex)
        {
            GD.PrintErr($"[Package] {npc}: NPC_ condition facts unavailable ({ex.GetType().Name}: {ex.Message}).");
            return NpcFacts.Unknown;
        }
    }

    private static double? GlobalOf(FormKey key)
    {
        try { return Npcs.GlobalValue(key); }
        catch (Exception ex)
        {
            GD.PrintErr($"[Package] {key}: GLOB value unavailable ({ex.GetType().Name}: {ex.Message}).");
            return null;
        }
    }

    private static void NoteUndecided(ActorIdentity actor, PackageEntry entry, PackageCandidateInput input, CandidateOutcome reason) =>
        Note($"{actor.RefKey}|{entry.Key}", () => reason == CandidateOutcome.ConditionUnevaluable
            ? $"{actor.RefKey}: stub, package {entry.Key} cannot be decided, condition function {RadicleCtdaAdapter.Evaluate(input.Conditions, input.Values).FirstUnevaluableFunction} has no value for this actor; no package selected."
            : $"{actor.RefKey}: stub, package {entry.Key} cannot be decided, its schedule is not evaluable; no package selected.");

    private static void Note(string once, Func<string> message)
    {
        if (Noted.Add(once)) GD.Print($"[Package] {message()}");
    }
}

using System.Collections.Generic;
using System.Linq;
using System;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Lighting;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Offscreen;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Character;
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
            KeyString = source.Key.ToString();
            var rows = candidate.Rows;
            for (int i = 0; i < rows.Length; i++)
            {
                var fn = rows[i].Function;
                if (fn == ConditionFunctions.GetVMQuestVariable
                    || fn == ConditionFunctions.GetWithinPackageLocation
                    || PackageStateConditions.Answers(fn)
                    || CurrentLocationConditions.Answers(fn)
                    || CombatStateConditions.Answers(fn)
                    || TeammateConditions.Answers(fn)
                    || LockConditions.Answers(fn)
                    || DetectionConditions.Answers(fn)
                    || MountFlightRows.Answers(fn)
                    || GeneratedCtdaEvaluators.IsLiveBacked(fn))
                {
                    NeedsTypedConditions = true;
                    break;
                }
            }
        }

        internal sealed class NodeConditionCache
        {
            public required RadicleCondition[] Rows;
            public required ConditionRule[] Rules;
            public required IReadOnlyList<RadicleTypedCondition> Typed;
            public required FormKey[] Globals;
        }

        public PackageSourceRecord Source { get; }
        public PackageProcedureBundle ProcedureBundle { get; }
        public PackageCandidate Candidate { get; }
        public bool NeedsTypedConditions { get; }
        public IReadOnlyList<RadicleTypedCondition>? TypedConditions { get; set; }
        public Dictionary<IReadOnlyList<BehaviorCondition>, NodeConditionCache>? NodeConditions { get; set; }
        public string KeyString { get; }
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
    private static readonly Dictionary<FormKey, int?> SexByNpc = new();
    private static readonly Dictionary<(FormKey Quest, int Alias), IReadOnlyList<FormKey>> AliasPackages = new();
    private static readonly HashSet<string> Noted = new();
    private static readonly LoadSession.EnvStamp EnvStamp = new();

    public ActivePackage? Active(ActorIdentity actor, GameClock clock) => Active(actor, clock, null);

    public ActivePackage? Active(ActorIdentity actor, GameClock clock, string? excludedPackageId) =>
        Active(actor, clock, excludedPackageId, GodotObject.IsInstanceValid(actor.Node) ? ScriptRuntimeAccess.Of(actor.Node) : null, null);

    internal IReadOnlyList<OffscreenSchedule> Schedules(ActorIdentity actor, IScriptRuntime? runtime)
    {
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(actor.NpcKey, out var npc)) return [];
        return PlayRecordAccess.TryReadRecords(records =>
            LoadSession.TryRead(records.Environment, () =>
            {
                Refresh(records.Environment);
                return CandidatesWithAliases(records, runtime, actor.RefKey, npc)
                    .Where(entry => entry.PackData is { Data: not null, Schedule: not null })
                    .Select(entry => new OffscreenSchedule(entry.KeyString, entry.PackData.Data!.Flags, entry.PackData.Schedule!.Month,
                        entry.PackData.Schedule.Weekday, entry.PackData.Schedule.Date, entry.PackData.Schedule.Hour,
                        entry.PackData.Schedule.Minute))
                    .ToArray();
            }, out var schedules) ? schedules : null,
            out var found, ex => GD.PushWarning($"[Offscreen] {actor.RefKey}: package schedules not read: {ex.Message}")) && found is not null ? found : [];
    }

    // Requires: with "only" set, that candidate's conditions are tested without its schedule.
    internal ActivePackage? Active(ActorIdentity actor, GameClock clock, string? excludedPackageId, IScriptRuntime? runtime, string? offscreenCell, string? only = null)
    {
        if (!PlayRecordAccess.HasRecords) return null;
        bool nodeValid = GodotObject.IsInstanceValid(actor.Node);
        string resolvedKey = nodeValid ? actor.Node.GetMeta(NpcPuppetMeta.ResolvedMeta, actor.BaseKey).AsString() : actor.NpcKey;
        if (!GameLoader.TryParseKey(resolvedKey, out var npc)) return null;
        FormKey? cell = offscreenCell is not null && GameLoader.TryParseKey(offscreenCell, out var parsed) ? parsed : null;
        Exception? error = null;
        var ok = PlayRecordAccess.TryReadRecords(records =>
            LoadSession.TryRead(records.Environment, () => SelectActive(records, runtime, actor, npc, clock, excludedPackageId, cell, only), out var active) ? active : null,
            out var selected,
            ex => error = ex);
        if (error is not null)
        {
            if (error is InvalidOperationException && error is not RadicleException) return null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
        return ok ? selected : null;
    }

    public ActivePackage? Forced(string package, string actor, bool followSteps = false)
    {
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(package, out var key)) return null;
        Exception? error = null;
        var ok = PlayRecordAccess.TryReadRecords(records =>
            LoadSession.TryRead(records.Environment, () =>
            {
                var env = records.Environment;
                Refresh(env);
                if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(records, key);
                if (entry is null) return null;
                var node = SceneActorLookup.FindActor(actor)?.Node;
                var runtime = node is not null && GodotObject.IsInstanceValid(node) ? ScriptRuntimeAccess.Of(node) : null;
                if (runtime is null)
                    Note($"{actor}|forced|{key}", () => $"{actor}: forced package {key} evaluated without a live script runtime; actor-dependent conditions have no value.");
                RuleVerdict Evaluate(IReadOnlyList<BehaviorCondition> conditions) => EvaluateNode(env, runtime, entry, actor, conditions);
                var leaf = PackageTreeConditions.SelectLeaf(entry.ProcTree, forced: true, Evaluate).Leaf;
                var held = ResolveGuarded(entry, leaf, Evaluate);
                return followSteps && leaf is not null ? WithNextStep(entry, leaf, held, Evaluate) : held;
            }, out var active) ? active : null,
            out var selected,
            ex => error = ex);
        if (error is not null)
        {
            if (error is InvalidOperationException && error is not RadicleException) return null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
        return ok ? selected : null;
    }

    private static void Refresh(RadicleEnvironment env)
    {
        if (!EnvStamp.Changed(env)) return;
        Entries.Clear();
        EntriesByNpc.Clear();
        SexByNpc.Clear();
        AliasPackages.Clear();
        Noted.Clear();
    }

    public static bool IsExcludedPackage(string packageKey, string? excludedPackageId) =>
        excludedPackageId is not null && string.Equals(packageKey, excludedPackageId, StringComparison.OrdinalIgnoreCase);

    private static ActivePackage? SelectActive(RecordSource records, IScriptRuntime? runtime, ActorIdentity actor, FormKey npc, GameClock clock, string? excludedPackageId, FormKey? cell, string? only)
    {
        var env = records.Environment;
        Refresh(env);
        var all = CandidatesWithAliases(records, runtime, actor.RefKey, npc);
        var list = all.Where(entry => !IsExcludedPackage(entry.Key.ToString(), excludedPackageId)
            && (only is null || entry.KeyString == only) && !DoneToday(entry, actor.RefKey, clock.DayIndex)).ToList();
        if (list.Count == 0)
        {
            Note($"{actor.RefKey}|empty", () => $"{actor.RefKey}: no package candidates for {npc} (empty or unreadable AI package list); nothing selected.");
            return null;
        }
        Prime(env, actor, npc, clock, cell);
        var inputs = new PackageCandidateInput[list.Count];
        for (int i = 0; i < list.Count; i++)
            inputs[i] = WithValues(env, runtime, list[i], actor.RefKey);
        if (only is not null)
            for (int i = 0; i < inputs.Length; i++) inputs[i] = inputs[i] with { Schedule = PackageRules.NoSchedule };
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

    private static bool DoneToday(PackageEntry entry, string actorRefKey, int day) =>
        entry.PackData.Data is { } data && (data.Flags & OffscreenPackages.OncePerDay) != 0
        && OffscreenSimulation.Actors.Marks.Has(actorRefKey, entry.KeyString, day);

    private static List<PackageEntry> CandidatesWithAliases(RecordSource records, IScriptRuntime? runtime, string actorRefKey, FormKey npc)
    {
        var env = records.Environment;
        var baseList = EntriesByNpc.TryGetValue(npc, out var cachedBase) ? cachedBase : CandidatesOf(records, npc, new RadicleRecordReader(records));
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
                Add(records, combined, pkgKey);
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
                foreach (var alias in read.Structure.WithAliasIds().Aliases)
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
        var cursor = new PackageTreeCursor();
        var plan = entry.ProcTree is { Decoded: true, Nodes.Count: > 1 }
            ? cursor.Begin(entry.ProcTree, Evaluate)
            : null;
        if (plan is not null)
        {
            var resolved = ResolveEntry(entry, plan.PrimaryLeaf, Evaluate);
            var concurrent = plan.ConcurrentLeaves.Count == 0
                ? null
                : plan.ConcurrentLeaves.Select(leaf => ResolveEntry(entry, leaf, Evaluate)).ToArray();
            var guard = GuardOfPlan(entry.ProcTree, resolved, plan.ConcurrentLeaves);
            return resolved with
            {
                ProcedureTree = entry.ProcTree,
                ActiveNodeIndex = plan.PrimaryNodeIndex,
                ConcurrentSteps = concurrent,
                Guard = guard,
            };
        }
        var selection = PackageTreeConditions.SelectLeaf(entry.ProcTree, forced: false, Evaluate);
        if (selection.Legacy) return ResolveEntry(entry, null);
        if (selection.Leaf is not { } leaf) return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        return WithNextStep(entry, leaf, ResolveGuarded(entry, leaf, Evaluate), Evaluate) with { ProcedureTree = entry.ProcTree };
    }

    private static PackageGuard? GuardOfPlan(PackageProcedureTree tree, ActivePackage resolved, IReadOnlyList<PackageProcedureNode>? concurrentLeaves)
    {
        if (resolved.Guard is { } existing) return existing;
        if (concurrentLeaves is null) return null;
        for (int i = 0; i < concurrentLeaves.Count; i++)
        {
            if (PackageTreeConditions.IsProcedure(concurrentLeaves[i], PackageProcedure.GuardArea))
                return PackageRecordMap.GuardOf(tree, concurrentLeaves[i]);
        }
        return null;
    }

    internal static ActivePackage? ResolveTreeNode(string packageKey, string actorKey, PackageProcedureTree tree, int nodeIndex, PackageProcedureNode leaf,
        IReadOnlyList<PackageProcedureNode>? concurrentLeaves = null)
    {
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(packageKey, out var key)) return null;
        if (!PlayRecordAccess.TryReadRecords(records =>
            LoadSession.TryRead(records.Environment, () =>
            {
                var env = records.Environment;
                Refresh(env);
                if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(records, key);
                if (entry is null) return null;
                var node = SceneActorLookup.FindActor(actorKey)?.Node;
                var runtime = node is not null && GodotObject.IsInstanceValid(node) ? ScriptRuntimeAccess.Of(node) : null;
                RuleVerdict Evaluate(IReadOnlyList<BehaviorCondition> conditions) => EvaluateNode(env, runtime, entry, actorKey, conditions);
                var resolved = ResolveEntry(entry, leaf, Evaluate);
                var concurrent = concurrentLeaves is { Count: > 0 }
                    ? concurrentLeaves.Select(c => ResolveEntry(entry, c, Evaluate)).ToArray()
                    : null;
                var guard = GuardOfPlan(tree, resolved, concurrentLeaves);
                return resolved with { ProcedureTree = tree, ActiveNodeIndex = nodeIndex, ConcurrentSteps = concurrent, Guard = guard };
            }, out var result) ? result : null, out var built)) return null;
        return built;
    }

    internal static RuleVerdict EvaluateTreeConditions(string packageKey, string actorKey, IReadOnlyList<BehaviorCondition> conditions)
    {
        if (conditions.Count == 0) return RuleVerdict.True;
        if (!PlayRecordAccess.HasRecords || !GameLoader.TryParseKey(packageKey, out var key)) return RuleVerdict.Unevaluable;
        return PlayRecordAccess.TryReadRecords(records =>
            LoadSession.TryRead(records.Environment, () =>
            {
                var env = records.Environment;
                Refresh(env);
                if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(records, key);
                if (entry is null) return RuleVerdict.Unevaluable;
                var node = SceneActorLookup.FindActor(actorKey)?.Node;
                var runtime = node is not null && GodotObject.IsInstanceValid(node) ? ScriptRuntimeAccess.Of(node) : null;
                return EvaluateNode(env, runtime, entry, actorKey, conditions);
            }, out var v) ? v : RuleVerdict.Unevaluable, out var verdict) ? verdict : RuleVerdict.Unevaluable;
    }

    private static ActivePackage WithNextStep(PackageEntry entry, PackageProcedureNode leaf, ActivePackage package, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate) =>
        PackageTreeConditions.StepAfter(entry.ProcTree, leaf, evaluate) is { } next
            ? package with { Then = ResolveEntry(entry, next) with { Guard = package.Guard } }
            : package;

    private static ActivePackage ResolveGuarded(PackageEntry entry, PackageProcedureNode? leaf, Func<IReadOnlyList<BehaviorCondition>, RuleVerdict> evaluate)
    {
        var package = ResolveEntry(entry, leaf, evaluate);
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
            var cacheMap = entry.NodeConditions ??= new Dictionary<IReadOnlyList<BehaviorCondition>, PackageEntry.NodeConditionCache>(ReferenceEqualityComparer.Instance);
            if (!cacheMap.TryGetValue(conditions, out var cached))
            {
                var builtRows = PackageDataConditions.Readable(conditions.Select(ConditionFunctions.ToRadicle));
                var builtTyped = env.ConditionParameters(record.Value, builtRows);
                var builtGlobals = Enumerable.Range(0, builtRows.Length).SelectMany(i => GlobalsOf(builtRows[i], builtTyped[i])).Distinct().ToArray();
                var builtRules = new ConditionRule[builtRows.Length];
                for (int i = 0; i < builtRows.Length; i++)
                {
                    var r = builtRows[i];
                    builtRules[i] = new ConditionRule(r.FlagsByte, r.ComparisonRaw, r.Function, r.RunOn, r.Reference);
                }
                cacheMap[conditions] = cached = new PackageEntry.NodeConditionCache
                {
                    Rows = builtRows,
                    Rules = builtRules,
                    Typed = builtTyped,
                    Globals = builtGlobals,
                };
            }
            var rows = cached.Rows;
            var typed = cached.Typed;
            var globals = cached.Globals;
            var store = EngineLiveState.Store;
            store.PrimeGlobals(globals, GlobalOf);
            var state = StateFor(store, runtime, entry, actorKey);
            var rules = cached.Rules;
            var inputs = env.ConditionInputs(record.Value, rows, state).ToArray();
            FillVmQuestVariables(runtime?.Session?.Host, rows, typed, rules, inputs);
            PackageLocationConditions.Fill(entry.ProcTree, rows, rules, inputs,
                (i, location) => PackageAnchorResolver.OffsetUnits(actorKey, entry.ProcTree, rows[i], typed[i], location, entry.PackData.OwnerQuest?.ToString()));
            PackageStateConditions.Fill(entry.ProcTree, rows, rules, inputs, i => ScenePlaying(runtime, typed[i]),
                i => NpcPowerArmor.Wears(actorKey, ConditionFunctions.FormOf(typed[i].Param1)));
            CurrentLocationConditions.Fill(rules, inputs, i => LocationAsked(state, rows[i], typed[i]), (cell, location) => CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), cell, location));
            CombatStateConditions.Fill(rules, inputs, i => state.CombatStateOf(SubjectOf(rows[i], typed[i])));
            TeammateConditions.Fill(rules, inputs, store, i => state.RefOf(SubjectOf(rows[i], typed[i])), i => ComparisonOf(store, typed[i]));
            LockConditions.Fill(rules, inputs, store.Locks, i => state.RefOf(SubjectOf(rows[i], typed[i])), i => ComparisonOf(store, typed[i]));
            DetectionConditions.Fill(rows, rules, inputs, i => PlayerDetected(actorKey, typed[i]));
            PackageDataConditions.Fill(rows, rules, inputs, i => IsActor(state.RefOf(SubjectOf(rows[i], typed[i]))),
                i => PackageAnchorResolver.HasLinkedRef(state.RefOf(SubjectOf(rows[i], typed[i]))));
            FillGeneratedLive(env, store, entry, rows, typed, rules, inputs, state);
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
            if (entry.NeedsTypedConditions)
            {
                var typed = entry.TypedConditions ??= env.ConditionParameters(entry.PackRecord, entry.CondRows);
                FillVmQuestVariables(runtime?.Session?.Host, entry.CondRows, typed, entry.Input.Conditions, inputs);
                PackageLocationConditions.Fill(entry.ProcTree, entry.CondRows, entry.Input.Conditions, inputs,
                    (i, location) => PackageAnchorResolver.OffsetUnits(actorKey, entry.ProcTree, entry.CondRows[i], typed[i], location, entry.PackData.OwnerQuest?.ToString()));
                PackageStateConditions.Fill(entry.ProcTree, entry.CondRows, entry.Input.Conditions, inputs, i => ScenePlaying(runtime, typed[i]),
                    i => NpcPowerArmor.Wears(actorKey, ConditionFunctions.FormOf(typed[i].Param1)));
                CurrentLocationConditions.Fill(entry.Input.Conditions, inputs, i => LocationAsked(state, entry.CondRows[i], typed[i]),
                    (cell, location) => CellLocations.IsIn(RecordEnvironmentAdapter.Of(env), cell, location));
                CombatStateConditions.Fill(entry.Input.Conditions, inputs, i => state.CombatStateOf(SubjectOf(entry.CondRows[i], typed[i])));
                TeammateConditions.Fill(entry.Input.Conditions, inputs, store, i => state.RefOf(SubjectOf(entry.CondRows[i], typed[i])), i => ComparisonOf(store, typed[i]));
                LockConditions.Fill(entry.Input.Conditions, inputs, store.Locks,
                    i => state.RefOf(SubjectOf(entry.CondRows[i], typed[i])), i => ComparisonOf(store, typed[i]));
                DetectionConditions.Fill(entry.CondRows, entry.Input.Conditions, inputs, i => PlayerDetected(actorKey, typed[i]));
                FillGeneratedLive(env, store, entry, entry.CondRows, typed, entry.Input.Conditions, inputs, state);
            }
            return entry.Input with { Values = inputs };
        }
        catch (RadicleException ex)
        {
            if (Noted.Add($"{entry.Key}|values")) GD.PrintErr($"[Package] {entry.Key}: condition values unavailable ({ex.GetType().Name}: {ex.Message}).");
            return entry.Input;
        }
    }

    private static bool? PlayerDetected(string actorKey, RadicleTypedCondition typed) =>
        ConditionFunctions.FormOf(typed.Param1) is { LocalId: PlayerIdentity.PlayerRefId } form
            && string.Equals(form.Plugin, PlayerIdentity.MasterPlugin, StringComparison.OrdinalIgnoreCase)
            && ActorRegistry.Player is { } player
            && ActorRegistry.Find(actorKey)?.Node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName) is { } detection
                ? detection.Senses(player)
                : null;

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

    internal static OpenCommonwealth.Services.Conditions.CtdaOutcome JudgeVmQuestConditions(RadicleEnvironment env, IScriptHost scripts, Record record, IReadOnlyList<DialogueCondition> conditions)
    {
        var rows = conditions.Select(ConditionFunctions.ToRadicle).ToArray();
        var rules = rows.Select(row => new ConditionRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var state = new StoreLiveState(EngineLiveState.Store, _ => null, knownQuestsOnly: true);
        var inputs = env.ConditionInputs(record, rows, state).ToArray();
        FillVmQuestVariables(scripts, rows, env.ConditionParameters(record, rows), rules, inputs);
        return OpenCommonwealth.Services.Conditions.CtdaEvaluator.Evaluate(
            rules.Select(rule => new OpenCommonwealth.Services.Conditions.CtdaRule(rule.FlagsByte, rule.ComparisonRaw, rule.Function, rule.RunOn, rule.Reference)).ToArray(),
            inputs.Select(RadicleCtdaAdapter.ToInput).ToArray());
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

    private static void FillGeneratedLive(
        RadicleEnvironment env,
        LiveStateStore store,
        PackageEntry entry,
        RadicleCondition[] rows,
        IReadOnlyList<RadicleTypedCondition> typed,
        IReadOnlyList<ConditionRule> rules,
        ConditionInput[] inputs,
        StoreLiveState state)
    {
        var recEnv = RecordEnvironmentAdapter.Of(env);
        for (int i = 0; i < rows.Length && i < inputs.Length && i < typed.Count && i < rules.Count; i++)
        {
            if (inputs[i].Known) continue;
            var rule = rules[i];
            if ((rule.FlagsByte & ConditionFunctions.FlagsNeedingMoreContext) != 0) continue;
            if (!GeneratedCtdaEvaluators.IsLiveBacked(rule.Function) && !MountFlightRows.Answers(rule.Function)) continue;

            var subject = SubjectOf(rows[i], typed[i]);
            var subjectKey = state.RefOf(subject);
            if (MountFlightRows.Answers(rule.Function))
            {
                var subjectActor = subjectKey is not null ? store.Actor(subjectKey) : null;
                var playerActor = store.Actor(LiveStateStore.PlayerKey);
                if (MountFlightRows.TryEvaluate(rule.Function, subjectActor, playerActor, out var mountValue))
                    inputs[i] = RadicleCtdaAdapter.Input(rule, mountValue, () => ComparisonOf(store, typed[i]));
                continue;
            }
            var ctx = new CtdaEvalContext(
                store,
                subjectKey,
                ConditionFunctions.FormOf(typed[i].Param1),
                rows[i].Param1,
                rows[i].Param2,
                entry.PackData.OwnerQuest,
                InDialogueWithPlayer: false,
                Quests: store.CurrentQuests,
                Aliases: store.CurrentAliases,
                Param2String: rows[i].Parameter2String,
                CellIsIn: (cell, loc) => CellLocations.IsIn(recEnv, cell, loc),
                SubjectRefKey: subjectKey,
                Param1String: rows[i].Parameter1String);
            if (GeneratedCtdaEvaluators.TryEvaluateLive(rule.Function, in ctx, out var liveValue))
                inputs[i] = RadicleCtdaAdapter.Input(rule, liveValue, () => ComparisonOf(store, typed[i]));
        }
    }

    private static void Prime(RadicleEnvironment env, ActorIdentity actor, FormKey npc, GameClock clock, FormKey? cell)
    {
        var facts = FactsOf(npc);
        var validNode = GodotObject.IsInstanceValid(actor.Node);
        var state = validNode ? ActorCombat.Of(actor.Node)?.State : null;
        var actorRef = GameLoader.TryParseKey(actor.RefKey, out var parsedRef) ? parsedRef : (FormKey?)null;
        var store = EngineLiveState.Store;
        store.HourOfDay = clock.HourOfDay;
        var factions = facts.Factions is { } own ? ActorFactions.Current.Merge(actor.RefKey, own) : null;
        // An unloaded actor has no combat state; keep its last level and death rather than leaving conditions unevaluable.
        var away = state is null ? OffscreenSimulation.Actors.Find(actor.RefKey) : null;
        var stored = state is null ? store.Actor(actor.RefKey) : null;
        double? level = state is null ? away?.Level ?? stored?.Level : state.LevelUnresolved is null ? (double?)state.StateLevel : null;
        var dead = state is null ? stored?.Dead ?? (away is null ? (bool?)null : false) : state.IsDead;
        var healthPct = state?.MaxHealth is > 0 and { } maxHp ? state.Health / maxHp : stored?.HealthPercentage;
        var pos = validNode ? new EngineVector3(actor.Node.GlobalPosition.X, actor.Node.GlobalPosition.Y, actor.Node.GlobalPosition.Z) : stored?.Position;
        var loco = validNode ? actor.Node.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) : null;
        var windowOpen = validNode && ScriptRuntimeAccess.Of(actor.Node) is PapyrusRuntime papyrusRuntime
            ? papyrusRuntime.SharedAttackTiming.IsWindowOpen(actor.RefKey)
            : (bool?)null;
        var combatDriver = validNode ? actor.Node.GetNodeOrNull<NpcCombatDriver>(NpcCombatDriver.NodeName) : null;
        var brainAttacking = combatDriver is not null ? combatDriver.Brain.Phase == CombatPhase.Attack : (bool?)null;
        var isAttacking = windowOpen is true || brainAttacking is true
            ? true
            : windowOpen is false || brainAttacking is false
                ? false
                : (bool?)null;
        store.PutActor(actor.RefKey, new ActorFacts(npc, facts.Race, factions, facts.Keywords,
            level, dead,
            Sex: SexOf(env, npc), Ref: actorRef, Cell: cell ?? CellOf(actor.Node), CombatState: store.CombatState(actor.RefKey),
            Position: pos, HealthPercentage: healthPct, IsBleedingOut: state?.IsEssentialDown ?? stored?.IsBleedingOut,
            TalkedToPC: store.HasTalkedToPC(actor.RefKey),
            IsRunning: loco is not null ? loco.State == NpcLocoState.Run : stored?.IsRunning,
            IsAttacking: isAttacking ?? stored?.IsAttacking,
            IsRidingMount: ActorMountState.Current.IsRidingMount(actor.RefKey),
            IsFlying: ActorMountState.Current.IsFlying(actor.RefKey),
            FlyingState: ActorMountState.Current.FlyingStateInt(actor.RefKey)));
        PrimePlayer(env, store);
    }

    internal static void PrimePlayer(RadicleEnvironment env, LiveStateStore store)
    {
        var playerSex = LivePlayerSex(env);
        var pcNode = ActorRegistry.Player?.Node as PlayerController;
        var validPc = pcNode is not null && GodotObject.IsInstanceValid(pcNode);
        var playerCell = CellOf(ActorRegistry.Player?.Node);
        var vitals = PlayerHealth.Current;
        var healthPct = vitals is { MaxHealth: > 0 } ? vitals.Health / vitals.MaxHealth : (double?)null;
        var staminaPct = vitals is { MaxActionPoints: > 0 } ? vitals.ActionPoints / vitals.MaxActionPoints : (double?)null;
        var pos = validPc ? new EngineVector3(pcNode!.GlobalPosition.X, pcNode.GlobalPosition.Y, pcNode.GlobalPosition.Z) : (EngineVector3?)null;
        var playerRefKey = ActorRegistry.Player?.RefKey ?? ActorRegistry.PlayerKey;
        bool playerRiding = ActorMountState.Current.IsPlayerRiding();
        bool playerFlying = ActorMountState.Current.IsFlying(playerRefKey);
        int playerFlyingState = ActorMountState.Current.FlyingStateInt(playerRefKey);
        var existingPlayer = store.Actor(LiveStateStore.PlayerKey);
        store.PutActor(LiveStateStore.PlayerKey, existingPlayer is not null
            ? existingPlayer with
            {
                Sex = playerSex ?? existingPlayer.Sex,
                Cell = playerCell ?? existingPlayer.Cell,
                HasPerk = existingPlayer.HasPerk ?? (perk => PlayerPerks.Current.Has(RecordKey.Format(perk))),
                Position = pos ?? existingPlayer.Position,
                IsSneaking = validPc ? pcNode!.PlayerSneaking : existingPlayer.IsSneaking,
                IsWeaponOut = validPc ? pcNode!.IsWeaponDrawn : existingPlayer.IsWeaponOut,
                HealthPercentage = healthPct ?? existingPlayer.HealthPercentage,
                StaminaPercentage = staminaPct ?? existingPlayer.StaminaPercentage,
                SittingState = validPc ? (pcNode!.IsSeated ? 3 : 0) : existingPlayer.SittingState,
                KnockedState = validPc ? (pcNode!.PlayerKnockedDown || pcNode.PlayerStaggered ? 2 : 0) : existingPlayer.KnockedState,
                IsSwimming = validPc ? pcNode!.IsSwimming : existingPlayer.IsSwimming,
                IsRunning = validPc ? pcNode!.IsRunning : existingPlayer.IsRunning,
                IsSprinting = validPc ? pcNode!.IsSprinting : existingPlayer.IsSprinting,
                IsAttacking = validPc ? pcNode!.Weapons.State == WeaponState.Attacking : existingPlayer.IsAttacking,
                GraphVariableFloat = validPc && pcNode!.AnimationBridge is { } bridge
                    ? name => bridge.TryGetVariable(name, out var value) ? value : null
                    : existingPlayer.GraphVariableFloat,
                GraphVariableInt = validPc && pcNode!.AnimationBridge is { } intBridge
                    ? name => intBridge.TryGetVariable(name, out var value) ? (int)Math.Round(value) : null
                    : existingPlayer.GraphVariableInt,
                IsRidingMount = playerRiding,
                IsFlying = playerFlying,
                FlyingState = playerFlyingState,
            }
            : new ActorFacts(null, null, null, null, null, vitals is { Health: <= 0 },
                Sex: playerSex, Cell: playerCell,
                HasPerk: perk => PlayerPerks.Current.Has(RecordKey.Format(perk)),
                Position: pos,
                IsSneaking: validPc ? pcNode!.PlayerSneaking : null,
                IsWeaponOut: validPc ? pcNode!.IsWeaponDrawn : null,
                HealthPercentage: healthPct,
                StaminaPercentage: staminaPct,
                SittingState: validPc ? (pcNode!.IsSeated ? 3 : 0) : null,
                KnockedState: validPc ? (pcNode!.PlayerKnockedDown || pcNode.PlayerStaggered ? 2 : 0) : null,
                IsSwimming: validPc ? pcNode!.IsSwimming : null,
                IsRunning: validPc ? pcNode!.IsRunning : null,
                IsSprinting: validPc ? pcNode!.IsSprinting : null,
                IsAttacking: validPc ? pcNode!.Weapons.State == WeaponState.Attacking : null,
                GraphVariableFloat: validPc && pcNode!.AnimationBridge is { } newBridge
                    ? name => newBridge.TryGetVariable(name, out var value) ? value : null
                    : null,
                GraphVariableInt: validPc && pcNode!.AnimationBridge is { } newIntBridge
                    ? name => newIntBridge.TryGetVariable(name, out var value) ? (int)Math.Round(value) : null
                    : null,
                IsRidingMount: playerRiding,
                IsFlying: playerFlying,
                FlyingState: playerFlyingState));
    }

    internal static FormKey? CellOf(Node3D? node) => PackageHostPort.Current.ResolveCellKey(node);

    internal static int? LivePlayerSex() =>
        PlayRecordAccess.TryReadRecords(records => LivePlayerSex(records.Environment), out var sex,
            ex => GD.PushWarning($"RadiclePackageSource.LivePlayerSex read failed: {ex.Message}")) ? sex : null;

    internal static int? LivePlayerSex(RadicleEnvironment env) =>
        PackageHostPort.Current.CaptureLivePlayerSex()
        ?? (RadicleNpcRecords.PlayerBaseKey(env) is { } playerKey ? SexOf(env, playerKey) : null);

    private static int? SexOf(RadicleEnvironment env, FormKey npc)
    {
        Refresh(env);
        if (SexByNpc.TryGetValue(npc, out var cached)) return cached;
        int? sex;
        try { sex = env.Winner(npc) is { } record ? (env.NpcVisual(record, 1, 0).Female ? 1 : 0) : null; }
        catch (RadicleException)
        {
            PlayRecordAccess.NoteFailedRead();
            return null;
        }
        SexByNpc[npc] = sex;
        return sex;
    }

    private static List<PackageEntry> CandidatesOf(RecordSource records, FormKey npc, IRecordReader reader)
    {
        if (EntriesByNpc.TryGetValue(npc, out var cached)) return cached;
        var list = new List<PackageEntry>();
        if (PackageRecordRows.HasRecord(reader, npc.ToString()))
        {
            var npcs = RadicleNpcRecords.For(records);
            var keys = npcs.PackageKeys(npc);
            if (keys == null) Note($"{npc}:package-template", () => npcs.TemplateFlags(npc) == null
                ? $"{npc}: stub, the NPC_ template flags are unreadable; the list is undecided and no package is selected."
                : $"{npc}: stub, the package list comes from an NPC_ template (AI Packages or Def Pack List flag) that cannot be followed (no link, not an NPC_, a leveled list, or deeper than 8 hops); the list is undecided and no package is selected.");
            else foreach (var key in keys) Add(records, list, key);
        }
        EntriesByNpc[npc] = list;
        return list;
    }

    private static void Add(RecordSource records, List<PackageEntry> list, FormKey key)
    {
        if (!Entries.TryGetValue(key, out var entry)) Entries[key] = entry = LoadEntry(records, key);
        if (entry != null) list.Add(entry);
    }

    private static PackageEntry? LoadEntry(RecordSource records, FormKey key)
    {
        try
        {
            var env = records.Environment;
            var reader = new RadicleRecordReader(records);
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

    private static ActivePackage ResolveEntry(PackageEntry entry, PackageProcedureNode? leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate = null)
    {
        var package = ResolveProcedure(entry, leaf);
        return WithGreetPlaces(entry, leaf, evaluate, package) with
        {
            Run = PackageRecordMap.PrefersRun(entry.PackData.Data),
            IgnoreCombat = PackageRecordMap.IgnoresCombat(entry.PackData.Data),
            Hellos = PackageRecordMap.AllowsHellos(entry.PackData.Data),
            IdleChatter = PackageRecordMap.AllowsIdleChatter(entry.PackData.Data),
            Greets = leaf is not null && PackageTreeConditions.GreetsOnArrival(entry.ProcTree, leaf, evaluate),
            GreetTopic = PackageTreeConditions.GreetTopicOf(entry.ProcTree, leaf, evaluate),
            Keeping = KeepingOf(entry, package.Kind),
            PackType = entry.PackData.Data?.Type ?? 0,
            Sneak = PackageRecordMap.AlwaysSneaks(entry.PackData.Data),
        };
    }

    // Invariant: PKDT types below 0x12 are the old-style packages; 0x12 and 0x13 run a procedure tree.
    private static PackageKeeping? KeepingOf(PackageEntry entry, PackageProcedureKind kind)
    {
        if (entry.PackData.Data is not { } data) return null;
        var schedule = entry.PackData.Schedule;
        var needsDone = data.Type >= 0x12 || kind is not (PackageProcedureKind.Eat or PackageProcedureKind.Sleep
            or PackageProcedureKind.Wander or PackageProcedureKind.Sandbox);
        return new PackageKeeping(data.Flags, schedule?.Hour ?? -1, schedule?.Minute ?? -1, schedule?.DurationMinutes ?? 0, needsDone,
            kind is PackageProcedureKind.Travel or PackageProcedureKind.Activate);
    }

    private static ActivePackage WithGreetPlaces(PackageEntry entry, PackageProcedureNode? leaf,
        Func<IReadOnlyList<BehaviorCondition>, RuleVerdict>? evaluate, ActivePackage package)
    {
        var (wait, player) = PackageTreeConditions.GreetPlacesOf(entry.ProcTree, leaf, evaluate);
        return package with { GreetWait = wait, GreetPlayer = player };
    }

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
        if (kind == PackageProcedureKind.UseWeapon) return PackageRecordMap.WeaponPackageOf(entry.Key.ToString(), entry.Procedure, entry.ProcTree, leaf ?? activeLeaf);
        if (kind == PackageProcedureKind.Flee && activeLeaf is not null) return FleePackage(entry, leaf, activeLeaf, kind);
        if (activeLeaf is null) return null;
        if (kind == PackageProcedureKind.Wait)
        {
            return new ActivePackage(entry.Key.ToString(), kind, Procedure: entry.Procedure)
            {
                Wait = PackageRecordMap.WaitOf(entry.ProcTree, activeLeaf),
            };
        }
        if (kind == PackageProcedureKind.HoldPosition)
        {
            var (anchor, radius, staysPut) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, anchor, radius, entry.Procedure)
            {
                StaysPut = staysPut,
                Hold = PackageRecordMap.HoldOf(entry.ProcTree, activeLeaf),
            };
        }
        if (kind == PackageProcedureKind.Headtrack || kind == PackageProcedureKind.KeepAnEyeOn)
        {
            var head = PackageRecordMap.HeadtrackOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, head.Target, Procedure: entry.Procedure)
            {
                Headtrack = head,
            };
        }
        if (kind == PackageProcedureKind.GuardArea)
        {
            var guard = PackageRecordMap.GuardOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, guard?.Area, guard?.RadiusMeters ?? 0f, entry.Procedure)
            {
                Guard = guard,
            };
        }
        if (kind is PackageProcedureKind.UseItemAt or PackageProcedureKind.Find or PackageProcedureKind.Acquire)
        {
            var action = PackageRecordMap.ItemActionOf(entry.ProcTree, activeLeaf, consume: kind == PackageProcedureKind.UseItemAt);
            return new ActivePackage(entry.Key.ToString(), kind, action.Location ?? action.Target, Procedure: entry.Procedure)
            {
                ItemAction = action,
            };
        }
        if (kind is PackageProcedureKind.Say or PackageProcedureKind.Dialogue or PackageProcedureKind.ForceGreet)
        {
            var speech = PackageRecordMap.SpeechOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, speech.Target, Procedure: entry.Procedure)
            {
                Speech = speech,
                Greets = kind == PackageProcedureKind.ForceGreet,
                GreetTopic = speech.Topic,
            };
        }
        if (kind is PackageProcedureKind.LockDoors or PackageProcedureKind.UnlockDoors)
        {
            var door = PackageRecordMap.DoorActionOf(entry.ProcTree, activeLeaf, isLock: kind == PackageProcedureKind.LockDoors);
            return new ActivePackage(entry.Key.ToString(), kind, door.Target, Procedure: entry.Procedure)
            {
                DoorAction = door,
            };
        }
        if (kind == PackageProcedureKind.Accompany)
        {
            var (target, radius, staysPut) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, target, radius, entry.Procedure)
            {
                StaysPut = staysPut,
                Follow = PackageTreeConditions.FollowOf(entry.ProcTree, activeLeaf),
            };
        }
        if (kind == PackageProcedureKind.Range || kind == PackageProcedureKind.UseMagic)
        {
            var (target, radius, staysPut) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
            return new ActivePackage(entry.Key.ToString(), kind, target, radius, entry.Procedure)
            {
                StaysPut = staysPut,
                Aim = target,
            };
        }
        return null;
    }

    private static bool IsFlightKind(PackageProcedureKind kind) =>
        kind is PackageProcedureKind.Hover or PackageProcedureKind.Orbit;

    private static ActivePackage EscortPackage(PackageEntry entry, PackageProcedureKind kind, PackageProcedureNode activeLeaf)
    {
        var escort = PackageRecordMap.EscortOf(entry.ProcTree, activeLeaf);
        return new ActivePackage(entry.Key.ToString(), kind, escort.Destination, escort.RadiusMeters, entry.Procedure)
        {
            Escortee = escort.Escortee,
            WaitMeters = escort.WaitMeters,
        };
    }

    private static ActivePackage ActivatePackage(PackageEntry entry, PackageProcedureKind kind, PackageProcedureNode activeLeaf)
    {
        var self = PackageRecordMap.TargetsSelf(entry.ProcTree, activeLeaf);
        var (target, reach, _) = self ? default : PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
        return new ActivePackage(entry.Key.ToString(), kind, target, reach, entry.Procedure) { OnSelf = self };
    }

    private static ActivePackage FlightPackage(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode activeLeaf, PackageProcedureKind kind)
    {
        if (leaf is null && activeLeaf.Conditions.Count > 0)
            return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        var (center, reach) = PackageTreeConditions.InputAt(entry.ProcTree, activeLeaf, 0)?.Location is { } place
            ? PackageRecordMap.LocationOf(place)
            : default;
        return new ActivePackage(entry.Key.ToString(), kind, center, reach, entry.Procedure)
        {
            Flight = PackageTreeConditions.FlightOf(entry.ProcTree, activeLeaf),
        };
    }

    private static ActivePackage FleePackage(PackageEntry entry, PackageProcedureNode? leaf, PackageProcedureNode activeLeaf, PackageProcedureKind kind)
    {
        if (leaf is null && activeLeaf.Conditions.Count > 0)
            return new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Unsupported, Procedure: entry.Procedure);
        var flee = PackageRecordMap.FleeOf(entry.ProcTree, activeLeaf);
        var anchor = flee?.Area ?? (flee?.Threat is null ? PackageRecordMap.LocationOf(entry.PackData).Anchor : null);
        return new ActivePackage(entry.Key.ToString(), kind, anchor, flee?.RadiusMeters ?? 0f, entry.Procedure) { Flee = flee };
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
        package = new ActivePackage(entry.Key.ToString(), kind, boundAnchor, boundRadius, entry.Procedure)
        {
            StaysPut = boundOwn,
            Sandbox = kind == PackageProcedureKind.Sandbox ? PackageTreeConditions.SandboxOf(entry.ProcTree, activeLeaf) : null,
        };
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
        var flight = leaf is not null && PackageRecordMap.IsFlyingPackage(entry.ProcTree, leaf)
            ? PackageTreeConditions.FlightOf(entry.ProcTree, leaf)
            : null;
        package = new ActivePackage(entry.Key.ToString(), PackageProcedureKind.Travel, boundAnchor, boundRadius, entry.Procedure)
        {
            StaysPut = boundAnchor is null,
            Flight = flight,
        };
        return true;
    }

    private static bool DestinationResolves(PackageLocation destination) =>
        PackageRecordMap.LocationOf(destination).Anchor is not null || PackageRecordMap.IsOwnPosition(destination);

    private static bool TryTreePackage(PackageEntry entry, PackageProcedureNode? activeLeaf, PackageProcedureKind kind, out ActivePackage package)
    {
        package = null!;
        var (treeAnchor, treeRadius, treeOwnPos) = PackageRecordMap.BoundAnchorOf(entry.ProcTree, activeLeaf);
        if (treeAnchor is null && !treeOwnPos) return false;
        package = new ActivePackage(entry.Key.ToString(), kind, treeAnchor, treeRadius, entry.Procedure)
        {
            StaysPut = treeOwnPos,
            Patrol = PatrolFor(entry, activeLeaf, kind),
            Follow = FollowFor(entry, activeLeaf, kind),
            Sit = SitFor(entry, activeLeaf, kind),
        };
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
        return new ActivePackage(entry.Key.ToString(), kind, anchor, radius, entry.Procedure)
        {
            StaysPut = staysPut,
            Patrol = PatrolFor(entry, activeLeaf, kind),
            Follow = FollowFor(entry, activeLeaf, kind),
            Sit = SitFor(entry, activeLeaf, kind),
        };
    }

    private static void NoteUnresolvedLocation(PackageEntry entry, PackageAnchor? anchor, bool staysPut)
    {
        if (anchor == null && entry.PackData.Locations.Count > 0 && !staysPut)
            Note($"{entry.Key}:location", () => $"stub, location type {RadicleEnvironment.PackageLocationTypeName(entry.PackData.Locations[0].Type) ?? entry.PackData.Locations[0].Type.ToString()} of {entry.Key} is not resolved; the actor's own position stands in.");
    }

    private static NpcFacts FactsOf(FormKey npc)
    {
        Note("facts:base-keywords", () => "stub, HasKeyword sees base-record keywords and script changes; perk keywords and equipped-item keywords are not seen.");
        return PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc), out var facts,
            ex => GD.PrintErr($"[Package] {npc}: NPC_ condition facts unavailable ({ex.GetType().Name}: {ex.Message})."))
            ? facts
            : NpcFacts.Unknown;
    }

    private static double? GlobalOf(FormKey key) =>
        PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).GlobalValue(key), out var value,
            ex => GD.PrintErr($"[Package] {key}: GLOB value unavailable ({ex.GetType().Name}: {ex.Message})."))
            ? value
            : null;

    private static void NoteUndecided(ActorIdentity actor, PackageEntry entry, PackageCandidateInput input, CandidateOutcome reason) =>
        Note($"{actor.RefKey}|{entry.Key}", () => reason == CandidateOutcome.ConditionUnevaluable
            ? $"{actor.RefKey}: stub, package {entry.Key} cannot be decided, condition function {RadicleCtdaAdapter.Evaluate(input.Conditions, input.Values).FirstUnevaluableFunction} has no value for this actor; no package selected."
            : $"{actor.RefKey}: stub, package {entry.Key} cannot be decided, its schedule is not evaluable; no package selected.");

    private static void Note(string once, Func<string> message)
    {
        if (Noted.Add(once)) GD.Print($"[Package] {message()}");
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Idles;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using ConditionRunOn = Radicle.Interop.ConditionRunOn;
using FormKey = Radicle.Interop.FormKey;
using LiveSubject = Radicle.Interop.LiveSubject;

namespace OpenCommonwealth;

internal static class PapyrusActorIdleFacts
{
    private static readonly Dictionary<string, string> Roots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> UnknownGraphs = new(StringComparer.Ordinal);
    private static int _session = -1;
    private static (int Session, IdleSelector Selector)? _tree;

    internal static readonly IdleChains Chains = new();

    private static void DropOtherSessions()
    {
        if (_session == GameLoader.SessionId) return;
        Roots.Clear();
        Chains.Clear();
        UnknownGraphs.Clear();
        _session = GameLoader.SessionId;
    }

    internal static IdleNode? ReadNode(RecordSource records, FormKey key)
    {
        if (records.Winner(key) is not { } record || records.Info(record).Signature != "IDLE") return null;
        var idle = records.Environment.IdlePaired(record);
        return new IdleNode(RecordKey.Format(records.Info(record).FormKey), KeyOf(idle.Parent), KeyOf(idle.Previous),
            idle.BehaviorGraph, idle.AnimationEvent, idle.IsSequence, idle.IsBlocking);
    }

    internal static IdleSelector Selector(RecordSource records)
    {
        if (_tree is { } cached && cached.Session == GameLoader.SessionId) return cached.Selector;
        var nodes = records.Environment.LiveWinnersOf("IDLE")
            .Select(record => ReadNode(records, records.Info(record).FormKey))
            .OfType<IdleNode>()
            .ToList();
        var selector = new IdleSelector(nodes);
        _tree = (GameLoader.SessionId, selector);
        return selector;
    }

    internal static IReadOnlyList<string> UsableGraphs(RecordSource records, Node3D puppet, ActorIdentity? identity, bool isPlayer, bool inFurniture)
    {
        DropOtherSessions();
        var furniture = RadicleFurnitureRecords.For(records);
        (string Npc, string Ref)? keys = isPlayer ? (PlayerIdentity.PlayerBaseKey, PlayerIdentity.PlayerRefKey) : null;
        if (FurnitureClipSource.Resolve(furniture, puppet, keys, out var failure) is not { } actor) return Unknown(puppet, failure);
        string? root;
        try { root = RootGraph(records, actor.Race, Female(records, puppet, isPlayer)); }
        catch (Exception ex) when (ex is Radicle.Interop.RadicleException or IOException or ArgumentException) { return Unknown(puppet, ex.Message); }
        if (root is null) return Unknown(puppet, "its race names no readable root behaviour graph");
        var rows = FurnitureClipDirs.RaceChain(key => FurnitureRaceClipLookup.ReadRace(furniture, key), actor.Race);
        return IdleGraphs.Known(root, IdleGraphs.Subgraphs(rows, actor.Keywords.Cast<FormKey?>().ToHashSet(),
            WeaponKeywords(records, furniture, puppet, identity, isPlayer), inFurniture, isPlayer));
    }

    private static IReadOnlyList<string> Unknown(Node3D puppet, string reason)
    {
        if (UnknownGraphs.Add(puppet.Name.ToString()))
            GD.PushWarning($"[Papyrus] Idle: the behaviour graphs of {puppet.Name} are unknown, named idles are not checked against them: {reason}.");
        return [];
    }

    internal static bool? Verdict(RecordSource records, string idleKey, string actorKey, string? targetKey, string whenUnknown)
    {
        if (!GameLoader.TryParseKey(idleKey, out var key) || records.Winner(key) is not { } record) return null;
        var rows = records.Conditions(record);
        if (rows.Count == 0) return true;
        var store = EngineLiveState.Store;
        records.PrimePlayer(store);
        RefreshCell(store, actorKey);
        RefreshCell(store, targetKey);
        var typed = records.Environment.ConditionParameters(record, rows);
        var globals = new List<FormKey>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Function == ConditionFunctions.GetGlobalValue && ConditionFunctions.FormOf(typed[i].Param1) is { } read) globals.Add(read);
            if ((rows[i].FlagsByte & ConditionFunctions.FlagUseGlobal) != 0 && ConditionFunctions.FormOf(typed[i].Comparison) is { } compared) globals.Add(compared);
        }
        store.PrimeGlobals(globals, global => RadicleNpcRecords.For(records).GlobalValue(global));
        var subject = StoreLiveState.PackageSubjects(actorKey, _ => null);
        var target = StoreLiveState.PackageSubjects(targetKey, _ => null);
        var live = new StoreLiveState(store, who => who.RunOn == (uint)ConditionRunOn.Target
            ? target(new LiveSubject((uint)ConditionRunOn.Subject, who.Reference, who.ReferenceRaw, who.Param3))
            : subject(who), knownQuestsOnly: true);
        var rules = rows.Select(row => new CtdaRule(row.FlagsByte, row.ComparisonRaw, row.Function, row.RunOn, row.Reference)).ToArray();
        var inputs = records.ConditionInputs(record, rows, live).Select(RadicleCtdaAdapter.ToInput).ToArray();
        var outcome = CtdaEvaluator.Evaluate(rules, inputs);
        if (outcome.Verdict == CtdaVerdict.Unevaluable)
            GD.PushWarning($"[Papyrus] Idle {idleKey} on {actorKey}: condition function {Radicle.Interop.ConditionFunctions.Info(outcome.FirstUnevaluableFunction)?.Name ?? outcome.FirstUnevaluableFunction.ToString()} cannot be evaluated; {whenUnknown}.");
        return outcome.Verdict == CtdaVerdict.Unevaluable ? null : outcome.Verdict == CtdaVerdict.True;
    }

    private static void RefreshCell(LiveStateStore store, string? key)
    {
        if (key is not null && ActorRegistry.Find(key)?.Node is { } node && RadiclePackageSource.CellOf(node) is { } cell)
            IdleSelector.Place(store, key, cell);
    }

    private static string? KeyOf(FormKey? form) => form is { } key ? RecordKey.Format(key) : null;

    private static bool Female(RecordSource records, Node3D puppet, bool isPlayer)
    {
        if (isPlayer) return puppet is IPlayerBody body && string.Equals(body.BodySex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
        var npc = puppet.GetMeta(NpcPuppetMeta.ResolvedMeta, "").AsString();
        if (npc.Length == 0) npc = puppet.GetMeta(NpcPuppetMeta.BaseKeyMeta, "").AsString();
        return GameLoader.TryParseKey(npc, out var key) && records.Winner(key) is { } record
            && records.Environment.NpcVisual(record, 1, 0).Female;
    }

    private static string? RootGraph(RecordSource records, FormKey race, bool female)
    {
        if (records.Winner(race) is not { } record
            || IdleGraphs.RaceProject(records.ReadPayload(record).Subrecords, female) is not { } project) return null;
        if (Roots.TryGetValue(project, out var cached)) return cached;
        if (ProjectRoot(project) is not { } root) return null;
        return Roots[project] = root;
    }

    private static string? ProjectRoot(string projectPath) =>
        OpenCommonwealth.Services.Hkx.HkxProjectChain.TryResolve(projectPath, out var resolved)
            ? resolved?.BehaviorPath
            : null;

    private static HashSet<FormKey?> WeaponKeywords(RecordSource records, IFurnitureRecords furniture, Node3D puppet, ActorIdentity? identity, bool isPlayer)
    {
        var weaponKey = isPlayer ? (puppet as PlayerController)?.WeaponKey
            : identity is null ? null : NpcCombatDriver.ReadCombatSetup(identity).WeaponKey;
        return weaponKey is not null && PlayRecordAccess.TryParseFormKey(weaponKey, out var weapon)
            ? NpcWeaponClips.Keywords(records, furniture, weapon, weaponKey)
            : [];
    }
}

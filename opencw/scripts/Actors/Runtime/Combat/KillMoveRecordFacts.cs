using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI;
using FormKey = Radicle.Interop.FormKey;
using HkbGraph = Radicle.Interop.HkbGraph;

namespace OpenCommonwealth;

internal sealed record KillMovePick(
    KillIdle Idle, string AttackerEntry, string VictimEntry, Animation AttackerClip, Animation VictimClip, bool FromBehind);

internal sealed class KillMoveRecordFacts
{
    public static KillMoveRecordFacts Shared { get; } = new();

    private readonly Dictionary<string, IReadOnlyList<HkbGraphFile>> _graphs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HkbGraph?> _parsed = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<KillIdle> _idles = [];
    private string? _rootAction;
    private object? _loadedFor;
    private int _loadedSession = int.MinValue;
    private int _graphSession = int.MinValue;

    internal sealed record HkbGraphFile(string Entry, HkbGraph Graph);

    private sealed record Subject(ActorIdentity Actor, string? WeaponKey);

    public KillMovePick? Pick(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, string? weaponKey) =>
        PickPaired(attacker, victim, attackerNode, weaponKey, lethal: true);

    public KillMovePick? PickPaired(ActorIdentity attacker, ActorIdentity victim, Node3D attackerNode, string? weaponKey, bool lethal)
    {
        if (UiRecordSources.Current()?.Records is not { } records) return null;
        Load(records);
        if (_rootAction is null) return null;
        var attackerModel = PairedRuntime.ModelOfNode(attackerNode);
        var victimModel = PairedRuntime.ModelOfNode(victim.Node);
        if (attackerModel is null || victimModel is null) return null;
        var attackerSkeleton = PairedRuntime.SkeletonOf(attackerModel);
        var victimSkeleton = PairedRuntime.SkeletonOf(victimModel);
        if (CreatureBehaviorDiscovery.BehaviorsFolderOf(attackerSkeleton) is not { } attackerFolder) return null;
        var victimFolder = CreatureBehaviorDiscovery.BehaviorsFolderOf(victimSkeleton);

        var subjects = new[]
        {
            new Subject(attacker, weaponKey ?? WeaponOf(attacker)),
            new Subject(victim, WeaponOf(victim)),
        };
        var behind = IsBehind(attackerNode, victim.Node);
        var angle = RelativeAngle(attackerNode, victim.Node);
        KillMovePick? pick = null;
        KillIdles.SelectCrossSpecies(
            _idles, _rootAction, attackerFolder, victimFolder, lethal,
            condition => ValueOf(records, condition, subjects, angle),
            global => GlobalVariables.Current.Get(RecordKey.Format(global)) ?? RadicleFormLookup.GlobalValue(RecordKey.Format(global)),
            idle =>
            {
                var idleFolder = idle.Graph is { Length: > 0 } ? KillIdles.FolderOf(idle.Graph) : attackerFolder;
                if (ClipsFor(idleFolder, victimFolder ?? idleFolder, idle) is not { } clips) return false;
                var attackerClip = PairedRuntime.ClipAt(clips.Attacker, attackerSkeleton);
                var victimClip = PairedRuntime.ClipAt(clips.Victim, victimSkeleton);
                if (attackerClip is null || victimClip is null)
                {
                    GD.PushWarning($"[KillMove] {idle.Event}: clip did not load ({clips.Attacker} / {clips.Victim})");
                    return false;
                }
                pick = new KillMovePick(idle, clips.Attacker, clips.Victim, attackerClip, victimClip, behind);
                return true;
            });
        return pick;
    }

    private void Load(IRecordReader records)
    {
        if (ReferenceEquals(_loadedFor, records) && _loadedSession == GameLoader.SessionId) return;
        _graphs.Clear();
        _parsed.Clear();
        _rootAction = null;
        _idles = [];
        if (!PlayRecordAccess.TryReadRecords(
            _ =>
            {
                _rootAction = KillIdles.RootAction(records);
                _idles = records.KillIdleRows();
            },
            ex => GD.PushWarning($"[KillMove] idle records did not load: {ex.Message}"))) return;
        foreach (var idle in _idles.Where(i => i.Conditions is null))
            GD.PushWarning($"[KillMove] conditions of idle {idle.Key} did not read; it is skipped");
        _loadedFor = records;
        _loadedSession = GameLoader.SessionId;
    }

    private (string Attacker, string Victim)? ClipsFor(string attackerFolder, string victimFolder, KillIdle idle)
    {
        var own = KillIdles.FolderOf(idle.Graph!) + "/" + System.IO.Path.GetFileName(idle.Graph!.Replace('\\', '/')).ToLowerInvariant();
        foreach (var file in GraphsIn(attackerFolder).OrderBy(g => g.Entry.Equals(own, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            if (KillClipResolver.Resolve(file.Graph, idle.Event!) is { } clips)
                return (KillClipResolver.EntryOf(attackerFolder, clips.Attacker), KillClipResolver.EntryOf(victimFolder, clips.Victim));
        if (!string.Equals(attackerFolder, victimFolder, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var file in GraphsIn(victimFolder))
                if (KillClipResolver.Resolve(file.Graph, idle.Event!) is { } clips)
                    return (KillClipResolver.EntryOf(attackerFolder, clips.Attacker), KillClipResolver.EntryOf(victimFolder, clips.Victim));
        }
        return null;
    }

    internal IReadOnlyList<HkbGraphFile> GraphsIn(string folder)
    {
        if (_graphSession != GameLoader.SessionId)
        {
            _graphs.Clear();
            _parsed.Clear();
            _graphSession = GameLoader.SessionId;
        }
        if (_graphs.TryGetValue(folder, out var cached)) return cached;
        var files = new List<HkbGraphFile>();
        var complete = true;
        try
        {
            foreach (var path in HkxArchiveIndex.ListUnder(folder))
                complete &= AddGraph(files, path);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[KillMove] behaviour graphs in {folder} did not load: {ex.Message}");
            complete = false;
        }
        if (complete) _graphs[folder] = files;
        return files;
    }

    private bool AddGraph(List<HkbGraphFile> files, string path)
    {
        try
        {
            if (!_parsed.TryGetValue(path, out var graph))
            {
                if (GameLoader.RadicleArchives.Read(path) is not { } bytes) return false;
                _parsed[path] = graph = OpenCommonwealth.Services.Hkx.HkxBehaviorParser.GraphFrom(bytes);
            }
            if (graph is not null) files.Add(new HkbGraphFile(path.Replace('\\', '/').ToLowerInvariant(), graph));
            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[KillMove] behaviour graph {path} did not load: {ex.Message}");
            return false;
        }
    }

    private const ushort GetRandomPercent = 77;
    private const ushort IsWeaponMagicOut = 101;
    private const ushort GetKnockStateEnum = 725;
    private const ushort IsSneaking = 286;
    private const ushort GetRelativeAngle = 584;
    private const ushort GetInFaction = 71;
    private const ushort GetIsID = 72;
    private const ushort GetIsRace = 69;
    private const ushort HasPerk = 448;
    private const ushort WornHasKeyword = 682;

    private static double? ValueOf(IRecordReader records, RecordCondition condition, Subject[] subjects, double angle)
    {
        var run = condition.Row.RunOn;
        if (run >= subjects.Length) return null;
        var subject = subjects[run];
        var actor = subject.Actor;
        var form = condition.Param1 is { } key ? RecordKey.Format(key) : null;
        return condition.Row.Function switch
        {
            GetRandomPercent => Random.Shared.Next(100),
            KillIdles.ShouldAttackKill => 1,
            IsWeaponMagicOut => run != 0 ? null : Flag(actor.Node is not PlayerController player || player.IsWeaponDrawn),
            GetKnockStateEnum => (int)(ActorCombat.Of(actor.Node)?.State.Knock ?? ActorKnock.Normal),
            IsSneaking => actor.Node is PlayerController { PlayerSneaking: true } ? 1 : 0,
            GetRelativeAngle => angle,
            GetInFaction => Factions(actor) is { } factions && condition.Param1 is { } faction ? Flag(factions.ContainsKey(faction)) : null,
            GetIsID => form is null ? null : Flag(Same(form, BaseOf(actor)) || Same(form, actor.BaseKey)),
            GetIsRace => condition.Param1 is { } race && FactsOf(actor)?.Race is { } own ? Flag(own.Equals(race)) : null,
            HasPerk => condition.Param1 is { } perk ? PerkHeld(records, actor, perk) : null,
            WornHasKeyword => form is null ? null : WeaponHasKeyword(records, subject.WeaponKey, form),
            _ => null,
        };
    }

    private static double Flag(bool value) => value ? 1 : 0;

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string BaseOf(ActorIdentity actor) => actor.Kind == ActorKind.Player ? PlayerIdentity.PlayerBaseKey : actor.NpcKey;

    private static NpcFacts? FactsOf(ActorIdentity actor)
    {
        if (!GameLoader.TryParseKey(BaseOf(actor), out var npc)) return null;
        return PlayRecordAccess.TryReadRecords(records => RadicleNpcRecords.For(records).FactsOf(npc), out var facts, ex => GD.PushWarning($"[KillMove] npc facts for {npc} did not load: {ex.Message}")) ? facts : null;
    }

    private static IReadOnlyDictionary<FormKey, int>? Factions(ActorIdentity actor) =>
        (actor.Kind == ActorKind.Player ? EngineLiveState.Store.Actor("player")?.Factions : null) ?? FactsOf(actor)?.Factions;

    private static double? PerkHeld(IRecordReader records, ActorIdentity actor, FormKey asked)
    {
        var perk = RecordKey.Format(asked);
        if (actor.Kind == ActorKind.Player) return Flag(PlayerPerks.Current.Has(perk));
        if (NpcPowerArmor.Wears(actor.RefKey, asked) == true) return 1;
        return records.NpcPerks(ActorTemplateChoices.Current.Root(actor.NpcKey, actor.RefKey, Radicle.Interop.Native.NpcTemplateSlot.SpellList)) is { } perks ? Flag(perks.Any(held => Same(RecordKey.Format(held.Perk), perk))) : null;
    }

    private static double WeaponHasKeyword(IRecordReader records, string? weaponKey, string keyword)
    {
        if (weaponKey is null) return Flag(Same(keyword, records.FindEditorId("WeaponTypeUnarmed", "KYWD")));
        return Flag(records.FormLinks(weaponKey, "KWDA").Contains(keyword, StringComparer.OrdinalIgnoreCase));
    }

    private static string? WeaponOf(ActorIdentity actor) =>
        actor.Kind == ActorKind.Player ? (actor.Node as PlayerController)?.WeaponKey : NpcCombatDriver.ReadCombatSetup(actor).WeaponKey;

    private static double RelativeAngle(Node3D attacker, Node3D victim)
    {
        var heading = victim.GlobalPosition - attacker.GlobalPosition;
        var facing = -victim.GlobalTransform.Basis.Z;
        var degrees = Mathf.RadToDeg(Mathf.Atan2(facing.X, facing.Z) - Mathf.Atan2(heading.X, heading.Z));
        return Mathf.PosMod(degrees, 360f);
    }

    private static bool IsBehind(Node3D attacker, Node3D victim) => RelativeAngle(attacker, victim) is < 90 or > 270;
}

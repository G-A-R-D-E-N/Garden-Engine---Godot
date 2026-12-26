using System.Runtime.CompilerServices;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusNativeBinder(PapyrusRuntime runtime) : IPapyrusNativeBinder
{
    private readonly ScriptedDoorLocks _doorLocks = PapyrusInventoryHost.CreateDoorLocks();
    private readonly CarryState _carriedForms = new();
    private readonly LoopingRefs _refLoops = LoopingRefs.Shared;
    private GameSession? Session => runtime.Session;

    [ModuleInitializer]
    internal static void RegisterFactory() =>
        PapyrusNativeBinderFactory.Create = node => new PapyrusNativeBinder((PapyrusRuntime)node);

    private static void RecordDeath(ActorCombat combat, string? killer)
    {
        NativeWorldState.Current.RecordDeath(combat.Identity.BaseKey, combat.Identity.RefKey);
        TryAutoClearLocation(combat);
    }

    private static void TryAutoClearLocation(ActorCombat combat)
    {
        if (combat.Identity.Node is not { } body || !Godot.GodotObject.IsInstanceValid(body) || !body.IsInsideTree()) return;
        const string RefTypesMeta = "fo4_location_ref_types";
        const string LocationMeta = "fo4_location_reference";
        if (!body.HasMeta(RefTypesMeta)) return;
        var refTypes = body.GetMeta(RefTypesMeta).AsString();
        if (!refTypes.Contains("Boss", System.StringComparison.OrdinalIgnoreCase)) return;
        string? location = body.HasMeta(LocationMeta) ? body.GetMeta(LocationMeta).AsString() : null;
        if (string.IsNullOrWhiteSpace(location))
        {
            for (Godot.Node? n = body; n is not null; n = n.GetParent())
            {
                if (n is Godot.Node3D cell && PlayCellSceneSession.CellFormKeyOf(cell) is { } cellKey)
                {
                    location = PlayerCellLocation.LocationOf(cellKey);
                    break;
                }
            }
        }
        if (string.IsNullOrWhiteSpace(location)) return;
        location = CanonicalLocationKey(location);
        if (string.IsNullOrWhiteSpace(location) || NativeWorldState.Current.IsCleared(location)) return;
        var root = body.GetTree()?.Root;
        if (root is null) return;
        var allBosses = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var placed in WorkshopLocationRefs.Placed(root, location, "Boss")) allBosses.Add(placed);
        foreach (var recordBoss in RecordBossRefs(location)) allBosses.Add(recordBoss);
        foreach (var extra in NativeWorldState.Current.LocationRefs.RefsOf(location, "Boss")) allBosses.Add(extra);
        if (allBosses.Count == 0) return;
        allBosses.Add(combat.Identity.RefKey);
        var session = ScriptRuntimeAccess.Of(body)?.Session;
        var services = session?.Services;
        foreach (var bossKey in allBosses)
        {
            if (SceneActorLookup.SameForm(bossKey, combat.Identity.RefKey)) continue;
            if (services is not null && services.ActorState.TryGetActorDead(bossKey, out var dead) && dead) continue;
            if (ActorRegistry.Find(bossKey) is { Node: { } node } && !NpcPuppetMeta.IsAlive(node)) continue;
            return;
        }
        double? gameHours = OpenCommonwealth.Services.Ui.Character.GlobalVariables.Current.Get("GameDaysPassed") is { } days && double.IsFinite(days)
            ? days * 24.0
            : null;
        NativeWorldState.Current.SetCleared(location, true, gameHours);
        session?.AnnounceRemote("OnLocationCleared", OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerId.ForForm(location));
    }

    private static string CanonicalLocationKey(string location)
    {
        if (OpenCommonwealth.Services.GameLoader.TryParseKey(location, out var parsed))
            return OpenCommonwealth.Services.Ui.Records.RecordKey.Format(parsed);
        if (PlayRecordAccess.TryReadRecords(records =>
                new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records).FindEditorId(location, "LCTN"),
                out var resolved, _ => { }) && !string.IsNullOrWhiteSpace(resolved))
            return resolved;
        return location;
    }

    private static System.Collections.Generic.IReadOnlyList<string> RecordBossRefs(string locationKey)
    {
        if (!OpenCommonwealth.Services.GameLoader.TryParseKey(locationKey, out var fk)) return [];
        if (!PlayRecordAccess.TryReadRecords(records =>
        {
            if (records.Winner(fk) is not { } locRecord) return [];
            var refs = new System.Collections.Generic.List<string>();
            var special = records.Environment.LocationRefTypes(locRecord).SpecialRefs;
            for (int i = 0; i < special.Count; i++)
            {
                var entry = special[i];
                if (entry.Removed) continue;
                var typeRec = records.Winner(entry.RefType);
                var typeEdid = typeRec is { } tr ? records.Info(tr).EditorId : null;
                if (typeEdid is not null && typeEdid.Contains("Boss", System.StringComparison.OrdinalIgnoreCase))
                    refs.Add(OpenCommonwealth.Services.Ui.Records.RecordKey.Format(entry.Reference));
            }
            return refs;
        }, out var result, _ => { })) return [];
        return result;
    }

    public void BindActorSystems()
    {
        if (Session is null || runtime.Flow.ActorEventsBound) return;
        PapyrusWorldSystemBinder.BindAll(runtime, Session, _doorLocks, _carriedForms, _refLoops);
        var queries = new PapyrusScriptQueryHost(runtime);
        ActorCombat.Killed -= RecordDeath;
        ActorCombat.Killed += RecordDeath;
        new QueryNativeAdapters(Session.Host, queries, NativeWorldState.Current).Bind();
        new SenseNativeAdapters(Session.Host, queries).Bind();
        new FindNativeAdapters(Session.Host, queries).Bind();
        new MagicScriptNativeAdapters(Session.Host, queries, runtime.ActiveMagicEffects, runtime.EffectBindings).Bind();
        if (Session.Services is { } services)
            new WorldSwitchNativeAdapters(
                Session.Host,
                queries,
                services.InputLayers,
                NativeWorldState.Current,
                ReferenceOverrides.Current,
                LiveOwnerRecordKinds.Instance).Bind();
        new VisualEffectNativeAdapters(Session.Host, new PapyrusVisualEffectHost(runtime)).Bind();
        new PlacementNativeAdapters(Session.Host, new PapyrusPlacementHost(runtime), NativeWorldState.Current).Bind();
        new ActorBodyNativeAdapters(Session.Host, new PapyrusActorBodyHost(runtime), NativeWorldState.Current).Bind();
        new TrapNativeAdapters(Session.Host, new PapyrusTrapHost(runtime)).Bind();
        runtime.Flow.BindActorEvents(Session);
    }

    public void AdoptQuestNatives() => PapyrusWorldSystemBinder.AdoptQuestNatives(Session);

    private sealed class LiveOwnerRecordKinds : IOwnerRecordKinds
    {
        public static readonly LiveOwnerRecordKinds Instance = new();

        public bool IsFaction(string formKey) =>
            GameLoader.TryParseKey(formKey, out var form)
            && PlayRecordAccess.TryReadRecords(records => records.Winner(form) is { } rec && records.Info(rec).Signature == "FACT", out var isFact)
            && isFact;
    }
}

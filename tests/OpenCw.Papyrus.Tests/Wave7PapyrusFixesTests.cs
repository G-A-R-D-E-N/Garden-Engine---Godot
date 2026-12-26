namespace OpenCw.Papyrus.Tests;

using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Actors;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class Wave7PapyrusFixesTests
{
    private const string ActorKey = "000010:Test.esm";
    private const string ItemKey = "000020:Test.esm";
    private const string SpellKey = "000030:Test.esm";
    private const string CellKey = "000040:Test.esm";
    private const string LocKey = "000050:Test.esm";
    private const string ZoneKey = "000060:Test.esm";
    private const string PartKey = "000070:Test.esm";
    private const string ExtraPartKey = "000071:Test.esm";

    private sealed class RecordingHost : IScriptHost
    {
        public Dictionary<NativeId, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue>> Natives { get; } = new();
        public List<long> CompletedTokens { get; } = new();

        public EvidenceGate Gate { get; } = TestHosts.DefaultGate();
        public ScriptOverrideRegistry? Overrides { get; set; }
        public int WaitingCount => 0;

        public PapyrusValue Invoke(string script, string function, PapyrusValue receiver, params PapyrusValue[] args) =>
            Natives[new NativeId(script, function)](receiver, args);

        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body,
            NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            Natives[native] = (_, args) => body(args);

        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
            NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            Natives[native] = body;

        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body,
            NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
        {
            Natives[native] = (_, args) => body(args);
            return true;
        }

        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body,
            NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null)
        {
            Natives[native] = body;
            return true;
        }

        public bool CompleteLatent(long token, PapyrusValue result)
        {
            CompletedTokens.Add(token);
            return true;
        }

        public bool IsNativeRegistered(NativeId id) => Natives.ContainsKey(id);
        public IReadOnlyList<ScriptInstance> Instances => Array.Empty<ScriptInstance>();
        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null,
            PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) => throw new NotSupportedException();
        public void Discard(ScriptInstance instance) { }
        public VmResult Initialize(ScriptInstance instance) => throw new NotSupportedException();
        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] args) => throw new NotSupportedException();
        public bool HasScript(string name) => false;
        public bool HasInvalidParentChain(string name) => false;
        public int RunStep(int budget) => 0;
        public bool TryReadScalarProperty(ScriptInstance instance, string name, out object value) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private sealed class StubQueryHost : IScriptQueryHost, IScriptMagicHost, IScriptVisualEffectHost, IScriptPlacementHost, IScriptActorBodyHost
    {
        public List<string> Warnings { get; } = new();
        public string? LastMovedToEditor { get; private set; }
        public int LastEquipIndex { get; private set; } = -1;
        public string? LastInterrupted { get; private set; }
        public (string Actor, string Variable, double Value)? LastSubGraphVar { get; private set; }
        public (string Actor, string Event)? LastSubGraphAnim { get; private set; }
        public (string Anchor, string Base, int LevelMod, string? Zone)? LastPlaceActor { get; private set; }
        public (string Anchor, string Node, string Form, int Count, bool Persist, bool Disabled, bool DeleteWhenAble, bool Attach)? LastPlaceAtNode { get; private set; }
        public (string Actor, int Stage)? LastCriticalStage { get; private set; }

        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings.Add(message);
        public (double X, double Y, double Z)? AnglesOf(string refKey) => (0, 0, 0);
        public (double X, double Y, double Z)? PositionOf(string refKey) => (0, 0, 0);
        public bool? MapMarkerVisible(string refKey) => false;
        public IReadOnlyList<string> RecordRefTypes(string refKey) => Array.Empty<string>();
        public bool FurnitureInUse(string refKey) => false;
        public bool IsInMenuMode() => false;
        public bool IsAiEnabled(string actorKey) => true;
        public string? EquippedWeaponOf(string actorKey) => ItemKey;
        public string? EquippedWeaponOf(string actorKey, int equipIndex) { LastEquipIndex = equipIndex; return equipIndex == 2 ? SpellKey : ItemKey; }
        public bool MoveToEditorLocation(string refKey) { LastMovedToEditor = refKey; return true; }
        public string? AmmoOf(string weaponKey) => null;
        public int CombatStateOf(string actorKey) => 0;
        public int SleepStateOf(string actorKey) => 0;
        public bool? Detects(string observerKey, string targetKey) => false;
        public bool? CellIsInterior(string cellKey) => false;
        public bool CellIsAttached(string cellKey) => true;
        public string? EncounterZoneOf(string refKey) => null;
        public string? EditorLocationOf(string refKey) => null;
        public bool IsDeleted(string refKey) => false;
        public EngineObjectReference? ContainerOf(string refKey) => null;
        public long InventoryValueOf(string refKey) => 0;
        public string? ActorValueForm(string editorId) => $"AVIF:{editorId}";
        public void Cast(string spellKey, string casterKey, string targetKey) { }
        public void InterruptCast(string refKey) => LastInterrupted = refKey;
        public IReadOnlyList<string> KeywordsOf(string effectKey) => Array.Empty<string>();
        public IReadOnlyList<string> CarriedEffectsOf(string refKey) => Array.Empty<string>();
        public void Play(string effectKey, string targetKey, double seconds, string? facingKey) { }
        public void Stop(string effectKey, string targetKey) { }
        public bool RejectSubGraph { get; set; }
        public bool SetSubGraphFloatVariable(string actorKey, string variableName, double value) { LastSubGraphVar = (actorKey, variableName, value); return !RejectSubGraph; }
        public bool PlaySubGraphAnimation(string actorKey, string eventName) { LastSubGraphAnim = (actorKey, eventName); return !RejectSubGraph; }
        public ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey) => PlaceActor(anchorKey, actorBaseKey, 4, null);
        public ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey, int levelMod, string? encounterZoneKey) { LastPlaceActor = (anchorKey, actorBaseKey, levelMod, encounterZoneKey); return new ScriptPlacement(actorBaseKey, "dyn1", "Actor"); }
        public ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool disabled) => PlaceAtNode(anchorKey, node, formKey, count, false, disabled, false, false);
        public ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool forcePersist, bool disabled, bool deleteWhenAble, bool attach) { LastPlaceAtNode = (anchorKey, node, formKey, count, forcePersist, disabled, deleteWhenAble, attach); return new ScriptPlacement(formKey, "dyn2", "ObjectReference"); }
        public ScriptPlacement? Drop(string holderKey, string? itemKey, int count, bool disabled) => null;
        public bool HasBodyPart(string actorKey, string part) => true;
        public bool Dismember(string actorKey, string part, bool explode) => true;
        public void SetAlpha(string actorKey, double alpha) { }
        public void SwitchToPowerArmor(string actorKey, string? furnitureKey) { }
        public void ApplyCriticalStage(string actorKey, int stage) => LastCriticalStage = (actorKey, stage);
    }

    private static PapyrusValue Obj(string key, string type = "ObjectReference") =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });

    [Fact]
    public void ControlQueriesAndFastTravelLayerReflectDisabledFlags()
    {
        var input = new InputLayerService();
        var layer = input.CreateLayer(InputLayerFlags.None, "test");
        var host = new RecordingHost();
        new WorldSwitchNativeAdapters(host, new StubQueryHost(), input, new NativeWorldState(), new ReferenceOverrides()).Bind();

        var layerObj = Obj($"InputEnableLayer:{layer}", "InputEnableLayer");
        Assert.True(host.Invoke("InputEnableLayer", "IsFastTravelEnabled", layerObj).Flag);
        host.Invoke("InputEnableLayer", "DisableFastTravel", layerObj);
        Assert.False(host.Invoke("InputEnableLayer", "IsFastTravelEnabled", layerObj).Flag);

        input.SetLayerControlEnabled(layer, InputLayerFlags.CamSwitch | InputLayerFlags.Sneaking | InputLayerFlags.Menu
            | InputLayerFlags.Activate | InputLayerFlags.JournalTabs | InputLayerFlags.Vats
            | InputLayerFlags.Favorites | InputLayerFlags.Running | InputLayerFlags.Sprinting, false);

        Assert.False(UiAudioServiceNativeAdapters.IsCamSwitchControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsSneakingControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsMenuControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsActivateControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsJournalControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsVATSControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsFavoritesControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsRunningControlsEnabled(input));
        Assert.False(UiAudioServiceNativeAdapters.IsSprintingControlsEnabled(input));

        UiAudioServiceNativeAdapters.ForceThirdPerson(input);
        Assert.Equal(1, input.ForceThirdPersonCount);
    }

    [Fact]
    public void CoreNativesSetAiDrivenCloseMenuResolveAvsAndMoveToEditorLocation()
    {
        var actors = new ActorStateService();
        RefuseServiceNativeAdapters.SetPlayerAiDriven(actors, true);
        Assert.True(actors.IsPlayerAiDriven);
        RefuseServiceNativeAdapters.SetPlayerAiDriven(actors, false);
        Assert.False(actors.IsPlayerAiDriven);

        var ui = new UiMenuService();
        Assert.True(ui.OpenMenu("PauseMenu"));
        Assert.Contains(new NativeId("UI", "CloseMenu"), UiMenuServiceNativeAdapters.Adopted);
        Assert.True(UiMenuServiceNativeAdapters.CloseMenu(ui, new[] { EngineValue.FromString("PauseMenu") }));
        Assert.False(ui.IsMenuOpen("PauseMenu"));
        Assert.False(UiMenuServiceNativeAdapters.CloseMenu(ui, new[] { EngineValue.FromString("PauseMenu") }));

        var host = new RecordingHost();
        var queries = new StubQueryHost();
        new QueryNativeAdapters(host, queries, new NativeWorldState()).Bind();
        Assert.True(QueryNativeAdapters.ActorValueGetters.Count >= 30);
        foreach (var (fn, editorId) in QueryNativeAdapters.ActorValueGetters)
            Assert.Equal($"AVIF:{editorId}", (host.Invoke("Game", fn, PapyrusValue.None).Reference as EngineObjectReference)?.Identity);

        host.Invoke("ObjectReference", "MoveToMyEditorLocation", Obj(ActorKey, "Actor"));
        Assert.Equal(ActorKey, queries.LastMovedToEditor);

        Assert.Equal(SpellKey, (host.Invoke("Actor", "GetEquippedWeapon", Obj(ActorKey, "Actor"), PapyrusValue.FromInt(2)).Reference as EngineObjectReference)?.Identity);
        Assert.Equal(2, queries.LastEquipIndex);
    }

    [Fact]
    public void UtilityWaitPausesInMenuModeWhileWaitMenuModeAdvances()
    {
        var host = new RecordingHost();
        var ui = new UiMenuService();
        var adapter = new ChargenNativeAdapters(host, TestHosts.DefaultGate(), new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } })
        {
            UiMenus = ui,
        };
        Assert.True(ui.OpenMenu("PauseMenu"));
        var gameWait = adapter.BeginUtilityWait(1.0);
        var menuWait = adapter.BeginUtilityWaitMenuMode(1.0);
        adapter.Wait3DLoadTimeoutSeconds = 0.5;
        Assert.False(adapter.TryBeginWaitFor3DLoad(ItemKey, out var loadWait));
        Assert.NotNull(loadWait);

        adapter.Tick(1.5);
        Assert.Contains(menuWait, host.CompletedTokens);
        Assert.Contains(loadWait!.Value, host.CompletedTokens);
        Assert.DoesNotContain(gameWait, host.CompletedTokens);

        ui.CloseMenu("PauseMenu");
        adapter.Tick(1.5);
        Assert.Contains(gameWait, host.CompletedTokens);
    }

    [Fact]
    public void ActorLimbsRaiseFullPartialAndHealCrippleEvents()
    {
        var owner = PapyrusOwnerId.ForPlacedReference(ItemKey, ActorKey);
        var limbs = new ActorLimbs { CrippleFraction = 0.0f };
        var seen = new List<(ActorBodyPart Part, bool Partial, bool Crippled, string? ActorValueKey)>();
        limbs.CrippledChanged += (_, part, partial, crippled, avKey) => seen.Add((part, partial, crippled, avKey));

        limbs.Apply(owner, ActorBodyPart.LeftArm, 0.55);
        limbs.Apply(owner, ActorBodyPart.LeftArm, 0.60);
        limbs.Heal(owner, ActorBodyPart.LeftArm, 0.50);

        Assert.Contains((ActorBodyPart.LeftArm, true, true, null), seen);
        Assert.Contains((ActorBodyPart.LeftArm, false, true, null), seen);
        Assert.Contains((ActorBodyPart.LeftArm, false, false, null), seen);
        Assert.Equal("LeftAttackCondition", ActorLimbs.ActorValueNameOf(ActorBodyPart.LeftArm));
    }

    [Fact]
    public void ActorLimbsPassRuleActorValueKeyWhenPresent()
    {
        var owner = PapyrusOwnerId.ForPlacedReference(ItemKey, ActorKey);
        var limbs = new ActorLimbs(new FixedBodyPartSource("0002D4:Test.esm")) { CrippleFraction = 0.0f };
        var seen = new List<string?>();
        limbs.CrippledChanged += (_, _, _, _, avKey) => seen.Add(avKey);

        limbs.Apply(owner, ActorBodyPart.LeftArm, 0.55);
        limbs.Apply(owner, ActorBodyPart.LeftArm, 0.60);
        limbs.Heal(owner, ActorBodyPart.LeftArm, 0.50);

        Assert.Equal(new string?[] { "0002D4:Test.esm", "0002D4:Test.esm", "0002D4:Test.esm" }, seen);
    }

    private sealed class FixedBodyPartSource(string actorValueKey) : IActorBodyPartSource
    {
        public IReadOnlyList<ActorBodyPartRule> Rules(PapyrusOwnerId actor) =>
            new[] { new ActorBodyPartRule(ActorBodyPart.LeftArm, 1f, 1f, actorValueKey) };
    }

    [Fact]
    public void DropScriptWaitsDropsAndRestoresMenuModeWaits()
    {
        var host = new RecordingHost();
        var ui = new UiMenuService();
        ui.OpenMenu("PauseMenu");
        var adapter = new ChargenNativeAdapters(host, TestHosts.DefaultGate(), new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } })
        {
            UiMenus = ui,
        };
        var menuWait = adapter.BeginUtilityWaitMenuMode(1.0);
        var restore = adapter.DropScriptWaits();

        adapter.Tick(2.0);
        Assert.DoesNotContain(menuWait, host.CompletedTokens);

        restore();
        adapter.Tick(2.0);
        Assert.Contains(menuWait, host.CompletedTokens);
    }

    [Fact]
    public void VisualEffectHostWarnsOnRejectedSubGraphCalls()
    {
        var host = new RecordingHost();
        var stub = new StubQueryHost { RejectSubGraph = true };
        new VisualEffectNativeAdapters(host, stub).Bind();

        host.Invoke("Actor", "SetSubGraphFloatVariable", Obj(ActorKey, "Actor"), PapyrusValue.FromString("fSpeed"), PapyrusValue.FromFloat(1.0));
        host.Invoke("Actor", "PlaySubGraphAnimation", Obj(ActorKey, "Actor"), PapyrusValue.FromString("StartAnim"));

        Assert.Equal(2, stub.Warnings.Count);
    }

    [Fact]
    public void RemoveHeadPartRefusesWhenSinkRejectsWithoutMutatingState()
    {
        var service = new ActorPresentationService(new RejectingHeadPartSink());
        Assert.False(service.RemoveHeadPart(ActorKey, PartKey));
    }

    private sealed class RejectingHeadPartSink : IActorPresentationService
    {
        public bool PlayIdleAnimation(string actorRefKey, string idleKey) => false;
        public bool PlayGamebryoAnimation(string refKey, string animName, bool backwards = false) => false;
        public bool SendAnimationEvent(string refKey, string eventName) => false;
        public bool SetLookAtTarget(string actorRefKey, string? targetRefKey, bool pathingLookAt) => false;
        public bool ClearLookAtTarget(string actorRefKey) => false;
        public bool SetHeadTrackingEnabled(string actorRefKey, bool enabled) => false;
        public bool SetExpressionOverride(string actorRefKey, int moodIndex, double strength) => false;
        public bool ClearExpressionOverride(string actorRefKey) => false;
        public bool AttachHeadPart(string actorRefKey, string headPartKey) => false;
        public bool RemoveHeadPart(string actorRefKey, string headPartKey, bool removeExtraParts = false) => false;
        public bool UpdateBodyPreset(string actorRefKey, string presetJson) => false;
    }

    [Fact]
    public void CastSpellEmitsSpellCastForInstantOnlyDelivery()
    {
        var castEvents = new List<(string Caster, string Spell)>();
        var active = new ActiveMagicEffects();
        var spells = MagicEffectApplication.WithImmediate(active, (_, _, _) => (Array.Empty<ResolvedMagicModifier>(), true));
        var actors = new LiveActorValueService(
            new ActorStateService(),
            new ActorValueOverlay(),
            active,
            (string _, string _, out string source) => { source = string.Empty; return null; },
            new LiveActorHosts(Runtime: new LiveActorRuntime(new ActorRuntimeOverlay(), Spells: spells, SpellCast: (c, s) => castEvents.Add((c, s)))));

        Assert.False(actors.CastSpell(SpellKey, ActorKey, ActorKey));
        Assert.Equal(new[] { (ActorKey, SpellKey) }, castEvents);
    }

    [Fact]
    public void ReferenceItemEventsKeepQueueNamesCleanAndExposeNewEventNames()
    {
        var events = new ReferenceItemEvents(new EventRegistrations());
        events.ItemEquipped(ActorKey, ItemKey);
        events.ItemUnequipped(ActorKey, ItemKey);
        events.LimbCrippled(ActorKey, "LeftAttackCondition", partial: false, crippled: true);
        events.LimbCrippled(ActorKey, "LeftAttackCondition", partial: true, crippled: true);
        events.SpellCastEvent(ActorKey, SpellKey);

        Assert.Equal(new[] { "OnItemEquipped", "OnItemUnequipped", "OnCripple", "OnPartialCripple", "OnSpellCast" },
            System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(events.Queued, e => e.Name)));
    }

    [Fact]
    public void PlacementHeadPartSubGraphMagicElevatorCriticalAndSecondaryNativesWork()
    {
        var host = new RecordingHost();
        var stub = new StubQueryHost();
        var world = new NativeWorldState();
        var overrides = new ReferenceOverrides();
        new PlacementNativeAdapters(host, stub, world).Bind();
        new VisualEffectNativeAdapters(host, stub).Bind();
        new MagicScriptNativeAdapters(host, stub, new ActiveMagicEffects(), new ActiveEffectBindings()).Bind();
        new ActorBodyNativeAdapters(host, stub, world).Bind();
        new TrapNativeAdapters(host, new StubTrapHost()).Bind();
        new WorldSwitchNativeAdapters(host, stub, new InputLayerService(), world, overrides, new FixedOwnerRecordKinds(LocKey)).Bind();

        host.Invoke("ObjectReference", "PlaceActorAtMe", Obj(ActorKey), Obj(ItemKey, "ActorBase"), PapyrusValue.FromInt(2), Obj(ZoneKey, "EncounterZone"));
        Assert.Equal((ActorKey, ItemKey, 2, ZoneKey), stub.LastPlaceActor);

        host.Invoke("ObjectReference", "PlaceAtNode", Obj(ActorKey), PapyrusValue.FromString("Weapon"), Obj(ItemKey),
            PapyrusValue.FromInt(1), PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(true), PapyrusValue.FromBool(true));
        Assert.Equal((ActorKey, "Weapon", ItemKey, 1, true, false, true, true), stub.LastPlaceAtNode);

        var presentation = new ActorPresentationService();
        Assert.True(presentation.AttachHeadPart(ActorKey, PartKey));
        Assert.True(presentation.AttachHeadPart(ActorKey, ExtraPartKey));
        CoreServiceNativeAdapters.ChangeHeadPart(presentation, EngineValue.FromReference(new EngineRefHandle(ActorKey)), new EngineFormKey("Test.esm", 0x70u), removePart: true);
        Assert.DoesNotContain(PartKey, presentation.GetState(ActorKey).HeadParts);
        Assert.Contains(ExtraPartKey, presentation.GetState(ActorKey).HeadParts);
        CoreServiceNativeAdapters.ChangeHeadPart(presentation, EngineValue.FromReference(new EngineRefHandle(ActorKey)), new EngineFormKey("Test.esm", 0x71u), removeExtraParts: true);
        Assert.Empty(presentation.GetState(ActorKey).HeadParts);

        host.Invoke("Actor", "SetSubGraphFloatVariable", Obj(ActorKey, "Actor"), PapyrusValue.FromString("fSpeed"), PapyrusValue.FromFloat(1.5));
        Assert.Equal((ActorKey, "fSpeed", 1.5), stub.LastSubGraphVar);
        host.Invoke("Actor", "PlaySubGraphAnimation", Obj(ActorKey, "Actor"), PapyrusValue.FromString("StartAnim"));
        Assert.Equal((ActorKey, "StartAnim"), stub.LastSubGraphAnim);

        host.Invoke("ObjectReference", "InterruptCast", Obj(ActorKey));
        Assert.Equal(ActorKey, stub.LastInterrupted);

        host.Invoke("Actor", "SetCriticalStage", Obj(ActorKey, "Actor"), PapyrusValue.FromInt(2));
        Assert.Equal(2, world.CriticalStageOf(ActorKey));
        Assert.Equal((ActorKey, 2), stub.LastCriticalStage);

        host.Invoke("Location", "SetCleared", Obj(LocKey, "Location"), PapyrusValue.FromBool(true));
        Assert.True(host.Invoke("Location", "IsCleared", Obj(LocKey, "Location")).Flag);
        Assert.True(host.Invoke("Location", "IsSameLocation", Obj(LocKey, "Location"), Obj(LocKey, "Location")).Flag);
        Assert.False(host.IsNativeRegistered(new NativeId("ObjectReference", "DamageObject")));
        Assert.False(host.IsNativeRegistered(new NativeId("ObjectReference", "ClearDestruction")));
        Assert.False(host.IsNativeRegistered(new NativeId("ObjectReference", "GetCurrentDestructionStage")));

        overrides.SetOwner(CellKey, new OwnerOverride(ActorKey, null, false));
        Assert.Equal(ActorKey, (host.Invoke("Cell", "GetActorOwner", Obj(CellKey, "Cell")).Reference as EngineObjectReference)?.Identity);
        Assert.Equal(PapyrusValueKind.None, host.Invoke("Cell", "GetFactionOwner", Obj(CellKey, "Cell")).Kind);
        overrides.SetOwner(CellKey, new OwnerOverride(LocKey, null, false));
        Assert.Equal(LocKey, (host.Invoke("Cell", "GetFactionOwner", Obj(CellKey, "Cell")).Reference as EngineObjectReference)?.Identity);
        Assert.Equal(PapyrusValueKind.None, host.Invoke("Cell", "GetActorOwner", Obj(CellKey, "Cell")).Kind);
    }

    private sealed class FixedOwnerRecordKinds(string factionKey) : IOwnerRecordKinds
    {
        public bool IsFaction(string formKey) => string.Equals(formKey, factionKey, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubTrapHost : ITrapNativeHost
    {
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) { }
        public void TrapHit(string victimKey, TrapHit hit) { }
        public void KnockArea(string sourceKey, double magnitude, double radius) { }
        public bool FireWeapon(string weaponKey, string sourceKey, string? ammoKey) => false;
    }
}

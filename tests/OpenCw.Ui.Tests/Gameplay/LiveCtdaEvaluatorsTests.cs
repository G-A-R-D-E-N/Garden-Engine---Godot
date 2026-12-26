using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using Radicle.Interop;
using Xunit;
using ConditionFunctions = OpenCommonwealth.ConditionFunctions;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class LiveCtdaEvaluatorsTests
{
    private const string Plugin = "Fallout4.esm";

    private static FormKey Key(uint id) => new(Plugin, id);

    private sealed class StubQuestState : IQuestState
    {
        private readonly Dictionary<(FormKey Quest, string Name), double> _vars = new();

        public void SetVar(FormKey quest, string name, double value) => _vars[(quest, name)] = value;

        public QuestState StateOf(FormKey quest) => QuestState.Running;
        public int StageOf(FormKey quest) => 10;
        public bool StageDone(FormKey quest, int stage) => stage <= 10;
        public double? Variable(FormKey quest, string name) => _vars.TryGetValue((quest, name), out var v) ? v : null;
    }

    private sealed class StubWorldQuery : IWorldQueryService
    {
        private readonly Dictionary<string, EngineVector3> _positions = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<(string, string)> _los = new();
        private readonly Dictionary<(string, string?), string> _links = new();
        private readonly Dictionary<string, int> _openStates = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _locked = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> _enabled = new(StringComparer.OrdinalIgnoreCase);

        public string? CurrentWorldspace { get; set; }

        public void SetPosition(string refKey, EngineVector3 pos) => _positions[refKey] = pos;
        public void SetLos(string a, string b) => _los.Add((a, b));
        public void SetLink(string refKey, string? kw, string target) => _links[(refKey, kw)] = target;
        public void SetOpenState(string refKey, int state) => _openStates[refKey] = state;
        public void SetLocked(string refKey, bool locked) => _locked[refKey] = locked;
        public void SetEnabled(string refKey, bool enabled) => _enabled[refKey] = enabled;

        public bool CellExists(string cellKey) => true;
        public string? GetCurrentCellKey() => null;
        public string? GetCurrentWorldspaceKey() => CurrentWorldspace;
        public bool TryGetReferencePosition(string refKey, out EngineVector3 position) => _positions.TryGetValue(refKey, out position);
        public bool TryGetReferenceTransform(string refKey, out EngineTransform transform) { transform = EngineTransform.Identity; return false; }
        public bool IsReferenceEnabled(string refKey) => _enabled.TryGetValue(refKey, out var enabled) ? enabled : true;
        public bool IsReferenceLoaded(string refKey) => true;
        public bool IsDoorLocked(string doorRefKey) => _locked.TryGetValue(doorRefKey, out var locked) && locked;
        public int GetLockLevel(string doorRefKey) => 0;
        public bool HasDirectLineOfSight(string sourceRefKey, string targetRefKey) => _los.Contains((sourceRefKey, targetRefKey));
        public double GetDistance(string fromRefKey, string toRefKey) =>
            _positions.TryGetValue(fromRefKey, out var a) && _positions.TryGetValue(toRefKey, out var b) ? a.DistanceTo(b) : double.PositiveInfinity;
        public bool IsPluginInstalled(string pluginName) => true;
        public double GetGlobalValue(string globalKey) => 0;
        public string? GetLinkedReference(string refKey, string? keywordKey = null) => _links.GetValueOrDefault((refKey, keywordKey));
        public int GetOpenState(string refKey) => _openStates.TryGetValue(refKey, out var state) ? state : 3;
        public IReadOnlyList<string> FindReferencesInCell(string cellKey, string? baseFilterKey = null) => [];
    }

    [Fact]
    public void Family1_PerksAndEquipment_EvaluateLiveState()
    {
        var store = new LiveStateStore();
        var perkOwned = Key(0x4A0B5);
        var perkMissing = Key(0x4A0B6);
        var rifle = Key(0x1F669);
        var pistol = Key(0x48220);
        var kwArmor = Key(0x5B6E9);
        var kwOther = Key(0x5B6EA);

        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(
            null, null, null, null, 10, false,
            Ref: Key(0x14),
            Perks: new HashSet<FormKey> { perkOwned },
            EquippedItems: new HashSet<FormKey> { rifle },
            EquippedItemType: 9,
            WornKeywords: new HashSet<FormKey> { kwArmor },
            WornApparelKeywordCount: kw => kw == kwArmor ? 3 : 0));

        // HasPerk (448) & DialogueHasPerk (507)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(448, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: perkOwned), out var hasPerk));
        Assert.Equal(1.0, hasPerk);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(507, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: perkMissing), out var dlgPerk));
        Assert.Equal(0.0, dlgPerk);

        // GetEquipped (182) & GetEquippedItemType (597)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(182, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: rifle), out var eqRifle));
        Assert.Equal(1.0, eqRifle);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(182, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: pistol), out var eqPistol));
        Assert.Equal(0.0, eqPistol);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(597, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Raw: 1), out var eqType));
        Assert.Equal(9.0, eqType);

        // WornHasKeyword (682) & WornApparelHasKeywordCount (722)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(682, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: kwArmor), out var wornKw));
        Assert.Equal(1.0, wornKw);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(682, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: kwOther), out var wornOther));
        Assert.Equal(0.0, wornOther);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(722, new CtdaEvalContext(store, LiveStateStore.PlayerKey, Param1Form: kwArmor), out var wornCount));
        Assert.Equal(3.0, wornCount);
    }

    [Fact]
    public void Family2_SpatialLosInteriorWorldspaceAndLocation_EvaluateLiveState()
    {
        var npcRef = Key(0x2F1F);
        var targetRef = Key(0x14);
        var worldspace = Key(0x3C);
        var locSanctuary = Key(0x2CF0);
        var locOther = Key(0x2CF1);
        var locList = Key(0x9001);
        var linkKw = Key(0x8801);
        var quest = Key(0x1CC2A);

        var world = new StubWorldQuery { CurrentWorldspace = worldspace.ToString() };
        world.SetPosition(npcRef.ToString(), new EngineVector3(0, 0, 0));
        world.SetPosition(targetRef.ToString(), new EngineVector3(30, 40, 0));
        world.SetLos(npcRef.ToString(), targetRef.ToString());
        world.SetLink(npcRef.ToString(), linkKw.ToString(), targetRef.ToString());

        var store = new LiveStateStore
        {
            WorldQuery = world,
            ClearedLocations = new HashSet<FormKey> { locSanctuary },
            AliasLocation = (q, alias) => q == quest && alias == 2 ? locSanctuary : null,
            FormListMembers = list => list == locList ? [locOther, locSanctuary] : null,
        };
        store.PutActor("npc", new ActorFacts(
            Key(0x2F1E), null, null, null, 5, false,
            Ref: npcRef,
            IsInterior: true,
            Worldspace: worldspace,
            CurrentLocation: locSanctuary));

        // GetDistance (1), GetLineOfSight (27), GetWithinDistance (639)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(1, new CtdaEvalContext(store, "npc", Param1Form: targetRef), out var dist));
        Assert.Equal(50.0, dist, precision: 4);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(27, new CtdaEvalContext(store, "npc", Param1Form: targetRef), out var los));
        Assert.Equal(1.0, los);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(639, new CtdaEvalContext(store, "npc", Param1Form: targetRef, Param2Raw: BitConverter.SingleToInt32Bits(60f)), out var withinYes));
        Assert.Equal(1.0, withinYes);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(639, new CtdaEvalContext(store, "npc", Param1Form: targetRef, Param2Raw: BitConverter.SingleToInt32Bits(25f)), out var withinNo));
        Assert.Equal(0.0, withinNo);

        // IsInInterior (300), GetInWorldspace (310)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(300, new CtdaEvalContext(store, "npc"), out var interior));
        Assert.Equal(1.0, interior);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(310, new CtdaEvalContext(store, "npc", Param1Form: worldspace), out var inWs));
        Assert.Equal(1.0, inWs);

        // GetInCurrentLocation (359), GetInCurrentLocationAlias (360), GetInCurrentLocationFormList (444)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(359, new CtdaEvalContext(store, "npc", Param1Form: locSanctuary), out var inLoc));
        Assert.Equal(1.0, inLoc);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(360, new CtdaEvalContext(store, "npc", Param1Raw: 2, ContextQuest: quest), out var inAliasLoc));
        Assert.Equal(1.0, inAliasLoc);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(444, new CtdaEvalContext(store, "npc", Param1Form: locList), out var inListLoc));
        Assert.Equal(1.0, inListLoc);

        // GetLocationCleared (250), HasLinkedRef (362)
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(250, new CtdaEvalContext(store, "npc", Param1Form: locSanctuary), out var cleared));
        Assert.Equal(1.0, cleared);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(362, new CtdaEvalContext(store, "npc", Param1Form: linkKw), out var hasLink));
        Assert.Equal(1.0, hasLink);
    }

    [Fact]
    public void Family3_CombatStealthHealthPercentAndMagicEffects_EvaluateLiveState()
    {
        var npcRef = Key(0x5501);
        var otherRef = Key(0x5502);
        var mgef = Key(0x366);
        var mgefKw = Key(0x367);
        var avHealth = Key(0x2D4);

        var store = new LiveStateStore
        {
            IsHostileToActor = (a, b) => a == npcRef.ToString() && b == otherRef.ToString(),
        };
        store.PutActor("npc", new ActorFacts(
            null, null, null, null, 12, false,
            Ref: npcRef,
            Values: new Dictionary<FormKey, double?> { [avHealth] = 60.0 },
            BaseValues: new Dictionary<FormKey, double?> { [avHealth] = 100.0 },
            PermanentValues: new Dictionary<FormKey, double?> { [avHealth] = 120.0 },
            CombatState: 1,
            IsSneaking: true,
            IsWeaponOut: true,
            HealthPercentage: 0.5,
            StaminaPercentage: 0.75,
            ActiveMagicEffects: new HashSet<FormKey> { mgef },
            ActiveMagicEffectKeywords: new HashSet<FormKey> { mgefKw },
            IsBleedingOut: true));

        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(289, new CtdaEvalContext(store, "npc"), out var inCombat));
        Assert.Equal(1.0, inCombat);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(323, new CtdaEvalContext(store, "npc"), out var combatState));
        Assert.Equal(1.0, combatState);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(286, new CtdaEvalContext(store, "npc"), out var sneaking));
        Assert.Equal(1.0, sneaking);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(263, new CtdaEvalContext(store, "npc"), out var weaponOut));
        Assert.Equal(1.0, weaponOut);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(430, new CtdaEvalContext(store, "npc"), out var hpPct));
        Assert.Equal(0.5, hpPct);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(640, new CtdaEvalContext(store, "npc", Param1Form: avHealth), out var avPct));
        Assert.Equal(0.5, avPct, precision: 4);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(128, new CtdaEvalContext(store, "npc"), out var apPct));
        Assert.Equal(0.75, apPct);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(214, new CtdaEvalContext(store, "npc", Param1Form: mgef), out var hasMgef));
        Assert.Equal(1.0, hasMgef);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(699, new CtdaEvalContext(store, "npc", Param1Form: mgefKw), out var hasMgefKw));
        Assert.Equal(1.0, hasMgefKw);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(719, new CtdaEvalContext(store, "npc", Param1Form: otherRef), out var hostile));
        Assert.Equal(1.0, hostile);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(580, new CtdaEvalContext(store, "npc"), out var bleed));
        Assert.Equal(1.0, bleed);
    }

    [Fact]
    public void Family4_ObjectStateSceneRandomnessVmVarsAndWorkshop_EvaluateLiveState()
    {
        var objRef = Key(0x7701);
        var sceneKey = Key(0x7702);
        var questKey = Key(0x7703);
        var avFood = Key(0x331);
        var baseTurret = Key(0x7704);

        var world = new StubWorldQuery();
        world.SetOpenState(objRef.ToString(), 1);
        world.SetLocked(objRef.ToString(), true);
        world.SetEnabled(objRef.ToString(), false);

        var quests = new StubQuestState();
        quests.SetVar(questKey, "::StageCounter_var", 42.0);

        var store = new LiveStateStore
        {
            WorldQuery = world,
            Quests = quests,
            IsDestroyed = r => r == objRef.ToString(),
            IsScenePlaying = s => s == sceneKey,
            IsInScene = r => r == objRef.ToString(),
            IsPowered = r => r == objRef.ToString(),
            CanProduceForWorkshop = r => r == objRef.ToString(),
            WorkshopResourceDamage = (r, av) => r == objRef.ToString() && av == avFood ? 2.5 : 0.0,
            WorkshopObjectCount = (r, b) => r == objRef.ToString() && b == baseTurret ? 4 : 0,
        };
        store.MarkTalkedToPC(objRef.ToString());
        store.PutActor("obj", new ActorFacts(null, null, null, null, 1, false, Ref: objRef, SittingState: 3, SleepingState: 2));

        // GetRandomPercent (77): real RNG in [0, 99], not hardcoded 50
        var samples = new HashSet<double>();
        for (int i = 0; i < 64; i++)
        {
            Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(77, new CtdaEvalContext(store, "obj"), out var roll));
            Assert.InRange(roll, 0.0, 99.0);
            samples.Add(roll);
        }
        Assert.True(samples.Count > 1, "GetRandomPercent must sample real RNG, not return a constant.");

        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(157, new CtdaEvalContext(store, "obj"), out var openState));
        Assert.Equal(1.0, openState);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(5, new CtdaEvalContext(store, "obj"), out var locked));
        Assert.Equal(1.0, locked);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(35, new CtdaEvalContext(store, "obj"), out var disabled));
        Assert.Equal(1.0, disabled);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(203, new CtdaEvalContext(store, "obj"), out var destroyed));
        Assert.Equal(1.0, destroyed);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(248, new CtdaEvalContext(store, "obj", Param1Form: sceneKey), out var scenePlaying));
        Assert.Equal(1.0, scenePlaying);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(590, new CtdaEvalContext(store, "obj"), out var inScene));
        Assert.Equal(1.0, inScene);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(159, new CtdaEvalContext(store, "obj"), out var sitting));
        Assert.Equal(3.0, sitting);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(49, new CtdaEvalContext(store, "obj"), out var sleeping));
        Assert.Equal(2.0, sleeping);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(50, new CtdaEvalContext(store, "obj"), out var talked));
        Assert.Equal(1.0, talked);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(629, new CtdaEvalContext(store, "obj", Param1Form: questKey, Param2String: "::StageCounter_var"), out var vmVar));
        Assert.Equal(42.0, vmVar);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(798, new CtdaEvalContext(store, "obj"), out var powered));
        Assert.Equal(1.0, powered);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(734, new CtdaEvalContext(store, "obj"), out var canProduce));
        Assert.Equal(1.0, canProduce);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(661, new CtdaEvalContext(store, "obj", Param1Form: avFood), out var wsDmg));
        Assert.Equal(2.5, wsDmg);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(691, new CtdaEvalContext(store, "obj", Param1Form: baseTurret), out var wsCount));
        Assert.Equal(4.0, wsCount);
    }

    [Fact]
    public void AnimationMovementAndGraphVariableEvaluators_EvaluateLiveState()
    {
        var store = new LiveStateStore
        {
            KnockedState = key => key == "cb" ? 1 : null,
            SittingState = key => key == "cb" ? 3 : null,
            IsSwimming = key => key == "cb",
            IsRunning = key => key == "cb",
            IsSprinting = key => key == "cb",
            IsAttacking = key => key == "cb",
            GraphVariableFloat = (key, name) => key == "cb" && name == "Speed" ? 2.5 : null,
            GraphVariableInt = (key, name) => key == "cb" && name == "iState" ? 4 : null,
        };
        store.PutActor("npc", new ActorFacts(
            null, null, null, null, 10, false,
            KnockedState: 2,
            SittingState: 3,
            IsSwimming: true,
            IsRunning: true,
            IsSprinting: false,
            IsAttacking: true,
            GraphVariableFloat: name => name == "fBlend" ? 0.75 : null,
            GraphVariableInt: name => name == "iWeaponType" ? 7 : null));

        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(107, new CtdaEvalContext(store, "npc"), out var knocked));
        Assert.Equal(2.0, knocked);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(159, new CtdaEvalContext(store, "npc"), out var sitting));
        Assert.Equal(3.0, sitting);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(185, new CtdaEvalContext(store, "npc"), out var swimming));
        Assert.Equal(1.0, swimming);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(287, new CtdaEvalContext(store, "npc"), out var running));
        Assert.Equal(1.0, running);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(568, new CtdaEvalContext(store, "npc"), out var sprinting));
        Assert.Equal(0.0, sprinting);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(672, new CtdaEvalContext(store, "npc"), out var attacking));
        Assert.Equal(1.0, attacking);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(447, new CtdaEvalContext(store, "npc", Param1String: "fBlend"), out var gvFloat));
        Assert.Equal(0.75, gvFloat);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(675, new CtdaEvalContext(store, "npc", Param1String: "iWeaponType"), out var gvInt));
        Assert.Equal(7.0, gvInt);

        // Verify store callback fallback when no ActorFacts field is set.
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(107, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbKnocked));
        Assert.Equal(1.0, cbKnocked);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(159, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbSitting));
        Assert.Equal(3.0, cbSitting);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(185, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbSwim));
        Assert.Equal(1.0, cbSwim);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(287, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbRun));
        Assert.Equal(1.0, cbRun);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(568, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbSprint));
        Assert.Equal(1.0, cbSprint);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(672, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb"), out var cbAttack));
        Assert.Equal(1.0, cbAttack);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(447, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb", Param1String: "Speed"), out var cbFloat));
        Assert.Equal(2.5, cbFloat);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(675, new CtdaEvalContext(store, "missing", SubjectRefKey: "cb", Param2String: "iState"), out var cbInt));
        Assert.Equal(4.0, cbInt);
    }

    [Fact]
    public void TalkedToPc_SaveRoundTrip_PreservedAcrossPostLoadReset_ClearedOnNewGame()
    {
        var npcA = Key(0x1200);
        var npcB = Key(0x1201);
        var stale = Key(0x1202);
        var store = new LiveStateStore();
        Assert.Empty(TalkedToPcSave.Sections(store));

        store.MarkTalkedToPC(npcB.ToString());
        store.MarkTalkedToPC(npcA.ToString());
        store.PutActor("npc", new ActorFacts(null, null, null, null, 5, false, Ref: npcA));
        var saved = TalkedToPcSave.Sections(store);
        Assert.Contains(TalkedToPcSave.SectionName, saved.Keys);

        // Simulate loading into a session that had different live state.
        var loaded = new LiveStateStore();
        loaded.MarkTalkedToPC(stale.ToString());
        loaded.PutActor("stale", new ActorFacts(null, null, null, null, 1, false, Ref: stale));
        loaded.HourOfDay = 14.0;
        var parsed = TalkedToPcSave.Read(saved);
        loaded.RestoreTalkedToPC(parsed);
        loaded.Reset(clearTalkedToPc: false);

        Assert.True(loaded.HasTalkedToPC(npcA.ToString()));
        Assert.True(loaded.HasTalkedToPC(npcB.ToString()));
        Assert.False(loaded.HasTalkedToPC(stale.ToString()));
        Assert.Null(loaded.Actor("stale"));
        Assert.Null(loaded.HourOfDay);

        loaded.PutActor("npc", new ActorFacts(null, null, null, null, 5, false, Ref: npcA));
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(50, new CtdaEvalContext(loaded, "npc"), out var talked));
        Assert.Equal(1.0, talked);

        // Loading an older save without the section clears talked-to state.
        loaded.RestoreTalkedToPC(TalkedToPcSave.Read(new Dictionary<string, byte[]>()));
        Assert.False(loaded.HasAnyTalkedToPC);

        // New game reset clears talked-to state as well.
        loaded.MarkTalkedToPC(npcA.ToString());
        loaded.Reset();
        Assert.False(loaded.HasAnyTalkedToPC);
        Assert.False(loaded.HasTalkedToPC(npcA.ToString()));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"version\":2,\"refs\":[]}")]
    [InlineData("{\"version\":1,\"refs\":\"bad\"}")]
    [InlineData("{\"version\":1,\"refs\":[\"\"]}")]
    [InlineData("{\"version\":1,\"refs\":[123]}")]
    public void TalkedToPc_Read_RejectsMalformedSection(string json)
    {
        var sections = new Dictionary<string, byte[]>
        {
            [TalkedToPcSave.SectionName] = System.Text.Encoding.UTF8.GetBytes(json),
        };
        Assert.Throws<FormatException>(() => TalkedToPcSave.Read(sections));
    }

    [Fact]
    public void Family5_GetValueVsBaseValueVsPermanentValue_DoNotAlias()
    {
        var avStr = Key(0x2C2);
        var store = new LiveStateStore();
        store.PutActor("npc", new ActorFacts(
            null, null, null, null, 10, false,
            Values: new Dictionary<FormKey, double?> { [avStr] = 7.0 },
            BaseValues: new Dictionary<FormKey, double?> { [avStr] = 5.0 },
            PermanentValues: new Dictionary<FormKey, double?> { [avStr] = 6.0 }));

        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(14, new CtdaEvalContext(store, "npc", Param1Form: avStr), out var current));
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(277, new CtdaEvalContext(store, "npc", Param1Form: avStr), out var baseVal));
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(494, new CtdaEvalContext(store, "npc", Param1Form: avStr), out var permVal));

        Assert.Equal(7.0, current);
        Assert.Equal(5.0, baseVal);
        Assert.Equal(6.0, permVal);
    }

    [Fact]
    public void DialogueConditionValues_RoutesLiveFunctionsThroughGeneratedEvaluator()
    {
        var avStr = Key(0x2C2);
        var perk = Key(0x4A0B5);
        var store = new LiveStateStore();
        var npc = new ActorFacts(
            Key(0x2F1E), null, null, null, 10, false,
            Ref: Key(0x2F1F),
            Values: new Dictionary<FormKey, double?> { [avStr] = 9.0 },
            BaseValues: new Dictionary<FormKey, double?> { [avStr] = 5.0 },
            PermanentValues: new Dictionary<FormKey, double?> { [avStr] = 6.0 },
            IsSneaking: true);
        var pc = new ActorFacts(null, null, null, null, 10, false, Ref: Key(0x14), Perks: new HashSet<FormKey> { perk });
        var source = new DialogueSource(npc, 12.0, () => pc, Key(0x14), _ => null);

        var rowBase = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(5f), ConditionFunctions.GetBaseValue, 0, 0, 0, 0, 0, 0, null, null);
        var rowPerm = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(6f), ConditionFunctions.GetPermanentValue, 0, 0, 0, 0, 0, 0, null, null);
        var rowSneak = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), 286, 0, 0, 0, 0, 0, 0, null, null);
        var rowDlgPerk = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.DialogueHasPerk, 0, 0, 0, 1, 0, 0, null, null);

        var conditions = new[]
        {
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(5f), ConditionFunctions.GetBaseValue, 0, 0), avStr, null, Row: rowBase),
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(6f), ConditionFunctions.GetPermanentValue, 0, 0), avStr, null, Row: rowPerm),
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(1f), 286, 0, 0), null, null, Row: rowSneak),
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.DialogueHasPerk, 1, 0), perk, null, Row: rowDlgPerk),
        };

        var inputs = DialogueConditionValues.ValuesFrom((_, rows, _) => rows.Select(_ => RadicleCtdaAdapter.Unknown).ToArray(),
            store, conditions, playerSpoken: false, source);
        var outcome = RadicleCtdaAdapter.Evaluate(conditions.Select(c => c.Rule).ToArray(), inputs.ToArray());

        Assert.Equal(RuleVerdict.True, outcome.Verdict);
    }

    private sealed class CompletedRunningQuestState(FormKey quest, bool completed) : IQuestState
    {
        public QuestState StateOf(FormKey q) => q == quest ? QuestState.Running : QuestState.NotStarted;
        public int StageOf(FormKey q) => q == quest ? 100 : 0;
        public bool StageDone(FormKey q, int stage) => q == quest && stage <= 100;
        public bool IsCompleted(FormKey q) => q == quest && completed;
    }

    [Fact]
    public void LiveCallbacks_ReceiveSubjectRefKeyInsteadOfBaseSubjectKey()
    {
        var baseKey = Key(0x2F1E);
        var refKey = Key(0x2F1F);
        var av = Key(0x2C2);
        var perk = Key(0x4A0B5);
        var seen = new List<string>();

        string Record(string key)
        {
            seen.Add(key);
            return key;
        }

        var store = new LiveStateStore
        {
            CurrentActorValue = (k, _) => Record(k) == refKey.ToString() ? 11.0 : null,
            BaseActorValue = (k, _) => Record(k) == refKey.ToString() ? 5.0 : null,
            PermanentActorValue = (k, _) => Record(k) == refKey.ToString() ? 7.0 : null,
            ActorValuePercent = (k, _) => Record(k) == refKey.ToString() ? 0.5 : null,
            HasPerk = (k, _) => Record(k) == refKey.ToString(),
            EquippedItemType = (k, _) => Record(k) == refKey.ToString() ? 9 : null,
            IsInInterior = k => Record(k) == refKey.ToString(),
            IsInCombat = k => Record(k) == refKey.ToString(),
            IsSneaking = k => Record(k) == refKey.ToString(),
            IsWeaponOut = k => Record(k) == refKey.ToString(),
            HealthPercentage = k => Record(k) == refKey.ToString() ? 0.4 : null,
            StaminaPercentage = k => Record(k) == refKey.ToString() ? 0.6 : null,
            IsBleedingOut = k => Record(k) == refKey.ToString(),
        };
        store.PutActor(baseKey.ToString(), new ActorFacts(baseKey, null, null, null, 5, false, Ref: refKey));

        var ctx = new CtdaEvalContext(store, baseKey.ToString(), Param1Form: av, SubjectRefKey: refKey.ToString());
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(14, in ctx, out var cur) && cur == 11.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(277, in ctx, out var @base) && @base == 5.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(494, in ctx, out var perm) && perm == 7.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(640, in ctx, out var avPct) && avPct == 0.5);
        var perkCtx = ctx with { Param1Form = perk };
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(448, in perkCtx, out var hasPerk) && hasPerk == 1.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(597, in ctx, out var eqType) && eqType == 9.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(300, in ctx, out var interior) && interior == 1.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(289, in ctx, out var combat) && combat == 1.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(286, in ctx, out var sneak) && sneak == 1.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(263, in ctx, out var wep) && wep == 1.0);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(430, in ctx, out var hp) && hp == 0.4);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(128, in ctx, out var ap) && ap == 0.6);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(580, in ctx, out var bleed) && bleed == 1.0);
        Assert.All(seen, k => Assert.Equal(refKey.ToString(), k));
    }

    [Fact]
    public void GetQuestCompleted_UsesIsCompletedFlagEvenWhenStateIsRunning()
    {
        var quest = Key(0x1CC2A);
        var storeDone = new LiveStateStore { Quests = new CompletedRunningQuestState(quest, completed: true) };
        var storeActive = new LiveStateStore { Quests = new CompletedRunningQuestState(quest, completed: false) };

        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(543, new CtdaEvalContext(storeDone, null, Param1Form: quest), out var doneVal));
        Assert.Equal(1.0, doneVal);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(543, new CtdaEvalContext(storeActive, null, Param1Form: quest), out var activeVal));
        Assert.Equal(0.0, activeVal);
    }

    [Fact]
    public void GeneratedLiveRows_DoesNotOverwriteUnresolvedDialogueRowsOutsideDialogue()
    {
        var npcBase = Key(0x10);
        var npcRef = Key(0x11);
        var playerRef = Key(0x14);
        var store = new LiveStateStore();
        var source = new DialogueSource(
            new ActorFacts(npcBase, null, null, null, 1, false, Ref: npcRef),
            12.0,
            () => new ActorFacts(null, null, null, null, 1, false, Ref: playerRef),
            playerRef,
            _ => null,
            NpcRef: npcRef);

        var row = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.IsInDialogueWithPlayer!.Value, (ushort)ConditionRunOn.QuestAlias, 0, 0, 0, 0, 0, null, null);
        var distRow = new RadicleCondition(0, BitConverter.SingleToUInt32Bits(128f), ConditionFunctions.GetMyDialogueTargetDistance!.Value, (ushort)ConditionRunOn.QuestAlias, 0, 0, 0, 0, 0, null, null);
        var conditions = new[]
        {
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(1f), ConditionFunctions.IsInDialogueWithPlayer!.Value, (uint)ConditionRunOn.QuestAlias, 0), null, null, Row: row),
            new InfoCondition(new ConditionRule(0, BitConverter.SingleToUInt32Bits(128f), ConditionFunctions.GetMyDialogueTargetDistance!.Value, (uint)ConditionRunOn.QuestAlias, 0), null, null, Row: distRow),
        };

        var inputs = DialogueConditionValues.ValuesFrom((_, rows, _) => rows.Select(_ => RadicleCtdaAdapter.Unknown).ToArray(),
            store, conditions, playerSpoken: false, source);

        Assert.All(inputs, v => Assert.False(v.Known));
    }

    [Fact]
    public void ReadDistanceAndWithinDistance_ConvertActorFactsMetersToFo4Units()
    {
        var npcRef = Key(0x2F1F);
        var playerRef = Key(0x14);
        var store = new LiveStateStore();
        store.PutActor("npc", new ActorFacts(null, null, null, null, 1, false, Ref: npcRef, Position: new EngineVector3(0, 0, 0)));
        store.PutActor(LiveStateStore.PlayerKey, new ActorFacts(null, null, null, null, 1, false, Ref: playerRef, Position: new EngineVector3(3, 4, 0)));

        var expected = 5.0 * OpenCommonwealth.Services.WorldScale.Fo4UnitsPerMeter;
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(1, new CtdaEvalContext(store, "npc", Param1Form: playerRef), out var dist));
        Assert.Equal(expected, dist, precision: 2);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(639, new CtdaEvalContext(store, "npc", Param1Form: playerRef, Param2Raw: BitConverter.SingleToInt32Bits(500f)), out var withinYes));
        Assert.Equal(1.0, withinYes);
        Assert.True(GeneratedCtdaEvaluators.TryEvaluateLive(639, new CtdaEvalContext(store, "npc", Param1Form: playerRef, Param2Raw: BitConverter.SingleToInt32Bits(100f)), out var withinNo));
        Assert.Equal(0.0, withinNo);
    }

    [Fact]
    public void ReadInWorldspace_ReturnsUnknownWhenSubjectIsNull()
    {
        var worldspace = Key(0x3C);
        var store = new LiveStateStore
        {
            WorldQuery = new StubWorldQuery { CurrentWorldspace = worldspace.ToString() },
        };

        Assert.False(GeneratedCtdaEvaluators.TryEvaluateLive(310, new CtdaEvalContext(store, "missing-alias", Param1Form: worldspace), out _));
    }
}

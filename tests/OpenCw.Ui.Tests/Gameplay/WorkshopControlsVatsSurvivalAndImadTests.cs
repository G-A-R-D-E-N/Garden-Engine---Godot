using System;
using System.Collections.Generic;
using OpenCommonwealth;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.World;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Vats;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Simulation.Services;
using Radicle.Interop;
using Xunit;
using FormKey = Radicle.Interop.FormKey;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class WorkshopControlsVatsSurvivalAndImadTests
{
    private sealed class FakeSettlementProvider(IReadOnlyList<SettlerInfo> settlers, IReadOnlyList<SettlementInfo> settlements) : ISettlementProvider
    {
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<SettlementInfo> Settlements => settlements;
        public IReadOnlyList<SettlementInfo> Destinations => settlements;
        public IReadOnlyList<SettlerInfo> Settlers => settlers;
        public IReadOnlyList<RouteInfo> Routes => [];
        public SettlementSurplus SurplusFor(string settlementId) => new(0, 0);
        public IReadOnlyList<JobTarget> ListJobTargets(string settlerId) => [];
        public ActionResult MoveHome(string settlerId, string settlementId) => new(true);
        public ActionResult AssignCaravan(string settlerId, string settlementId) => new(true);
        public ActionResult AssignJob(string settlerId, string objectId) => new(true);
        public ActionResult Unassign(string settlerId) => new(true);
        public ActionResult UnassignBed(string settlerId) => new(true);
        public ActionResult RemoveRoute(string routeId) => new(true);
    }

    private sealed class StubAvSink(bool removeResult) : IAudioVisualService
    {
        public AudioPlayHandle PlaySound(string soundKey, string? sourceRefKey = null) => AudioPlayHandle.Invalid;
        public bool StopSound(AudioPlayHandle handle) => true;
        public bool SetMusicTypeActive(string musicTypeKey, bool active) => true;
        public bool SetSoundSnapshotActive(string snapshotKey, bool active) => true;
        public bool SetRadioStationActive(string radioRefKey, bool active) => true;
        public bool IsRadioStationActive(string radioRefKey) => false;
        public bool ApplyImageSpaceModifier(string imodKey, double strength = 1.0, double crossFadeSeconds = 0.0) => true;
        public bool CrossFadeImageSpaceModifier(string imodKey, double fadeSeconds) => true;
        public bool PopImageSpaceModifier(string imodKey, string? targetImodKey = null, double crossFadeSeconds = 0.0) => true;
        public bool RemoveImageSpaceModifier(string imodKey) => true;
        public bool RemoveCrossFadeImageSpaceModifiers(double fadeSeconds = 1.0) => true;
        public bool TriggerScreenFade(bool fadeOut, double durationSeconds, uint colorRgba = 0x000000FF) => true;
        public bool TriggerScreenFade(bool fadeOut, bool blackFade, double delaySeconds, double durationSeconds, bool stayFaded) => true;
        public bool ApplyEffectShader(string targetRefKey, EffectShaderPlan plan) => true;
        public bool RemoveEffectShader(string targetRefKey, string effectShaderKey) => removeResult;
        public bool DispatchMagicEffectArt(MagicEffectDispatchEvent dispatch) => true;
        public bool PlayParticleEffect(ParticleEffectEvent playback) => true;
        public void AdvanceVisualEffects(double deltaSeconds) { }
    }

    [Fact]
    public void WorkshopSettlersCatalogAndPickerMatchFormKeysCaseInsensitively()
    {
        var assignments = new SettlerAssignments();
        assignments.Assign("0001a4d7:Fallout4.esm", "000250fe:Fallout4.esm", bed: false);
        Assert.Equal("000250fe:Fallout4.esm", assignments.WorkObjectOf("0001A4D7:fallout4.esm"));
        Assert.True(assignments.Conflicts("000250FE:Fallout4.esm", bed: true));
        assignments.Assign("0001A4D7:Fallout4.esm", "000250ff:Fallout4.esm", bed: false);
        Assert.Null(assignments.OwnerOf("000250fe:Fallout4.esm"));
        Assert.True(assignments.ObjectGone("000250FF:Fallout4.esm"));

        var legacyAssignments = new SettlerAssignments();
        const string legacyJson = "[{\"settler\":\"s1\",\"object\":\"obj1\",\"bed\":false},{\"settler\":\"s2\",\"object\":\"OBJ1\",\"bed\":false},{\"settler\":\"S1\",\"object\":\"obj2\",\"bed\":false},{\"settler\":\"s3\",\"object\":\"oBj1\",\"bed\":true}]";
        legacyAssignments.Apply(new Dictionary<string, byte[]> { [SettlerAssignments.SectionName] = System.Text.Encoding.UTF8.GetBytes(legacyJson) });
        Assert.Equal("obj1", legacyAssignments.WorkObjectOf("S1"));
        Assert.Null(legacyAssignments.OwnerOf("obj2"));
        Assert.Null(legacyAssignments.BedOf("s3"));
        const string exactDupJson = "[{\"settler\":\"s1\",\"object\":\"obj1\",\"bed\":false},{\"settler\":\"s2\",\"object\":\"obj1\",\"bed\":false}]";
        Assert.Throws<FormatException>(() => legacyAssignments.Apply(new Dictionary<string, byte[]> { [SettlerAssignments.SectionName] = System.Text.Encoding.UTF8.GetBytes(exactDupJson) }));

        var roster = new WorkshopRoster(
            new SettlementInfo("000250FE:Fallout4.esm", "Sanctuary", []),
            () => [new SettlerInfo("s1", "Marcy", "000250fe:Fallout4.esm"), new SettlerInfo("s2", "Jun", "000250fe:Fallout4.esm")],
            () => [new WorkObject("obj1", "Guard Post", RequiresActor: true, IsBed: false)],
            () => [new SettlementInfo("000250fe:Fallout4.esm", "Sanctuary Dup", []), new SettlementInfo("000250FF:Fallout4.esm", "Red Rocket", [])]);
        Assert.Equal(2, roster.Settlements.Count);
        var providerAssignments = new SettlerAssignments();
        providerAssignments.Assign("S1", "OBJ1", bed: false);
        providerAssignments.Apply(new Dictionary<string, byte[]> { [SettlerAssignments.SectionName] = System.Text.Encoding.UTF8.GetBytes("[{\"settler\":\"s1\",\"object\":\"obj1\",\"bed\":false}]") });
        var liveProvider = new SettlerAssignmentsProvider(roster, providerAssignments);
        Assert.Equal(2, liveProvider.CaravanDestinations("s1").Count);
        Assert.Equal(string.Empty, Assert.Single(liveProvider.ListJobTargets("s1")).TakenBy);
        Assert.Equal("Marcy", Assert.Single(liveProvider.ListJobTargets("s2")).TakenBy);

        var reader = new FakeRecordReader();
        const string benchKw = "000010:Test.esm";
        const string steel = "000020:Test.esm";
        const string chair = "000030:Test.esm";
        reader.Add(benchKw, "KYWD", "WorkshopBench");
        reader.Add(steel, "CMPO", "c_Steel");
        reader.Add(chair, "FURN", "Chair", name: "Chair");
        reader.AddRecipe("000100AA:Fallout4.esm", chair, benchKw, [], (steel, 10u));

        var items = new PlayerItems();
        var ledger = new BuiltObjectLedger();
        ledger.Add("CELL1", "000100aa:fallout4.esm", "UNKNOWN_BASE", 0, 0, 0, 0);
        var catalog = new RecordWorkshopCatalog(reader, new ComponentPool(reader, items, []), [benchKw],
            new WorkshopCatalogOptions(freeBuild: false, built: ledger, budget: new WorkshopBudget(triangleCostOf: _ => 50.0, limit: 100.0)));
        Assert.Equal(50.0, catalog.BuiltCost());
        var elsewhere = new RecordWorkshopCatalog(reader, new ComponentPool(reader, items, []), [benchKw],
            new WorkshopCatalogOptions(built: ledger, budget: new WorkshopBudget(triangleCostOf: _ => 50.0, limit: 100.0, inScope: _ => false)));
        Assert.Equal(0.0, elsewhere.BuiltCost());
        Assert.Equal(WorkshopItemStatus.LackingMaterials, catalog.StatusOf("000100aa:Fallout4.esm"));
        items.Add(steel, 10);
        Assert.Equal(1, catalog.BuildableCount("000100aa:fallout4.esm"));

        var provider = new FakeSettlementProvider(
            [new SettlerInfo("0001a4d7:Fallout4.esm", "Marcy", "000250fe:Fallout4.esm")],
            [new SettlementInfo("000250FE:Fallout4.esm", "Sanctuary", []), new SettlementInfo("000250FF:Fallout4.esm", "Red Rocket", [])]);
        using var controller = new SettlerCommandController(provider, "0001A4D7:Fallout4.esm");
        DestinationPickerController? picker = null;
        controller.PickerRequested += p => picker = p;
        while (controller.Rows.Selected?.Key != SettlerCommandController.MoveKey && controller.Handle(MenuInputAction.Down)) { }
        Assert.True(controller.Handle(MenuInputAction.Accept));
        Assert.Equal("000250FF:Fallout4.esm", picker!.Rows.Selected?.Id);
    }

    [Fact]
    public void ControlLockImadBlenderTranslationAndWorldQueryCleanupWorkCorrectly()
    {
        var lockSvc = new PlayerControlLock();
        lockSvc.Disable(PlayerControlLock.GameLayerId, PlayerControlMask.Movement);
        Assert.True(lockSvc.SetLayer(PlayerControlLock.GameLayerId, PlayerControlMask.Movement, fastTravelDisabled: true));
        lockSvc.Enable(PlayerControlLock.GameLayerId, PlayerControlMask.Movement);
        Assert.True(lockSvc.FastTravelDisabled);
        lockSvc.Reset(PlayerControlLock.GameLayerId);
        Assert.False(lockSvc.FastTravelDisabled);

        var track = new ReferenceTranslationTrack(0, 0, 0, 0, 10, 0, 2.0);
        Assert.False(track.Step(double.NaN).Completed);
        Assert.True(track.Step(5.0).Completed);
        var infStep = new ReferenceTranslationTrack(0, 0, 0, 0, 10, 0, double.PositiveInfinity).Step(0.0);
        Assert.True(double.IsFinite(infStep.Y));

        var world = new WorldQueryService();
        var mutation = new WorldMutationService(world);
        var id = new EngineTransform(new EngineVector3(1, 0, 0), new EngineVector3(0, 1, 0), new EngineVector3(0, 0, 1), new EngineVector3(0, 0, 0));
        world.RegisterCell("C1");
        world.RegisterReference("R1", new WorldQueryService.ReferenceState("C1", "B1", id));
        world.RegisterReference("R2", new WorldQueryService.ReferenceState("C1", "B2", id));
        mutation.SetActivationBlocked("R1", true, false);
        world.RegisterMapMarker("R1", visible: true, canTravel: true);
        world.SetLinkedReference("R1", "R2", "K1");
        world.SetLinkedReference("R2", "R1", "K2");
        Assert.True(mutation.DeleteReference("R1"));
        Assert.False(world.IsActivationBlocked("R1"));
        Assert.False(world.CanFastTravelToMarker("R1"));
        Assert.Null(world.GetLinkedReference("R1", "K1"));
        Assert.Null(world.GetLinkedReference("R2", "K2"));
    }

    [Fact]
    public void VatsTimeScaleCanvasAndClipRolesGuardEdgeCases()
    {
        double current = 1.0;
        var driver = new VatsTimeScale(() => current, v => current = v);
        driver.Apply(VatsPlaybackSettings.Defaults);
        Assert.False(driver.IsActive);
        current = 0.3;
        driver.Restore();
        Assert.Equal(0.3, current);
        driver.Apply(new VatsPlaybackSettings(0.2, 0.25, 0.1, 0.3, 40, 10, 1, 2, 0, 1));
        Assert.Equal(0.2, current);
        driver.Restore();
        Assert.Equal(0.3, current);

        var positions = new Dictionary<string, (float X, float Y)> { ["bad"] = (float.NaN, 50f), ["torso"] = (100f, 50f), ["head"] = (115f, 50f) };
        Assert.Equal("head", VatsCanvasFormatter.FindHitPart(positions, 115f, 50f, 24f));

        var roles = new List<(string Role, string Entry)>(NpcClipRoles.SupplementRoles(["../escape/turnleft.hkx", "animations/turnleft.hkx"], NpcClipRoles.RobotRoot));
        Assert.Single(roles);
        Assert.Equal("meshes/actors/robot/animations/turnleft.hkx", roles[0].Entry);
        Assert.Equal(0f, NpcLocomotionStates.TurnSeconds(float.NaN, 1f, 1f));
        Assert.Equal(0f, NpcLocomotionStates.FallbackTurnSeconds(float.NaN));
    }

    [Fact]
    public void DroppedItemsSpousePolicySurvivalFastTravelAvAndImadTriggersWorkCorrectly()
    {
        var store = new DroppedItemStates();
        var modded = new ItemState(["MOD1"], 0.75, 1, "Kellogg's");
        store.Place(new DroppedRef("Dropped:00000001", "Cell:B", "Rifle", "Weapon", 1, modded, 1, 2, 3, 0));
        Assert.Contains("Dropped:00000001", store.Reconcile("Cell:A", ["Dropped:00000001"]).Free);
        Assert.Equal(modded, store.Take("Dropped:00000001"));

        var spouseReader = new FakeRecordReader();
        spouseReader.Add("000001:Test.esm", "QUST", "MS01");
        spouseReader.Add("000123:Test.esm", "QUST", "MQ101").QuestAliasRows.Add(new QuestAliasRef(1, "MQ101PlayerSpouseFemale", "0A7D38:Test.esm"));
        Assert.Equal("0A7D38:Test.esm", PrewarSpouseSpawnPolicy.Resolve(spouseReader).FemaleRefKey);

        GameDifficulty.Configure(["very_easy", "easy", "normal", "hard", "very_hard", "survival"], "normal", 5);
        try
        {
            GameDifficulty.Set("survival");
            var input = new InputLayerService();
            input.SetFastTravelEnabled(true);
            Assert.False(input.IsFastTravelEnabled());
            GameDifficulty.Set("normal");
            Assert.True(input.IsFastTravelEnabled());
        }
        finally { GameDifficulty.Set("normal"); }

        Assert.False(new AudioVisualService(new StubAvSink(false)).RemoveEffectShader("000014:Fallout4.esm", "000100:Fallout4.esm"));
        Assert.True(new AudioVisualService(new StubAvSink(true)).RemoveEffectShader("000014:Fallout4.esm", "000100:Fallout4.esm"));

        var live = new LiveInputLayerService(new PlayerControlLock(), new FastTravelState(_ => null));
        var layerId = live.CreateLayer(InputLayerFlags.None, "test");
        Assert.True(live.SetLayerControlEnabled(layerId, InputLayerFlags.FastTravel, false));
        Assert.False(live.IsFastTravelEnabled());
        Assert.True(live.SetLayerControlEnabled(layerId, InputLayerFlags.FastTravel, true));
        Assert.True(live.SetPlayerControlsEnabled(InputLayerFlags.FastTravel, false));
        Assert.False(live.IsFastTravelEnabled());
        Assert.True(live.SetFastTravelEnabled(false));
        Assert.True(live.SetPlayerControlsEnabled(InputLayerFlags.FastTravel, true));
        Assert.False(live.IsFastTravelEnabled());
        Assert.True(live.SetFastTravelEnabled(true));
        Assert.True(live.IsFastTravelEnabled());

        var imadReader = new FakeRecordReader();
        imadReader.Add("000004:Test.esm", "IMAD", "ChemImad");
        imadReader.Add("000005:Test.esm", "MGEF", "chem_effect").Scalars[RecordImageSpaceTriggers.MagicEffectImageSpaceModifierPath] = "000004:Test.esm";
        imadReader.Add("000010:Test.esm", "GMST", RecordImageSpaceTriggers.ChemConditionGmst).Scalars[GmstSettings.StringPath] = "chem_effect";
        imadReader.Add("000020:Test.esm", "IMAD", "HitImad");
        imadReader.Add("000021:Test.esm", "GMST", RecordImageSpaceTriggers.HitModifierGmst).Scalars[GmstSettings.StringPath] = "000020:Test.esm";
        var triggers = new RecordImageSpaceTriggers(imadReader);
        Assert.Equal("000004:Test.esm", triggers.ChemRule!.ModifierKey);

        var hitBlender = new ImageSpaceModifierBlender();
        hitBlender.RegisterProfile("000020:Test.esm", new ImageSpaceModifierProfile(ExposureDelta: 1.0, Duration: 1.0));
        var sync = new ImageSpaceTriggerSync(hitBlender, triggers);
        sync.OnPlayerHit(0.2);
        hitBlender.Tick(0.8);
        sync.OnPlayerHit(0.2);
        hitBlender.Tick(0.5);
        Assert.True(hitBlender.IsActive("000020:Test.esm"));
        hitBlender.Tick(0.5);
        Assert.False(hitBlender.IsActive("000020:Test.esm"));
    }
}

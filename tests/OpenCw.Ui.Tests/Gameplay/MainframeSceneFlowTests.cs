using OpenCommonwealth;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Placement;
using OpenCommonwealth.Services.Ui.Hud;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class MainframeSceneFlowTests
{
    [Fact]
    public void DiagnosticsToggleAndFormatLiveSnapshot()
    {
        var model = new LiveDiagnosticsModel();
        Assert.False(model.Toggle(true, true, true));
        Assert.False(model.Toggle(false, false, true));
        Assert.False(model.Toggle(true, false, false));
        Assert.True(model.Toggle(true, false, true));
        Assert.True(model.Visible);
        var text = LiveDiagnosticsModel.Format(null, 1, 2, new[] { "quest  Running  stage 10" }, 1, new[] { "scene  phase 3" }, new[] { "trace" }, new[] { "quest alias 7: no live reference" });
        Assert.Contains("Live quest / scene diagnostics (~)", text);
        Assert.Contains("Quests: 1  Queued fragments: 2", text);
        Assert.Contains("quest  Running  stage 10", text);
        Assert.Contains("Scenes: 1", text);
        Assert.Contains("scene  phase 3", text);
        Assert.Contains("trace", text);
        Assert.Contains("[EMPTY ALIAS] quest alias 7: no live reference", text);
        Assert.Contains("unavailable", LiveDiagnosticsModel.Format("unavailable", 0, 0, Array.Empty<string>(), 0, Array.Empty<string>(), Array.Empty<string>()));
        Assert.True(model.Toggle(true, false, true));
        Assert.False(model.Visible);
    }

    [Fact]
    public void InitiallyDisabledNpcMarkerSpawnsLiveWhenEnabledAndDespawnsWhenDisabled()
    {
        Assert.Equal(SpawnSyncAction.None, NpcSpawnSyncPlan.Decide(appliedEnabled: false, hasPuppet: false, isQueued: false, targetEnabled: false));
        Assert.Equal(SpawnSyncAction.Spawn, NpcSpawnSyncPlan.Decide(appliedEnabled: false, hasPuppet: false, isQueued: false, targetEnabled: true));
        Assert.Equal(SpawnSyncAction.Spawn, NpcSpawnSyncPlan.Decide(appliedEnabled: null, hasPuppet: false, isQueued: false, targetEnabled: true));
        Assert.Equal(SpawnSyncAction.None, NpcSpawnSyncPlan.Decide(appliedEnabled: true, hasPuppet: false, isQueued: true, targetEnabled: true));
        Assert.Equal(SpawnSyncAction.None, NpcSpawnSyncPlan.Decide(appliedEnabled: true, hasPuppet: true, isQueued: false, targetEnabled: true));
        Assert.Equal(SpawnSyncAction.Despawn, NpcSpawnSyncPlan.Decide(appliedEnabled: true, hasPuppet: true, isQueued: false, targetEnabled: false));
    }

    [Fact]
    public void FormKeyNormalizationMatchesHexPaddingAndCaseAcrossPapyrusAndSceneMeta()
    {
        Assert.True(PlayTravelRouter.KeysEqual("0001A2B3:Fallout4.esm", "1a2b3:fallout4.esm"));
        Assert.True(PlayTravelRouter.KeysEqual("01A2B3:Fallout4.esm", "0001A2B3:FALLOUT4.ESM"));
        Assert.False(PlayTravelRouter.KeysEqual("0001A2B3:Fallout4.esm", "0001A2B4:Fallout4.esm"));
        Assert.Equal("custom_marker_key", PlayTravelRouter.NormalizeKey("custom_marker_key"));
    }

    [Fact]
    public void MoveRouterTransitionsBetweenExteriorAndInteriorWhileKeepingSameCellTeleportsLocal()
    {
        const string interiorA = "00012345:Fallout4.esm";
        const string interiorB = "00067890:Fallout4.esm";
        const string exteriorCell = "0000DD01:Fallout4.esm";

        Assert.Equal(new MoveRoute(MoveRouteKind.TravelToCell, interiorA), PlayTravelRouter.PlanMove(null, interiorA, true, hostCanTravel: true));
        Assert.Equal(new MoveRoute(MoveRouteKind.Refuse, interiorA), PlayTravelRouter.PlanMove(null, interiorA, true, hostCanTravel: false));
        Assert.Equal(new MoveRoute(MoveRouteKind.SameCellTeleport), PlayTravelRouter.PlanMove("12345:fallout4.esm", interiorA, true, hostCanTravel: true));
        Assert.Equal(new MoveRoute(MoveRouteKind.TravelToCell, interiorB), PlayTravelRouter.PlanMove(interiorA, interiorB, true, hostCanTravel: true));
        Assert.Equal(new MoveRoute(MoveRouteKind.TravelToCell, exteriorCell), PlayTravelRouter.PlanMove(interiorA, exteriorCell, false, hostCanTravel: true));
        Assert.Equal(new MoveRoute(MoveRouteKind.SameCellTeleport), PlayTravelRouter.PlanMove(null, exteriorCell, false, hostCanTravel: true));
        Assert.Equal(new MoveRoute(MoveRouteKind.SameCellTeleport), PlayTravelRouter.PlanMove(interiorA, null, null, hostCanTravel: true));

        Assert.True(PlayTravelRouter.SpawnsUnloadedActor("12345:fallout4.esm", interiorA, true));
        Assert.False(PlayTravelRouter.SpawnsUnloadedActor(interiorA, interiorB, true));
        Assert.False(PlayTravelRouter.SpawnsUnloadedActor(null, exteriorCell, false));
        Assert.False(PlayTravelRouter.SpawnsUnloadedActor(interiorA, null, null));
    }

    [Fact]
    public void ForceFirstPersonNativeDispatchesToCameraHost()
    {
        var host = new StubNativeHost();
        var calls = 0;
        PapyrusPresentationBridge.Bind(host, () => null, new PlayerControlLock(), _ => { }, forceFirstPerson: () => calls++);

        host.Invoke(new NativeId("Game", "ForceFirstPerson"), PapyrusValue.None, []);

        Assert.Equal(1, calls);
        Assert.Contains(new NativeId("Game", "ForceFirstPerson"), PapyrusPresentationBridge.BoundNatives);
    }

    [Fact]
    public void DeletingOneInputLayerReleasesItsControlsWithoutReleasingAnother()
    {
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });
        var first = PapyrusValue.FromObject(new EngineObjectReference(locks.AllocateLayerId()));
        var second = PapyrusValue.FromObject(new EngineObjectReference(locks.AllocateLayerId()));
        host.Invoke(new NativeId("InputEnableLayer", "DisablePlayerControls"), first, []);
        host.Invoke(new NativeId("InputEnableLayer", "DisableMovement"), second, []);

        host.Invoke(new NativeId("InputEnableLayer", "Delete"), first, []);

        Assert.True(locks.MovementDisabled);
        Assert.False(locks.LookingDisabled);
        Assert.False(locks.ActivateDisabled);
        host.Invoke(new NativeId("InputEnableLayer", "Delete"), second, []);
        Assert.False(locks.MovementDisabled);
    }

    [Fact]
    public void ControlLockRefCountsLayersAndUnlocksWhenDeleted()
    {
        var locks = new PlayerControlLock();
        Assert.False(locks.MovementDisabled);
        Assert.False(locks.ActivateDisabled);

        locks.Disable("InputEnableLayer:1", PlayerControlMask.Movement | PlayerControlMask.Activate | PlayerControlMask.Looking);
        locks.Disable("InputEnableLayer:2", PlayerControlMask.Movement);
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.ActivateDisabled);
        Assert.True(locks.LookingDisabled);
        Assert.Equal(2, locks.LayerCount);

        locks.Enable("InputEnableLayer:1", PlayerControlMask.Looking);
        Assert.False(locks.LookingDisabled);
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.ActivateDisabled);

        Assert.True(locks.Delete("InputEnableLayer:1"));
        Assert.False(locks.ActivateDisabled);
        Assert.True(locks.MovementDisabled);

        Assert.True(locks.Delete("InputEnableLayer:2"));
        Assert.False(locks.MovementDisabled);
        Assert.Equal(0, locks.LayerCount);
    }

    [Fact]
    public void FadeOutPlanDrivesFadeControllerForFreezeSequenceAndFadeBackIn()
    {
        var fade = new FadeController();
        FadeOutPlan.Apply(fade, fadingOut: true, blackFade: true, secsBeforeFade: 0.5, fadeDuration: 1.0, stayFaded: true);

        fade.Tick(0.5);
        Assert.True(fade.IsClear);

        fade.Tick(0.5);
        Assert.True(fade.Alpha > 0.4 && fade.Alpha < 0.6);

        fade.Tick(0.5);
        Assert.True(fade.IsBlack);
        Assert.False(fade.IsBusy);

        FadeOutPlan.Apply(fade, fadingOut: false, blackFade: true, secsBeforeFade: 0.0, fadeDuration: 1.0, stayFaded: false);
        fade.Tick(1.0);
        Assert.True(fade.IsClear);
    }

    [Fact]
    public void PresentationBridgeBindsFadeAndControlLockNatives()
    {
        var fade = new FadeController();
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => fade, locks, _ => { });

        var layer = PapyrusValue.FromObject(new EngineObjectReference("InputEnableLayer:42") { ScriptType = "InputEnableLayer" });
        host.Invoke(new NativeId("InputEnableLayer", "DisablePlayerControls"), layer, [PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(true)]);
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.LookingDisabled);
        Assert.True(locks.ActivateDisabled);
        Assert.False(locks.IsDisabled(PlayerControlMask.Fighting));

        host.Invoke(new NativeId("Game", "FadeOutGame"), PapyrusValue.None, [PapyrusValue.FromBool(true), PapyrusValue.FromBool(true), PapyrusValue.FromFloat(0.0), PapyrusValue.FromFloat(1.0), PapyrusValue.FromBool(true)]);
        fade.Tick(1.0);
        Assert.True(fade.IsBlack);

        host.Invoke(new NativeId("InputEnableLayer", "Delete"), layer, []);
        Assert.False(locks.MovementDisabled);
        Assert.False(locks.ActivateDisabled);
    }

    [Fact]
    public void ReferenceTranslationTrackMovesElevatorCarriesRiderAndCompletes()
    {
        var track = new ReferenceTranslationTrack(0.0, 10.0, 0.0, 0.0, 2.0, 0.0, 4.0);
        Assert.True(ReferenceTranslationTrack.IsRiderOnPlatform(true, true, 1.0, 0.7, 0.0));
        Assert.False(ReferenceTranslationTrack.IsRiderOnPlatform(true, false, 1.0, 0.7, 0.0));

        var first = track.Step(1.0);
        Assert.False(first.Completed);
        Assert.Equal(6.0, first.Y, 3);
        Assert.Equal(-4.0, first.DeltaY, 3);

        var second = track.Step(1.5);
        Assert.True(second.Completed);
        Assert.Equal(2.0, second.Y, 3);
        Assert.Equal(-4.0, second.DeltaY, 3);

        var idle = track.Step(1.0);
        Assert.True(idle.Completed);
        Assert.Equal(0.0, idle.DeltaY, 3);
    }

    [Theory]
    [InlineData(false, true, 1.0, 0.0)]
    [InlineData(true, false, 1.0, 0.0)]
    [InlineData(true, true, 0.0, 0.0)]
    [InlineData(true, true, 1.0, 1.0)]
    public void PlatformCarryReleasesWithoutSupportingFloorContact(bool grounded, bool matchingCollider, double normalUp, double velocityY)
    {
        Assert.False(ReferenceTranslationTrack.IsRiderOnPlatform(grounded, matchingCollider, normalUp, 0.7, velocityY));
    }

    [Fact]
    public void PlatformCarryTracksVerticalDescentWhileContactPersists()
    {
        var track = new ReferenceTranslationTrack(0, 10, 0, 0, 0, 0, 2);
        double riderY = 10;
        for (int i = 0; i < 5; i++)
        {
            var step = track.Step(1);
            if (ReferenceTranslationTrack.IsRiderOnPlatform(true, true, 1, 0.7, 0)) riderY += step.DeltaY;
            Assert.Equal(step.Y, riderY, 6);
        }
    }

    [Fact]
    public void MoveRouterHandsOffVault111ExteriorToInteriorCellTravel()
    {
        const string vault111Int = "0001A26F:Fallout4.esm";
        Assert.Equal(
            new MoveRoute(MoveRouteKind.TravelToCell, vault111Int),
            PlayTravelRouter.PlanMove(null, vault111Int, targetIsInterior: true, hostCanTravel: true));
        Assert.Equal(
            new MoveRoute(MoveRouteKind.Refuse, vault111Int),
            PlayTravelRouter.PlanMove(null, vault111Int, targetIsInterior: true, hostCanTravel: false));
    }

    [Fact]
    public void ControlLockOverlappingLayersAndGameControlsNeverSoftLock()
    {
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });

        var layerA = PapyrusValue.FromObject(new EngineObjectReference(locks.AllocateLayerId()) { ScriptType = "InputEnableLayer" });
        var layerB = PapyrusValue.FromObject(new EngineObjectReference(locks.AllocateLayerId()) { ScriptType = "InputEnableLayer" });

        host.Invoke(new NativeId("InputEnableLayer", "DisableMovement"), layerA, []);
        host.Invoke(new NativeId("InputEnableLayer", "EnableFighting"), layerA, [PapyrusValue.FromBool(false)]);
        host.Invoke(new NativeId("InputEnableLayer", "EnableMenu"), layerA, [PapyrusValue.FromBool(false)]);
        host.Invoke(new NativeId("InputEnableLayer", "EnableJournal"), layerA, [PapyrusValue.FromBool(false)]);
        host.Invoke(new NativeId("InputEnableLayer", "EnableFavorites"), layerA, [PapyrusValue.FromBool(false)]);
        host.Invoke(new NativeId("InputEnableLayer", "EnableRunning"), layerA, [PapyrusValue.FromBool(false)]);

        host.Invoke(new NativeId("InputEnableLayer", "EnableMovement"), layerB, [PapyrusValue.FromBool(false)]);
        host.Invoke(new NativeId("InputEnableLayer", "EnableVATS"), layerB, [PapyrusValue.FromBool(false)]);

        host.Invoke(new NativeId("Game", "DisablePlayerControls"), PapyrusValue.None, [PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false)]);

        Assert.Equal(3, locks.LayerCount);
        Assert.Equal(3, locks.RefCount(PlayerControlMask.Movement));
        Assert.Equal(1, locks.RefCount(PlayerControlMask.Fighting));
        Assert.Equal(1, locks.RefCount(PlayerControlMask.Vats));
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.FightingDisabled);
        Assert.True(locks.MenuDisabled);
        Assert.True(locks.JournalDisabled);
        Assert.True(locks.FavoritesDisabled);
        Assert.True(locks.RunningDisabled);
        Assert.True(locks.VatsDisabled);
        Assert.False(host.InvokeWithResult(new NativeId("InputEnableLayer", "IsMovementEnabled"), layerA, []).Flag);
        Assert.True(host.InvokeWithResult(new NativeId("InputEnableLayer", "IsVATSEnabled"), layerA, []).Flag);

        host.Invoke(new NativeId("Game", "EnablePlayerControls"), PapyrusValue.None, []);
        Assert.Equal(2, locks.RefCount(PlayerControlMask.Movement));
        Assert.True(locks.MovementDisabled);

        host.Invoke(new NativeId("InputEnableLayer", "Delete"), layerA, []);
        Assert.Equal(1, locks.LayerCount);
        Assert.Equal(1, locks.RefCount(PlayerControlMask.Movement));
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.VatsDisabled);
        Assert.False(locks.FightingDisabled);
        Assert.False(locks.MenuDisabled);
        Assert.False(locks.JournalDisabled);
        Assert.False(locks.FavoritesDisabled);
        Assert.False(locks.RunningDisabled);

        host.Invoke(new NativeId("InputEnableLayer", "Reset"), layerB, []);
        Assert.Equal(1, locks.LayerCount);
        Assert.Equal(PlayerControlMask.None, locks.ActiveMask);
        Assert.True(locks.IsEnabled(PlayerControlMask.Movement));
        Assert.True(locks.IsEnabled(PlayerControlMask.Vats));
    }

    [Fact]
    public void InputLayerServiceAndPresentationNativesShareTheSameLayer()
    {
        var locks = new PlayerControlLock();
        var service = new LiveInputLayerService(locks, new OpenCommonwealth.Services.Papyrus.World.FastTravelState(_ => null));
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });
        var id = service.CreateLayer(OpenCommonwealth.Core.InputLayerFlags.Movement, "test");
        var layer = PapyrusValue.FromObject(new EngineObjectReference(PlayerControlLock.LayerPrefix + id));
        Assert.False(host.InvokeWithResult(new NativeId("InputEnableLayer", "IsMovementEnabled"), layer, []).Flag);
        host.Invoke(new NativeId("InputEnableLayer", "DisableLooking"), layer, []);
        Assert.False(service.IsControlEnabled(OpenCommonwealth.Core.InputLayerFlags.Looking));
        host.Invoke(new NativeId("InputEnableLayer", "Reset"), layer, []);
        Assert.True(service.SetPlayerMovementEnabled(id, false));
        host.Invoke(new NativeId("InputEnableLayer", "Delete"), layer, []);
        Assert.False(service.SetPlayerMovementEnabled(id, false));
    }

    [Fact]
    public void ControlLockPersistsAcrossSaveLoadAndAvoidsLayerIdCollisions()
    {
        var original = new PlayerControlLock();
        original.Disable("InputEnableLayer:7", PlayerControlMask.Movement | PlayerControlMask.Activate | PlayerControlMask.JournalTabs);
        original.Disable(PlayerControlLock.GameLayerId, PlayerControlMask.Fighting | PlayerControlMask.Favorites);

        var sections = original.Sections();
        Assert.True(sections.ContainsKey(PlayerControlLock.SectionName));

        var read = OpenCommonwealth.Services.GeSaveContainer.Read(OpenCommonwealth.Services.GeSaveContainer.Write(sections));
        Assert.Equal(OpenCommonwealth.Services.GeSaveStatus.Ok, read.Status);
        var restored = new PlayerControlLock();
        restored.Apply(read.Sections);
        Assert.Equal(sections[PlayerControlLock.SectionName], restored.Sections()[PlayerControlLock.SectionName]);

        Assert.Equal(2, restored.LayerCount);
        Assert.True(restored.MovementDisabled);
        Assert.True(restored.ActivateDisabled);
        Assert.True(restored.JournalDisabled);
        Assert.True(restored.FightingDisabled);
        Assert.True(restored.FavoritesDisabled);
        Assert.False(restored.LookingDisabled);
        Assert.Equal("InputEnableLayer:8", restored.AllocateLayerId());

        var badSections = new Dictionary<string, byte[]>
        {
            [PlayerControlLock.SectionName] = System.Text.Encoding.UTF8.GetBytes("{ \"version\": 99, \"layers\": [] }"),
        };
        Assert.Throws<FormatException>(() => restored.Apply(badSections));
        Assert.Equal(3, restored.LayerCount);

        restored.Apply(new Dictionary<string, byte[]>());
        Assert.Equal(0, restored.LayerCount);
        Assert.Empty(restored.Sections());
    }

    [Fact]
    public void ControlQueriesReportTheCombinedLayerState()
    {
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });
        var layer = PapyrusValue.FromObject(new EngineObjectReference(locks.AllocateLayerId()) { ScriptType = "InputEnableLayer" });
        host.Invoke(new NativeId("InputEnableLayer", "DisableLooking"), layer, []);
        host.Invoke(new NativeId("Game", "DisablePlayerControls"), PapyrusValue.None,
            [PapyrusValue.FromBool(true), PapyrusValue.FromBool(true), PapyrusValue.FromBool(false), PapyrusValue.FromBool(false)]);
        Assert.False(host.InvokeWithResult(new NativeId("Game", "IsMovementControlsEnabled"), PapyrusValue.None, []).Flag);
        Assert.False(host.InvokeWithResult(new NativeId("Game", "IsFightingControlsEnabled"), PapyrusValue.None, []).Flag);
        Assert.False(host.InvokeWithResult(new NativeId("Game", "IsLookingControlsEnabled"), PapyrusValue.None, []).Flag);
        host.Invoke(new NativeId("Game", "EnablePlayerControls"), PapyrusValue.None, []);
        Assert.True(host.InvokeWithResult(new NativeId("Game", "IsMovementControlsEnabled"), PapyrusValue.None, []).Flag);
        Assert.False(host.InvokeWithResult(new NativeId("Game", "IsLookingControlsEnabled"), PapyrusValue.None, []).Flag);
    }

    [Fact]
    public void FirstPersonGeometryNativeSurvivesSaveAndResetsForOldSaves()
    {
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });
        host.Invoke(new NativeId("Game", "ShowFirstPersonGeometry"), PapyrusValue.None, [PapyrusValue.FromBool(false)]);
        var restored = new PlayerControlLock();
        restored.Apply(locks.Sections());
        Assert.False(restored.ShowFirstPersonGeometry);
        restored.Apply(new Dictionary<string, byte[]>());
        Assert.True(restored.ShowFirstPersonGeometry);
    }

    [Fact]
    public void UnlockedAllocatedLayerDoesNotCollideAfterLoad()
    {
        var original = new PlayerControlLock();
        var first = original.AllocateLayerId();
        var restored = new PlayerControlLock();
        restored.Apply(original.Sections());
        var second = restored.AllocateLayerId();
        Assert.NotEqual(first, second);
        restored.Disable(first, PlayerControlMask.Movement);
        restored.Disable(second, PlayerControlMask.Movement);
        restored.Delete(first);
        Assert.True(restored.MovementDisabled);
    }

    [Fact]
    public void CharGenCompletionReleasesOpeningControlLayersAndKeepsLayerIdsMonotonic()
    {
        var locks = new PlayerControlLock();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, locks, _ => { });

        var openingLayerId = locks.AllocateLayerId();
        var openingLayer = PapyrusValue.FromObject(new EngineObjectReference(openingLayerId) { ScriptType = "InputEnableLayer" });
        host.Invoke(new NativeId("InputEnableLayer", "DisablePlayerControls"), openingLayer, []);
        host.Invoke(new NativeId("Game", "ShowFirstPersonGeometry"), PapyrusValue.None, [PapyrusValue.FromBool(false)]);

        locks.Disable("LooksMenu", PlayerControlMask.AllControls);
        locks.Delete("LooksMenu");
        Assert.True(locks.MovementDisabled);
        Assert.True(locks.LookingDisabled);
        Assert.False(locks.ShowFirstPersonGeometry);

        var registry = EvidenceRegistry.Load(
            $$"""{ "schema": "{{EvidenceRegistry.SchemaName}}", "rows": [{ "key": "{{ChargenNativeAdapters.SystemKey}}", "status": "ENGINE_POLICY" }] }""");
        var chargen = new ChargenNativeAdapters(host, new EvidenceGate(registry), (_, _, _) => true, _ => { }, createLayerId: locks.AllocateLayerId);
        chargen.CharGenCompleted += _ => locks.ReleaseAllLayers();

        chargen.RecordCharGenResult(new CharGenResult("male", "Nate", "preset_default", true));

        Assert.False(locks.MovementDisabled);
        Assert.False(locks.LookingDisabled);
        Assert.False(locks.ActivateDisabled);
        Assert.Equal(0, locks.LayerCount);
        Assert.True(locks.ShowFirstPersonGeometry);
        Assert.NotEqual(openingLayerId, locks.AllocateLayerId());
    }

    [Fact]
    public void ShakeCameraNativeStartsImpulseThatDecaysAndStops()
    {
        var host = new StubNativeHost();
        var shake = new CameraShakeImpulse();
        PapyrusPresentationBridge.Bind(host, () => null, new PlayerControlLock(), _ => { }, shakeCamera: shake.Start);

        host.Invoke(new NativeId("Game", "ShakeCamera"), PapyrusValue.None,
            [PapyrusValue.None, PapyrusValue.FromFloat(0.8), PapyrusValue.FromFloat(2.0)]);
        Assert.Equal(0.8, shake.Amplitude, 4);
        shake.Tick(1.0);
        Assert.Equal(0.4, shake.Amplitude, 4);
        shake.Tick(1.0);
        Assert.Equal(0.0, shake.Amplitude, 4);
        shake.Start(double.NaN, 2.0);
        Assert.Equal(0.0, shake.Amplitude, 4);
    }

    [Fact]
    public void ImageSpaceModifierBlenderHandlesApplyCrossFadePopToAndRemoveTransitions()
    {
        var blender = new ImageSpaceModifierBlender();
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, new PlayerControlLock(), _ => { }, blender);

        const string imadRad = "00010001:Fallout4.esm";
        const string imadFade = "00010002:Fallout4.esm";
        const string imadConcussion = "00010003:Fallout4.esm";

        blender.RegisterProfile(imadRad, new ImageSpaceModifierProfile(
            ExposureDelta: 0.5,
            BloomIntensity: 1.2,
            SaturationDelta: -0.3,
            TintR: 0.2, TintG: 1.0, TintB: 0.2, TintStrength: 0.6,
            VignetteStrength: 0.4));
        blender.RegisterProfile(imadFade, new ImageSpaceModifierProfile(
            FadeR: 1.0, FadeG: 1.0, FadeB: 1.0, FadeAlpha: 1.0));
        blender.RegisterProfile(imadConcussion, new ImageSpaceModifierProfile(
            RadialBlurStrength: 0.8,
            ContrastDelta: 0.4));

        var radObj = PapyrusValue.FromObject(new EngineObjectReference(imadRad) { ScriptType = "ImageSpaceModifier" });
        var fadeObj = PapyrusValue.FromObject(new EngineObjectReference(imadFade) { ScriptType = "ImageSpaceModifier" });
        var concObj = PapyrusValue.FromObject(new EngineObjectReference(imadConcussion) { ScriptType = "ImageSpaceModifier" });

        host.Invoke(new NativeId("ImageSpaceModifier", "Apply"), radObj, [PapyrusValue.FromFloat(0.5)]);
        var state = blender.Evaluate();
        Assert.True(state.HasActiveModifiers);
        Assert.Equal(0.25, state.ExposureDelta, 4);
        Assert.Equal(0.6, state.BloomIntensity, 4);
        Assert.Equal(0.2, state.VignetteStrength, 4);

        host.Invoke(new NativeId("ImageSpaceModifier", "PopTo"), radObj, [concObj, PapyrusValue.FromFloat(1.0)]);
        Assert.False(blender.IsActive(imadRad));
        Assert.True(blender.IsActive(imadConcussion));
        state = blender.Evaluate();
        Assert.Equal(0.0, state.ExposureDelta, 4);
        Assert.Equal(0.8, state.RadialBlurStrength, 4);
        Assert.Equal(0.4, state.ContrastDelta, 4);

        host.Invoke(new NativeId("ImageSpaceModifier", "Remove"), concObj, []);
        Assert.False(blender.Evaluate().HasActiveModifiers);

        host.Invoke(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), fadeObj, [PapyrusValue.FromFloat(2.0)]);
        Assert.Equal(imadFade, blender.CurrentCrossFade);
        Assert.Equal(0.0, blender.CrossFadeWeight, 4);

        blender.Tick(1.0);
        Assert.Equal(0.5, blender.CrossFadeWeight, 4);
        state = blender.Evaluate();
        Assert.Equal(0.5, state.FadeAlpha, 4);
        Assert.Equal(1.0, state.FadeR, 4);

        blender.Tick(1.0);
        Assert.Equal(1.0, blender.CrossFadeWeight, 4);
        Assert.Equal(1.0, blender.Evaluate().FadeAlpha, 4);

        host.Invoke(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), radObj, [PapyrusValue.FromFloat(2.0)]);
        blender.Tick(1.0);
        Assert.Equal(0.5, blender.CrossFadeWeight, 4);
        Assert.Equal(0.5, blender.PreviousCrossFadeWeight, 4);
        state = blender.Evaluate();
        Assert.Equal(0.5, state.FadeAlpha, 4);
        Assert.Equal(0.25, state.ExposureDelta, 4);

        blender.Tick(1.0);
        Assert.Null(blender.PreviousCrossFade);
        Assert.Equal(1.0, blender.CrossFadeWeight, 4);

        host.Invoke(new NativeId("ImageSpaceModifier", "RemoveCrossFade"), PapyrusValue.None, [PapyrusValue.FromFloat(2.0)]);
        Assert.True(blender.IsCrossFadeRemoving);
        blender.Tick(1.0);
        Assert.Equal(0.5, blender.CrossFadeWeight, 4);
        blender.Tick(1.0);
        Assert.Null(blender.CurrentCrossFade);
        Assert.False(blender.Evaluate().HasActiveModifiers);
    }

    [Fact]
    public void InterruptedImageSpaceFadesKeepTheirWeightsAndSurviveSave()
    {
        var original = new ImageSpaceModifierBlender();
        original.Apply("overlay", 0.3);
        original.ApplyCrossFade("a", 0);
        original.ApplyCrossFade("b", 2);
        original.Tick(1);
        original.ApplyCrossFade("c", 2);
        Assert.Equal(0.5, original.WeightOf("a"), 5);
        Assert.Equal(0.5, original.WeightOf("b"), 5);
        original.Tick(0.5);
        var restored = new ImageSpaceModifierBlender();
        restored.Apply(original.Sections());
        foreach (var key in new[] { "overlay", "a", "b", "c" })
            Assert.Equal(original.WeightOf(key), restored.WeightOf(key), 5);
        var removed = new ImageSpaceModifierBlender();
        removed.Apply(original.Sections());
        removed.Remove("c");
        removed.Tick(2);
        Assert.False(removed.IsActive("a"));
        Assert.False(removed.IsActive("b"));
        original.Tick(0.5);
        restored.Tick(0.5);
        foreach (var key in new[] { "overlay", "a", "b", "c" })
            Assert.Equal(original.WeightOf(key), restored.WeightOf(key), 5);
        restored.RemoveCrossFade(1);
        restored.Tick(1);
        Assert.Equal(0.3, restored.WeightOf("overlay"), 5);
        Assert.False(restored.IsActive("a"));
        Assert.False(restored.IsActive("b"));
        Assert.False(restored.IsActive("c"));
    }

    [Fact]
    public void InvalidImageSpaceSaveDoesNotChangeLiveState()
    {
        var blender = new ImageSpaceModifierBlender();
        blender.Apply("existing");
        var bad = new Dictionary<string, byte[]> { [ImageSpaceModifierBlender.SectionName] = System.Text.Encoding.UTF8.GetBytes("{}") };
        Assert.Throws<FormatException>(() => blender.Apply(bad));
        Assert.True(blender.IsActive("existing"));
        blender.Apply(new Dictionary<string, byte[]>());
        Assert.False(blender.IsActive("existing"));
    }

    [Fact]
    public void ImageSpaceModifierProfileFromRadicleEvaluatesCurves()
    {
        var modifier = new Radicle.Interop.ImageSpaceModifier(
            HasData: true,
            AnimatableFlags: 1u,
            Animatable: true,
            Duration: 2f,
            RadialBlurUseTarget: false,
            RadialBlurCenter: (0.5f, 0.5f),
            DofUseTarget: false,
            DofFlags: 0,
            TintKeys: [new Radicle.Interop.ImadColorKey(0f, 0.2f, 0.8f, 0.4f, 0.5f)],
            FadeKeys: [new Radicle.Interop.ImadColorKey(0f, 0.1f, 0.1f, 0.1f, 0.25f)],
            ScalarCurves: new Dictionary<Radicle.Interop.Native.ImadScalarCurve, IReadOnlyList<Radicle.Interop.ImadScalarKey>>
            {
                [Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessAdd] = [new Radicle.Interop.ImadScalarKey(0f, 0.35f)],
                [Radicle.Interop.Native.ImadScalarCurve.HdrBloomScaleAdd] = [new Radicle.Interop.ImadScalarKey(0f, 0.75f)],
                [Radicle.Interop.Native.ImadScalarCurve.RadialBlurStrength] = [new Radicle.Interop.ImadScalarKey(0f, 0.6f)],
            });

        var profile = ImageSpaceModifierProfile.FromRadicle(modifier, 0f);
        Assert.Equal(0.35, profile.ExposureDelta, 4);
        Assert.Equal(0.75, profile.BloomIntensity, 4);
        Assert.Equal(0.6, profile.RadialBlurStrength, 4);
        Assert.Equal(0.2, profile.TintR, 4);
        Assert.Equal(0.8, profile.TintG, 4);
        Assert.Equal(0.5, profile.TintStrength, 4);
        Assert.Equal(0.25, profile.FadeAlpha, 4);
    }

    [Fact]
    public void ImageSpaceNativesEvaluateAnimatedRadicleCurvesAndRestartOnApply()
    {
        var modifier = new Radicle.Interop.ImageSpaceModifier(
            true, 1u, true, 2f, false, (0.5f, 0.5f), false, 0,
            [new(0f, 0f, 0f, 0f, 0f), new(2f, 1f, 0.5f, 0f, 1f)],
            [new(0f, 0f, 0f, 0f, 0f), new(2f, 1f, 1f, 1f, 1f)],
            new Dictionary<Radicle.Interop.Native.ImadScalarCurve, IReadOnlyList<Radicle.Interop.ImadScalarKey>>
            {
                [Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessAdd] = [new(0f, 0f), new(2f, 2f)]
            });
        var blender = new ImageSpaceModifierBlender { ModifierResolver = _ => modifier };
        var host = new StubNativeHost();
        PapyrusPresentationBridge.Bind(host, () => null, new PlayerControlLock(), _ => { }, blender);
        var first = PapyrusValue.FromObject(new EngineObjectReference("first") { ScriptType = "ImageSpaceModifier" });
        var second = PapyrusValue.FromObject(new EngineObjectReference("second") { ScriptType = "ImageSpaceModifier" });

        host.Invoke(new NativeId("ImageSpaceModifier", "Apply"), first, [PapyrusValue.FromFloat(0.5)]);
        blender.Tick(1);
        var state = blender.Evaluate();
        Assert.Equal(0.5, state.ExposureDelta, 4);
        Assert.Equal(0.5, state.TintR, 4);
        Assert.Equal(0.25, state.FadeAlpha, 4);
        host.Invoke(new NativeId("ImageSpaceModifier", "Apply"), first, [PapyrusValue.FromFloat(1)]);
        Assert.Equal(0, blender.Evaluate().ExposureDelta, 4);
        host.Invoke(new NativeId("ImageSpaceModifier", "Remove"), first, []);
        Assert.False(blender.Evaluate().HasActiveModifiers);

        host.Invoke(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), first, [PapyrusValue.FromFloat(0)]);
        blender.Tick(1);
        host.Invoke(new NativeId("ImageSpaceModifier", "ApplyCrossFade"), second, [PapyrusValue.FromFloat(2)]);
        blender.Tick(1);
        Assert.Equal(1.5, blender.Evaluate().ExposureDelta, 4);
        host.Invoke(new NativeId("ImageSpaceModifier", "RemoveCrossFade"), PapyrusValue.None, [PapyrusValue.FromFloat(0)]);
        Assert.False(blender.Evaluate().HasActiveModifiers);
    }

    [Fact]
    public void ImageSpaceModifierCacheInvalidationReloadsTypedRecord()
    {
        var original = new Radicle.Interop.ImageSpaceModifier(true, 0, false, 1, false, (0, 0), false, 0,
            [], [], new Dictionary<Radicle.Interop.Native.ImadScalarCurve, IReadOnlyList<Radicle.Interop.ImadScalarKey>>());
        var current = original;
        int reads = 0;
        var blender = new ImageSpaceModifierBlender { ModifierResolver = _ => { reads++; return current; } };
        blender.Apply("one");
        blender.Evaluate();
        blender.Evaluate();
        Assert.Equal(1, reads);
        current = original with { ScalarCurves = new Dictionary<Radicle.Interop.Native.ImadScalarCurve, IReadOnlyList<Radicle.Interop.ImadScalarKey>>
        {
            [Radicle.Interop.Native.ImadScalarCurve.CinematicBrightnessAdd] = [new(0, 3)]
        } };
        blender.ClearResolvedProfiles();
        Assert.Equal(3, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void ImageSpaceModifierBlenderClearsResolvedCacheOnClearAndResolverReassign()
    {
        var blender = new ImageSpaceModifierBlender();
        const string manualKey = "00010010:Fallout4.esm";
        const string dynamicKey = "00010011:Fallout4.esm";
        blender.RegisterProfile(manualKey, new ImageSpaceModifierProfile(ExposureDelta: 0.25));

        int calls = 0;
        double dynamicExposure = 0.5;
        blender.ProfileResolver = key =>
        {
            if (key != dynamicKey) return null;
            calls++;
            return new ImageSpaceModifierProfile(ExposureDelta: dynamicExposure);
        };

        blender.Apply(dynamicKey, 1.0);
        Assert.Equal(0.5, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(0.5, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(1, calls);

        dynamicExposure = 0.9;
        blender.Clear();
        blender.Apply(dynamicKey, 1.0);
        Assert.Equal(0.9, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(2, calls);

        blender.ProfileResolver = key => key == dynamicKey ? new ImageSpaceModifierProfile(ExposureDelta: 0.1) : null;
        Assert.Equal(0.1, blender.Evaluate().ExposureDelta, 4);

        blender.Clear();
        blender.Apply(manualKey, 1.0);
        Assert.Equal(0.25, blender.Evaluate().ExposureDelta, 4);
        blender.Remove(manualKey);

        blender.Clear();
        const string missingKey = "00010012:Fallout4.esm";
        int missingCalls = 0;
        blender.ProfileResolver = key =>
        {
            if (key == missingKey) missingCalls++;
            return null;
        };
        blender.Apply(missingKey, 1.0);
        Assert.Equal(0.0, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(0.0, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(1, missingCalls);

        blender.ClearResolvedProfiles();
        Assert.Equal(0.0, blender.Evaluate().ExposureDelta, 4);
        Assert.Equal(2, missingCalls);
    }

    private sealed class StubNativeHost : IScriptHost
    {
        private readonly Dictionary<NativeId, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue>> _handlers = new();

        public EvidenceGate Gate => throw new NotSupportedException();

        public ScriptOverrideRegistry? Overrides { get; set; }

        public IReadOnlyList<ScriptInstance> Instances { get; } = [];

        public int WaitingCount => 0;

        public bool TryRegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers.TryAdd(native, (_, args) => body(args));

        public bool TryRegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers.TryAdd(native, body);

        public void RegisterNative(NativeId native, Func<IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers[native] = (_, args) => body(args);

        public void RegisterNative(NativeId native, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.Static, string? requiredScript = null) =>
            _handlers[native] = body;

        public void Invoke(NativeId id, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            Assert.True(_handlers.TryGetValue(id, out var handler));
            handler(receiver, arguments);
        }

        public PapyrusValue InvokeWithResult(NativeId id, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
        {
            Assert.True(_handlers.TryGetValue(id, out var handler));
            return handler(receiver, arguments);
        }

        public ScriptInstance Attach(string scriptName, IReadOnlyDictionary<string, PapyrusValue>? properties = null, PapyrusOwnerId? owner = null, PapyrusOwnerId? stateIdentity = null) =>
            throw new NotSupportedException();

        public void Discard(ScriptInstance instance) { }

        public VmResult Initialize(ScriptInstance instance) => throw new NotSupportedException();

        public VmResult RunEvent(ScriptInstance instance, string functionName, params PapyrusValue[] arguments) =>
            throw new NotSupportedException();

        public bool HasScript(string name) => false;

        public bool HasInvalidParentChain(string name) => false;

        public int RunStep(int budget) => 0;

        public bool CompleteLatent(long token, PapyrusValue value) => false;
    }
}

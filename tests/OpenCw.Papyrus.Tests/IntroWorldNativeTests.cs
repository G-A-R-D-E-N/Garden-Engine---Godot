namespace OpenCw.Papyrus.Tests;

using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Simulation.Services;
using Xunit;

public sealed class IntroWorldNativeTests : HostFixture
{
    private const string Door = "000100:Test.esm";
    private const string Collision = "000101:Test.esm";
    private const string SecondCollision = "000102:Test.esm";
    private const string Cell = "000200:Test.esm";
    private const string Player = "000014:Test.esm";

    [Fact]
    public void LinkChainsToggleOnlyTheLinkedRefsAndScriptsCanReadTheCellAndSitState()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Keyword"), TestHosts.Stub("Cell"),
            TestHosts.Stub("ObjectReference", null,
                "Function EnableLinkChain(Keyword apKeyword = None, bool abFadeIn = false) native",
                "Function DisableLinkChain(Keyword apKeyword = None, bool abFadeOut = false) native",
                "Cell Function GetParentCell() native"),
            TestHosts.Stub("Actor", "ObjectReference", "int Function GetSitState() native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Door() global native", "Actor Function Player() global native",
                "Cell Function Home() global native"),
            new ScriptSpec("IntroDoorUser", "Scriptname IntroDoorUser\nBool Property InCell Auto\nInt Property Sit Auto\n" +
                "Function Close()\n  Probe.Door().DisableLinkChain()\n  InCell = Probe.Door().GetParentCell() == Probe.Home()\n" +
                "  Sit = Probe.Player().GetSitState()\nEndFunction\n" +
                "Function Open()\n  Probe.Door().EnableLinkChain()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Door"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Door) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Player"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Player) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Home"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Cell) { ScriptType = "Cell" }));

        var links = new Dictionary<string, string> { [Door] = Collision, [Collision] = SecondCollision };
        var world = new WorldQueryService();
        Assert.True(world.RegisterCell(Cell));
        foreach (var key in new[] { Door, Collision, SecondCollision })
            Assert.True(world.RegisterReference(key, new(Cell, Door, EngineTransform.Identity)));
        var mutation = new WorldMutationService(world);
        foreach (var key in new[] { Door, Collision, SecondCollision })
            Assert.True(mutation.SetReferenceEnabled(key, true, false));
        var services = new EngineServicesContainer(world, mutation, new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
                () => null, () => null, () => null, () => null, () => null)
            {
                LinkedRefSource = (key, _) => links.GetValueOrDefault(key),
                ParentCellSource = key => key == Door ? Cell : null,
                SitStateSource = key => key == Player ? 3 : 0,
            },
        };
        foreach (var native in ReferenceServiceNativeAdapters.Adopted)
            host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject);
        ReferenceServiceAdoption.Enable(host, services);

        var instance = host.Attach("IntroDoorUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.RunEvent(instance, "Close").Completed, instance.Failure);

        Assert.True(world.IsReferenceEnabled(Door));
        Assert.False(world.IsReferenceEnabled(Collision));
        Assert.False(world.IsReferenceEnabled(SecondCollision));
        Assert.True(host.TryReadScalarProperty(instance, "InCell", out var inCell) && (bool)inCell);
        Assert.True(host.TryReadScalarProperty(instance, "Sit", out var sit));
        Assert.Equal(3, System.Convert.ToInt32(sit));

        Assert.True(host.RunEvent(instance, "Open").Completed, instance.Failure);
        Assert.True(world.IsReferenceEnabled(Collision) && world.IsReferenceEnabled(SecondCollision));
    }

    [Fact]
    public void GetCurrentLocationAnswersTheSourceAndNoneWithoutALocation()
    {
        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
            () => null, () => null, () => null, () => null, () => null)
        {
            CurrentLocationSource = key => key == Door ? Cell : null,
        };
        EngineValue Reference(string key) => EngineValue.FromReference(new EngineRefHandle(key));

        var here = ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(Door));
        Assert.Equal(Cell, here.RefKey);
        Assert.Equal("Location", here.ScriptType);
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetCurrentLocation(state, Reference(Player)));
    }

    [Fact]
    public void GetWorldSpaceAnswersWorldSpaceForExteriorAndEmptyForInteriorAndInheritedActorCalls()
    {
        const string worldSpace = "00003C:Test.esm";
        const string indoorRef = "000105:Test.esm";
        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
            () => null, () => null, () => null, () => null, () => null)
        {
            WorldSpaceSource = key => key is Door or Player ? worldSpace : key == indoorRef ? "" : null,
        };
        EngineValue Reference(string key) => EngineValue.FromReference(new EngineRefHandle(key));

        var ext = ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(Door));
        Assert.Equal(worldSpace, ext.RefKey);
        Assert.Equal("WorldSpace", ext.ScriptType);
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(indoorRef)));
        Assert.Equal(EngineRefHandle.Empty, ReferenceServiceNativeAdapters.GetWorldSpace(state, Reference(Collision)));

        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("WorldSpace"),
            TestHosts.Stub("ObjectReference", null, "WorldSpace Function GetWorldSpace() native"),
            TestHosts.Stub("Actor", "ObjectReference"),
            TestHosts.Stub("Probe", null,
                "ObjectReference Function Door() global native",
                "ObjectReference Function Indoor() global native",
                "Actor Function Player() global native",
                "WorldSpace Function Commonwealth() global native"),
            new ScriptSpec("WorldSpaceProbe",
                "Scriptname WorldSpaceProbe\n" +
                "Bool Property DoorMatches Auto\n" +
                "Bool Property PlayerMatches Auto\n" +
                "Bool Property IndoorIsNone Auto\n" +
                "Function Check()\n" +
                "  DoorMatches = Probe.Door().GetWorldSpace() == Probe.Commonwealth()\n" +
                "  PlayerMatches = Probe.Player().GetWorldSpace() == Probe.Commonwealth()\n" +
                "  IndoorIsNone = Probe.Indoor().GetWorldSpace() == None\n" +
                "EndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Door"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Door) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Indoor"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(indoorRef) { ScriptType = "ObjectReference" }));
        host.RegisterNative(new NativeId("Probe", "Player"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(Player) { ScriptType = "Actor" }));
        host.RegisterNative(new NativeId("Probe", "Commonwealth"),
            _ => PapyrusValue.FromObject(new EngineObjectReference(worldSpace) { ScriptType = "WorldSpace" }));

        var world = new WorldQueryService();
        var services = new EngineServicesContainer(world, new WorldMutationService(world), new ActorStateService(),
            new ActorPresentationService(), new FactionService(), new InputLayerService(), new InventoryService(), new QuestSceneService(),
            new AudioVisualService(), new UiMenuService())
        {
            ScriptHostState = state,
        };
        foreach (var native in ReferenceServiceNativeAdapters.Adopted)
            host.TryRegisterGeneratedNative(native, services, NativeTargetKind.EngineObject);
        ReferenceServiceAdoption.Enable(host, services);

        var instance = host.Attach("WorldSpaceProbe");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        Assert.True(host.RunEvent(instance, "Check").Completed, instance.Failure);

        Assert.True(host.TryReadScalarProperty(instance, "DoorMatches", out var doorMatches) && (bool)doorMatches);
        Assert.True(host.TryReadScalarProperty(instance, "PlayerMatches", out var playerMatches) && (bool)playerMatches);
        Assert.True(host.TryReadScalarProperty(instance, "IndoorIsNone", out var indoorIsNone) && (bool)indoorIsNone);
    }

    [Fact]
    public void TheSettlementMenusAnswerNoneLikeACancel()
    {
        var lines = new List<string>();
        var state = new LiveScriptHostState(new ScriptTimers(), new ScriptTimers(), new EventRegistrations(), new CustomEventRegistry(),
            () => null, () => null, () => null, () => null, () => null)
        {
            WorldHostSource = () => new WorldNativeHost(null!, null!, lines.Add, null!, null!, null!, null!, null!, null!, null!, null!),
        };
        var settler = EngineValue.FromReference(new EngineRefHandle(Door));

        Assert.Equal(EngineRefHandle.Empty, WorldStateServiceNativeAdapters.OpenWorkshopSettlementMenu(state, settler, []));
        Assert.Equal(EngineRefHandle.Empty, WorldStateServiceNativeAdapters.OpenWorkshopSettlementMenuEx(state, settler, []));
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void ThePipBoyShowsTheStatTheValueServiceHoldsAndTheRecordOtherwise()
    {
        var overlay = new ActorValueOverlay();
        var service = new LiveActorValueService(new ActorStateService(), overlay, new ActiveMagicEffects(),
            (string _, string _, out string source) => { source = ""; return null; });
        overlay.Set(Player, "avif:Strength", 7);
        var shown = PlayerSpecialRows.LiveOr(service, Player, id => "avif:" + id, _ => 2);

        Assert.Equal(7d, shown("Strength"));
        Assert.Equal(2d, shown("Luck"));
        Assert.Equal(2d, PlayerSpecialRows.LiveOr(null, Player, _ => throw new System.InvalidOperationException("no key without a service"), _ => 2)("Strength"));
    }
}

namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class QueryNativeTests : HostFixture
{
    private const string Chair = "000500:Test.esm";
    private const string Door = "000501:Test.esm";
    private const string Home = "000600:Test.esm";
    private const string Tag = "000700:Test.esm";
    private const string Gun = "000800:Test.esm";
    private const string Round = "000801:Test.esm";

    [Fact]
    public void HeadingTurnsClockwiseFromNorthAndWraps()
    {
        Assert.Equal(90, QueryNativeAdapters.HeadingTo(1, 0, 0), 6);
        Assert.Equal(-90, QueryNativeAdapters.HeadingTo(-1, 0, 0), 6);
        Assert.Equal(20, QueryNativeAdapters.HeadingTo(0, 1, 340), 6);
        Assert.Equal(0, QueryNativeAdapters.HeadingTo(0, 0, 45), 6);
    }

    [Fact]
    public void DeathsAreCountedOncePerActorAndSaved()
    {
        var world = new NativeWorldState();
        world.RecordDeath(Home, "000001:Test.esm");
        world.RecordDeath(Home, "000001:Test.esm");
        world.RecordDeath(Home, "000002:Test.esm");

        var loaded = new NativeWorldState();
        loaded.Apply(world.Sections());

        Assert.Equal(2, loaded.DeadCount(Home));
        Assert.Equal(0, loaded.DeadCount(Tag));
    }

    [Fact]
    public void KeywordDataSurvivesASaveAndASaveWithoutItClearsIt()
    {
        var world = new NativeWorldState();
        world.SetKeywordData(Home, Tag, 0);
        Assert.True(world.IsEmpty);
        world.SetKeywordData(Home, Tag, 4);

        var loaded = new NativeWorldState();
        loaded.Apply(world.Sections());
        Assert.Equal(4, loaded.KeywordData(Home, Tag));

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void ScriptsReadRotationHeadingMarkersAndLocationData()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "float Function GetAngleX() native", "float Function GetAngleZ() native",
                "float Function GetHeadingAngle(ObjectReference akOther) native",
                "bool Function IsMapMarkerVisible() native", "bool Function HasLocRefType(Form akRefType) native"),
            TestHosts.Stub("Location", "Form",
                "float Function GetKeywordData(Keyword akKeyword) native", "Function SetKeywordData(Keyword akKeyword, float afData) native"),
            TestHosts.Stub("Keyword", "Form"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Chair() global native", "ObjectReference Function Door() global native",
                "Location Function Home() global native", "Keyword Function Tag() global native"),
            new ScriptSpec("QueryUser", "Scriptname QueryUser\nBool Property Turned Auto\nBool Property Faces Auto\nBool Property Marked Auto\n" +
                "Bool Property Typed Auto\nBool Property Stored Auto\nBool Property Refused Auto\n" +
                "Function Run()\n  ObjectReference chair = Probe.Chair()\n  Location home = Probe.Home()\n  Keyword tag = Probe.Tag()\n" +
                "  Turned = chair.GetAngleX() == 10.0 && chair.GetAngleZ() == 0.0\n" +
                "  Faces = chair.GetHeadingAngle(Probe.Door()) == 90.0\n" +
                "  Marked = chair.IsMapMarkerVisible()\n  Typed = chair.HasLocRefType(tag)\n" +
                "  home.SetKeywordData(tag, 3.0)\n  Stored = home.GetKeywordData(tag) == 3.0\n" +
                "  Refused = chair.GetHeadingAngle(None) == 0.0 && !Probe.Door().IsMapMarkerVisible()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Door"), _ => Handle(Door, "ObjectReference"));
        host.RegisterNative(new NativeId("Probe", "Home"), _ => Handle(Home, "Location"));
        host.RegisterNative(new NativeId("Probe", "Tag"), _ => Handle(Tag, "Keyword"));
        new ChargenNativeAdapters(host, gate, new ChargenHostContext { MoveTo = (_, _, _) => false, Log = _ => { } }).Bind();
        var queries = new Queries();
        var world = new NativeWorldState();
        new QueryNativeAdapters(host, queries, world).Bind();

        var instance = host.Attach("QueryUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        foreach (var name in new[] { "Turned", "Faces", "Marked", "Typed", "Stored", "Refused" })
            Assert.True(host.TryReadScalarProperty(instance, name, out var value) && (bool)value, name);
        Assert.Equal(2, queries.Warnings.Count);
    }

    [Fact]
    public void ScriptsReadWeaponAmmoStatesAndDetection()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form", "int Function GetInventoryValue() native", "Location Function GetEditorLocation() native"),
            TestHosts.Stub("Actor", "ObjectReference", "Weapon Function GetEquippedWeapon(int aiEquipSlot = 0) native",
                "int Function GetCombatState() native", "int Function GetSleepState() native", "bool Function IsDetectedBy(Actor akOther) native"),
            TestHosts.Stub("Weapon", "Form", "Ammo Function GetAmmo() native"),
            TestHosts.Stub("Ammo", "Form"),
            TestHosts.Stub("Location", "Form"),
            TestHosts.Stub("Cell", "Form", "bool Function IsInterior() native"),
            TestHosts.Stub("Probe", null, "Actor Function Guard() global native", "Actor Function Watcher() global native",
                "Cell Function Room() global native"),
            new ScriptSpec("StateUser", "Scriptname StateUser\nBool Property Armed Auto\nBool Property Fighting Auto\nBool Property Seen Auto\n" +
                "Bool Property Valued Auto\nBool Property Refused Auto\n" +
                "Function Run()\n  Actor guard = Probe.Guard()\n  Weapon gun = guard.GetEquippedWeapon()\n" +
                "  Armed = gun != None && gun.GetAmmo() != None && guard.GetEquippedWeapon(1) == None\n" +
                "  Fighting = guard.GetCombatState() == 2 && guard.GetSleepState() == 3\n" +
                "  Seen = guard.IsDetectedBy(Probe.Watcher()) && !Probe.Watcher().IsDetectedBy(guard)\n" +
                "  Valued = guard.GetInventoryValue() == 25 && guard.GetEditorLocation() == None\n" +
                "  Refused = !Probe.Room().IsInterior()\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Guard"), _ => Handle(Chair, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Watcher"), _ => Handle(Door, "Actor"));
        host.RegisterNative(new NativeId("Probe", "Room"), _ => Handle(Home, "Cell"));
        var queries = new Queries();
        new QueryNativeAdapters(host, queries, new NativeWorldState()).Bind();

        var instance = host.Attach("StateUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        foreach (var name in new[] { "Armed", "Fighting", "Seen", "Valued", "Refused" })
            Assert.True(host.TryReadScalarProperty(instance, name, out var value) && (bool)value, name);
        Assert.Single(queries.Warnings);
    }

    [Fact]
    public void ScriptsQueryFurnitureMarkerOccupancyAndReservation()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "bool Function IsFurnitureMarkerInUse(int aiMarker, bool abIgnoreReserved = false) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Chair() global native"),
            new ScriptSpec("MarkerUser", "Scriptname MarkerUser\nBool Property Busy Auto\nBool Property Free Auto\n" +
                "Bool Property Reserved Auto\nBool Property IgnoreReserved Auto\nBool Property Negative Auto\n" +
                "Function Run()\n  ObjectReference chair = Probe.Chair()\n" +
                "  Busy = chair.IsFurnitureMarkerInUse(0)\n" +
                "  Free = !chair.IsFurnitureMarkerInUse(1)\n" +
                "  Reserved = chair.IsFurnitureMarkerInUse(2)\n" +
                "  IgnoreReserved = !chair.IsFurnitureMarkerInUse(2, true)\n" +
                "  Negative = !chair.IsFurnitureMarkerInUse(-1)\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Chair"), _ => Handle(Chair, "ObjectReference"));
        var queries = new Queries();
        new QueryNativeAdapters(host, queries, new NativeWorldState()).Bind();

        var instance = host.Attach("MarkerUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        foreach (var name in new[] { "Busy", "Free", "Reserved", "IgnoreReserved", "Negative" })
            Assert.True(host.TryReadScalarProperty(instance, name, out var value) && (bool)value, name);
    }

    private static PapyrusValue Handle(string key, string type) =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });

    internal sealed class Queries : IScriptQueryHost
    {
        public List<string> Warnings { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings.Add(message);
        public (double X, double Y, double Z)? AnglesOf(string refKey) => (10, 0, 0);
        public (double X, double Y, double Z)? PositionOf(string refKey) => refKey == Chair ? (0, 0, 0) : (5, 0, 0);
        public bool? MapMarkerVisible(string refKey) => refKey == Chair ? true : null;
        public IReadOnlyList<string> RecordRefTypes(string refKey) => [Tag];
        public bool FurnitureInUse(string refKey) => false;
        public bool FurnitureMarkerInUse(string refKey, int markerIndex, bool ignoreReserved = false) =>
            refKey == Chair && (markerIndex == 0 || (markerIndex == 2 && !ignoreReserved));
        public bool IsInMenuMode() => false;
        public bool IsAiEnabled(string actorKey) => true;
        public string? EquippedWeaponOf(string actorKey) => Gun;
        public string? AmmoOf(string weaponKey) => weaponKey == Gun ? Round : null;
        public int CombatStateOf(string actorKey) => 2;
        public int SleepStateOf(string actorKey) => 3;
        public bool? Detects(string observerKey, string targetKey) => observerKey == Door && targetKey == Chair;
        public bool? CellIsInterior(string cellKey) => null;
        public bool CellIsAttached(string cellKey) => true;
        public string? EncounterZoneOf(string refKey) => Tag;
        public string? EditorLocationOf(string refKey) => null;
        public bool IsDeleted(string refKey) => false;
        public EngineObjectReference? ContainerOf(string refKey) => null;
        public long InventoryValueOf(string refKey) => 25;
        public string? ActorValueForm(string editorId) => editorId == "Confidence" ? Tag : null;
    }
}

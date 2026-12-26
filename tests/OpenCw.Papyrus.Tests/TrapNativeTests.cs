namespace OpenCw.Papyrus.Tests;

using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

public sealed class TrapNativeTests : HostFixture
{
    private const string Victim = "000500:Test.esm";
    private const string Trap = "000501:Test.esm";
    private const string Gun = "000502:Test.esm";
    private const string Shell = "000503:Test.esm";

    [Theory]
    [InlineData(0, 3, 100, 3)]
    [InlineData(50, 4, 100, 3)]
    [InlineData(100, 4, 100, 0)]
    [InlineData(150, 4, 100, 0)]
    [InlineData(10, 4, 0, 0)]
    public void AreaStaggerFallsWithTheSquareOfDistance(double distance, double magnitude, double radius, int expected) =>
        Assert.Equal(expected, TrapNativeAdapters.AreaStagger(distance, magnitude, radius));

    [Fact]
    public void ScriptsHitKnockAndRideWithoutStopping()
    {
        var gate = TestHosts.DefaultGate();
        var host = (RadicleScriptHost)Track(TestHosts.Create(HostKind.Radicle, gate,
            TestHosts.Stub("Form"),
            TestHosts.Stub("ObjectReference", "Form",
                "Function ProcessTrapHit(ObjectReference akTrap, float afDamage, float afPushback, float afXVel, float afYVel, float afZVel, " +
                "float afXPos, float afYPos, float afZPos, int aeMaterial, float afStagger) native",
                "Function KnockAreaEffect(float afMagnitude, float afRadius) native"),
            TestHosts.Stub("Game", "Form", "Function SetPlayerOnElevator(bool abOnElevator) global native"),
            TestHosts.Stub("Ammo", "Form"),
            TestHosts.Stub("Weapon", "Form", "Function Fire(ObjectReference akSource, Ammo akAmmo = None) native"),
            TestHosts.Stub("Probe", null, "ObjectReference Function Victim() global native", "ObjectReference Function Trap() global native",
                "Weapon Function Gun() global native", "Ammo Function Shell() global native"),
            new ScriptSpec("TrapUser", "Scriptname TrapUser\nBool Property Finished Auto\nFunction Run()\n" +
                "  ObjectReference victim = Probe.Victim()\n" +
                "  victim.ProcessTrapHit(Probe.Trap(), 25.0, 2.0, 1.0, 0.0, 0.0, 4.0, 5.0, 6.0, 3, 2.0)\n" +
                "  victim.ProcessTrapHit(None, 25.0, 2.0, 1.0, 0.0, 0.0, 4.0, 5.0, 6.0, 3, 2.0)\n" +
                "  Probe.Trap().KnockAreaEffect(3.0, 200.0)\n" +
                "  Game.SetPlayerOnElevator(true)\n" +
                "  Probe.Gun().Fire(Probe.Trap())\n" +
                "  Probe.Gun().Fire(Probe.Trap(), Probe.Shell())\n" +
                "  Probe.Gun().Fire(None)\n" +
                "  Finished = true\nEndFunction\n")));
        host.RegisterNative(new NativeId("Probe", "Victim"), _ => Handle(Victim));
        host.RegisterNative(new NativeId("Probe", "Trap"), _ => Handle(Trap));
        host.RegisterNative(new NativeId("Probe", "Gun"), _ => Handle(Gun, "Weapon"));
        host.RegisterNative(new NativeId("Probe", "Shell"), _ => Handle(Shell, "Ammo"));
        var world = new World();
        new TrapNativeAdapters(host, world).Bind();

        var instance = host.Attach("TrapUser");
        Assert.True(host.Initialize(instance).Completed, instance.Failure);
        var result = host.RunEvent(instance, "Run");

        Assert.True(result.Completed, TestHosts.Describe(host, result));
        Assert.True(host.TryReadScalarProperty(instance, "Finished", out var finished) && (bool)finished);
        Assert.Equal([(Victim, new TrapHit(25, 2, (1, 0, 0), (4, 5, 6), 2, Trap, 3))], world.Hits);
        Assert.Equal([(Trap, 3.0, 200.0)], world.Knocks);
        Assert.Equal([(Gun, Trap, null), (Gun, Trap, Shell)], world.Shots);
        Assert.Equal(2, world.Warnings.Count);
    }

    private static PapyrusValue Handle(string key, string type = "ObjectReference") =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = type });

    private sealed class World : ITrapNativeHost
    {
        public List<(string, TrapHit)> Hits { get; } = [];
        public List<(string, double, double)> Knocks { get; } = [];
        public List<(string, string, string?)> Shots { get; } = [];
        public List<string> Warnings { get; } = [];
        public string? ResolveAlias(string questKey, int aliasId) => null;
        public void Warn(string message) => Warnings.Add(message);
        public void TrapHit(string victimKey, TrapHit hit) => Hits.Add((victimKey, hit));
        public void KnockArea(string sourceKey, double magnitude, double radius) => Knocks.Add((sourceKey, magnitude, radius));
        public bool FireWeapon(string weaponKey, string sourceKey, string? ammoKey)
        {
            Shots.Add((weaponKey, sourceKey, ammoKey));
            return true;
        }
    }
}

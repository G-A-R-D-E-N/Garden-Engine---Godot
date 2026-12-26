using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using Radicle.Interop;
using Xunit;
using NumVec3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class CombatBallisticsLockpickAndTerminalTests
{
    private sealed class StubPins : IPinStock
    {
        public int Count { get; private set; } = 5;
        public bool Take() { if (Count <= 0) return false; Count--; return true; }
    }

    private sealed class DoubleSweetSpot : ILockpickSweetSpot
    {
        public double Adjust(string lockId, double baseWindow) => baseWindow * 2.0;
    }

    private sealed class IntelHost(float intelligence) : IRecordTerminalHost
    {
        public double Seconds() => 0;
        public int NextRecordSeed() => 7;
        public bool IsValid(string terminalId) => true;
        public ITagResolver? Tags(string terminalId) => null;
        public double Guesses(string terminalId, double baseGuesses) => baseGuesses;
        public void RunEntry(TerminalEntryRun entry) { }
        public float Intelligence(string terminalId) => intelligence;
        public OpenCommonwealth.Services.Ui.Lockpick.IPerkTierGate PerkTiers(string terminalId) => OpenCommonwealth.Services.Ui.Lockpick.UnrestrictedPerkTiers.Instance;
    }

    private sealed class FixedTermRecords(TerminalPlacement placement) : ITerminalRecords
    {
        public TerminalPlacement? Placement(string refKey) => placement;
        public TerminalRecord? Terminal(string baseKey) => new(default, default, default, default, [], [], []);
    }

    private sealed class PoolWords : IHackingWords
    {
        public IReadOnlyList<string> OfLength(int length) =>
            Enumerable.Range(0, 24).Select(i => ((char)('A' + i)).ToString() + new string('X', Math.Max(0, length - 1))).ToList();
    }

    [Fact]
    public void UnreachableThrowAndRangedSneakAndStealthTrackerBehaveCleanly()
    {
        var info = new ProjectileInfo("0001:Test.esm", new ProjectileMotion(10f, 9.81f, 500f, 0f),
            new ProjectilePayload(0f, 0f, 0f, 3f), new ProjectileMine(0u, 0u, null, null)) { HasGravity = true };
        var level = ThrowVelocity.Solve(NumVec3.Zero, new NumVec3(100f, 0f, 0f), info);
        var elevated = ThrowVelocity.Solve(NumVec3.Zero, new NumVec3(100f, 20f, 0f), info);
        float expected45 = 10f / MathF.Sqrt(2f);
        Assert.Equal(expected45, level!.Velocity.X, 4);
        Assert.Equal(expected45, level.Velocity.Y, 4);
        Assert.Equal(0f, level.Velocity.Z, 4);
        Assert.True(elevated!.Velocity.Y > level.Velocity.Y);

        var items = new PlayerItems();
        var controller = new WeaponController(items);
        var hits = new List<WeaponAttack>();
        controller.Attacked += hits.Add;
        var fields = new Dictionary<string, string>
        {
            ["WEAP\\AnimationType"] = "9", ["WEAP\\BaseDamage"] = "20", ["WEAP\\Capacity"] = "10",
            ["WEAP\\Speed"] = "1", ["WEAP\\MaxRange"] = "100",
        };
        var rifle = WeaponInfo.Read(p => fields.GetValueOrDefault(p), p => p == "WEAP\\Ammo" ? "AMMO1" : null);
        items.Add("AMMO1", 20);
        Assert.True(controller.Equip("W_RIFLE", rifle, clip: 10));
        controller.Draw();
        controller.IsSneaking = true;
        controller.AttackerUndetectedProvider = () => false;
        Assert.Equal(FireResult.Fired, controller.Fire());
        var detectedShot = Assert.Single(hits);
        Assert.False(detectedShot.SneakAttack);
        var boosted = (detectedShot with { SneakPerkMultiplier = 2.5 }).ForTarget("npc1", true);
        Assert.True(boosted.SneakAttack);
        Assert.Equal(2.5, boosted.SneakMult);
        Assert.False(boosted.ForTarget("npc2", false).SneakAttack);

        var tracker = new StealthTracker(StealthTunables.Default);
        tracker.Snap("player");
        tracker.ObserveSight(0.25f, "companion", 0f);
        Assert.Equal("player", tracker.Subject);
        Assert.Equal(StealthState.Danger, tracker.State);
    }

    [Fact]
    public void PlayerVitalsClampsToEffectiveMaxHealthAndAvoidsDoubleRadMitigation()
    {
        var vitals = new PlayerVitals(100, 100, 100, 100);
        vitals.AddRads(500);
        vitals.AddBuffFromEffect(TrackedActorValue.Health.ToString(), 100, 10, source: "chem", effect: "buffout");
        vitals.AddHealth(200);
        vitals.DispelFrom("chem", "buffout");
        Assert.True(vitals.Health <= vitals.EffectiveMaxHealth + 1e-6);

        var radVitals = new PlayerVitals(100, 100, 100, 100);
        radVitals.AddBuffFromEffect(TrackedActorValue.RadResistExposure.ToString(), 50, 60, source: "chem", effect: "radx");
        var settings = TestResistance.Every(TestResistance.Rule(0.25f));
        var worn = new DamageResistanceProfile(Ballistic: 50, Radiation: 100);
        var target = new PlayerVitalsTarget(radVitals, () => worn, () => settings, () => PlayerHealth.BuffResistances(radVitals));
        Assert.True(target.Change(TrackedActorValue.Rads, -100));
        Assert.Equal(DamageResistanceCurve.Mitigate(100, DamageType.Radiation, worn, settings) * 0.5, radVitals.Rads, 6);

        var debuffVitals = new PlayerVitals(100, 100, 100, 100);
        debuffVitals.AddBuffFromEffect(DamageResistanceProfile.BallisticValue, -30, 10, source: "chem", effect: "debuff");
        var debuffTarget = new PlayerVitalsTarget(debuffVitals, () => worn, () => settings, () => PlayerHealth.BuffResistances(debuffVitals));
        Assert.True(debuffTarget.Change(TrackedActorValue.Health, -50));
        double expectedHealthLoss = DamageResistanceCurve.Mitigate(50, DamageType.Ballistic, new DamageResistanceProfile(Ballistic: 20), settings);
        Assert.Equal(100 - expectedHealthLoss, debuffVitals.Health, 6);
    }

    [Fact]
    public void LockpickSweetSpotPerkAndTerminalHostIntelligenceWorkCleanly()
    {
        var reader = new FakeRecordReader();
        reader.Add("GM1", "GMST", LockpickGmstSettings.SweetSpotNoviceSetting).Scalars[GmstSettings.FloatPath] = "4";
        var sessions = new BobbyPinSessions(new BobbyPinSessionsConfig(new StubPins(), SweetSpot: new DoubleSweetSpot(),
            Sources: new BobbyPinSessionSkillSources(Gmst: LockpickGmstSettings.Read(reader))));
        var session = Assert.IsType<BobbyPinSession>(sessions.Start("lock-1", LockLevel.Novice));
        session.MovePick(BobbyPinSessions.SweetAngle("lock-1") + 3.5);
        session.Step(1, 1);
        Assert.Equal(LockpickPhase.Solved, session.View.Phase);

        var placement = new TerminalPlacement("0002:Test.esm", TerminalLockState.Password, 0);
        var lowInt = new RecordTerminalSource(new FixedTermRecords(placement), new PoolWords(), new IntelHost(1f), ledger: new ContainerLedger());
        var highInt = new RecordTerminalSource(new FixedTermRecords(placement), new PoolWords(), new IntelHost(10f), ledger: new ContainerLedger());
        var fallback = new RecordTerminalSource(new FixedTermRecords(placement), new PoolWords(), new IntelHost(float.NaN),
            options: new RecordTerminalOptions { Intelligence = 10f }, ledger: new ContainerLedger());
        int lowWords = CountWords(lowInt.Open("0001:Test.esm").Hack!);
        int highWords = CountWords(highInt.Open("0001:Test.esm").Hack!);
        Assert.True(highWords < lowWords);
        Assert.Equal(highWords, CountWords(fallback.Open("0001:Test.esm").Hack!));
    }

    private static int CountWords(IHackingSession board)
    {
        int total = board.Geometry.Columns * board.Geometry.CellsPerColumn;
        var starts = new HashSet<int>();
        for (int i = 0; i < total; i++)
            if (board.HitAt(i) is { Kind: HackingHitKind.Word } hit) starts.Add(hit.Start);
        return starts.Count;
    }
}

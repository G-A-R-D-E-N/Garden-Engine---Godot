using System.Numerics;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Conditions;
using Radicle.Interop;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace OpenCw.Ui.Tests.Gameplay;

[Collection("PlayerHealth")]
public sealed class PairedKillmoveTests
{
    private sealed class Facts : IPairedConditionFacts
    {
        public double? Level(PairedRole role) => role switch { PairedRole.Target => 3, PairedRole.Reference => 2, _ => 5 };
        public bool? HasKeyword(PairedRole role, string keywordKey) => role == PairedRole.Subject && keywordKey == "kw:1";
        public bool? IsForm(PairedRole role, string formKey) => role == PairedRole.Target;
        public bool? IsRace(PairedRole role, string raceKey) => null;
        public int? Sex(PairedRole role) => role == PairedRole.Target ? 1 : 0;
        public double? Global(string globalKey) => globalKey == "glob:1" ? 7 : null;
    }

    private sealed class NullFacts : IPairedConditionFacts
    {
        public double? Level(PairedRole role) => null;
        public bool? HasKeyword(PairedRole role, string keywordKey) => null;
        public bool? IsForm(PairedRole role, string formKey) => null;
        public bool? IsRace(PairedRole role, string raceKey) => null;
        public int? Sex(PairedRole role) => null;
        public double? Global(string globalKey) => null;
    }

    private static PairedIdle Idle(string key, Dictionary<string, string?>? fields = null, IReadOnlyList<PairedCondition>? conditions = null)
    {
        var map = fields ?? new Dictionary<string, string?> { ["KillMove"] = "1" };
        return PairedRecordReader.Build(key, "meshes/test.hkx", "TestEvent", null, map, conditions ?? []);
    }

    private static PairedCondition LevelCondition(float compare, byte op)
    {
        var flags = (byte)(op << 5);
        var rule = new CtdaRule(flags, BitConverter.SingleToUInt32Bits(compare), Radicle.Interop.ConditionFunctions.Id("GetLevel")!.Value, 0, 0);
        return new PairedCondition(rule, "GetLevel", null, null, null);
    }

    private static PairedRequest Lethal(double? fraction = 0.2, bool melee = true, bool wouldKill = true, bool canDie = true, double pending = 50) =>
        new(PairedTriggerKind.LethalMelee, "a:1", "v:1", melee, false, wouldKill, canDie, fraction, null, pending);

    [Fact]
    public void ClassifiedReadsChanceDurationHealthSeparationAndSneakFromGmsts()
    {
        var settings = PairedSettings.FromClassified([
            (PairedSettingKind.Chance, 10),
            (PairedSettingKind.Duration, 2.5),
            (PairedSettingKind.HealthThreshold, 0.25),
            (PairedSettingKind.Separation, 1.8),
            (PairedSettingKind.SneakMultiplier, 3.5),
        ]);
        Assert.Equal(0.1, settings.Chance, 9);
        Assert.Equal(2.5, settings.DurationSeconds);
        Assert.Equal(0.25, settings.HealthThreshold);
        Assert.Equal(1.8, settings.SeparationMeters);
        Assert.Equal(3.5, settings.SneakMultiplier);
        Assert.Equal(3.5, settings.SneakMultiplierValue);
    }

    [Fact]
    public void ClassifiedClampsPercentAndRejectsNonFinite()
    {
        var settings = PairedSettings.FromClassified([
            (PairedSettingKind.Chance, 250),
            (PairedSettingKind.Duration, double.NaN),
        ]);
        Assert.Equal(1, settings.Chance);
        Assert.Null(settings.DurationSeconds);
        Assert.Equal(1, PairedSettings.Empty.SneakMultiplierValue);
    }

    [Fact]
    public void ClassifyGmstScopesKillmovePairedAndSneakSettings()
    {
        Assert.Equal(PairedSettingKind.Chance, PairedRecordReader.ClassifyGmst("iKillMoveChance"));
        Assert.Equal(PairedSettingKind.Duration, PairedRecordReader.ClassifyGmst("fKillMoveDurationSeconds"));
        Assert.Equal(PairedSettingKind.HealthThreshold, PairedRecordReader.ClassifyGmst("fKillMoveHealthThreshold"));
        Assert.Equal(PairedSettingKind.Separation, PairedRecordReader.ClassifyGmst("fPairedSeparationDistance"));
        Assert.Equal(PairedSettingKind.SneakMultiplier, PairedRecordReader.ClassifyGmst("fCombatSneak1HSwordMult"));
        Assert.Null(PairedRecordReader.ClassifyGmst("fSneakAttackDamageMult"));
        Assert.Null(PairedRecordReader.ClassifyGmst("fOtherSetting"));
        Assert.Null(PairedRecordReader.ClassifyGmst("fUnrelatedChance"));
    }

    [Fact]
    public void ClassifyIdleReadsKillmoveStealthAndPartnerFields()
    {
        var classified = PairedRecordReader.ClassifyIdle(new Dictionary<string, string?>
        {
            ["KillMove"] = "1", ["StealthKill"] = "1", ["SupportingIdle"] = "idle:v",
        });
        Assert.True(classified.Killmove);
        Assert.True(classified.StealthKill);
        Assert.True(classified.Paired);
        Assert.Equal("idle:v", classified.PartnerKey);
        var plain = PairedRecordReader.ClassifyIdle(new Dictionary<string, string?> { ["KillMove"] = "0" });
        Assert.False(plain.Killmove);
        Assert.False(plain.StealthKill);
        Assert.False(plain.Paired);
        Assert.Null(plain.PartnerKey);
    }

    [Fact]
    public void LethalMeleeTriggersOnlyWhenRollPassesAndIdleIsKillmove()
    {
        var settings = new PairedSettings(0.5, 2, null, null);
        var candidates = new[] { Idle("idle:1") };
        Assert.NotNull(PairedTrigger.Evaluate(Lethal(), candidates, settings, new Facts(), () => 0.49));
        Assert.Null(PairedTrigger.Evaluate(Lethal(), candidates, settings, new Facts(), () => 0.5));
        Assert.Null(PairedTrigger.Evaluate(Lethal(melee: false), candidates, settings, new Facts(), () => 0));
        Assert.Null(PairedTrigger.Evaluate(Lethal(wouldKill: false), candidates, settings, new Facts(), () => 0));
        Assert.Null(PairedTrigger.Evaluate(Lethal(canDie: false), candidates, settings, new Facts(), () => 0));
        Assert.Null(PairedTrigger.Evaluate(Lethal(fraction: 1.2), candidates, settings, new Facts(), () => 0));
    }

    [Fact]
    public void HealthThresholdBlocksLethalMeleeAboveThreshold()
    {
        var settings = new PairedSettings(1, null, 0.2, null);
        var candidates = new[] { Idle("idle:1") };
        Assert.Null(PairedTrigger.Evaluate(Lethal(fraction: 0.21), candidates, settings, new Facts(), () => 0));
        Assert.NotNull(PairedTrigger.Evaluate(Lethal(fraction: 0.2), candidates, settings, new Facts(), () => 0));
    }

    [Fact]
    public void StealthStrikeRequiresSneakingAndAcceptsStealthOrKillmove()
    {
        var settings = new PairedSettings(1, null, null, null);
        var stealth = Idle("idle:s", new Dictionary<string, string?> { ["StealthKill"] = "1" });
        var request = new PairedRequest(PairedTriggerKind.StealthStrike, "a:1", "v:1", true, true, false, true, 0.9, null, 10);
        Assert.NotNull(PairedTrigger.Evaluate(request, [stealth], settings, new Facts(), () => 0.99));
        var notSneaking = request with { AttackerSneaking = false };
        Assert.Null(PairedTrigger.Evaluate(notSneaking, [stealth], settings, new Facts(), () => 0));
        var plain = Idle("idle:p", new Dictionary<string, string?> { ["Paired"] = "1" });
        Assert.Null(PairedTrigger.Evaluate(request, [plain], settings, new Facts(), () => 0));
    }

    [Fact]
    public void ExplicitIdleSkipsRollAndChance()
    {
        var settings = PairedSettings.Empty;
        var idle = Idle("idle:x", new Dictionary<string, string?>());
        var request = new PairedRequest(PairedTriggerKind.ExplicitIdle, "a:1", "v:1", true, false, false, true, null, "idle:x", 0);
        Assert.NotNull(PairedTrigger.Evaluate(request, [idle], settings, new Facts(), () => 0.99));
        Assert.Null(PairedTrigger.Evaluate(request with { ExplicitIdleKey = "idle:missing" }, [idle], settings, new Facts(), () => 0));
    }

    [Fact]
    public void VictimSideResolvesFromPartnerField()
    {
        var victim = Idle("idle:v", new Dictionary<string, string?>());
        var fields = new Dictionary<string, string?> { ["KillMove"] = "1", ["PartnerIdle"] = "idle:v" };
        var attacker = Idle("idle:a", fields);
        var settings = new PairedSettings(1, null, null, null);
        var choice = PairedTrigger.Evaluate(Lethal(), [victim, attacker], settings, new Facts(), () => 0);
        Assert.NotNull(choice);
        Assert.Equal("idle:v", choice!.VictimIdle?.Key);
        Assert.Equal(50, choice.PendingDamage);
        TypedDamageChannel[] typed = [new(DamageType.Energy, 1)];
        Assert.Same(typed, PairedTrigger.Evaluate(Lethal() with { Channels = typed }, [victim, attacker], settings, new Facts(), () => 0)!.Channels);
        var named = Lethal() with { Kind = PairedTriggerKind.ExplicitIdle, ExplicitIdleKey = "idle:a", Channels = typed };
        Assert.Same(typed, PairedTrigger.Evaluate(named, [victim, attacker], settings, new Facts(), () => 0)!.Channels);
    }

    [Fact]
    public void ConditionsFailClosedWhenUnevaluable()
    {
        var gated = Idle("idle:g", null, [LevelCondition(6, 2)]);
        var settings = new PairedSettings(1, null, null, null);
        Assert.Null(PairedTrigger.Evaluate(Lethal(), [gated], settings, new NullFacts(), () => 0));
        Assert.Null(PairedTrigger.Evaluate(Lethal(), [gated], settings, new Facts(), () => 0));
        var passing = Idle("idle:p", null, [LevelCondition(4, 3)]);
        Assert.NotNull(PairedTrigger.Evaluate(Lethal(), [passing], settings, new Facts(), () => 0));
    }

    [Fact]
    public void ConditionHelpersUseRunOnRoles()
    {
        Assert.True(PairedTrigger.ConditionsPass(Idle("i:1", null, [new PairedCondition(
            new CtdaRule(0x60, BitConverter.SingleToUInt32Bits(1), Radicle.Interop.ConditionFunctions.Id("HasKeyword")!.Value, 0, 0), "HasKeyword", "kw:1", null, null)]), new Facts()));
        Assert.True(PairedTrigger.ConditionsPass(Idle("i:2", null, [new PairedCondition(
            new CtdaRule(0x60, BitConverter.SingleToUInt32Bits(1), Radicle.Interop.ConditionFunctions.Id("HasKeyword")!.Value, 1, 0), "HasKeyword", "kw:1", null, null)]), new Facts()) == false);
    }

    [Fact]
    public void AlignmentKeepsSeparationAndFacesEachOther()
    {
        var result = PairedAlignment.Align(new Vector3(4, 0, 0), new Vector3(0, 0, 0), 0, 0, 1.5);
        Assert.Equal(new Vector3(1.5f, 0, 0), result.AttackerPosition);
        Assert.True(Math.Abs(result.AttackerYaw - PairedAlignment.YawToward(result.AttackerPosition, Vector3.Zero)) < 1e-5);
        Assert.True(Math.Abs(result.VictimYaw - PairedAlignment.YawToward(Vector3.Zero, result.AttackerPosition)) < 1e-5);
        var kept = PairedAlignment.Align(new Vector3(3, 2, 4), new Vector3(0, 5, 0), 0, 0, 0);
        Assert.Equal(5, kept.AttackerPosition.Length());
        Assert.Equal(5, kept.AttackerPosition.Y);
    }

    [Fact]
    public void SessionCompletesExactlyOnceAndCancelCommitsNothing()
    {
        var idle = Idle("idle:1");
        var choice = new PairedChoice(idle, null, PairedTriggerKind.LethalMelee, 25);
        var session = new PairedSession(choice, "a:1", "v:1", 2);
        var completed = 0;
        session.CompletedNow += _ => completed++;
        Assert.False(session.Tick(1));
        Assert.True(session.Tick(1));
        Assert.False(session.Tick(1));
        Assert.False(session.CompleteNow());
        Assert.Equal(1, completed);
        Assert.True(session.Completed);
        var cancelled = new PairedSession(choice, "a:1", "v:1", 2);
        var cancels = 0;
        cancelled.CancelledNow += _ => cancels++;
        cancelled.Cancel("test");
        cancelled.Cancel("again");
        Assert.Equal(1, cancels);
        Assert.True(cancelled.Cancelled);
        Assert.False(cancelled.CompleteNow());
    }

    [Fact]
    public void ZeroDurationSessionWaitsForCompleteNow()
    {
        var session = new PairedSession(new PairedChoice(Idle("idle:1"), null, PairedTriggerKind.ExplicitIdle, 0), "a:1", "v:1", 0);
        Assert.False(session.Tick(1));
        Assert.True(session.Locked);
        Assert.True(session.CompleteNow());
        Assert.True(session.Completed);
    }

    [Fact]
    public void MapConditionOnlyCarriesKeywordFormsForKeywordFunctions()
    {
        var row = new RadicleCondition(0, 0, Radicle.Interop.ConditionFunctions.Id("HasKeyword")!.Value, 0, 0, 0, 0, 0, 0, null, null);
        var mapped = PairedRecordReader.MapCondition(row, null, new FormKey("Test.esm", 0x1234), null, null, "HasKeyword");
        Assert.NotNull(mapped);
        Assert.Equal("001234:Test.esm", mapped!.Param1Key);
        var other = PairedRecordReader.MapCondition(row, null, new FormKey("Test.esm", 0x1234), null, null, "GetLevel");
        Assert.Null(other!.Param1Key);
    }

    [Fact]
    public void MapConditionCarriesRawSexOnlyForGetIsSex()
    {
        var row = new RadicleCondition(0, 0, Radicle.Interop.ConditionFunctions.Id("GetIsSex")!.Value, 0, 0, 0, 0, 0, 0, null, null);
        var mapped = PairedRecordReader.MapCondition(row, null, null, null, null, "GetIsSex", 1);
        Assert.Equal(1, mapped!.Param1Raw);
        var other = PairedRecordReader.MapCondition(row, null, null, null, null, "GetLevel", 1);
        Assert.Null(other!.Param1Raw);
    }

    [Fact]
    public void GetIsSexConditionUsesRawSexIntegerAndFailsClosedWhenUnknown()
    {
        var femaleTarget = new PairedCondition(
            new CtdaRule(0x60, BitConverter.SingleToUInt32Bits(1), Radicle.Interop.ConditionFunctions.Id("GetIsSex")!.Value, 1, 0), "GetIsSex", null, null, null, 1);
        Assert.True(PairedTrigger.ConditionsPass(Idle("i:sex", null, [femaleTarget]), new Facts()));
        var maleTarget = femaleTarget with { Param1Raw = 0 };
        Assert.False(PairedTrigger.ConditionsPass(Idle("i:sex0", null, [maleTarget]), new Facts()));
        Assert.False(PairedTrigger.ConditionsPass(Idle("i:sexu", null, [femaleTarget]), new NullFacts()));
    }

    [Fact]
    public void VictimSideConditionsGateTheChoice()
    {
        var victim = Idle("idle:v", new Dictionary<string, string?>(), [TargetLevelCondition(4, 2)]);
        var attacker = Idle("idle:a", new Dictionary<string, string?> { ["KillMove"] = "1", ["PartnerIdle"] = "idle:v" });
        var settings = new PairedSettings(1, null, null, null);
        Assert.Null(PairedTrigger.Evaluate(Lethal(), [victim, attacker], settings, new Facts(), () => 0));
        var passingVictim = Idle("idle:v", new Dictionary<string, string?>(), [TargetLevelCondition(2, 3)]);
        Assert.NotNull(PairedTrigger.Evaluate(Lethal(), [passingVictim, attacker], settings, new Facts(), () => 0));
    }

    private static PairedCondition TargetLevelCondition(float compare, byte op)
    {
        var flags = (byte)(op << 5);
        var rule = new CtdaRule(flags, BitConverter.SingleToUInt32Bits(compare), Radicle.Interop.ConditionFunctions.Id("GetLevel")!.Value, 1, 0);
        return new PairedCondition(rule, "GetLevel", null, null, null);
    }

    [Fact]
    public void SneakMultiplierFallsBackToOneWhenUnsetOrInvalid()
    {
        Assert.Equal(1, new PairedSettings(1, null, null, null).SneakMultiplierValue);
        Assert.Equal(1, new PairedSettings(1, null, null, null, 0).SneakMultiplierValue);
        Assert.Equal(2.5, new PairedSettings(1, null, null, null, 2.5).SneakMultiplierValue);
    }

    [Fact]
    public void MapRejectsBlankIdle()
    {
        Assert.Null(PairedRecordReader.Map("", null, null, null, new Dictionary<string, string?>(), []));
        Assert.NotNull(PairedRecordReader.Map("idle:1", null, null, null, new Dictionary<string, string?>(), []));
    }
}

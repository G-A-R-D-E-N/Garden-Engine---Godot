using OpenCommonwealth.Services.Papyrus;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class LockConditionTests
{
    private const byte UseGlobal = 0x04;
    private static readonly uint One = BitConverter.SingleToUInt32Bits(1f);

    private sealed class Door(bool locked, int level) : IRefLocks
    {
        public bool? Locked(string refKey) => refKey == "door" ? locked : null;
        public int? Level(string refKey) => refKey == "door" ? level : null;
    }

    private static RuleVerdict Verdict(ConditionRule rule, IRefLocks locks, string? refKey = "door", double? global = null)
    {
        var rules = new[] { rule };
        var inputs = new[] { RadicleCtdaAdapter.Unknown };
        LockConditions.Fill(rules, inputs, locks, _ => refKey, _ => global);
        return RadicleCtdaAdapter.Evaluate(rules, inputs).Verdict;
    }

    [Theory]
    [InlineData(true, RuleVerdict.True)]
    [InlineData(false, RuleVerdict.False)]
    public void TheLockedRowFollowsTheReference(bool locked, RuleVerdict expected) =>
        Assert.Equal(expected, Verdict(new ConditionRule(0, One, LockConditions.Locked, 2, 0), new Door(locked, 50)));

    [Theory]
    [InlineData(50d, RuleVerdict.True)]
    [InlineData(75d, RuleVerdict.False)]
    [InlineData(null, RuleVerdict.Unevaluable)]
    public void TheLockLevelRowComparesWithItsGlobal(double? global, RuleVerdict expected) =>
        Assert.Equal(expected, Verdict(new ConditionRule(UseGlobal, 0x800, LockConditions.Level, 5, 0), new Door(true, 50), global: global));

    [Theory]
    [InlineData(null)]
    [InlineData("unreadable")]
    public void ARowWhoseReferenceCannotBeReadStaysUnknown(string? refKey) =>
        Assert.Equal(RuleVerdict.Unevaluable, Verdict(new ConditionRule(0, 0, LockConditions.Locked, 2, 0), new Door(false, 0), refKey));
}

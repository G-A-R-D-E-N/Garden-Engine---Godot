using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class ReferenceEnableApplyPolicyTests
{
    [Fact]
    public void Decide_handles_override_restore_noop_furniture_eviction_and_light_disable()
    {
        var compiledEnabled = new ReferenceEnableSnapshot(
            AppliedOverride: null, WasVisible: true, WasProcessDisabled: false,
            EnabledByMeta: true, HasOwnOverride: false, WithOverrides: true, IsLight: false);
        var noChange = ReferenceEnableApplyPolicy.Decide(compiledEnabled, isFurniture: true);
        Assert.Equal(ReferenceEnableAction.NoChange, noChange.Action);
        Assert.True(noChange.WantEnabled);
        Assert.False(noChange.ShouldEvictFurniture);

        var disableFurniture = compiledEnabled with { HasOwnOverride = true, WithOverrides = false };
        var appliedDisable = ReferenceEnableApplyPolicy.Decide(disableFurniture, isFurniture: true);
        Assert.Equal(ReferenceEnableAction.ApplyOverride, appliedDisable.Action);
        Assert.False(appliedDisable.WantEnabled);
        Assert.True(appliedDisable.ShouldEvictFurniture);
        Assert.True(appliedDisable.ShouldSaveOriginals);

        var repeatedDisable = disableFurniture with { AppliedOverride = false };
        var repeatNoop = ReferenceEnableApplyPolicy.Decide(repeatedDisable, isFurniture: true);
        Assert.Equal(ReferenceEnableAction.NoChange, repeatNoop.Action);
        Assert.True(repeatNoop.ShouldEvictFurniture);

        var backToCompiled = compiledEnabled with { AppliedOverride = false };
        var restore = ReferenceEnableApplyPolicy.Decide(backToCompiled, isFurniture: false);
        Assert.Equal(ReferenceEnableAction.RestoreOriginal, restore.Action);
        Assert.True(restore.WantEnabled);
        Assert.False(restore.ShouldSaveOriginals);

        var compiledDisabledLight = new ReferenceEnableSnapshot(
            AppliedOverride: null, WasVisible: false, WasProcessDisabled: true,
            EnabledByMeta: false, HasOwnOverride: false, WithOverrides: false, IsLight: true);
        var lightDisable = ReferenceEnableApplyPolicy.Decide(compiledDisabledLight, isFurniture: false);
        Assert.Equal(ReferenceEnableAction.ApplyOverride, lightDisable.Action);
        Assert.False(lightDisable.WantEnabled);
        Assert.True(lightDisable.ShouldSaveOriginals);
    }

    [Theory]
    [InlineData(true, false, CollisionBodyAction.NoChange)]
    [InlineData(true, true, CollisionBodyAction.RestoreSaved)]
    [InlineData(false, false, CollisionBodyAction.SaveAndDisable)]
    [InlineData(false, true, CollisionBodyAction.DisableOnly)]
    public void DecideBodyAction_covers_all_enable_and_saved_mask_states(bool enable, bool hasSavedMasks, CollisionBodyAction expected)
    {
        Assert.Equal(expected, ReferenceEnableApplyPolicy.DecideBodyAction(enable, hasSavedMasks));
    }

    [Theory]
    [InlineData(false, false, false, true, false, false, true)]
    [InlineData(true, false, false, true, false, false, false)]
    [InlineData(false, true, false, true, false, false, false)]
    [InlineData(false, false, true, true, false, false, false)]
    [InlineData(false, false, false, false, false, false, false)]
    [InlineData(false, false, false, true, true, false, false)]
    [InlineData(false, false, false, true, false, true, false)]
    public void CanDeferRegistration_only_defers_plain_active_default_references(
        bool hasParent,
        bool initiallyDisabled,
        bool hasOverride,
        bool visible,
        bool processDisabled,
        bool hasAppliedMeta,
        bool expected)
    {
        Assert.Equal(
            expected,
            ReferenceEnableApplyPolicy.CanDeferRegistration(
                hasParent, initiallyDisabled, hasOverride, visible, processDisabled, hasAppliedMeta));
    }
}

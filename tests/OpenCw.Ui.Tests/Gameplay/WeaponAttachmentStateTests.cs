using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class WeaponAttachmentStateTests
{
    private static Func<string, int> Bones(params string[] names) =>
        name => Array.IndexOf(names, name);

    [Fact]
    public void ResolverPrefersWeaponThenUppercaseThenRightHand()
    {
        Assert.Equal("Weapon", WeaponBoneResolver.Resolve(Bones("RArm_Hand", "WEAPON", "Weapon")));
        Assert.Equal("WEAPON", WeaponBoneResolver.Resolve(Bones("RArm_Hand", "WEAPON")));
        Assert.Equal("RArm_Hand", WeaponBoneResolver.Resolve(Bones("RArm_Hand", "Camera")));
    }

    [Fact]
    public void ResolverReturnsNullWhenNoCandidateBoneExists() =>
        Assert.Null(WeaponBoneResolver.Resolve(Bones("Camera", "Root")));

    [Fact]
    public void ResolverFallsBackToCaseInsensitiveBoneScan()
    {
        string[] names = ["Root", "weapon", "Camera"];
        Assert.Equal("weapon", WeaponBoneResolver.Resolve(_ => -1, names.Length, i => names[i]));
    }

    [Fact]
    public void ModelPathResolverPrefersPrimaryAndDeduplicatesMods()
    {
        var paths = WeaponModelPathResolver.Collect(
            "Weapons\\10mm\\10mmReceiver.nif",
            "Weapons\\10mm\\10mmFP.nif",
            ["weapons\\10mm\\10mmreceiver.nif", "Weapons\\10mm\\10mmBarrel.nif", "", "Weapons\\10mm\\10mmGrip.nif"]);
        Assert.Equal(
            ["Weapons\\10mm\\10mmReceiver.nif", "Weapons\\10mm\\10mmBarrel.nif", "Weapons\\10mm\\10mmGrip.nif"],
            paths);
    }

    [Fact]
    public void ModelPathResolverFallsBackToFirstPersonModelWhenPrimaryMissing()
    {
        var paths = WeaponModelPathResolver.Collect(null, "Weapons\\Shotgun\\FP.nif", ["Weapons\\Shotgun\\Barrel.nif"]);
        Assert.Equal(["Weapons\\Shotgun\\FP.nif", "Weapons\\Shotgun\\Barrel.nif"], paths);
        Assert.Empty(WeaponModelPathResolver.Collect(null, " ", null));
        Assert.Empty(WeaponModelPathResolver.Collect(null, " ", ["Weapons\\Shotgun\\Barrel.nif"]));
    }

    [Fact]
    public void SelectModKeysFallsBackToDefaultsWhenInstanceModsEmpty()
    {
        string[] defaults = ["000A:Fallout4.esm", "000B:Fallout4.esm"];
        string[] custom = ["000C:Fallout4.esm"];
        Assert.Equal(defaults, WeaponModelPathResolver.SelectModKeys(null, () => defaults));
        Assert.Equal(defaults, WeaponModelPathResolver.SelectModKeys([], () => defaults));
        Assert.Equal(custom, WeaponModelPathResolver.SelectModKeys(custom, () => defaults));
    }

    [Fact]
    public void InitialEmptyStateIsNoOp()
    {
        var step = new WeaponAttachmentState().Sync(null, false);
        Assert.False(step.Changed);
        Assert.False(step.Reload);
        Assert.False(step.Visible);
    }

    [Fact]
    public void SameKeyAndDrawnIsNoOp()
    {
        var state = new WeaponAttachmentState();
        state.Sync("Fallout4.esm:1F66B", true);
        var step = state.Sync("Fallout4.esm:1F66B", true);
        Assert.False(step.Changed);
        Assert.False(step.Reload);
        Assert.True(step.Visible);
    }

    [Fact]
    public void FirstEquipReloadsAndShowsWhenDrawn()
    {
        var step = new WeaponAttachmentState().Sync("A", true);
        Assert.True(step.Changed);
        Assert.True(step.Reload);
        Assert.True(step.Visible);
    }

    [Fact]
    public void HolsterTogglesVisibilityWithoutReload()
    {
        var state = new WeaponAttachmentState();
        state.Sync("A", true);
        var holster = state.Sync("A", false);
        Assert.True(holster.Changed);
        Assert.False(holster.Reload);
        Assert.False(holster.Visible);
        var draw = state.Sync("A", false);
        Assert.False(draw.Changed);
        var redraw = state.Sync("A", true);
        Assert.True(redraw.Changed);
        Assert.False(redraw.Reload);
        Assert.True(redraw.Visible);
    }

    [Fact]
    public void SwapReloadsAndKeepsDrawnVisibility()
    {
        var state = new WeaponAttachmentState();
        state.Sync("A", true);
        var swap = state.Sync("B", true);
        Assert.True(swap.Reload);
        Assert.True(swap.Visible);
        Assert.Equal("B", state.Key);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void UnequipReloadsAndHides(string? emptyKey)
    {
        var state = new WeaponAttachmentState();
        state.Sync("A", true);
        var step = state.Sync(emptyKey, true);
        Assert.True(step.Reload);
        Assert.False(step.Visible);
        Assert.Null(state.Key);
        Assert.False(state.Sync(null, true).Changed);
    }

    [Fact]
    public void ResetForgetsCachedWeapon()
    {
        var state = new WeaponAttachmentState();
        state.Sync("A", true);
        state.Reset();
        Assert.True(state.Sync("A", true).Reload);
    }

    [Fact]
    public void HiddenEquipDefersLoadUntilDrawn()
    {
        var state = new WeaponAttachmentState();
        var hidden = state.Sync("A", false);
        Assert.False(hidden.Changed);
        Assert.False(hidden.Reload);
        Assert.False(hidden.Visible);
        var drawn = state.Sync("A", true);
        Assert.True(drawn.Changed);
        Assert.True(drawn.Reload);
        Assert.True(drawn.Visible);
    }

    [Fact]
    public void ModChangeTriggersReload()
    {
        var state = new WeaponAttachmentState();
        state.Sync("A", true, ["M1"]);
        Assert.False(state.Sync("A", true, ["M1"]).Changed);
        var swapped = state.Sync("A", true, ["M1", "M2"]);
        Assert.True(swapped.Changed);
        Assert.True(swapped.Reload);
        Assert.True(swapped.Visible);
        Assert.True(state.Sync("A", true, []).Reload);
        Assert.True(state.Sync("A", true, null).Reload);
        state.InvalidateLoad();
        Assert.True(state.Sync("A", true, null).Reload);
    }
}

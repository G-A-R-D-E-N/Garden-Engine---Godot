using System;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class WeaponClipDirsTests
{
    private static readonly FormKey Grip = new("Example.esm", 1);
    private static readonly FormKey Gun = new("Example.esm", 2);
    private static readonly FormKey Mood = new("Example.esm", 3);

    private static RaceSubgraphRow Row(FormKey?[] actor, FormKey?[] weapon, string prefix, ushort role = 1, ushort perspective = 0) =>
        new(actor, weapon, "Weapon.hkx", new[] { prefix }, role, perspective);

    [Fact]
    public void The_most_specific_third_person_weapon_row_is_searched_first()
    {
        var rows = new[]
        {
            Row([], [Grip], @"Actors\A\Grip"),
            Row([], [Gun, Grip], @"Actors\A\Gun"),
            Row([Mood], [Gun, Grip], @"Actors\A\Mood"),
            Row([], [], @"Actors\A\NoKeyword"),
            Row([], [Grip], @"Actors\A\FirstPerson", perspective: 1),
            Row([], [Grip], @"Actors\A\Furniture", role: 2),
        };

        Assert.Equal(
            new[] { "meshes/actors/a/gun", "meshes/actors/a/grip" },
            WeaponClipDirs.Directories(rows, new FormKey?[] { Gun, Grip }, Array.Empty<FormKey?>()));
    }

    [Fact]
    public void Clips_are_picked_from_full_archive_paths_by_stem_then_folder()
    {
        var paths = new[]
        {
            @"meshes\actors\a\gun\Equip.hkx",
            @"meshes\actors\a\grip\WPNEquip.hkx",
            @"meshes\actors\a\gun\WPNReload.hkx",
            @"meshes\actors\a\grip\WPNReload.hkx",
            @"meshes\actors\a\gun\sub\WPNFireSingleReady.hkx",
        };

        Assert.Equal(
            new[] { "meshes/actors/a/grip/WPNEquip.hkx", "meshes/actors/a/gun/WPNReload.hkx" },
            WeaponClipDirs.Pick(
                new[] { "meshes/actors/a/gun", "meshes/actors/a/grip" }, paths,
                new[] { new[] { "wpnequip", "equip" }, new[] { "wpnreload" }, new[] { "wpnfiresingleready" } }));
    }
}

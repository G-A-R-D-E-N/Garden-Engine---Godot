using OpenCommonwealth;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class PlayerWeaponLocomotionClipTests
{
    [Theory]
    [InlineData(PlayerLocomotionRole.Idle, "idle")]
    [InlineData(PlayerLocomotionRole.Run, "runforward")]
    [InlineData(PlayerLocomotionRole.Sprint, "sprintforward")]
    [InlineData(PlayerLocomotionRole.Fall, "jumpfall")]
    [InlineData(PlayerLocomotionRole.Jump, "jumpstart")]
    [InlineData(PlayerLocomotionRole.Land, "jumpland")]
    public void LocomotionRoleNamesTheFirstPersonClip(PlayerLocomotionRole role, string expected) =>
        Assert.Equal(expected, PlayerWeaponClipResolver.LocomotionClipNames(role)[0]);

    [Fact]
    public void RifleLocomotionResolvesFromWeaponFolderThenFallsBackToUnarmed()
    {
        const string baseDir = "user://garden/cache/meshes/actors/character/_1stperson/animations/h2h/";
        const string rifle = "user://garden/cache/meshes/actors/character/_1stperson/animations/2hr/";
        const string pistol = "user://garden/cache/meshes/actors/character/_1stperson/animations/1hp/";
        var names = PlayerWeaponClipResolver.LocomotionClipNames(PlayerLocomotionRole.Run);
        var folders = PlayerWeaponClipResolver.LocomotionFolders(8);
        string? armed = PlayerWeaponClipResolver.ResolveFirstExisting(baseDir, folders, names, p => p == rifle + "runforward.res" || p == baseDir + "runforward.res");
        string? bare = PlayerWeaponClipResolver.ResolveFirstExisting(baseDir, folders, names, p => p == pistol + "runforward.res" || p == baseDir + "runforward.res");
        Assert.Equal(rifle + "runforward.res", armed);
        Assert.Equal(baseDir + "runforward.res", bare);
    }

    [Fact]
    public void WeaponFolderNamesListsDistinctSubfoldersWithoutUnarmed()
    {
        const string root = "meshes/actors/character/_1stperson/animations/";
        string[] entries =
        [
            root + "h2h/idle.hkx",
            root + "2hr/idle.hkx",
            root + "2hr/runforward.hkx",
            root + "1HP/idle.hkx",
            root + "loose.hkx",
            "meshes/other/2ha/idle.hkx",
        ];
        Assert.Equal(["1hp", "2hr"], PlayerWeaponClipResolver.WeaponFolderNames(entries, root));
    }
}

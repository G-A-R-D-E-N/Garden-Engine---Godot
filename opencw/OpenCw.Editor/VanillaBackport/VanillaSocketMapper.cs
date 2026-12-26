using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Editor.VanillaBackport;

public sealed record VanillaSocketMapping(
    string GardenSocket,
    string VanillaNifNode,
    string Category,
    string Notes);

/// <summary>
/// Maps Garden / Blender authoring socket names to vanilla Fallout 4 NIF node names.
/// </summary>
public static class VanillaSocketMapper
{
    private static readonly IReadOnlyList<VanillaSocketMapping> Mappings =
    [
        new("Muzzle", "ProjectileNode", "Weapon", "Spawn point for projectile rays and muzzle flash effects."),
        new("GripRight", "WeaponGrip", "Weapon", "Primary right-hand weapon grip pivot."),
        new("GripLeft", "LeftHandIK", "Weapon", "Support-hand inverse kinematics target on weapon."),
        new("OpticMount", "P-Scope", "Weapon", "Connect point for sights and optics attachments."),
        new("MagSocket", "P-Mag", "Weapon", "Connect point for detachable magazines."),
        new("EjectPort", "WeaponCasing", "Weapon", "Shell casing ejection origin and orientation."),
        new("Head", "HEAD", "Actor", "Head bone / neck attachment anchor."),
        new("WeaponRight", "WEAPON", "Actor", "Right-hand equipped weapon attach bone."),
        new("CameraEye", "Camera1st", "Camera", "First-person camera anchor node."),
        new("Root", "NPC Root [Root]", "Actor", "Character ground-level root transform node."),
        new("Origin", "BSFadeNode", "Scene", "Top-level fadeable static/prop root node."),
    ];

    private static readonly Dictionary<string, VanillaSocketMapping> ByGardenName = BuildLookup();

    public static VanillaSocketMapping? MapSocket(string gardenSocket)
    {
        if (string.IsNullOrWhiteSpace(gardenSocket))
        {
            return null;
        }

        var trimmed = gardenSocket.Trim();
        if (ByGardenName.TryGetValue(trimmed, out var mapping))
        {
            return mapping;
        }

        return null;
    }

    public static IReadOnlyList<VanillaSocketMapping> AllMappings() => Mappings;

    private static Dictionary<string, VanillaSocketMapping> BuildLookup()
    {
        var lookup = new Dictionary<string, VanillaSocketMapping>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Mappings.Count; i++)
        {
            lookup[Mappings[i].GardenSocket] = Mappings[i];
        }
        return lookup;
    }
}

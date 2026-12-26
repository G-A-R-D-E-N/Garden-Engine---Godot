using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

// Constraint: asked before the clip folders, which would answer a gun shot with the unarmed punch.
internal sealed class PlayerRaceWeaponClips(Node3D player, AnimationLibrary lib)
{
    private readonly Dictionary<string, string> _names = new();
    private readonly RetryLedger _attempts = new();

    public string? For(string? weaponKey, PlayerWeaponAnimEvent kind, bool alternateAttack = false)
    {
        if (weaponKey is null) return null;
        string key = $"race_{kind}_{alternateAttack}_{weaponKey}".ValidateNodeName();
        if (_names.TryGetValue(key, out var known)) return known;
        if (_attempts.Claim("player", [key]).Count == 0) return null;
        var names = PlayerWeaponClipResolver.ActionClipNames(kind, firstPerson: false, alternateAttack);
        string[] stems = kind == PlayerWeaponAnimEvent.Fire ? ["wpnfiresingleready", .. names] : [.. names];
        if (stems.Length == 0 || NpcWeaponClips.PlayerClipPath(player, weaponKey, stems) is not { } path
            || PlayerAnimator.LoadPlayerClip(path) is not { } clip)
            return null;
        if (!lib.HasAnimation(key)) lib.AddAnimation(key, clip);
        return _names[key] = key;
    }
}

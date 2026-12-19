namespace OpenCommonwealth.Services.Combat
{
public static class CombatSoundRules
{
    public const int MaxMaterialDepth = 8;
    public const int LoopAfterShots = 2;
    public const string Attack = @"WEAP\SoundAttack", Attack2D = @"WEAP\SoundAttack2D", AttackFail = @"WEAP\SoundAttackFail", AttackLoop = @"WEAP\SoundAttackLoop";
    public const string Equip = @"WEAP\SoundEquip", UnEquip = @"WEAP\SoundUnEquip", FastEquip = @"WEAP\SoundFastEquip";
    public const string ExplosionSound1 = @"EXPL\Sound1", ExplosionSound2 = @"EXPL\Sound2";

    private static readonly string[] PlayerFire = [Attack2D, Attack];
    private static readonly string[] NpcFire = [Attack];

    private static readonly string[] SwapEquip = [FastEquip, Equip];
    private static readonly string[] DrawEquip = [Equip];

    public static IReadOnlyList<string> DryFireCues { get; } = [AttackFail];
    public static IReadOnlyList<string> HolsterCues { get; } = [UnEquip];
    public static IReadOnlyList<string> ExplosionCues { get; } = [ExplosionSound1, ExplosionSound2];

    public static IReadOnlyList<string> EquipCues(bool swapped) => swapped ? SwapEquip : DrawEquip;

    public static string? LoopWeapon(string? weaponKey, bool automatic, bool firing, int burstShots) =>
        weaponKey is not null && automatic && firing && burstShots >= LoopAfterShots ? weaponKey : null;

    public static IReadOnlyList<string> FireCues(bool player) => player ? PlayerFire : NpcFire;

    public static T? PickImpact<T>(IReadOnlyList<(T? Material, T? Impact)> pairs, T? material, Func<T, T?> parentOf)
        where T : struct, IEquatable<T>
    {
        if (material is null) return pairs.FirstOrDefault(pair => pair.Impact is not null).Impact;
        var seen = new HashSet<T>();
        for (T? at = material; at is { } current && seen.Count < MaxMaterialDepth && seen.Add(current); at = parentOf(current))
            foreach (var pair in pairs)
                if (pair.Impact is not null && pair.Material is { } m && m.Equals(current)) return pair.Impact;
        return null;
    }
}

public enum LoopEdge { None, Start, Stop }

public sealed class FireLoopLatch
{
    private string? _weapon;

    public LoopEdge Step(string? firingWeapon)
    {
        if (string.Equals(firingWeapon, _weapon, StringComparison.OrdinalIgnoreCase)) return LoopEdge.None;
        if (_weapon is not null) { _weapon = null; return LoopEdge.Stop; }
        _weapon = firingWeapon;
        return LoopEdge.Start;
    }

    public void Reset() => _weapon = null;
}

public sealed class DryFireLatch
{
    private bool _clicked;

    public bool Click(bool triggerHeld, bool empty)
    {
        if (!triggerHeld) { _clicked = false; return false; }
        if (!empty || _clicked) return false;
        _clicked = true;
        return true;
    }
}
}

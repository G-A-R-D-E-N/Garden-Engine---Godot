namespace OpenCommonwealth.Services.Combat;

public enum AggroRadiusStep
{
    None,
    Warn,
    Attack,
}

public static class AggroRadiusRules
{
    /* Constraint: PKDT interrupt flag "Aggro Radius Behavior"; Radicle's PACK schema does not name the bit. */
    private const int PackageInterrupt = 0x40;

    public static AggroRadiusStep Step(float distance, float warn, float warnAttack, float attack) =>
        !(distance < MathF.Max(warn, MathF.Max(warnAttack, attack))) ? AggroRadiusStep.None
        : distance < attack ? AggroRadiusStep.Attack
        : AggroRadiusStep.Warn;

    public static bool PackageAllows(int? interruptFlags) => interruptFlags is { } flags && (flags & PackageInterrupt) != 0;

    /* Constraint: two NPCs of one faction read as neutral, so a neutral NPC never provokes; the player side does. */
    public static bool Provokes(bool playerSide, bool enemy, bool neutral) => enemy || (playerSide && neutral);
}

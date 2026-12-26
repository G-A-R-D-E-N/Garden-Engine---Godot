namespace OpenCommonwealth.Services.Combat;

public static class FleeRules
{
    public const int Levels = 5;

    public static float Level(int confidence, float modifier) =>
        Math.Clamp(confidence > 0 && confidence < Levels - 1 ? confidence + modifier : confidence, 0f, Levels - 1);

    public static float Threshold(float level, IReadOnlyList<float> thresholds)
    {
        int low = Math.Clamp((int)level, 0, thresholds.Count - 1);
        int high = Math.Min(low + 1, thresholds.Count - 1);
        return thresholds[low] + (thresholds[high] - thresholds[low]) * (level - low);
    }

    public static double Strength(double damage, double cooldown, double health) =>
        damage > 0 && cooldown > 0 && health > 0 ? damage / cooldown * health : 0;

    /* Constraint: an actor not yet hit in this fight, or facing a side of unknown strength, does not flee unless cowardly. */
    public static bool Flees(int confidence, float threshold, bool frenzied, bool attacked, double own, double enemy) =>
        !frenzied && (confidence == NpcCombatProfile.Cowardly || (attacked && own > 0 && enemy > 0 && threshold > own / enemy));
}

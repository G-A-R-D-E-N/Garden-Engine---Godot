namespace OpenCommonwealth.Services.Ui.Character
{
using global::OpenCommonwealth.Services.Combat;

public static class SneakPerks
{
    private const byte ModDetectionLight = 47;
    private const byte ModDetectionMovement = 48;
    private const byte ModDetectionSneakSkill = 57;

    public static SightQuery Apply(PerkEntryPointEvaluator perks, SightQuery query, string observer) => query with
    {
        LightScale = (float)perks.ApplyOr(ModDetectionLight, "Player", query.LightScale, observer),
        MovementScale = (float)perks.ApplyOr(ModDetectionMovement, "Player", query.MovementScale, observer),
        SneakValue = (float)perks.ApplyOr(ModDetectionSneakSkill, "Player", query.SneakValue, observer),
    };
}
}

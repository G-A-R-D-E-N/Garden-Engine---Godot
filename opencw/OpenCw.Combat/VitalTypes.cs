namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::OpenCommonwealth.Services.Ui.PipBoy;
public enum Vital
{
    Health,
    ActionPoints,
    Rads,
}

public readonly record struct ActiveBuff(string ActorValue, double Amount, double Left, string Source = "", string Effect = "", string? SourceChemId = null, string? SourceGroupKey = null)
{
    public ActiveBuff(TrackedActorValue actorValue, double amount, double left)
        : this(ActiveBuffName(actorValue), amount, left)
    {
    }

    public TrackedActorValue Tracked =>
        Enum.TryParse<TrackedActorValue>(ActorValue, true, out var value) && Enum.IsDefined(value) ? value : TrackedActorValue.None;

    private static string ActiveBuffName(TrackedActorValue value) => value.ToString();
}

public readonly record struct PendingHeal(double Rate, double Left, Vital Target, string Source = "", string Effect = "");

public readonly record struct PendingDamage(double Rate, double Left, string Source = "", string Effect = "");

public sealed record VitalsSnapshot(double BaseMaxHealth, double BaseMaxActionPoints, double Health, double ActionPoints, double Rads, IReadOnlyList<PendingHeal> Heals, IReadOnlyList<ActiveBuff> Buffs, IReadOnlyList<AddictionState>? Addictions = null, IReadOnlyList<ChemWithdrawal>? WithdrawalDebuffs = null, double ResistExposure = 0, double ResistIngestion = 0, IReadOnlyList<PendingDamage>? Damages = null);
}

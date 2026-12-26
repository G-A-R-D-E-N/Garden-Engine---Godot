using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Ui.PipBoy;

namespace OpenCommonwealth.Services.Character;

public sealed class PlayerLiveValues(
    string playerKey,
    Func<PlayerVitals?> vitals,
    PlayerLimbs limbs,
    Func<string, string?> editorIdOf,
    Func<string, double?> limbBase) : IPlayerLiveValues
{
    public double? Current(string actor, string value)
    {
        if (!IsPlayer(actor)) return null;
        if (vitals() is { } player)
        {
            switch (editorIdOf(value))
            {
                case "Health": return player.Health;
                case "ActionPoints": return player.ActionPoints;
                case "Rads": return player.Rads;
            }
        }
        return LimbOf(value) is { } limb && LimbBase(value) is { } full ? full * (limbs.Get(limb)?.Fraction ?? 1) : null;
    }

    public double? Maximum(string actor, string value)
    {
        if (!IsPlayer(actor)) return null;
        if (vitals() is { } player)
        {
            switch (editorIdOf(value))
            {
                case "Health": return player.MaxHealth;
                case "ActionPoints": return player.MaxActionPoints;
            }
        }
        return LimbOf(value) is not null ? LimbBase(value) : null;
    }

    public double? Permanent(string actor, string value)
    {
        if (!IsPlayer(actor)) return null;
        if (vitals() is { } player)
        {
            switch (editorIdOf(value))
            {
                case "Health": return player.PermanentMaxHealth;
                case "ActionPoints": return PermanentActionPoints(player);
            }
        }
        return LimbOf(value) is not null ? LimbBase(value) : null;
    }

    private static double PermanentActionPoints(PlayerVitals player)
    {
        var baseAp = player.Capture().BaseMaxActionPoints;
        var permanentBuffs = 0.0;
        foreach (var buff in player.Buffs)
        {
            if (double.IsPositiveInfinity(buff.Left)
                && string.Equals(buff.ActorValue, nameof(TrackedActorValue.ActionPoints), StringComparison.OrdinalIgnoreCase))
                permanentBuffs += buff.Amount;
        }
        return Math.Max(0, baseAp + permanentBuffs);
    }

    public bool TryChange(string actor, string value, double delta)
    {
        if (!IsPlayer(actor) || !double.IsFinite(delta)) return false;
        if (vitals() is { } player)
        {
            switch (editorIdOf(value))
            {
                case "Health": player.AddHealth(delta); return true;
                case "ActionPoints": player.AddActionPoints(delta); return true;
                case "Rads": if (delta > 0 || !PlayerHealth.GodMode) player.AddRads(-delta); return true;
            }
        }
        if (LimbOf(value) is not { } limb || LimbBase(value) is not { } full) return false;
        var change = delta / full;
        if (change > 0) limbs.Heal(limb, change);
        else if (change < 0 && !PlayerHealth.GodMode) limbs.Set(limb, (limbs.Get(limb)?.Fraction ?? 1) + change);
        return true;
    }

    private bool IsPlayer(string actor) => SameForm(actor, playerKey);

    private double? LimbBase(string value) => limbBase(value) is { } full && full > 0 ? full : null;

    private LimbKind? LimbOf(string value)
    {
        foreach (var limb in Enum.GetValues<LimbKind>())
            if (limbs.RuleOf(limb)?.ActorValue is { } limbValue && SameForm(limbValue, value)) return limb;
        return null;
    }

    private static bool SameForm(string left, string right) => Form(left) is { } a && Form(right) == a;

    private static (uint Id, string Plugin)? Form(string key)
    {
        var split = key.IndexOf(':');
        return split > 0 && uint.TryParse(key.AsSpan(0, split), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id)
            ? (id, key[(split + 1)..].ToLowerInvariant())
            : null;
    }
}

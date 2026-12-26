using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth.Services.Character;

public sealed class ActorHealthValues(
    IPlayerLiveValues player,
    Func<string, (double Current, double Maximum)?> healthOf,
    Action<string, double> changeHealth,
    Func<string, string?> editorIdOf) : IPlayerLiveValues
{
    public double? Current(string actor, string value) =>
        player.Current(actor, value) ?? Health(actor, value)?.Current;

    public double? Maximum(string actor, string value) =>
        player.Maximum(actor, value) ?? Health(actor, value)?.Maximum;

    public double? Permanent(string actor, string value) =>
        player.Permanent(actor, value) ?? Health(actor, value)?.Maximum;

    public bool TryChange(string actor, string value, double delta)
    {
        if (player.TryChange(actor, value, delta)) return true;
        if (!double.IsFinite(delta) || Health(actor, value) is null) return false;
        changeHealth(actor, delta);
        return true;
    }

    private (double Current, double Maximum)? Health(string actor, string value) =>
        editorIdOf(value) == "Health" ? healthOf(actor) : null;
}

namespace OpenCommonwealth.Services;

public static class PlacedStartsDead
{
    public static bool Of(string? signature, uint? recordFlags) =>
        signature == "ACHR" && recordFlags is { } raw
        && PlacedRefFlags.Decode(raw, "ACHR", "NPC_").Contains(PlacedRefFlags.StartsDead);
}

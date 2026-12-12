namespace OpenCommonwealth.Services.Ui.Vats
{
using global::System.Globalization;

public interface IBodyPartSource
{
    IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey);
}

public static class VatsBodyParts
{
    public const int PartSlotCount = 26;

    public static IReadOnlyList<VatsBodyPart> Targetable(IBodyPartSource source, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Parts(actorBaseKey) is not { } rows)
            return [];
        var lastOfType = new Dictionary<byte, int>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].PartType < PartSlotCount)
                lastOfType[rows[i].PartType] = i;
        return lastOfType.Values
            .Order()
            .Select(i => rows[i])
            .Where(r => !string.IsNullOrWhiteSpace(r.Target))
            .Select(r => new VatsBodyPart(
                string.IsNullOrWhiteSpace(r.Name) ? r.Target! : r.Name,
                r.Target!,
                r.Node,
                r.PartType,
                r.ToHitChance,
                r.DamageMult,
                r.HealthPercent,
                (VatsPartFlags)r.Flags,
                r.GeometrySegmentIndex))
            .ToArray();
    }

    public static VatsBodyPart? PartById(IReadOnlyList<VatsBodyPart> parts, string partId) =>
        parts.FirstOrDefault(part => part.PartType.ToString(CultureInfo.InvariantCulture) == partId);

    public static IReadOnlyList<VatsBodyPart> AllParts(IBodyPartSource source, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Parts(actorBaseKey) is not { } rows) return [];
        return rows
            .Where(r => r.PartType < PartSlotCount)
            .Select(r => new VatsBodyPart(
                string.IsNullOrWhiteSpace(r.Name) ? r.Target ?? r.Node ?? r.PartType.ToString(CultureInfo.InvariantCulture) : r.Name,
                r.Target ?? string.Empty,
                r.Node,
                r.PartType,
                r.ToHitChance,
                r.DamageMult,
                r.HealthPercent,
                (VatsPartFlags)r.Flags,
                r.GeometrySegmentIndex))
            .ToArray();
    }
}
}

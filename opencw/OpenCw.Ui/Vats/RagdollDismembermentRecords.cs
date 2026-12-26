namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Vats;
using global::Radicle.Interop;

public static class RagdollRecordSettings
{
    public static IReadOnlyList<BodyPartData>? Parts(IBodyPartSource source, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Parts(actorBaseKey) is not { } rows) return null;
        return rows.Select(row => new BodyPartData(row.PartType, row.Node, row.Name, row.DamageMult, row.Flags, row.HealthPercent, row.GeometrySegmentIndex,
            row.ExplodableChance, row.DismemberChance, row.ActorValue, row.ToHitChance,
            row.NonLethalDismembermentChance, row.Gore)).ToArray();
    }

    public static DismemberSettings Dismember(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return DismemberSettings.Read(editorId => GmstSettings.Int(reader, editorId));
    }

    public static bool SubsegmentedDamage(IRecordReader reader, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (BodyPartRace.Resolve(actorBaseKey, new RadicleBodyPartSource(reader)) is not { } race) return false;
        var mask = reader.SchemaValue("RACE", "RACE\\Flags2", "Use Subsegmented Damage") ?? 0;
        return uint.TryParse(reader.Scalar(race, "RACE\\Flags2"), out var flags) && (flags & mask) != 0;
    }

    public static int WeaponOnHit(IRecordReader reader, string weaponKey) =>
        int.TryParse(reader.Scalar(weaponKey, "WEAP\\OnHit"), out var value) ? value : 0;

    public static RaceGoreData? RaceGore(IRecordReader reader, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return BodyPartRace.Resolve(actorBaseKey, new RadicleBodyPartSource(reader)) is { } race
            ? reader.RaceGore(race)
            : null;
    }

    public static IRagdollDismemberService Create(IBodyPartSource? source) =>
        source is null ? RagdollDismemberService.Unavailable : new RagdollDismemberService(actorBaseKey => Parts(source, actorBaseKey));
}
}

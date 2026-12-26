using LockKind = global::Radicle.Interop.Native.LockKind;
using global::OpenCommonwealth.Services.Ui.Lockpick;
using global::OpenCommonwealth.Services.Ui.Terminals;
using global::OpenCommonwealth.Services.Ui.Vats;
using global::Radicle.Interop;
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;

namespace OpenCommonwealth.Services.Ui.Records
{

public sealed class RadicleBodyPartSource : IBodyPartSource, IBodyPartNpcRecords
{
    private const string NpcRacePath = "NPC_\\Race";
    private const string NpcTemplateFlagsPath = "NPC_\\TemplateFlags";
    private const string NpcTemplateTraitsSlot = "Traits";
    private const string RaceBodyPartDataPath = "RACE\\BodyPartData";

    private readonly IRecordReader _reader;

    public RadicleBodyPartSource(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
    }

    public IReadOnlyList<VatsBodyPartData>? Parts(string actorBaseKey)
    {
        if (_reader.Signature(actorBaseKey) != "NPC_" || BodyPartRace.Resolve(actorBaseKey, this) is not { } raceKey)
            return null;
        if (_reader.Signature(raceKey) != "RACE" || RecordRows.Link(_reader, raceKey, RaceBodyPartDataPath) is not { } bptdKey)
            return null;
        if (_reader.BodyParts(bptdKey) is not { } parts)
            return null;
        return parts
            .Select(p => new VatsBodyPartData(p.Name, p.Node, p.Target, p.PartType, p.DamageMult,
                p.Flags, p.HealthPercent, p.ToHitChance, p.GeometrySegmentIndex, p.ExplodableChance, p.DismemberChance, p.ActorValue,
                p.NonLethalDismembermentChance, p.Gore))
            .ToArray();
    }

    uint? IBodyPartNpcRecords.TemplateFlags(string npcKey) =>
        uint.TryParse(_reader.Scalar(npcKey, NpcTemplateFlagsPath), NumberStyles.None, CultureInfo.InvariantCulture, out var flags) ? flags : null;

    string? IBodyPartNpcRecords.TraitsOwner(string npcKey) => _reader.NpcTemplateOwner(npcKey, NpcTemplateTraitsSlot);

    string? IBodyPartNpcRecords.Race(string npcKey) => RecordRows.Link(_reader, npcKey, NpcRacePath);
}

public sealed class RadicleTerminalRecords : ITerminalRecords
{
    public const string LockedText = "This terminal is locked.";

    private readonly IRecordReader _reader;
    private readonly ILockFacts? _facts;

    public RadicleTerminalRecords(IRecordReader reader, ILockFacts? facts = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        _reader = reader;
        _facts = facts;
    }

    public TerminalRecord? Terminal(string baseKey) => _reader.Terminal(baseKey);

    public TerminalPlacement? Placement(string refKey)
    {
        if (_reader.PlacedBase(refKey) is not { } baseKey)
            return null;
        var failuresBefore = _reader.FailureCount;
        var lockData = _reader.Lock(refKey);
        if (_reader.FailureCount != failuresBefore || lockData is not { } held)
            return null;
        if (!held.HasLockData || held.Kind == LockKind.None)
            return new TerminalPlacement(baseKey, TerminalLockState.Unlocked);
        return held.Kind is >= LockKind.Novice and <= LockKind.Master
            ? new TerminalPlacement(baseKey, TerminalLockState.Password, (int)held.Kind - (int)LockKind.Novice, HasKey: _facts?.HasKey(refKey) ?? false)
            : new TerminalPlacement(baseKey, TerminalLockState.Refused, RefusedReason: LockedText, HasKey: _facts?.HasKey(refKey) ?? false);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
public interface IBodyPartNpcRecords
{
    uint? TemplateFlags(string npcKey);

    string? TraitsOwner(string npcKey);

    string? Race(string npcKey);
}

public static class BodyPartRace
{
    public const uint TraitsFlag = 1u << 0;

    public static string? Resolve(string npcKey, IBodyPartNpcRecords records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var flags = records.TemplateFlags(npcKey) ?? uint.MaxValue;
        var owner = (flags & TraitsFlag) == 0 ? npcKey : records.TraitsOwner(npcKey);
        return owner is null ? null : records.Race(owner);
    }
}
}

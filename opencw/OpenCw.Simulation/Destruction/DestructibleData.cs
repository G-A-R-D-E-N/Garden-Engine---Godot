using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Destruction;

[Flags]
public enum DestructionStageFlags : byte
{
    None = 0,
    CapDamage = 1,
    Disable = 2,
    Destroy = 4,
    IgnoreExternalDamage = 8,
    BecomesDynamic = 16,
}

public sealed record DestructionStage(int HealthPercent, int Index, int ModelDamageStage, DestructionStageFlags Flags, int SelfDamagePerSecond, string? ExplosionKey, string? DebrisKey, int DebrisCount)
{
    public string? SequenceName { get; init; }

    public string? ModelPath { get; init; }

    public string? MaterialSwapKey { get; init; }

    public float? ColorRemap { get; init; }

    public bool Has(DestructionStageFlags flag) => (Flags & flag) != 0;
}

public sealed record DestructionResistance(DamageType Type, double Percent);

public sealed record DestructibleData(int Health, byte Flags, IReadOnlyList<DestructionResistance> Resistances, IReadOnlyList<DestructionStage> Stages)
{
    public bool VatsTargetable => (Flags & 1) != 0;

    public bool LargeActorDestroys => (Flags & 2) != 0;
}

public static class DestructionRecords
{
    private const int HeaderSize = 8;
    private const int ResistanceSize = 8;
    private const int StageSize = 20;

    public static DestructibleData? Read(RadicleEnvironment env, Record record)
    {
        ArgumentNullException.ThrowIfNull(env);
        if (env.Info(record).Signature == "NPC_")
        {
            var traits = env.NpcTemplateSource(record, Radicle.Interop.Native.NpcTemplateSlot.Traits);
            if (traits.Reason is Radicle.Interop.Native.NpcTemplateReason.TemplateNpc && env.Winner(traits.Source) is { } owner) record = owner;
        }
        return Parse(env.ReadPayload(record).Subrecords,
            raw => env.ResolveFormId(record, raw) is { LocalId: not 0 } key ? RecordKey.Format(key) : null,
            damageType => ResistanceTypeOf(env, damageType));
    }

    public static DestructibleData? Parse(IReadOnlyList<Subrecord> subrecords, Func<uint, string?> formKey, Func<string, DamageType?> resistanceType)
    {
        ArgumentNullException.ThrowIfNull(subrecords);
        ArgumentNullException.ThrowIfNull(formKey);
        ArgumentNullException.ThrowIfNull(resistanceType);
        (int Health, byte Flags)? header = null;
        var resistances = new List<DestructionResistance>();
        var stages = new List<DestructionStage>();
        var open = false;
        foreach (var subrecord in subrecords)
        {
            var bytes = subrecord.Bytes;
            if (subrecord.Signature == "DEST" && bytes.Length >= HeaderSize)
                header = (Int32(bytes, 0), bytes[5]);
            else if (subrecord.Signature == "DAMC")
                for (var at = 0; at + ResistanceSize <= bytes.Length; at += ResistanceSize)
                {
                    var percent = UInt32(bytes, at + 4);
                    if (percent != 0 && formKey(UInt32(bytes, at)) is { } damageType && resistanceType(damageType) is { } type)
                        resistances.Add(new DestructionResistance(type, percent));
                }
            else if (subrecord.Signature == "DSTD" && bytes.Length >= StageSize)
            {
                stages.Add(new DestructionStage(bytes[0], bytes[1], bytes[2], (DestructionStageFlags)bytes[3], Int32(bytes, 4),
                    formKey(UInt32(bytes, 8)), formKey(UInt32(bytes, 12)), Int32(bytes, 16)));
                open = true;
            }
            else if (subrecord.Signature == "DSTF") open = false;
            else if (open && subrecord.Signature == "DSTA") stages[^1] = stages[^1] with { SequenceName = Text(bytes) };
            else if (open && subrecord.Signature == "DMDL") stages[^1] = stages[^1] with { ModelPath = Text(bytes) };
            else if (open && subrecord.Signature == "DMDS" && bytes.Length >= 4) stages[^1] = stages[^1] with { MaterialSwapKey = formKey(UInt32(bytes, 0)) };
            else if (open && subrecord.Signature == "DMDC" && bytes.Length >= 4) stages[^1] = stages[^1] with { ColorRemap = BinaryPrimitives.ReadSingleLittleEndian(bytes) };
        }
        return header is { } found && stages.Count > 0 ? new DestructibleData(found.Health, found.Flags, resistances, stages) : null;
    }

    private static DamageType? ResistanceTypeOf(RadicleEnvironment env, string damageType) =>
        RecordKey.TryParse(damageType, out var plugin, out var localId)
        && env.Winner(new FormKey(plugin, localId)) is { } record
        && env.DamageTypeActorValue(record) is { } actorValue
        && env.Winner(actorValue) is { } resist
            ? DamageResistanceCurve.TypeOfResist(env.Info(resist).EditorId)
            : null;

    private static int Int32(byte[] bytes, int at) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at));

    private static uint UInt32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));

    private static string? Text(byte[] bytes)
    {
        var length = Array.IndexOf(bytes, (byte)0);
        var text = Encoding.Latin1.GetString(bytes, 0, length < 0 ? bytes.Length : length);
        return text.Length > 0 ? text : null;
    }
}

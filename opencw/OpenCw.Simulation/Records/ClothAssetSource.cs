using System;
using OpenCommonwealth.Core.Cloth;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Cloth;

public sealed record ClothAssetPart(string MeshEntry, string? MaterialPath, string? AlbedoPath, ClothClassification Classification);

public sealed record ClothSkinWeights(string[] BoneNames, int[] BoneIndices, float[] BoneWeights, float AreaM2);

public sealed record ClothSkeletonData(string[] BoneNames, int[] Parents, ClothVec3[] RestTranslationsMeters);

public sealed record ClothCapsuleData(float? FirstBodyMassKg, string SourceBodyKind);

public abstract class ClothAssetSourceBase
{
    protected ClothAssetSourceBase(IRecordSource source, RecordSourceArchiveReader readArchive)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        ReadArchive = readArchive ?? throw new ArgumentNullException(nameof(readArchive));
    }

    public IRecordSource Source { get; }

    public RecordSourceArchiveReader ReadArchive { get; }

    public byte[]? Read(string entry) => IsSafeEntry(entry) ? ReadArchive(entry) : null;

    public static bool IsSafeEntry(string? entry) =>
        !string.IsNullOrWhiteSpace(entry)
        && !System.IO.Path.IsPathRooted(entry)
        && !entry.Contains(':')
        && !entry.Split('/', '\\').Contains("..");
}

public delegate byte[]? RecordSourceArchiveReader(string entry);

public sealed class RecordClothAssetSource : ClothAssetSourceBase
{
    public RecordClothAssetSource(IRecordSource source, RecordSourceArchiveReader readArchive) : base(source, readArchive) { }

    public NpcVisual VisualFor(Record npc, ushort level, ulong seed) => Source.Environment.NpcVisual(npc, level, seed);

    public Record? Winner(FormKey key) => Source.Environment.Winner(key);
}

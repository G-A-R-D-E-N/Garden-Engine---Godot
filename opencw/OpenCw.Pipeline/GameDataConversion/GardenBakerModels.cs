using System.Text.Json.Serialization;

namespace OpenCommonwealth.Services.GameDataConversion;

public readonly record struct GardenBakerProbeResult(
    bool Available,
    string? LibraryPath,
    uint AbiVersion,
    string? Error);

public sealed class GardenBakerAudioBatchRequest
{
    public int Codec { get; init; } = 3;
    public int WavCompressionMode { get; init; } = 1;
    public int WaveSize { get; init; } = 512;
    public bool SkipNonGnrl { get; init; } = true;
    public long Limit { get; init; } = -1;
    public string? Filter { get; init; }
    public IReadOnlyList<string> LooseRoots { get; init; } = [];
    public long MaxChunkBytes { get; init; }
    public string? MountPrefix { get; init; }
    public bool IsDelta { get; init; }
    public int ZstdLevel { get; init; } = 3;
    public Action<long, long, long, long>? OnProgress { get; init; }
}

public sealed class GardenBakerGpakBatchOptions
{
    public string? MountPrefix { get; init; }
    public bool IsDelta { get; init; }
    public int ZstdLevel { get; init; } = 3;
    public int MaxThreads { get; init; }
}

public sealed record GardenBakerGpakEntryData(
    string VirtualPath,
    byte[] Bytes,
    bool Compress = true);

public sealed class GardenBakerAudioResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("total")]
    public long Total { get; init; }

    [JsonPropertyName("done")]
    public long Done { get; init; }

    [JsonPropertyName("failed")]
    public long Failed { get; init; }

    [JsonPropertyName("bytes_written")]
    public long BytesWritten { get; init; }

    [JsonPropertyName("elapsed_ms")]
    public long ElapsedMs { get; init; }

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("fallback_count")]
    public long FallbackCount { get; init; }

    [JsonPropertyName("fallback_entries")]
    public string[] FallbackEntries { get; init; } = [];

    [JsonPropertyName("written_chunks")]
    public string[] WrittenChunks { get; init; } = [];

    [JsonPropertyName("entry_count")]
    public long EntryCount { get; init; }

    [JsonPropertyName("unique_blob_count")]
    public long UniqueBlobCount { get; init; }

    [JsonPropertyName("dedup_bytes_saved")]
    public long DedupBytesSaved { get; init; }

    [JsonPropertyName("total_uncompressed_bytes")]
    public long TotalUncompressedBytes { get; init; }

    [JsonPropertyName("total_compressed_bytes")]
    public long TotalCompressedBytes { get; init; }

    public string EffectiveError =>
        !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;
}

public sealed class GardenBakerGpakResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("written_chunks")]
    public string[] WrittenChunks { get; init; } = [];

    [JsonPropertyName("entry_count")]
    public long EntryCount { get; init; }

    [JsonPropertyName("unique_blob_count")]
    public long UniqueBlobCount { get; init; }

    [JsonPropertyName("dedup_bytes_saved")]
    public long DedupBytesSaved { get; init; }

    [JsonPropertyName("total_uncompressed_bytes")]
    public long TotalUncompressedBytes { get; init; }

    [JsonPropertyName("total_compressed_bytes")]
    public long TotalCompressedBytes { get; init; }

    [JsonPropertyName("blob_count")]
    public long BlobCount { get; init; }

    [JsonPropertyName("uncompressed_bytes")]
    public long UncompressedBytes { get; init; }

    [JsonPropertyName("compressed_bytes")]
    public long CompressedBytes { get; init; }

    [JsonPropertyName("archive_bytes")]
    public long ArchiveBytes { get; init; }

    [JsonPropertyName("output_path")]
    public string OutputPath { get; init; } = "";

    [JsonPropertyName("thread_count_used")]
    public int ThreadCountUsed { get; init; }

    public string EffectiveError =>
        !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;

    public long EffectiveBlobCount => UniqueBlobCount != 0 ? UniqueBlobCount : BlobCount;

    public long EffectiveUncompressedBytes => TotalUncompressedBytes != 0 ? TotalUncompressedBytes : UncompressedBytes;

    public long EffectiveCompressedBytes => TotalCompressedBytes != 0 ? TotalCompressedBytes : CompressedBytes;

    public string[] EffectiveWrittenChunks =>
        WrittenChunks.Length > 0 ? WrittenChunks : (!string.IsNullOrEmpty(OutputPath) ? [OutputPath] : []);
}

public sealed class GardenBakerAnimClipSpec
{
    [JsonPropertyName("length")]
    public float Length { get; init; }

    [JsonPropertyName("key_count")]
    public int KeyCount { get; init; }

    [JsonPropertyName("loop_mode")]
    public int LoopMode { get; init; }

    [JsonPropertyName("track_paths")]
    public string[] TrackPaths { get; init; } = [];

    [JsonPropertyName("translations")]
    public double[] Translations { get; init; } = [];

    [JsonPropertyName("rotations")]
    public double[] Rotations { get; init; } = [];

    [JsonPropertyName("scales")]
    public double[] Scales { get; init; } = [];

    [JsonPropertyName("meta")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, object?>? Meta { get; init; }
}

public sealed class GardenBakerAnimBatchEntry
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    [JsonPropertyName("compress")]
    public bool Compress { get; init; } = true;

    [JsonPropertyName("bytes_base64")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BytesBase64 { get; init; }

    [JsonPropertyName("clip")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GardenBakerAnimClipSpec? Clip { get; init; }
}

public sealed class GardenBakerCompiledAnimItem
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    [JsonPropertyName("bytes_base64")]
    public string BytesBase64 { get; init; } = "";

    [JsonPropertyName("error")]
    public string Error { get; init; } = "";
}

public sealed class GardenBakerCompileAnimationsResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; init; }

    [JsonPropertyName("thread_count_used")]
    public int ThreadCountUsed { get; init; }

    [JsonPropertyName("first_error")]
    public string FirstError { get; init; } = "";

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; init; } = "";

    [JsonPropertyName("results")]
    public GardenBakerCompiledAnimItem[] Results { get; init; } = [];

    public string EffectiveError =>
        !string.IsNullOrEmpty(FirstError) ? FirstError : ErrorMessage;
}

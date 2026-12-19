using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OpenCommonwealth.Services.Compression;

public static class AudioCacheLayout
{
    public const string BasePackFileName = "Fallout4 - Audio.gpak";
    public const string PackStampFileName = ".audio_pack_stamp";
    public const string DefaultMountPrefix = "user://garden/cache/";
    public const long DefaultMaxChunkBytes = 16L * 1024 * 1024 * 1024;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong StandardFnvPrime = 1099511628211UL;

    public static AudioCompressionMode ActiveCodec() =>
        ParseCodec(Environment.GetEnvironmentVariable("GE_AUDIO_CACHE_CODEC"));

    public static AudioCompressionMode ParseCodec(string? value)
    {
        string? env = value?.Trim();
        if (string.Equals(env, "adpcm", StringComparison.OrdinalIgnoreCase))
            return AudioCompressionMode.ImaAdpcm;
        if (string.Equals(env, "lossless", StringComparison.OrdinalIgnoreCase)
            || string.Equals(env, "brotli", StringComparison.OrdinalIgnoreCase))
            return AudioCompressionMode.LosslessDeltaBrotli;
        return AudioCompressionMode.NativeXwm;
    }

    public static bool IsSupportedSourcePath(string? normalizedPath)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath)) return false;
        return normalizedPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.EndsWith(".xwm", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAudioArchivePath(string? normalizedPath)
    {
        if (!IsSupportedSourcePath(normalizedPath)) return false;
        return normalizedPath!.StartsWith("sound/", StringComparison.OrdinalIgnoreCase)
            || normalizedPath.StartsWith("music/", StringComparison.OrdinalIgnoreCase);
    }

    public static ReadOnlySpan<byte> ExtractFuzLipBlock(ReadOnlySpan<byte> rawFuz)
    {
        if (rawFuz.Length < 12) return ReadOnlySpan<byte>.Empty;
        if (rawFuz[0] == (byte)'F' && rawFuz[1] == (byte)'U' && rawFuz[2] == (byte)'Z' && rawFuz[3] == (byte)'E')
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(rawFuz.Slice(4, 4));
            uint lipSize = BinaryPrimitives.ReadUInt32LittleEndian(rawFuz.Slice(8, 4));
            if (version != 1 || lipSize == 0 || lipSize > (uint)(rawFuz.Length - 12))
                return ReadOnlySpan<byte>.Empty;
            return rawFuz.Slice(12, (int)lipSize);
        }
        return rawFuz;
    }

    public static ReadOnlySpan<byte> ExtractFuzAudioPayload(ReadOnlySpan<byte> rawFuz)
    {
        if (rawFuz.Length < 12) return ReadOnlySpan<byte>.Empty;
        if (rawFuz[0] != (byte)'F' || rawFuz[1] != (byte)'U' || rawFuz[2] != (byte)'Z' || rawFuz[3] != (byte)'E')
            return ReadOnlySpan<byte>.Empty;
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(rawFuz.Slice(4, 4));
        uint lipSize = BinaryPrimitives.ReadUInt32LittleEndian(rawFuz.Slice(8, 4));
        if (version != 1 || lipSize > (uint)(rawFuz.Length - 12))
            return ReadOnlySpan<byte>.Empty;
        int audioOffset = 12 + (int)lipSize;
        return audioOffset < rawFuz.Length ? rawFuz.Slice(audioOffset) : ReadOnlySpan<byte>.Empty;
    }

    public static byte[]? ToPcm16(byte[] pcm, int bitsPerSample)
    {
        if (pcm.Length == 0) return null;
        if (bitsPerSample == 16) return pcm;
        if (bitsPerSample != 8) return null;
        var out16 = new byte[pcm.Length * 2];
        for (int i = 0; i < pcm.Length; i++)
        {
            short sample = (short)((pcm[i] - 128) << 8);
            out16[i * 2] = (byte)(sample & 0xFF);
            out16[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return out16;
    }

    public static string BasePackPath(string cacheRootAbs) =>
        Path.Combine(cacheRootAbs, BasePackFileName);

    public static string PackStampPath(string cacheRootAbs) =>
        Path.Combine(cacheRootAbs, PackStampFileName);

    public static string MountPrefix(string? cacheRoot)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot))
            return DefaultMountPrefix;
        string trimmed = cacheRoot.Trim();
        if (TryNormalizeSchemePrefix(trimmed, "user://") is { } userPrefix)
            return userPrefix;
        if (TryNormalizeSchemePrefix(trimmed, "res://") is { } resPrefix)
            return resPrefix;
        return DefaultMountPrefix;
    }

    public static string? VirtualGfuzPath(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
            return null;
        string trimmed = gamePath.Trim();
        if (trimmed.Contains(':') || Path.IsPathRooted(trimmed))
            return null;
        string normalized = trimmed.Replace('\\', '/').Trim('/');
        if (string.IsNullOrEmpty(normalized))
            return null;

        string[] segments = normalized.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (seg.Length == 0 || seg == "." || seg == "..")
                return null;
        }

        string canonical = string.Join('/', segments).ToLowerInvariant();
        string ext = Path.GetExtension(canonical).TrimStart('.');
        string noExt = Path.ChangeExtension(canonical, null) ?? canonical;
        string leaf = string.IsNullOrEmpty(ext) ? $"{noExt}.gfuz" : $"{noExt}_{ext}.gfuz";
        return "audio/" + leaf;
    }

    public static string? VirtualCachePath(string? cacheRoot, string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(cacheRoot))
            return null;
        if (VirtualGfuzPath(gamePath) is not { } rel)
            return null;
        return MountPrefix(cacheRoot) + rel;
    }

    public static string? LooseGfuzPath(string? cacheRootAbs, string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(cacheRootAbs))
            return null;
        if (VirtualGfuzPath(gamePath) is not { } rel)
            return null;
        string audioRoot = Path.GetFullPath(Path.Combine(cacheRootAbs, "audio"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string subPath = rel["audio/".Length..].Replace('/', Path.DirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(audioRoot, subPath));
        string prefix = audioRoot + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    public static bool HasLooseSourceFile(string? gamePath, IReadOnlyList<string> dataRoots, string? gameDataFolder)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
            return false;
        string trimmed = gamePath.Trim();
        if (trimmed.Contains(':') || Path.IsPathRooted(trimmed))
            return false;
        string rel = trimmed.Replace('\\', '/').Trim('/').Replace('/', Path.DirectorySeparatorChar);
        if (string.IsNullOrEmpty(rel) || rel.Contains("..", StringComparison.Ordinal))
            return false;
        for (int i = 0; i < dataRoots.Count; i++)
        {
            string root = dataRoots[i];
            if (!string.IsNullOrWhiteSpace(root) && File.Exists(Path.Combine(root, rel)))
                return true;
        }
        return !string.IsNullOrWhiteSpace(gameDataFolder) && File.Exists(Path.Combine(gameDataFolder, rel));
    }

    public static string ComputePackStamp(
        AudioCompressionMode codec,
        IReadOnlyList<string> dataRoots,
        IReadOnlyList<string> archives)
    {
        ulong hash = FnvOffsetBasis;
        MixString(ref hash, ((byte)codec).ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < dataRoots.Count; i++)
            MixString(ref hash, dataRoots[i]);
        MixString(ref hash, "@ba2");
        for (int i = 0; i < archives.Count; i++)
            MixFileStat(ref hash, archives[i]);
        return $"{(byte)codec}:{hash:x16}";
    }

    public static bool PackStampMatchesCodec(string? stamp, AudioCompressionMode codec) =>
        !string.IsNullOrWhiteSpace(stamp)
        && stamp.StartsWith($"{(byte)codec}:", StringComparison.Ordinal);

    private static string? TryNormalizeSchemePrefix(string trimmed, string scheme)
    {
        if (!trimmed.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            return null;
        string rest = trimmed[scheme.Length..].Trim('/');
        return rest.Length == 0 ? scheme : scheme + rest + "/";
    }

    private static void MixFileStat(ref ulong hash, string path)
    {
        MixString(ref hash, path);
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                MixLong(ref hash, info.Length);
                MixLong(ref hash, info.LastWriteTimeUtc.Ticks);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MixString(ref hash, $"<stat-err:{ex.GetType().Name}>");
        }
    }

    private static void MixString(ref ulong h, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            for (int i = 0; i < value.Length; i++)
            {
                h ^= (byte)char.ToLowerInvariant(value[i]);
                h *= StandardFnvPrime;
            }
        }
        h ^= (byte)'|';
        h *= StandardFnvPrime;
    }

    private static void MixLong(ref ulong h, long value)
    {
        ulong v = unchecked((ulong)value);
        for (int i = 0; i < 8; i++)
        {
            h ^= (byte)(v & 0xFF);
            h *= StandardFnvPrime;
            v >>= 8;
        }
    }
}

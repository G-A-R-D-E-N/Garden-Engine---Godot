using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenCommonwealth.Core;
using System.Threading;
using Godot;
using OpenCommonwealth.Services.Compression;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public sealed record VoiceClip(AudioStreamWav Stream, LipAnimation? Lip, double Seconds);

internal sealed record LoadedSound(AudioStreamWav Stream, string Path);
internal sealed record CachedStreamPcm(byte[] Pcm, AudioStreamFormat Format);

public static class GameAudio
{
    internal const int MemoryCapacity = 128;
    internal const int LipCapacity = 512;
    internal const int StreamPcmCapacity = 16;
    internal const int StreamPcmMaxEntryBytes = 32 * 1024 * 1024;
    private static readonly BoundedLru<string, LoadedSound?> Memory = new(MemoryCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, LipAnimation?> Lips = new(LipCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, CachedStreamPcm> StreamPcm = new(StreamPcmCapacity, StringComparer.OrdinalIgnoreCase);
    internal const int MissingVoiceCapacity = 256;
    private static readonly BoundedLru<string, bool> MissingVoice = new(MissingVoiceCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly object FallbackGate = new();
    private static readonly object LoadOrderTagGate = new();
    private static string? _cachedLoadOrderKey;
    private static string? _cachedLoadOrderTag;
    private static AssetResolver? _fallbackArchives;
    private static bool _fallbackResolved;

    public static AudioStreamWav? Load(string gamePath, bool loop) => Fetch(gamePath, loop, false)?.Stream;

    public static ChunkedAudioStreamBuffer? OpenStream(string gamePath, bool loop, AudioStreamingOptions? options = null) =>
        Reading(() => OpenStreamLocked(gamePath, loop, options));

    public static bool TryOpenStream(string gamePath, bool loop, out ChunkedAudioStreamBuffer? buffer) =>
        (buffer = OpenStream(gamePath, loop)) is not null;

    public static AudioStreamFormat? FormatOf(string gamePath) =>
        ReadSoundAsset(gamePath, false) is { } asset ? FormatOf(asset.Sound) : null;

    internal static AudioStreamFormat? FormatOf(SoundPcm sound)
    {
        if (sound.Channels is < 1 or > 2 || sound.BitsPerSample is not (8 or 16) || sound.SampleRate <= 0) return null;
        return new AudioStreamFormat(sound.SampleRate, sound.Channels, sound.BitsPerSample);
    }

    internal static IAudioPcmChunkSource? ChunkSourceOf(SoundPcm sound) =>
        DecodeSoundPcm(sound) is { } decoded ? new ArrayPcmChunkSource(decoded.Pcm, decoded.Format) : null;

    internal static CachedStreamPcm? DecodeSoundPcm(SoundPcm sound)
    {
        if (FormatOf(sound) is not { } format) return null;
        var pcm = sound.Pcm;
        if (pcm is null) return null;
        if (format.BitsPerSample == 8) pcm = Array.ConvertAll(pcm, b => (byte)(b - 128));
        return new CachedStreamPcm(pcm, format);
    }

    internal static ChunkedAudioStreamBuffer CreateBufferOrDispose(IAudioPcmChunkSource source, bool loop, AudioStreamingOptions? options)
    {
        try
        {
            return new ChunkedAudioStreamBuffer(source, options) { Loop = loop };
        }
        catch
        {
            if (source is IDisposable disposable) disposable.Dispose();
            throw;
        }
    }

    private static ChunkedAudioStreamBuffer? OpenStreamLocked(string gamePath, bool loop, AudioStreamingOptions? options)
    {
        if (string.IsNullOrWhiteSpace(gamePath)) return null;
        try
        {
            var source = ReadChunkSource(gamePath);
            if (source is null) return null;
            return CreateBufferOrDispose(source, loop, options);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GardenLog.Warn($"[Audio] {gamePath}: {e.Message}");
            return null;
        }
    }

    private static IAudioPcmChunkSource? ReadChunkSource(string gamePath)
    {
        var loose = ReadLooseWavSource(gamePath);
        if (loose is not null) return loose;
        int session = GameLoader.SessionId;
        if (StreamPcm.TryGet(session, gamePath, out var cached) && cached is not null)
            return new ArrayPcmChunkSource(cached.Pcm, cached.Format);
        var decoded = DecodeArchivePcm(gamePath);
        if (decoded is null) return null;
        if (decoded.Pcm.Length <= StreamPcmMaxEntryBytes)
            StreamPcm.Set(session, gamePath, decoded);
        return new ArrayPcmChunkSource(decoded.Pcm, decoded.Format);
    }

    private static CachedStreamPcm? DecodeArchivePcm(string gamePath)
    {
        var asset = ReadSoundAsset(gamePath, true);
        if (asset is not null) return DecodeSoundPcm(asset.Sound);
        var bytes = ReadRawBytes(gamePath);
        if (bytes is null || bytes.Length == 0) return null;
        return DecodeXwmPcm(bytes);
    }

    private static WavFilePcmChunkSource? ReadLooseWavSource(string gamePath)
    {
        if (!gamePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var root in GameLoader.DataRoots)
        {
            var candidate = Path.Combine(root, gamePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));
            var source = WavFilePcmChunkSource.TryOpen(candidate);
            if (source is not null) return source;
        }
        return null;
    }

    internal static IAudioPcmChunkSource? XwmChunkSource(byte[] bytes) =>
        DecodeXwmPcm(bytes) is { } decoded ? new ArrayPcmChunkSource(decoded.Pcm, decoded.Format) : null;

    private static CachedStreamPcm? DecodeXwmPcm(byte[] bytes)
    {
        var decoded = XwmaAudio.Decode(bytes);
        var format = new AudioStreamFormat(decoded.SampleRate, decoded.Channels, 16);
        var pcm16 = decoded.Pcm16;
        if (pcm16 is null || !format.IsValid) return null;
        return new CachedStreamPcm(pcm16, format);
    }

    private static SoundAsset? ReadSoundAsset(string gamePath, bool quietMiss)
    {
        SoundAsset? asset = null;
        if (PlayRecordAccess.HasRecords)
        {
            ReleaseFallbackArchives();
            PlayRecordAccess.TryReadRecords(records => records.ReadSound(gamePath), out asset,
                ex => GardenLog.Warn($"[Audio] {gamePath}: {ex.Message}"));
        }
        else
        {
            asset = ReadFallbackSound(gamePath);
        }
        if (asset is null && !quietMiss) GardenLog.Warn($"[Audio] {gamePath} not found in the archives.");
        return asset;
    }

    private static byte[]? ReadRawBytes(string gamePath)
    {
        if (PlayRecordAccess.HasRecords)
        {
            ReleaseFallbackArchives();
            return PlayRecordAccess.TryReadRecords(records => records.ReadArchive(gamePath), out var raw,
                ex => GardenLog.Warn($"[Audio] {gamePath}: {ex.Message}")) ? raw : null;
        }
        lock (FallbackGate)
        {
            return _fallbackArchives is { } resolver ? resolver.Read(gamePath.Replace('/', '\\')) : null;
        }
    }

    public static VoiceClip? LoadVoice(IEnumerable<string> candidates) => Reading(() => LoadVoiceLocked(candidates));

    public static bool HasVoice(IEnumerable<string> candidates) => Reading(() =>
    {
        foreach (var candidate in candidates)
        {
            if (Fetch(candidate, false, true) is not null)
                return true;
        }
        return false;
    });

    internal static bool MissingVoiceFirstMiss(int sessionId, string firstCandidate) =>
        MissingVoice.TryAdd(sessionId, firstCandidate, true);

    private static VoiceClip? LoadVoiceLocked(IEnumerable<string> candidates)
    {
        var tried = new List<string>();
        foreach (var candidate in candidates)
        {
            tried.Add(candidate);
            if (Fetch(candidate, false, true) is not { } sound) continue;
            return new VoiceClip(sound.Stream, LipOf(sound.Path), sound.Stream.GetLength());
        }
        bool firstMiss = tried.Count > 0 && MissingVoiceFirstMiss(GameLoader.SessionId, tried[0]);
        if (firstMiss)
            GardenLog.Warn($"[Audio] no voice file found for any of: {string.Join(", ", tried)}");
        return null;
    }

    private static T Reading<T>(Func<T> read)
    {
        bool lockHere = !GameLoader.EnvLifetime.IsReadLockHeld && !GameLoader.EnvLifetime.IsWriteLockHeld;
        if (lockHere) GameLoader.EnvLifetime.EnterReadLock();
        try { return read(); }
        finally { if (lockHere) GameLoader.EnvLifetime.ExitReadLock(); }
    }

    private static LoadedSound? Fetch(string gamePath, bool loop, bool quietMiss) =>
        Reading(() =>
        {
            var session = GameLoader.SessionId;
            var key = (loop ? "L|" : "O|") + gamePath;
            if (Memory.TryGet(session, key, out var hit)) return hit;
            LoadedSound? sound;
            try { sound = Build(gamePath, loop, quietMiss); }
            catch (LockRecursionException) { throw; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GardenLog.Warn($"[Audio] {gamePath}: {e.Message}");
                return null;
            }
            Memory.Set(session, key, sound);
            return sound;
        });

    internal static LipAnimation? ReadLip(byte[] fuz, string name)
    {
        try { return LipAnimation.Decode(fuz); }
        catch (Exception e) when (e is RadicleException or ArgumentException)
        {
            GardenLog.Info($"[Audio] {name}: no usable lip data ({e.Message}).");
            return null;
        }
    }

    private static LipAnimation? LipOf(string resolved) =>
        Reading(() =>
        {
            var session = GameLoader.SessionId;
            if (Lips.TryGet(session, resolved, out var hit)) return hit;
            LipAnimation? lip;
            try
            {
                if (TryReadCachedGfuz(resolved) is { } gfuzBytes
                    && AudioArchiveCodec.ExtractLip(gfuzBytes) is { } cachedLip)
                    lip = ReadLip(cachedLip, resolved);
                else
                    lip = resolved.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase)
                        && PlayRecordAccess.TryReadRecords(records => records.ReadArchive(resolved), out var fuz)
                        && ReadLip(fuz!, resolved) is { } decodedLip
                        ? decodedLip
                        : null;
            }
            catch (LockRecursionException) { throw; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GardenLog.Warn($"[Audio] lip {resolved}: {e.Message}");
                return null;
            }
            Lips.Set(session, resolved, lip);
            return lip;
        });

    private static LoadedSound? Build(string gamePath, bool loop, bool quietMiss)
    {
        if (TryLoadCompressed(gamePath, loop) is { } cached)
            return cached;
        SoundAsset? asset;
        if (GameLoader.HasLoadOrder)
        {
            ReleaseFallbackArchives();
            asset = PlayRecordAccess.TryReadRecords(records => records.ReadSound(gamePath), out var loaded)
                ? loaded
                : null;
        }
        else
        {
            asset = ReadFallbackSound(gamePath);
        }
        if (asset is null)
        {
            if (!quietMiss) GardenLog.Warn($"[Audio] {gamePath} not found in the archives.");
            return null;
        }
        var stream = FromPcm(asset.Sound, loop);
        if (stream is null) { GD.PushWarning($"[Audio] {asset.Path} is not a supported PCM sound."); return null; }
        TryWriteCompressedCache(asset.Path, asset.Sound);
        return new LoadedSound(stream, asset.Path);
    }

    private static SoundAsset? ReadFallbackSound(string gamePath)
    {
        lock (FallbackGate)
        {
            if (!_fallbackResolved)
            {
                _fallbackResolved = true;
                var dataDir = System.Environment.GetEnvironmentVariable("GE_FO4_DATA");
                if (string.IsNullOrWhiteSpace(dataDir))
                    dataDir = ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : null;
                if (!string.IsNullOrWhiteSpace(dataDir) && Directory.Exists(dataDir))
                {
                    var vanilla = GameLoader.VanillaAssetRoots(dataDir);
                    var archives = vanilla.Archives ?? new List<string>();
                    if (archives.Count > 0 || vanilla.Roots.Count > 0)
                        _fallbackArchives = AssetResolver.OpenRoots(vanilla.Roots, archives);
                }
            }
            return _fallbackArchives is { } resolver ? SoundAudio.Read(resolver, gamePath) : null;
        }
    }

    private static void ReleaseFallbackArchives()
    {
        lock (LoadOrderTagGate)
        {
            _cachedLoadOrderKey = null;
            _cachedLoadOrderTag = null;
        }
        lock (FallbackGate)
        {
            if (_fallbackArchives is null) return;
            _fallbackArchives.Dispose();
            _fallbackArchives = null;
            _fallbackResolved = false;
        }
    }

    internal static AudioStreamWav? FromPcm(SoundPcm sound, bool loop)
    {
        var bits = sound.BitsPerSample;
        if (sound.Channels is < 1 or > 2 || bits is not (8 or 16) || sound.SampleRate <= 0) return null;
        var pcm = sound.Pcm;
        if (bits == 8) pcm = Array.ConvertAll(pcm, b => (byte)(b - 128));
        return new AudioStreamWav
        {
            Data = pcm,
            Format = bits == 8 ? AudioStreamWav.FormatEnum.Format8Bits : AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = sound.SampleRate,
            Stereo = sound.Channels == 2,
            LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
            LoopBegin = 0,
            LoopEnd = sound.FrameCount,
        };
    }

    private static LoadedSound? TryLoadCompressed(string gamePath, bool loop)
    {
        if (TryReadCachedGfuz(gamePath) is not { } bytes)
            return null;
        try
        {
            var decoded = AudioArchiveCodec.DecodeGfuz(bytes);
            var stream = new AudioStreamWav
            {
                Data = decoded.Pcm16,
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = decoded.SampleRate,
                Stereo = decoded.Channels == 2,
                LoopMode = loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled,
                LoopBegin = 0,
                LoopEnd = decoded.FrameCount,
            };
            return new LoadedSound(stream, gamePath);
        }
        catch (InvalidDataException e)
        {
            GardenLog.Warn($"[Audio] corrupt compressed cache for {gamePath}: {e.Message}");
            if (ResolveGfuzCachePath(gamePath) is { } corruptPath)
            {
                try { if (File.Exists(corruptPath)) File.Delete(corruptPath); }
                catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                {
                    GardenLog.Warn($"[Audio] failed to delete corrupt cache '{corruptPath}': {delEx.Message}");
                }
            }
            return null;
        }
    }

    private static byte[]? TryReadCachedGfuz(string gamePath)
    {
        if (ResolveGfuzCachePath(gamePath) is not { } absPath || !File.Exists(absPath))
            return null;
        try
        {
            return File.ReadAllBytes(absPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[Audio] failed to read compressed cache for {gamePath}: {e.Message}");
            return null;
        }
    }

    private static void TryWriteCompressedCache(string gamePath, SoundPcm sound)
    {
        if (sound.BitsPerSample != 16 || sound.Channels is < 1 or > 2 || sound.SampleRate <= 0)
            return;
        if (ResolveGfuzCachePath(gamePath) is not { } absPath || File.Exists(absPath))
            return;
        string tmpPath = $"{absPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            byte[]? lip = gamePath.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase) && GameLoader.HasLoadOrder
                && PlayRecordAccess.TryReadRecords(records => records.ReadArchive(gamePath), out var lipBytes)
                ? lipBytes
                : null;
            byte[] encoded = AudioArchiveCodec.EncodeGfuz(
                sound.Pcm,
                sound.SampleRate,
                sound.Channels,
                ActiveCacheCodec(),
                lip ?? ReadOnlySpan<byte>.Empty);
            Directory.CreateDirectory(Path.GetDirectoryName(absPath)!);
            File.WriteAllBytes(tmpPath, encoded);
            File.Move(tmpPath, absPath, overwrite: true);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not LockRecursionException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
            catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
            {
                GardenLog.Warn($"[Audio] failed to delete temp cache '{tmpPath}': {delEx.Message}");
            }
            GardenLog.Warn($"[Audio] failed to write compressed cache for {gamePath}: {e.Message}");
        }
    }

    private static string? ResolveGfuzCachePath(string gamePath)
    {
        if (!ProjectSettings.HasSetting("garden/assets/cache_root") || string.IsNullOrWhiteSpace(gamePath))
            return null;
        string root = ProjectSettings.GetSetting("garden/assets/cache_root").AsString();
        if (string.IsNullOrWhiteSpace(root))
            return null;
        string trimmed = gamePath.Trim();
        if (Path.IsPathRooted(trimmed))
            return null;
        string normalized = trimmed.TrimStart('/', '\\').Replace('\\', '/');
        if (string.IsNullOrEmpty(normalized) || Path.IsPathRooted(normalized))
            return null;

        string ext = Path.GetExtension(normalized).TrimStart('.').ToLowerInvariant();
        string noExt = Path.ChangeExtension(normalized, null) ?? normalized;
        string looseStamp = ComputeLooseSourceStamp(normalized);
        string suffix = string.IsNullOrEmpty(looseStamp) ? ext : string.IsNullOrEmpty(ext) ? looseStamp : $"{ext}_{looseStamp}";
        string leaf = string.IsNullOrEmpty(suffix) ? $"{noExt}.gfuz" : $"{noExt}_{suffix}.gfuz";
        string loadOrderTag = ComputeLoadOrderTag();
        string audioRoot = Path.GetFullPath(Path.Combine(root, "audio", loadOrderTag)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(audioRoot, leaf.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = audioRoot + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        return candidate;
    }

    private static string ComputeLooseSourceStamp(string normalizedGamePath)
    {
        string relOs = normalizedGamePath.Replace('/', Path.DirectorySeparatorChar);
        foreach (string dataRoot in GameLoader.DataRoots)
        {
            if (string.IsNullOrWhiteSpace(dataRoot)) continue;
            string full = Path.Combine(dataRoot, relOs);
            if (TryFileStamp(full) is { } stamp) return stamp;
        }
        if (!string.IsNullOrWhiteSpace(GameLoader.GameDataFolder))
        {
            string full = Path.Combine(GameLoader.GameDataFolder, relOs);
            if (TryFileStamp(full) is { } stamp) return stamp;
        }
        return "";
    }

    private static string? TryFileStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            ulong hash = 14695981039346656037UL;
            MixString(ref hash, path);
            MixLong(ref hash, info.Length);
            MixLong(ref hash, info.LastWriteTimeUtc.Ticks);
            return hash.ToString("x12", System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[Audio] failed to stat loose audio '{path}': {e.Message}");
            return "stat-err";
        }
    }

    private static AudioCompressionMode ActiveCacheCodec() =>
        string.Equals(System.Environment.GetEnvironmentVariable("GE_AUDIO_CACHE_CODEC")?.Trim(), "adpcm", StringComparison.OrdinalIgnoreCase)
            ? AudioCompressionMode.ImaAdpcm
            : AudioCompressionMode.LosslessDeltaBrotli;

    private static string? ResolveFallbackDataDir()
    {
        var dataDir = System.Environment.GetEnvironmentVariable("GE_FO4_DATA");
        if (string.IsNullOrWhiteSpace(dataDir))
            dataDir = ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : null;
        return string.IsNullOrWhiteSpace(dataDir) ? null : dataDir;
    }

    private static string ComputeLoadOrderTag()
    {
        bool hasLoadOrder = GameLoader.HasLoadOrder;
        string? activeHash = hasLoadOrder ? GameLoader.ActivePluginsHash() : null;
        string gameDataFolder = GameLoader.GameDataFolder ?? "";
        IReadOnlyList<string> dataRoots = GameLoader.DataRoots;
        AudioCompressionMode codec = ActiveCacheCodec();
        string? envDataDir = hasLoadOrder ? null : System.Environment.GetEnvironmentVariable("GE_FO4_DATA");
        string memoKey = string.Join(
            '\u001f',
            GameLoader.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            hasLoadOrder ? "1" : "0",
            activeHash ?? "",
            gameDataFolder,
            string.Join("|", dataRoots),
            envDataDir ?? "",
            ((byte)codec).ToString(System.Globalization.CultureInfo.InvariantCulture));

        lock (LoadOrderTagGate)
        {
            if (string.Equals(_cachedLoadOrderKey, memoKey, StringComparison.Ordinal) && _cachedLoadOrderTag != null)
                return _cachedLoadOrderTag;
        }

        string fallbackDir = hasLoadOrder ? "" : (ResolveFallbackDataDir() ?? "");
        ulong hash = 14695981039346656037UL;
        MixString(ref hash, hasLoadOrder ? "lo1" : "lo0");
        MixString(ref hash, ((byte)codec).ToString(System.Globalization.CultureInfo.InvariantCulture));
        MixString(ref hash, activeHash);
        MixString(ref hash, gameDataFolder);
        MixString(ref hash, fallbackDir);
        foreach (string root in dataRoots)
            MixString(ref hash, root);
        MixString(ref hash, "#");
        if (hasLoadOrder)
        {
            foreach (string plugin in GameLoader.PluginPaths)
                MixFileStat(ref hash, plugin, "plugin");
        }
        MixString(ref hash, "@ba2");
        HashBa2Archives(ref hash, dataRoots, gameDataFolder, fallbackDir);
        string tag = hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

        lock (LoadOrderTagGate)
        {
            _cachedLoadOrderKey = memoKey;
            _cachedLoadOrderTag = tag;
        }
        return tag;
    }

    private static void HashBa2Archives(ref ulong hash, IReadOnlyList<string> dataRoots, string gameDataFolder, string fallbackDataDir)
    {
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string>(dataRoots.Count + 2);
        foreach (string root in dataRoots)
        {
            if (!string.IsNullOrWhiteSpace(root) && seenDirs.Add(root)) dirs.Add(root);
        }
        if (!string.IsNullOrWhiteSpace(gameDataFolder) && seenDirs.Add(gameDataFolder))
            dirs.Add(gameDataFolder);
        if (!string.IsNullOrWhiteSpace(fallbackDataDir) && seenDirs.Add(fallbackDataDir))
            dirs.Add(fallbackDataDir);

        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var archives = Directory.GetFiles(dir, "*.ba2");
                Array.Sort(archives, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < archives.Length; i++)
                    MixFileStat(ref hash, archives[i], "ba2");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                GardenLog.Warn($"[Audio] failed to enumerate .ba2 archives in '{dir}': {e.Message}");
                MixString(ref hash, "<stat-err>");
            }
        }
    }

    private static void MixFileStat(ref ulong hash, string path, string kind)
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
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[Audio] failed to stat {kind} '{path}': {e.Message}");
            MixString(ref hash, "<stat-err>");
        }
    }

    private static void MixString(ref ulong h, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            for (int i = 0; i < value.Length; i++)
            {
                h ^= (byte)char.ToLowerInvariant(value[i]);
                h *= 1099511628211UL;
            }
        }
        h ^= (byte)'|';
        h *= 1099511628211UL;
    }

    private static void MixLong(ref ulong h, long value)
    {
        ulong v = unchecked((ulong)value);
        for (int i = 0; i < 8; i++)
        {
            h ^= (byte)(v & 0xFF);
            h *= 1099511628211UL;
            v >>= 8;
        }
    }
}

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
    internal const long StreamPcmMaxTotalBytes = 4L * StreamPcmMaxEntryBytes;
    private static readonly BoundedLru<string, LoadedSound?> Memory = new(MemoryCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, LipAnimation?> Lips = new(LipCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, CachedStreamPcm> StreamPcm = new(StreamPcmCapacity, StringComparer.OrdinalIgnoreCase,
        StreamPcmMaxTotalBytes, static sound => sound.Pcm.Length);
    internal const int MissingVoiceCapacity = 256;
    private static readonly BoundedLru<string, bool> MissingVoice = new(MissingVoiceCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly object FallbackGate = new();
    private static readonly object PackStampGate = new();
    private static string? _cachedPackStampKey;
    private static bool _cachedPackStampValid;
    private static AssetResolver? _fallbackArchives;
    private static bool _fallbackResolved;
    private static bool _fallbackAllResolved;

    public static AudioStreamWav? Load(string gamePath, bool loop) => Fetch(gamePath, loop, false)?.Stream;

    public static bool TryGetCached(string gamePath, bool loop, out AudioStreamWav? stream)
    {
        var key = (loop ? "L|" : "O|") + gamePath;
        if (Memory.TryGet(GameLoader.SessionId, key, out var hit))
        {
            stream = hit?.Stream;
            return true;
        }
        stream = null;
        return false;
    }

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
                if (TryReadCachedGfuz(resolved, out _) is { } gfuzBytes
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
        return new LoadedSound(stream, asset.Path);
    }

    public static bool IsAudioFallbackArchive(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) return false;
        if (name.EndsWith("Interface.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Meshes.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("MeshesExtra.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Materials.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Animations.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Geometry.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Misc.ba2", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith("Startup.ba2", StringComparison.OrdinalIgnoreCase))
            return false;
        return name.IndexOf("Textures", StringComparison.OrdinalIgnoreCase) < 0;
    }

    private static SoundAsset? ReadFallbackSound(string gamePath)
    {
        lock (FallbackGate)
        {
            var dataDir = ResolveFallbackDataDir();
            if (!_fallbackResolved)
            {
                _fallbackResolved = true;
                OpenFallbackArchivesLocked(dataDir, audioOnly: true);
            }
            if (_fallbackArchives is { } resolver && SoundAudio.Read(resolver, gamePath) is { } hit)
                return hit;
            if (!_fallbackAllResolved)
            {
                OpenFallbackArchivesLocked(dataDir, audioOnly: false);
                if (_fallbackArchives is { } fullResolver)
                    return SoundAudio.Read(fullResolver, gamePath);
            }
            return null;
        }
    }

    private static void OpenFallbackArchivesLocked(string? dataDir, bool audioOnly)
    {
        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir))
        {
            _fallbackAllResolved = true;
            return;
        }
        var vanilla = GameLoader.VanillaAssetRoots(dataDir);
        var allArchives = vanilla.Archives ?? new List<string>();
        var selected = audioOnly ? allArchives.Where(IsAudioFallbackArchive).ToList() : allArchives;
        if (audioOnly && selected.Count == allArchives.Count)
            _fallbackAllResolved = true;
        else if (!audioOnly)
            _fallbackAllResolved = true;
        _fallbackArchives?.Dispose();
        _fallbackArchives = (selected.Count > 0 || vanilla.Roots.Count > 0)
            ? AssetResolver.OpenRoots(vanilla.Roots, selected)
            : null;
    }

    private static void ReleaseFallbackArchives()
    {
        lock (FallbackGate)
        {
            if (_fallbackArchives is null) return;
            _fallbackArchives.Dispose();
            _fallbackArchives = null;
            _fallbackResolved = false;
            _fallbackAllResolved = false;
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
        if (TryReadCachedGfuz(gamePath, out string? looseOverridePath) is not { } bytes)
            return null;
        try
        {
            var decoded = AudioArchiveCodec.DecodeGfuz(bytes, DecodeNativeXwm);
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
            if (!string.IsNullOrEmpty(looseOverridePath))
            {
                try { if (File.Exists(looseOverridePath)) File.Delete(looseOverridePath); }
                catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                {
                    GardenLog.Warn($"[Audio] failed to delete corrupt cache '{looseOverridePath}': {delEx.Message}");
                }
            }
            return null;
        }
    }

    private static DecodedNativeAudio DecodeNativeXwm(ReadOnlySpan<byte> xwmBytes)
    {
        try
        {
            var decoded = XwmaAudio.Decode(xwmBytes.ToArray());
            if (decoded.Pcm16 is null || decoded.Pcm16.Length == 0 || decoded.SampleRate <= 0 || decoded.Channels is < 1 or > 2)
                throw new InvalidDataException($"Native XWMA decode produced invalid PCM ({decoded.Channels}ch {decoded.SampleRate}Hz).");
            return new DecodedNativeAudio(decoded.Pcm16, decoded.SampleRate, decoded.Channels);
        }
        catch (Exception ex) when (ex is RadicleException or ArgumentException)
        {
            throw new InvalidDataException($"Native XWMA decode failed: {ex.Message}", ex);
        }
    }

    private static byte[]? TryReadCachedGfuz(string gamePath, out string? looseOverridePath)
    {
        looseOverridePath = null;
        if (string.IsNullOrWhiteSpace(gamePath))
            return null;
        string rawRoot = AssetCachePaths.Root;
        if (string.IsNullOrWhiteSpace(rawRoot))
            return null;

        string absRoot = ResolveCacheRoot(rawRoot, ProjectSettings.GlobalizePath);
        if (AudioCacheLayout.LooseGfuzPath(absRoot, gamePath) is { } loosePath && File.Exists(loosePath))
        {
            try
            {
                byte[] looseBytes = File.ReadAllBytes(loosePath);
                looseOverridePath = loosePath;
                return looseBytes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                GardenLog.Warn($"[Audio] failed to read loose audio cache for {gamePath}: {e.Message}");
            }
        }

        if (AudioCacheLayout.HasLooseSourceFile(gamePath, GameLoader.DataRoots, GameLoader.GameDataFolder))
            return null;

        if (!IsMountedAudioPackCurrent(absRoot))
            return null;

        if (AudioCacheLayout.VirtualCachePath(rawRoot, gamePath) is { } vfsPath && Godot.FileAccess.FileExists(vfsPath))
        {
            byte[] bytes = Godot.FileAccess.GetFileAsBytes(vfsPath);
            if (bytes is { Length: > 0 })
                return bytes;
            var err = Godot.FileAccess.GetOpenError();
            if (err != Error.Ok)
                GardenLog.Warn($"[Audio] failed to read mounted audio pack entry '{vfsPath}': {err}");
        }

        return null;
    }

    private static bool IsMountedAudioPackCurrent(string absRoot)
    {
        var codec = AudioCacheLayout.ActiveCodec();
        bool hasLoadOrder = GameLoader.HasLoadOrder;
        string memoKey = $"{GameLoader.SessionId}|{(hasLoadOrder ? 1 : 0)}|{(byte)codec}|{absRoot}";
        lock (PackStampGate)
        {
            if (string.Equals(_cachedPackStampKey, memoKey, StringComparison.Ordinal))
                return _cachedPackStampValid;
        }

        bool valid = EvaluateMountedAudioPackStamp(absRoot, codec, hasLoadOrder);
        lock (PackStampGate)
        {
            _cachedPackStampKey = memoKey;
            _cachedPackStampValid = valid;
        }
        return valid;
    }

    private static bool EvaluateMountedAudioPackStamp(string absRoot, AudioCompressionMode codec, bool hasLoadOrder)
    {
        string stampPath = AudioCacheLayout.PackStampPath(absRoot);
        if (!File.Exists(stampPath))
            return !hasLoadOrder;
        try
        {
            string recorded = File.ReadAllText(stampPath).Trim();
            if (!hasLoadOrder)
                return AudioCacheLayout.PackStampMatchesCodec(recorded, codec);
            var existingRoots = GameLoader.DataRoots.Where(Directory.Exists).ToList();
            string expected = AudioCacheLayout.ComputePackStamp(codec, existingRoots, GameLoader.LoadedArchives);
            return string.Equals(recorded, expected, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GardenLog.Warn($"[Audio] failed to read audio pack stamp '{stampPath}': {ex.Message}");
            return false;
        }
    }

    public static string ResolveCacheRoot(string rawRoot, Func<string, string> globalize)
    {
        if (string.IsNullOrWhiteSpace(rawRoot))
            return string.Empty;
        string trimmed = rawRoot.Trim();
        if (trimmed.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
            return globalize(trimmed);
        return trimmed;
    }

    private static string? ResolveFallbackDataDir()
    {
        var dataDir = System.Environment.GetEnvironmentVariable("GE_FO4_DATA");
        if (string.IsNullOrWhiteSpace(dataDir))
            dataDir = ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : null;
        return string.IsNullOrWhiteSpace(dataDir) ? null : dataDir;
    }
}

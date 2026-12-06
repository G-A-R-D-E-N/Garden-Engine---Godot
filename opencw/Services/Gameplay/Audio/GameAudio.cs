using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Godot;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Audio;

public sealed record VoiceClip(AudioStreamWav Stream, LipAnimation? Lip, double Seconds);

internal sealed record LoadedSound(AudioStreamWav Stream, string Path);

public static class GameAudio
{
    internal const int MemoryCapacity = 128;
    internal const int LipCapacity = 512;
    private static readonly BoundedLru<string, LoadedSound?> Memory = new(MemoryCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly BoundedLru<string, LipAnimation?> Lips = new(LipCapacity, StringComparer.OrdinalIgnoreCase);
    internal const int MissingVoiceCapacity = 256;
    private static readonly BoundedLru<string, bool> MissingVoice = new(MissingVoiceCapacity, StringComparer.OrdinalIgnoreCase);
    private static readonly object FallbackGate = new();
    private static AssetResolver? _fallbackArchives;
    private static bool _fallbackResolved;

    public static AudioStreamWav? Load(string gamePath, bool loop) => Fetch(gamePath, loop, false)?.Stream;

    public static VoiceClip? LoadVoice(IEnumerable<string> candidates) => Reading(() => LoadVoiceLocked(candidates));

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
            GD.PushWarning($"[Audio] no voice file found for any of: {string.Join(", ", tried)}");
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
                GD.PushWarning($"[Audio] {gamePath}: {e.Message}");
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
            GD.Print($"[Audio] {name}: no usable lip data ({e.Message}).");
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
                lip = resolved.EndsWith(".fuz", StringComparison.OrdinalIgnoreCase) && GameLoader.Records.ReadArchive(resolved) is { } fuz
                    ? ReadLip(fuz, resolved)
                    : null;
            }
            catch (LockRecursionException) { throw; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                GD.PushWarning($"[Audio] lip {resolved}: {e.Message}");
                return null;
            }
            Lips.Set(session, resolved, lip);
            return lip;
        });

    private static LoadedSound? Build(string gamePath, bool loop, bool quietMiss)
    {
        SoundAsset? asset;
        if (GameLoader.HasLoadOrder)
        {
            ReleaseFallbackArchives();
            asset = GameLoader.Records.ReadSound(gamePath);
        }
        else
        {
            asset = ReadFallbackSound(gamePath);
        }
        if (asset is null)
        {
            if (!quietMiss) GD.PushWarning($"[Audio] {gamePath} not found in the archives.");
            return null;
        }
        var stream = FromPcm(asset.Sound, loop);
        if (stream is null) { GD.PushWarning($"[Audio] {asset.Path} is not a supported PCM sound."); return null; }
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
}

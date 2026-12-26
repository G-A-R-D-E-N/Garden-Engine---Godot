using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.PipBoy.Games;

public readonly record struct SwfRgba(float R, float G, float B, float A);

public readonly record struct SwfSoundAsset(
    ushort SoundId,
    byte Format,
    byte Rate,
    bool Sample16Bit,
    bool Stereo,
    uint SampleCount,
    int TagIndex);

public enum SwfHostSoundAction
{
    Play,
    Stop,
    Pause,
}

public interface ISwfHolotapeAssetResolver
{
    byte[]? ResolveAsset(string path);
}

public interface ISwfHolotapeHost
{
    string? HostCall(string method, IReadOnlyList<string> args);
}

public interface ISwfHolotapeStorage
{
    byte[]? ReadStorage(string key);
    bool WriteStorage(string key, byte[] data);
}

public readonly record struct SwfHostSoundCommand(
    SwfHostSoundAction Action,
    int Handle,
    string EditorId);

public static class SwfHolotapeInput
{
    public const uint KeyBackspace = 8;
    public const uint KeyTab = 9;
    public const uint KeyEnter = 13;
    public const uint KeyShift = 16;
    public const uint KeyControl = 17;
    public const uint KeyEscape = 27;
    public const uint KeySpace = 32;
    public const uint KeyPageUp = 33;
    public const uint KeyPageDown = 34;
    public const uint KeyEnd = 35;
    public const uint KeyHome = 36;
    public const uint KeyLeft = 37;
    public const uint KeyUp = 38;
    public const uint KeyRight = 39;
    public const uint KeyDown = 40;
    public const uint KeyDelete = 46;

    private static readonly IReadOnlyDictionary<MenuInputAction, uint> ActionKeys =
        new Dictionary<MenuInputAction, uint>
        {
            [MenuInputAction.Up] = KeyUp,
            [MenuInputAction.Down] = KeyDown,
            [MenuInputAction.Left] = KeyLeft,
            [MenuInputAction.Right] = KeyRight,
            [MenuInputAction.Accept] = KeyEnter,
            [MenuInputAction.Back] = KeyEscape,
            [MenuInputAction.PageUp] = KeyPageUp,
            [MenuInputAction.PageDown] = KeyPageDown,
            [MenuInputAction.Search] = 'F',
            [MenuInputAction.Sort] = 'S',
            [MenuInputAction.Compare] = 'C',
            [MenuInputAction.Favourite] = 'R',
            [MenuInputAction.TabPrev] = 'Q',
            [MenuInputAction.TabNext] = 'E',
            [MenuInputAction.SwitchView] = 'V',
        };

    private static readonly IReadOnlyDictionary<string, uint> NamedKeys =
        new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["Up"] = KeyUp,
            ["Down"] = KeyDown,
            ["Left"] = KeyLeft,
            ["Right"] = KeyRight,
            ["Enter"] = KeyEnter,
            ["KpEnter"] = KeyEnter,
            ["Return"] = KeyEnter,
            ["Space"] = KeySpace,
            ["Escape"] = KeyEscape,
            ["Tab"] = KeyTab,
            ["Backspace"] = KeyBackspace,
            ["Delete"] = KeyDelete,
            ["Shift"] = KeyShift,
            ["Ctrl"] = KeyControl,
            ["Control"] = KeyControl,
            ["PageUp"] = KeyPageUp,
            ["PageDown"] = KeyPageDown,
            ["Home"] = KeyHome,
            ["End"] = KeyEnd,
        };

    public static uint? FlashKeyForAction(MenuInputAction action) =>
        ActionKeys.TryGetValue(action, out var code) ? code : null;

    public static uint? FlashKeyForName(string? keyName)
    {
        if (string.IsNullOrWhiteSpace(keyName))
            return null;
        var trimmed = keyName.Trim();
        if (NamedKeys.TryGetValue(trimmed, out var named))
            return named;
        if (trimmed.Length == 1)
        {
            var ch = char.ToUpperInvariant(trimmed[0]);
            if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                return ch;
        }
        return null;
    }

    public static bool IsExitKeyName(string? keyName) =>
        string.Equals(keyName?.Trim(), "Escape", StringComparison.OrdinalIgnoreCase);
}

public static class SwfHolotapePaths
{
    public const string DefaultDirectory = @"Programs\";
    public const string InterfaceDirectory = @"Interface\Programs\";

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return string.Empty;
        return raw.Trim('\0', ' ', '\t', '\r', '\n').Replace('/', '\\').TrimStart('\\');
    }

    public static IReadOnlyList<string> CandidatePaths(string? program)
    {
        var normalized = Normalize(program);
        if (normalized.Length == 0)
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(6);

        void Add(string value)
        {
            var clean = value.TrimStart('\\');
            if (clean.Length > 0 && seen.Add(clean))
                result.Add(clean);
        }

        var fileName = FileNameOf(normalized);
        var hasInterfacePrefix = normalized.StartsWith(@"Interface\", StringComparison.OrdinalIgnoreCase);
        var hasProgramsPrefix = normalized.StartsWith(DefaultDirectory, StringComparison.OrdinalIgnoreCase);

        if (hasInterfacePrefix)
        {
            Add(normalized);
            var withoutInterface = normalized.Substring(@"Interface\".Length);
            Add(withoutInterface);
            if (!withoutInterface.StartsWith(DefaultDirectory, StringComparison.OrdinalIgnoreCase))
                Add(DefaultDirectory + withoutInterface);
        }
        else if (hasProgramsPrefix)
        {
            Add(normalized);
            Add(@"Interface\" + normalized);
        }
        else if (normalized.Contains('\\'))
        {
            Add(normalized);
            Add(DefaultDirectory + normalized);
            Add(@"Interface\" + normalized);
            Add(InterfaceDirectory + normalized);
        }
        else
        {
            Add(DefaultDirectory + normalized);
            Add(InterfaceDirectory + normalized);
        }

        if (!string.IsNullOrEmpty(fileName))
        {
            Add(DefaultDirectory + fileName);
            Add(InterfaceDirectory + fileName);
            Add(fileName);
        }

        return result;
    }

    private static string FileNameOf(string path)
    {
        var slash = path.LastIndexOfAny(['\\', '/']);
        return slash < 0 ? path : path.Substring(slash + 1);
    }

    public static string DirectoryOf(string? path)
    {
        var normalized = Normalize(path);
        var slash = normalized.LastIndexOfAny(['\\', '/']);
        return slash < 0 ? DefaultDirectory : normalized.Substring(0, slash + 1);
    }

    public static IReadOnlyList<string> CompanionCandidates(string? requested, string? mainDirectory)
    {
        var normalized = Normalize(requested);
        if (normalized.Length == 0)
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(6);

        void Add(string value)
        {
            var clean = value.TrimStart('\\');
            if (clean.Length > 0 && seen.Add(clean))
                result.Add(clean);
        }

        var dir = Normalize(mainDirectory);
        if (dir.Length > 0 && !dir.EndsWith('\\'))
            dir += '\\';

        if (dir.Length > 0)
            Add(dir + normalized);
        Add(normalized);
        Add(DefaultDirectory + normalized);
        Add(InterfaceDirectory + normalized);

        var fileName = FileNameOf(normalized);
        if (!string.IsNullOrEmpty(fileName))
        {
            if (dir.Length > 0)
                Add(dir + fileName);
            Add(DefaultDirectory + fileName);
            Add(InterfaceDirectory + fileName);
            Add(fileName);
        }

        return result;
    }
}

public sealed class SwfHolotapeSession : IDisposable
{
    private const double DefaultStageWidth = 826.0;
    private const double DefaultStageHeight = 700.0;
    private const double DefaultFrameRate = 30.0;
    private const double MaxAdvanceStepSeconds = 0.1;
    private const ushort DefineSoundTagCode = 14;

    private readonly Runtime _runtime;
    private readonly RuntimeMovie _movie;
    private readonly Dictionary<ushort, RuntimeArtShape> _shapes = new();
    private readonly Dictionary<ushort, RuntimeArtBitmap> _bitmaps = new();
    private readonly Dictionary<ushort, RuntimeArtFont> _fonts = new();
    private readonly Dictionary<ushort, SwfSoundAsset> _sounds = new();
    private readonly List<RuntimeSoundEvent> _pendingSounds = new();
    private readonly List<SwfHostSoundCommand> _pendingHostSounds = new();
    private readonly Dictionary<int, string> _registeredSoundIds = new();
    private readonly List<byte[]> _queuedCompanionSwfs = new();
    private readonly HashSet<int> _seenCompanionHashes = new();
    private readonly Dictionary<string, bool> _entryVisibility = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _entryAlpha = new(StringComparer.Ordinal);

    private RuntimeFrameSnapshot? _snapshot;
    private double _timeMs;
    private int _nextSoundHandle = 1;
    private bool _disposed;

    private readonly ISwfHolotapeHost? _externalHost;

    private SwfHolotapeSession(
        string programPath,
        double stageWidth,
        double stageHeight,
        double frameRate,
        Runtime runtime,
        RuntimeMovie movie,
        List<byte[]> queuedCompanionSwfs,
        Dictionary<ushort, SwfSoundAsset> sounds,
        ISwfHolotapeHost? externalHost)
    {
        ProgramPath = programPath;
        StageWidth = stageWidth > 0.0 ? stageWidth : DefaultStageWidth;
        StageHeight = stageHeight > 0.0 ? stageHeight : DefaultStageHeight;
        FrameRate = frameRate > 0.0 ? frameRate : DefaultFrameRate;
        _runtime = runtime;
        _movie = movie;
        _sounds = sounds;
        _queuedCompanionSwfs = queuedCompanionSwfs;
        _externalHost = externalHost;

        MergeArt(_movie.OpenArt());
        DrainQueuedCompanionArt();
        CaptureSnapshot();
    }

    public string ProgramPath { get; }

    public double StageWidth { get; }

    public double StageHeight { get; }

    public double FrameRate { get; }

    public int ArtRevision { get; private set; }

    public bool IsDisposed => _disposed;

    public RuntimeFrameSnapshot? CurrentSnapshot => _snapshot;

    public string? FrameError => _disposed ? null : _movie.FrameError;

    public RuntimeRootState? RootState => _disposed ? null : _movie.RootState;

    public IReadOnlyDictionary<ushort, RuntimeArtShape> Shapes => _shapes;

    public IReadOnlyDictionary<ushort, RuntimeArtBitmap> Bitmaps => _bitmaps;

    public IReadOnlyDictionary<ushort, RuntimeArtFont> Fonts => _fonts;

    public IReadOnlyDictionary<ushort, SwfSoundAsset> Sounds => _sounds;

    public double TimeMs => _timeMs;

    public static SwfHolotapeSession Open(
        ReadOnlySpan<byte> swfBytes,
        string programPath = "",
        ISwfHolotapeAssetResolver? assetResolver = null,
        string? movieDirectory = null,
        bool bgsHost = true,
        ISwfHolotapeHost? host = null,
        ISwfHolotapeStorage? storage = null)
    {
        if (swfBytes.IsEmpty)
            throw new ArgumentException("SWF bytes cannot be empty.", nameof(swfBytes));

        double stageWidth = DefaultStageWidth;
        double stageHeight = DefaultStageHeight;
        double frameRate = DefaultFrameRate;
        var sounds = new Dictionary<ushort, SwfSoundAsset>();

        using (var file = SwfFile.FromBytes(swfBytes))
        {
            var layout = file.Layout();
            if (layout.Stage.Width > 0.0)
                stageWidth = layout.Stage.Width;
            if (layout.Stage.Height > 0.0)
                stageHeight = layout.Stage.Height;
            if (layout.FrameRate > 0.0)
                frameRate = layout.FrameRate;
            ReadSoundMetadata(file, sounds);
        }

        var mainDir = string.IsNullOrWhiteSpace(movieDirectory)
            ? SwfHolotapePaths.DirectoryOf(programPath)
            : movieDirectory;
        var queuedCompanions = new List<byte[]>();

        SwfHolotapeSession? created = null;
        var callbacks = new RuntimeCallbacks
        {
            ResolveAsset = requested =>
            {
                if (assetResolver is null)
                    return null;
                foreach (var candidate in SwfHolotapePaths.CompanionCandidates(requested, mainDir))
                {
                    var bytes = assetResolver.ResolveAsset(candidate);
                    if (bytes is null || bytes.Length == 0)
                        continue;
                    if (candidate.EndsWith(".swf", StringComparison.OrdinalIgnoreCase))
                        queuedCompanions.Add(bytes);
                    return bytes;
                }
                return null;
            },
            HostCall = (method, args) => created is not null
                ? created.HandleHostCall(method, args)
                : host?.HostCall(method, args),
            ReadStorage = storage is null ? null : storage.ReadStorage,
            WriteStorage = storage is null ? null : storage.WriteStorage,
        };

        var runtime = Runtime.Open(callbacks);
        try
        {
            var movie = runtime.OpenMovie(swfBytes, bgsHost);
            created = new SwfHolotapeSession(
                programPath,
                stageWidth,
                stageHeight,
                frameRate,
                runtime,
                movie,
                queuedCompanions,
                sounds,
                host);
            return created;
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    public RuntimeFrameSnapshot? Advance(double dtSeconds)
    {
        if (_disposed)
            return null;
        var clamped = double.IsFinite(dtSeconds) && dtSeconds > 0.0
            ? Math.Min(dtSeconds, MaxAdvanceStepSeconds)
            : 0.0;
        if (clamped > 0.0)
        {
            _movie.Advance(clamped);
            _timeMs += clamped * 1000.0;
        }
        DrainQueuedCompanionArt();
        return CaptureSnapshot();
    }

    public RuntimeFrameSnapshot? RefreshSnapshot()
    {
        if (_disposed)
            return null;
        DrainQueuedCompanionArt();
        return CaptureSnapshot();
    }

    public void SendKeyDown(uint keyCode) => SendInput(RuntimeInputKind.KeyDown, 0.0, 0.0, 0, keyCode, 0);

    public void SendKeyUp(uint keyCode) => SendInput(RuntimeInputKind.KeyUp, 0.0, 0.0, 0, keyCode, 0);

    public void SendChar(uint charCode) => SendInput(RuntimeInputKind.Char, 0.0, 0.0, 0, charCode, 0);

    public void SendMouseMove(double x, double y) => SendInput(RuntimeInputKind.MouseMove, x, y, 0, 0, 0);

    public void SendMouseDown(double x, double y, int button = 0) => SendInput(RuntimeInputKind.MouseDown, x, y, button, 0, 0);

    public void SendMouseUp(double x, double y, int button = 0) => SendInput(RuntimeInputKind.MouseUp, x, y, button, 0, 0);

    public void SendWheel(double x, double y, int delta) => SendInput(RuntimeInputKind.Wheel, x, y, 0, 0, delta);

    public bool SendAction(MenuInputAction action, bool release = true)
    {
        if (_disposed)
            return false;
        if (SwfHolotapeInput.FlashKeyForAction(action) is not { } keyCode)
            return false;
        SendKeyDown(keyCode);
        if (release)
            SendKeyUp(keyCode);
        return true;
    }

    public RuntimeArtShape? GetDrawnShape(int entryIndex) =>
        _disposed || _snapshot is null || entryIndex < 0 || entryIndex >= _snapshot.Entries.Count
            ? null
            : _movie.DrawnShape(entryIndex);

    public bool TryGetShape(uint characterId, out RuntimeArtShape shape)
    {
        if (characterId <= ushort.MaxValue && _shapes.TryGetValue((ushort)characterId, out var found))
        {
            shape = found;
            return true;
        }
        shape = null!;
        return false;
    }

    public bool TryGetBitmap(uint characterId, out RuntimeArtBitmap bitmap)
    {
        if (characterId <= ushort.MaxValue && _bitmaps.TryGetValue((ushort)characterId, out var found))
        {
            bitmap = found;
            return true;
        }
        bitmap = null!;
        return false;
    }

    public bool TryGetFont(ushort fontId, out RuntimeArtFont font) => _fonts.TryGetValue(fontId, out font!);

    public bool TryGetSound(ushort soundId, out SwfSoundAsset sound) => _sounds.TryGetValue(soundId, out sound);

    public IReadOnlyList<RuntimeSoundEvent> DrainSounds()
    {
        if (_pendingSounds.Count == 0)
            return Array.Empty<RuntimeSoundEvent>();
        var copy = _pendingSounds.ToArray();
        _pendingSounds.Clear();
        return copy;
    }

    public IReadOnlyList<SwfHostSoundCommand> DrainHostSounds()
    {
        if (_pendingHostSounds.Count == 0)
            return Array.Empty<SwfHostSoundCommand>();
        var copy = _pendingHostSounds.ToArray();
        _pendingHostSounds.Clear();
        return copy;
    }

    public string? HandleHostCall(string method, IReadOnlyList<string> args)
    {
        if (string.Equals(method, "bgs.registerSound", StringComparison.Ordinal) && args.Count >= 1 && !string.IsNullOrWhiteSpace(args[0]))
        {
            var handle = _nextSoundHandle++;
            _registeredSoundIds[handle] = args[0].Trim();
            return handle.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (string.Equals(method, "bgs.playSound", StringComparison.Ordinal) && args.Count >= 1 && !string.IsNullOrWhiteSpace(args[0]))
        {
            _pendingHostSounds.Add(new SwfHostSoundCommand(SwfHostSoundAction.Play, 0, args[0].Trim()));
            return "true";
        }
        if (string.Equals(method, "bgs.playRegisteredSound", StringComparison.Ordinal) && args.Count >= 1 && int.TryParse(args[0], out var playHandle) && _registeredSoundIds.TryGetValue(playHandle, out var playEditorId))
        {
            _pendingHostSounds.Add(new SwfHostSoundCommand(SwfHostSoundAction.Play, playHandle, playEditorId));
            return "true";
        }
        if (string.Equals(method, "bgs.stopRegisteredSound", StringComparison.Ordinal) && args.Count >= 1 && int.TryParse(args[0], out var stopHandle) && _registeredSoundIds.TryGetValue(stopHandle, out var stopEditorId))
        {
            _pendingHostSounds.Add(new SwfHostSoundCommand(SwfHostSoundAction.Stop, stopHandle, stopEditorId));
            return "true";
        }
        if (string.Equals(method, "bgs.pauseRegisteredSound", StringComparison.Ordinal) && args.Count >= 1 && int.TryParse(args[0], out var pauseHandle) && _registeredSoundIds.TryGetValue(pauseHandle, out var pauseEditorId))
        {
            _pendingHostSounds.Add(new SwfHostSoundCommand(SwfHostSoundAction.Pause, pauseHandle, pauseEditorId));
            return "true";
        }
        return _externalHost?.HostCall(method, args);
    }

    public bool IsEntryVisible(int index, out double effectiveAlpha)
    {
        effectiveAlpha = 0.0;
        if (_snapshot is null || index < 0 || index >= _snapshot.Entries.Count)
            return false;
        var entry = _snapshot.Entries[index];
        if (!entry.Visible)
            return false;
        var alpha = entry.Alpha;
        var path = entry.Path;
        if (!string.IsNullOrEmpty(path))
        {
            var slash = path.LastIndexOf('/');
            while (slash > 0)
            {
                var parent = path.Substring(0, slash);
                if (_entryVisibility.TryGetValue(parent, out var parentVisible) && !parentVisible)
                    return false;
                if (_entryAlpha.TryGetValue(parent, out var parentAlpha))
                    alpha *= parentAlpha;
                slash = parent.LastIndexOf('/');
            }
        }
        if (entry.Colour.Length >= 4)
            alpha *= entry.Colour[3];
        if (alpha <= 0.001)
            return false;
        effectiveAlpha = Math.Clamp(alpha, 0.0, 1.0);
        return true;
    }

    public static SwfRgba ApplyColorTransform(uint argb, double[]? colour, double alphaScale, bool hasExplicitAlpha)
    {
        var baseA = hasExplicitAlpha ? ((argb >> 24) & 0xFF) / 255.0 : 1.0;
        var baseR = ((argb >> 16) & 0xFF) / 255.0;
        var baseG = ((argb >> 8) & 0xFF) / 255.0;
        var baseB = (argb & 0xFF) / 255.0;

        if (colour is not null && colour.Length >= 8)
        {
            baseR = baseR * colour[0] + colour[4] / 255.0;
            baseG = baseG * colour[1] + colour[5] / 255.0;
            baseB = baseB * colour[2] + colour[6] / 255.0;
            baseA = baseA + colour[7] / 255.0;
        }

        baseA *= alphaScale;
        return new SwfRgba(
            (float)Math.Clamp(baseR, 0.0, 1.0),
            (float)Math.Clamp(baseG, 0.0, 1.0),
            (float)Math.Clamp(baseB, 0.0, 1.0),
            (float)Math.Clamp(baseA, 0.0, 1.0));
    }

    public static bool ComputeEffectiveVisibility(
        IReadOnlyList<RuntimeSnapshotEntry> entries,
        int index,
        out double effectiveAlpha)
    {
        effectiveAlpha = 0.0;
        if (index < 0 || index >= entries.Count)
            return false;
        var entry = entries[index];
        if (!entry.Visible)
            return false;

        var alpha = entry.Alpha;
        var path = entry.Path;
        if (!string.IsNullOrEmpty(path))
        {
            for (var i = 0; i < entries.Count; i++)
            {
                if (i == index)
                    continue;
                var candidate = entries[i];
                if (string.IsNullOrEmpty(candidate.Path) || candidate.Path.Length >= path.Length)
                    continue;
                if (!path.StartsWith(candidate.Path, StringComparison.Ordinal) || path[candidate.Path.Length] != '/')
                    continue;
                if (!candidate.Visible)
                    return false;
                alpha *= candidate.Alpha;
            }
        }
        if (entry.Colour.Length >= 4)
            alpha *= entry.Colour[3];
        if (alpha <= 0.001)
            return false;
        effectiveAlpha = Math.Clamp(alpha, 0.0, 1.0);
        return true;
    }

    private void SendInput(RuntimeInputKind kind, double x, double y, int button, uint keyCode, int delta)
    {
        if (_disposed)
            return;
        _movie.Input(new RuntimeInput(_timeMs, kind, x, y, button, keyCode, delta));
        _timeMs += 0.001;
    }

    private RuntimeFrameSnapshot CaptureSnapshot()
    {
        var snapshot = _movie.Snapshot();
        _snapshot = snapshot;
        _entryVisibility.Clear();
        _entryAlpha.Clear();
        for (var i = 0; i < snapshot.Entries.Count; i++)
        {
            var entry = snapshot.Entries[i];
            if (!string.IsNullOrEmpty(entry.Path))
            {
                _entryVisibility[entry.Path] = entry.Visible;
                _entryAlpha[entry.Path] = entry.Alpha;
            }
        }
        if (snapshot.Sounds.Count > 0)
            _pendingSounds.AddRange(snapshot.Sounds);
        return snapshot;
    }

    private void DrainQueuedCompanionArt()
    {
        if (_queuedCompanionSwfs.Count == 0)
            return;
        var pending = _queuedCompanionSwfs.ToArray();
        _queuedCompanionSwfs.Clear();
        var mergedAny = false;
        foreach (var bytes in pending)
        {
            var hash = ComputeBytesKey(bytes);
            if (!_seenCompanionHashes.Add(hash))
                continue;
            try
            {
                using (var companionFile = SwfFile.FromBytes(bytes))
                    ReadSoundMetadata(companionFile, _sounds);
                using var companionRuntime = Runtime.Open();
                using var companionMovie = companionRuntime.OpenMovie(bytes, bgsHost: false);
                MergeArt(companionMovie.OpenArt());
                mergedAny = true;
            }
            catch (Exception)
            {
                // Companion SWFs may be font/tutorial assets with unsupported host calls; ignore art extraction failure.
            }
        }
        if (mergedAny)
            ArtRevision++;
    }

    private void MergeArt(RuntimeArt art)
    {
        foreach (var shape in art.Shapes)
            _shapes.TryAdd(shape.CharacterId, shape);
        foreach (var bitmap in art.Bitmaps)
            _bitmaps.TryAdd(bitmap.CharacterId, bitmap);
        foreach (var font in art.Fonts)
            _fonts.TryAdd(font.FontId, font);
    }

    private static void ReadSoundMetadata(SwfFile file, Dictionary<ushort, SwfSoundAsset> target)
    {
        foreach (var tag in file.Tags)
        {
            if (tag.Code != DefineSoundTagCode)
                continue;
            try
            {
                var record = file.Sound(tag.Index);
                target.TryAdd(record.SoundId, new SwfSoundAsset(
                    record.SoundId,
                    record.Format,
                    record.Rate,
                    record.Sample16Bit,
                    record.Stereo,
                    record.SampleCount,
                    tag.Index));
            }
            catch (Exception)
            {
                // Skip unreadable sound tags without blocking movie playback.
            }
        }
    }

    private static int ComputeBytesKey(byte[] bytes)
    {
        unchecked
        {
            var hash = 2166136261u;
            var step = Math.Max(1, bytes.Length / 256);
            for (var i = 0; i < bytes.Length; i += step)
                hash = (hash ^ bytes[i]) * 16777619u;
            hash = (hash ^ (uint)bytes.Length) * 16777619u;
            return (int)hash;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _snapshot = null;
        _pendingSounds.Clear();
        _pendingHostSounds.Clear();
        _registeredSoundIds.Clear();
        _queuedCompanionSwfs.Clear();
        _entryVisibility.Clear();
        _entryAlpha.Clear();
        _movie.Dispose();
        _runtime.Dispose();
    }
}

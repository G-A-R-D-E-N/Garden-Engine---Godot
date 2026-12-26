using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Swf;
using GD = Godot.GD;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public static class SwfMovieSource
{
    private const string InterfaceArchiveLabel = "Interface archive";

    internal static string? DataDir()
    {
        var data = Environment.GetEnvironmentVariable("FO4_DATA_DIR");
        if (string.IsNullOrWhiteSpace(data))
            data = ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : null;
        return data;
    }

    private static bool IsInterfaceArchive(string path) =>
        Path.GetFileName(path).EndsWith("Interface.ba2", StringComparison.OrdinalIgnoreCase);

    private static bool HasActiveLoadOrderFor(string? data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return false;
        using var scope = new RecordReadScope();
        if (!PlayRecordAccess.HasRecords || GameLoader.LoadedArchives.Count == 0)
            return false;
        var full = Path.GetFullPath(data);
        return GameLoader.DataRoots.Any(root => string.Equals(Path.GetFullPath(root), full, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> ResolveArchives(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || !Directory.Exists(data))
            return Array.Empty<string>();
        using (new RecordReadScope())
        {
            if (PlayRecordAccess.HasRecords && GameLoader.LoadedArchives.Count > 0)
            {
                var full = Path.GetFullPath(data);
                if (GameLoader.DataRoots.Any(root => string.Equals(Path.GetFullPath(root), full, StringComparison.OrdinalIgnoreCase)))
                    return GameLoader.LoadedArchives.ToArray();
            }
        }
        var plugins = GameLoader.VanillaLoadOrder(data);
        if (plugins.Count == 0)
            plugins = GameLoader.ImplicitMasters.ToList();
        try
        {
            return GameLoader.ArchiveOrder(new[] { data }, plugins);
        }
        catch (Exception ex)
        {
            DebugLog.Exception("SwfMovieSource.ResolveArchives:" + data, ex);
            return Array.Empty<string>();
        }
    }

    // Constraint: bytes are read from the user's own install at run time through the load-order archive list and stay in memory; nothing is written or committed.
    private static string? SwfArchivePath(string? data = null)
    {
        var archives = ResolveArchives(data ?? DataDir());
        return archives.LastOrDefault(IsInterfaceArchive);
    }

    private static readonly HashSet<string> Reported = new();
    private static bool _bannerShown;

    public static string? ArchiveProblem() => ArchiveProblem(DataDir());

    internal static string? ArchiveProblem(string? data)
    {
        const string effect = " Menus and HUD parts that need it will not be drawn.";
        if (data is null)
            return $"{InterfaceArchiveLabel} was not found because no Fallout 4 Data folder is set." + effect;
        var path = SwfArchivePath(data);
        if (path is null || !File.Exists(path))
            return $"{InterfaceArchiveLabel} is missing from {data}." + effect;
        var name = Path.GetFileName(path);
        try
        {
            using var assets = Radicle.Interop.AssetResolver.OpenRoots(Array.Empty<string>(), new[] { path });
            return assets.ArchiveCount > 0 ? null : $"{name} in {data} could not be read." + effect;
        }
        catch (Exception e)
        {
            return $"{name} in {data} could not be read ({e.Message})." + effect;
        }
    }

    internal static bool FirstReport(string what) => Reported.Add(what);

    internal static void ForgetReports()
    {
        Reported.Clear();
        _bannerShown = false;
    }

    public static void ReportArtFailure(Godot.Node from, string? art = null)
    {
        if (!FirstReport("asked " + art))
            return;
        var text = art is null ? ArchiveProblem()
            : Has(art) ? $"{art} could not be drawn."
            : ArchiveProblem() ?? $"{art} was not found in the interface archive.";
        if (text is null || !FirstReport(text))
            return;
        GD.PushError("[UI] " + text);
        if (_bannerShown)
            return;
        _bannerShown = true;
        LimitedModeBanner.ShowNotice(from.GetTree(), text);
    }

    public static bool Has(string entry) => LooseMod(entry, out _) is not null || ArchiveBytes(entry) is not null;

    public static string Stamp()
    {
        var archives = ResolveArchives(DataDir());
        if (archives.Count == 0)
            return "0";
        var primary = archives.LastOrDefault(IsInterfaceArchive) ?? archives[^1];
        var (size, ticks) = PluginStamp.Of(new FileInfo(primary));
        var primaryStamp = size.ToString("x") + ticks.ToString("x");
        if (archives.Count == 1)
            return primaryStamp;
        var sb = new System.Text.StringBuilder();
        foreach (var path in archives)
        {
            var (itemSize, itemTicks) = PluginStamp.Of(new FileInfo(path));
            sb.Append(Path.GetFileName(path).ToLowerInvariant()).Append('|').Append(itemSize).Append('|').Append(itemTicks).Append('\n');
        }
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return primaryStamp + "-" + Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static IEnumerable<SwfTemplate> Templates(string entry) =>
        entry == HudArt.Movie ? HudArt.Templates()
        : entry == DialogueArt.Movie ? DialogueArt.Templates()
        : entry == FavoritesArt.Movie ? FavoritesArt.Templates()
        : entry == ContainerArt.Movie || entry == BarterArt.Movie || entry == PipboyInvArt.Movie || entry == ExamineArt.Movie ? ItemCardArt.Templates()
        : entry == PipboyArt.ShellMovie ? PipboyShell.Templates()
        : entry == PipboyPages.DataMovie ? PipboyDataArt.Templates()
        : entry == MessageBoxArt.Movie ? MessageBoxArt.Templates()
        : entry == VatsArt.Movie ? VatsArt.Templates()
        : entry == WorkshopArt.Movie ? WorkshopArt.Templates()
        : entry == LooksMenuArt.Movie ? LooksMenuArt.Templates()
        : entry == PipboyMapArt.Movie ? PipboyMapArt.Templates()
        : Array.Empty<SwfTemplate>();

    public static SwfStage? OpenStage(string entry) => Decode(entry, new StageDecoder(entry, 0));

    public static SwfStage? OpenStage(string entry, int frame) => Decode(entry, new StageDecoder(entry, frame));

    public static T? Decode<T>(string entry, ISwfDecoder<T> decoder) where T : class
    {
        var value = Decode(entry, decoder, out var warning);
        if (warning is not null)
            GD.PushWarning(warning);
        return value;
    }

    public static T? Decode<T>(string entry, ISwfDecoder<T> decoder, out string? warning) where T : class
    {
        if (LooseMod(entry, out warning) is { } loose)
        {
            try
            {
                if (decoder.Decode(loose.Bytes) is { } decoded)
                    return decoded;
                warning = $"Mod SWF {loose.Path} decoded to an empty movie; using the vanilla {entry} from the interface archive.";
            }
            catch (Exception e)
            {
                warning = $"Mod SWF {loose.Path} failed to decode ({e.GetType().Name}: {e.Message}); using the vanilla {entry} from the interface archive.";
            }
        }
        return ArchiveBytes(entry) is { } bytes ? decoder.Decode(bytes) : null;
    }

    public static byte[]? OpenBytes(string entry)
    {
        var mod = LooseMod(entry, out var warning);
        if (warning is not null)
            GD.PushWarning(warning);
        return mod?.Bytes ?? ArchiveBytes(entry);
    }

    public static string LooseKey(params string[] entries)
    {
        if (DataDir() is not { } data || !Directory.Exists(data))
            return "";
        using var assets = Radicle.Interop.AssetResolver.OpenRoots(new[] { data }, Array.Empty<string>());
        return SwfConversionCache.LooseKey(entries.Select(assets.LocateLoose).OfType<Radicle.Interop.LooseAsset>().Select(l => (l.HostPath, l.Size, l.ModifiedUtc)));
    }

    private static (string Path, byte[] Bytes)? LooseMod(string entry, out string? warning)
    {
        warning = null;
        if (DataDir() is not { } data || !Directory.Exists(data))
            return null;
        try
        {
            using var assets = Radicle.Interop.AssetResolver.OpenRoots(new[] { data }, Array.Empty<string>());
            return assets.LocateLoose(entry) is { } loose && assets.Read(entry) is { } bytes ? (loose.HostPath, bytes) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning = $"loose {entry} unreadable ({e.Message}); using the vanilla archive copy";
            return null;
        }
    }

    private const string EnglishTranslations = "Interface/Translate_en.txt";
    private static readonly object TranslationsGate = new();
    private static string? _translationsKey;
    private static SwfTranslations? _translationsCache;

    private static byte[]? ArchiveBytes(string entry)
    {
        var data = DataDir();
        if (HasActiveLoadOrderFor(data))
        {
            using var scope = new RecordReadScope();
            if (PlayRecordAccess.HasRecords)
            {
                // Read directly from loaded archives in reverse priority order so a broken loose mod SWF
                // still falls back to the archive copy instead of re-reading the loose file.
                var loaded = GameLoader.RadicleArchives;
                for (var i = loaded.ArchiveCount - 1; i >= 0; i--)
                {
                    var archive = loaded.Archive(i);
                    if (archive.Find(entry) is { } index)
                        return archive.Extract(index);
                }
                return null;
            }
        }
        var archives = ResolveArchives(data);
        if (archives.Count == 0)
            return null;
        var interfaceArchives = archives.Where(IsInterfaceArchive).ToArray();
        if (interfaceArchives.Length > 0)
        {
            using var uiAssets = Radicle.Interop.AssetResolver.OpenRoots(Array.Empty<string>(), interfaceArchives);
            if (uiAssets.Read(entry) is { } uiBytes)
                return uiBytes;
        }
        var remaining = interfaceArchives.Length == 0 ? archives : archives.Where(a => !IsInterfaceArchive(a)).ToArray();
        if (remaining.Count == 0)
            return null;
        using var assets = Radicle.Interop.AssetResolver.OpenRoots(Array.Empty<string>(), remaining);
        return assets.Read(entry);
    }

    private sealed class StageDecoder(string entry, int frame) : ISwfDecoder<SwfStage>
    {
        public SwfStage Decode(byte[] bytes)
        {
            var options = SwfMovieReadOptions.For(entry);
            if (frame > 0)
                options = options with { Frame = frame };
            var stage = SwfStage.Read(bytes, options);
            foreach (var warning in stage.Warnings)
                GD.PushWarning($"SWF read {entry}: {warning}");
            return stage;
        }
    }

    public static SwfTranslations Translations()
    {
        var entry = SwfTranslations.Entry;
        try
        {
            var key = $"{DataDir() ?? ""}|{Stamp()}|{entry}|{LooseKey(entry, EnglishTranslations)}";
            lock (TranslationsGate)
            {
                if (_translationsCache is not null && string.Equals(_translationsKey, key, StringComparison.Ordinal))
                    return _translationsCache;
            }
            var parsed = (OpenBytes(entry) ?? OpenBytes(EnglishTranslations)) is { } bytes ? SwfTranslations.Parse(bytes) : SwfTranslations.Empty;
            lock (TranslationsGate)
            {
                _translationsKey = key;
                _translationsCache = parsed;
            }
            return parsed;
        }
        catch (Exception e)
        {
            GD.PushWarning($"{entry} unreadable ({e.GetType().Name}: {e.Message}); $ keys are shown cleaned.");
            return SwfTranslations.Empty;
        }
    }
}

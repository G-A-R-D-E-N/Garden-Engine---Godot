using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Swf;
using Radicle.Interop;
using GD = Godot.GD;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public static class SwfMovieSource
{
    public const string InterfaceArchive = "Fallout4 - Interface.ba2";

    internal static string? DataDir()
    {
        var data = Environment.GetEnvironmentVariable("GE_FO4_DATA");
        if (string.IsNullOrWhiteSpace(data))
            data = ToolPaths.Fallout4Root() is { } root ? Path.Combine(root, "Data") : null;
        return data;
    }

    // Constraint: bytes are read from the user's own install at run time and stay in memory; nothing is written or committed.
    private static string? SwfArchivePath()
    {
        var path = DataDir() is { } data ? Path.Combine(data, InterfaceArchive) : null;
        return path is not null && File.Exists(path) ? path : null;
    }

    private static readonly HashSet<string> Reported = new();
    private static bool _bannerShown;

    public static string? ArchiveProblem() => ArchiveProblem(DataDir());

    internal static string? ArchiveProblem(string? data)
    {
        const string effect = " Menus and HUD parts that need it will not be drawn.";
        if (data is null)
            return $"{InterfaceArchive} was not found because no Fallout 4 Data folder is set." + effect;
        var path = Path.Combine(data, InterfaceArchive);
        if (!File.Exists(path))
            return $"{InterfaceArchive} is missing from {data}." + effect;
        try
        {
            using var assets = AssetResolver.OpenRoots(Array.Empty<string>(), new[] { path });
            return assets.ArchiveCount > 0 ? null : $"{InterfaceArchive} in {data} could not be read." + effect;
        }
        catch (Exception e)
        {
            return $"{InterfaceArchive} in {data} could not be read ({e.Message})." + effect;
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
            : ArchiveProblem() ?? $"{art} was not found in {InterfaceArchive}.";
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
        if (SwfArchivePath() is not { } p)
            return "0";
        var (size, ticks) = PluginStamp.Of(new FileInfo(p));
        return size.ToString("x") + ticks.ToString("x");
    }

    public static IEnumerable<SwfTemplate> Templates(string entry) =>
        entry == HudArt.Movie ? HudArt.Templates()
        : entry == DialogueArt.Movie ? DialogueArt.Templates()
        : entry == FavoritesArt.Movie ? FavoritesArt.Templates()
        : entry == ContainerArt.Movie || entry == BarterArt.Movie || entry == PipboyInvArt.Movie ? ItemCardArt.Templates()
        : entry == PipboyArt.ShellMovie ? PipboyShell.Templates()
        : entry == MessageBoxArt.Movie ? MessageBoxArt.Templates()
        : entry == VatsArt.Movie ? VatsArt.Templates()
        : entry == WorkshopArt.Movie ? WorkshopArt.Templates()
        : entry == LooksMenuArt.Movie ? LooksMenuArt.Templates()
        : entry == PipboyMapArt.Movie ? PipboyMapArt.Templates()
        : Array.Empty<SwfTemplate>();

    public static SwfStage? OpenStage(string entry) => Decode(entry, new StageDecoder(entry));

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
        using var assets = AssetResolver.OpenRoots(new[] { data }, Array.Empty<string>());
        return SwfConversionCache.LooseKey(entries.Select(assets.LocateLoose).OfType<LooseAsset>().Select(l => (l.HostPath, l.Size, l.ModifiedUtc)));
    }

    private static (string Path, byte[] Bytes)? LooseMod(string entry, out string? warning)
    {
        warning = null;
        if (DataDir() is not { } data || !Directory.Exists(data))
            return null;
        try
        {
            using var assets = AssetResolver.OpenRoots(new[] { data }, Array.Empty<string>());
            return assets.LocateLoose(entry) is { } loose && assets.Read(entry) is { } bytes ? (loose.HostPath, bytes) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning = $"loose {entry} unreadable ({e.Message}); using the vanilla archive copy";
            return null;
        }
    }

    private static byte[]? ArchiveBytes(string entry)
    {
        if (SwfArchivePath() is not { } archivePath)
            return null;
        using var assets = AssetResolver.OpenRoots(Array.Empty<string>(), new[] { archivePath });
        return assets.Read(entry);
    }

    private sealed class StageDecoder(string entry) : ISwfDecoder<SwfStage>
    {
        public SwfStage Decode(byte[] bytes)
        {
            var stage = SwfStage.Read(bytes, SwfMovieReadOptions.For(entry));
            foreach (var warning in stage.Warnings)
                GD.PushWarning($"SWF read {entry}: {warning}");
            return stage;
        }
    }

    public static SwfTranslations Translations()
    {
        try
        {
            return OpenBytes(SwfTranslations.Entry) is { } bytes ? SwfTranslations.Parse(bytes) : SwfTranslations.Empty;
        }
        catch (Exception e)
        {
            GD.PushWarning($"{SwfTranslations.Entry} unreadable ({e.GetType().Name}: {e.Message}); $ keys are shown cleaned.");
            return SwfTranslations.Empty;
        }
    }
}

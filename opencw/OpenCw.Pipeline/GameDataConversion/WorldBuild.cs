using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenCommonwealth.Services.GameDataConversion;

public delegate int WorldBuildScene(string scene, IReadOnlyList<string> args, Action<string> onLine);

public static class WorldBuild
{
    public const string CellScene = "res://scenes/pipeline/cell_compiler_main.tscn";
    public const string ConvertScene = "res://scenes/pipeline/convert_main.tscn";
    public const string WorldspaceScene = "res://scenes/pipeline/worldspace_compiler_main.tscn";
    public const string SanctuaryWorldspace = "SanctuaryHillsWorld";
    public const string SanctuaryCenter = "-20,22";
    public const string SanctuaryRadius = "2";
    public const string SteamAppId = "377160";
    public const string Usage = "Pass one command first: build-worldspace, build-prewar-sanctuary, build-prewar-sanctuary-lod or stage-menu-art.";

    private static readonly (string Source, string Staged)[] MenuArt = [("logo.png", "logo.png"), ("library_hero.jpg", "background.jpg")];
    private static readonly Regex WorldspaceSanitizeRegex = new(@"[^\w.-]", RegexOptions.Compiled);
    private static readonly Regex MissingListRegex = new("listed in (.+?" + Regex.Escape(MissingModelsFile) + ");", RegexOptions.Compiled);

    public sealed class Options
    {
        public string Worldspace = "", Center = "", Radius = "", Steam = "";
        public bool NoPersistent, Force, ForceMeshes, Water, Hlod;
        public int Threads = 6;
        public string? Error;
    }

    public static Options Parse(IReadOnlyList<string> raw, params string[] allowed)
    {
        var o = new Options();
        for (var i = 1; i < raw.Count && o.Error == null; i++)
        {
            var flag = raw[i];
            if (Array.IndexOf(allowed, flag) < 0)
            {
                o.Error = $"Unknown argument '{flag}'; this command takes: {string.Join(", ", allowed)}.";
                break;
            }
            string Next()
            {
                if (i + 1 < raw.Count) return raw[++i];
                o.Error = $"{flag} is missing its value.";
                return "";
            }
            switch (flag)
            {
                case "--worldspace": o.Worldspace = Next(); break;
                case "--center": o.Center = Next(); break;
                case "--radius": o.Radius = Next(); break;
                case "--steam": o.Steam = Next(); break;
                case "--no-persistent": o.NoPersistent = true; break;
                case "--force": o.Force = true; break;
                case "--force-meshes": o.ForceMeshes = true; break;
                case "--water": o.Water = true; break;
                case "--hlod": o.Hlod = true; break;
                case "--threads":
                    if (int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var threads) && threads > 0) o.Threads = threads;
                    else o.Error ??= "--threads needs a whole number above zero.";
                    break;
            }
        }
        return o;
    }

    public static int Run(IReadOnlyList<string> raw, WorldBuildScene run, Action<string> say, string menuArtDir, IEnumerable<string> steamRoots)
    {
        var command = raw.Count > 0 ? raw[0] : "";
        var o = command switch
        {
            "build-worldspace" => Parse(raw, "--worldspace", "--center", "--radius", "--no-persistent", "--force", "--force-meshes", "--water", "--threads"),
            "build-prewar-sanctuary" => Parse(raw, "--threads", "--no-persistent"),
            "build-prewar-sanctuary-lod" => Parse(raw, "--hlod", "--threads", "--no-persistent"),
            "stage-menu-art" => Parse(raw, "--steam"),
            _ => new Options { Error = Usage },
        };
        if (o.Error != null) { say(o.Error); return 1; }
        switch (command)
        {
            case "build-worldspace":
                if (o.Worldspace.Length == 0) { say("--worldspace is required."); return 1; }
                if ((o.Center.Length == 0) != (o.Radius.Length == 0))
                {
                    say("--center and --radius go together; omit both to build the whole worldspace.");
                    return 1;
                }
                return Build(run, say, o.Worldspace, o.Center, o.Radius, !o.NoPersistent, o.Force, o.Threads, o.ForceMeshes, o.Water);
            case "build-prewar-sanctuary":
                {
                    var code = Build(run, say, SanctuaryWorldspace, SanctuaryCenter, SanctuaryRadius, !o.NoPersistent, true, o.Threads, true, true);
                    if (code == 0) say("Pre-war Sanctuary is ready as a LIMITED preview: persistent references and actors were not compiled. NEW on the main menu now starts there.");
                    return code;
                }
            case "build-prewar-sanctuary-lod":
                return BuildLod(run, say, o);
            default:
                return StageMenuArt(o.Steam.Length > 0 ? PrependRoot(steamRoots, o.Steam) : steamRoots, menuArtDir, say);
        }
    }

    private static IEnumerable<string> PrependRoot(IEnumerable<string> roots, string first)
    {
        yield return first;
        foreach (var root in roots) yield return root;
    }

    public static string NifListFor(string worldspace) => "user://" + WorldspaceSanitizeRegex.Replace(worldspace, "_") + "_nifs.txt";

    public static List<string> DumpNifs(IEnumerable<string> scope, string nifList) => [.. scope, "--dump-nifs", nifList];

    public static List<string> ConvertList(string nifList, int threads, bool force = false)
    {
        List<string> convert = ["--nif-list", nifList, "--threads", threads.ToString(CultureInfo.InvariantCulture)];
        if (force) convert.Add("--force");
        return convert;
    }

    public const string MissingModelsFile = "missing_lod_nifs.txt";

    public static bool ListsNothing(string nifListPath)
    {
        if (!File.Exists(nifListPath)) return false;
        foreach (var line in File.ReadLines(nifListPath))
            if (!string.IsNullOrWhiteSpace(line)) return false;
        return true;
    }

    public static string? MissingList(string line)
    {
        var m = MissingListRegex.Match(line);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static int Build(WorldBuildScene run, Action<string> say, string worldspace, string center, string radius,
        bool persistent, bool force, int threads, bool forceMeshes, bool water)
    {
        var nifList = NifListFor(worldspace);
        var area = center.Length > 0 && radius.Length > 0 ? new[] { "--center", center, "--radius", radius } : Array.Empty<string>();
        var code = run(CellScene, DumpNifs(["--worldspace", worldspace, .. area], nifList), Ignore);
        if (code != 0) { say($"The cell compiler exited with {code}; read its output above."); return 1; }

        var converted = run(ConvertScene, ConvertList(nifList, threads, forceMeshes), Ignore);

        List<string> compile = ["--worldspace", worldspace, .. area];
        if (!persistent) compile.Add("--no-persistent");
        if (force) compile.Add("--force");
        if (water) compile.AddRange(["--water", "--water-allow-missing-models"]);
        code = run(WorldspaceScene, compile, Ignore);
        if (code != 0) { say($"The compiler exited with {code}; read its output above."); return 1; }
        if (converted == 0) return 0;
        say("The model converter exited with errors; the cells were compiled and unconverted meshes show as placeholders. See its output above.");
        return 1;
    }

    private static int BuildLod(WorldBuildScene run, Action<string> say, Options o)
    {
        List<string> compile = ["--worldspace", SanctuaryWorldspace, "--center", SanctuaryCenter, "--radius", SanctuaryRadius];
        if (o.NoPersistent) compile.Add("--no-persistent");
        compile.AddRange(["--terrain-lod", "--water", "--water-allow-missing-models"]);
        if (o.Hlod) compile.Add("--hlod");

        string? missing = null;
        int Compile()
        {
            missing = null;
            return run(WorldspaceScene, compile, line => missing = MissingList(line) ?? missing);
        }
        var code = Compile();
        if (missing != null)
        {
            if (run(ConvertScene, ConvertList(missing, o.Threads), Ignore) != 0)
                say("The model converter exited with errors; see its output above.");
            code = Compile();
            if (missing != null) say("Some LOD models still failed to convert; see the converter output above.");
        }
        if (code != 0) { say($"The compiler exited with {code}; read its output above."); return 1; }
        say("Distant LOD baked. The worldspace manifest now links it and WorldspaceStreamer draws it past the loaded ring.");
        return 0;
    }

    public static int StageMenuArt(IEnumerable<string> steamRoots, string target, Action<string> say)
    {
        Directory.CreateDirectory(target);
        foreach (var root in steamRoots)
        {
            var cache = Path.Combine(root, "appcache", "librarycache");
            ReadOnlySpan<string> sources = [Path.Combine(cache, SteamAppId), cache];
            for (var s = 0; s < sources.Length; s++)
            {
                var source = sources[s];
                if (!File.Exists(Path.Combine(source, "logo.png")) && !File.Exists(Path.Combine(source, SteamAppId + "_logo.png"))) continue;
                var prefix = source == cache ? SteamAppId + "_" : "";
                foreach (var (name, staged) in MenuArt)
                {
                    var to = Path.Combine(target, staged);
                    File.Copy(Path.Combine(source, prefix + name), to, true);
                    say($"staged {to}");
                }
                return 0;
            }
        }
        say("Fallout 4 art not found in the Steam library cache. Open Steam once with Fallout 4 in your library, or pass --steam.");
        return 1;
    }

    private static void Ignore(string line)
    {
    }
}

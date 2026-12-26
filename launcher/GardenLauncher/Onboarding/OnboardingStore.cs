using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCommonwealth.Launcher;

internal sealed record OnboardingStep(string Id, string Title, string Detail, bool Done);

internal sealed record OnboardingGoal(string Id, string Title, bool Done);

internal sealed class OnboardingState
{
    public List<OnboardingStep> Steps { get; set; } = new();
    public List<OnboardingGoal> Goals { get; set; } = new();

    [JsonIgnore]
    public bool LoadFailed { get; set; }
}

internal static class OnboardingStore
{
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultPath => LauncherPaths.OnboardingFile;

    public static OnboardingState CreateDefault() => new()
    {
        Steps =
        [
            new OnboardingStep(
                "clone",
                "1. Sign in to GitHub & clone the repo",
                "Use Sign in in the launcher or gh auth login, and clone Garden-Engine (plus GardenTools if you work on Radicle).",
                false),
            new OnboardingStep(
                "setup",
                "2. Run Set up & Open Editor",
                "Installs the pinned Godot 4.8.0-dev double-mono build, builds Radicle + C#, and verifies Fallout 4 is found.",
                false),
            new OnboardingStep(
                "verify-build",
                "3. Verify local build & pinned Godot editor",
                "Confirm dotnet build opencw/OpenCommonwealth.csproj -c Debug passes with 0 errors and the pinned editor opens cleanly (full Sanctuary boot is still WIP).",
                false),
            new OnboardingStep(
                "explore-graph",
                "4. Explore the Code Graph & open PRs",
                "Check the Code Graph in the launcher and run gh pr list so you know which files are active and stay clear of DarkStar / P-GARDEN-5.",
                false),
            new OnboardingStep(
                "pick-task",
                "5. Get a contributor-ready task from Nomad",
                "Ask Nomad for a contributor-ready Linear ticket (GARDEN-*), keep PRs small off main, no inline // comments, under 1,000 lines/file.",
                false),
        ],
        Goals =
        [
            new OnboardingGoal("goal-boot", "Verify pinned Godot 4.8 editor opens cleanly on my machine", false),
            new OnboardingGoal("goal-first-pr", "Ship my first small, focused PR in a non-conflicting lane", false),
        ],
    };

    internal static bool EnsureImported(string? targetPath = null, IEnumerable<string>? legacyPaths = null)
    {
        if (targetPath is null && legacyPaths is null && LauncherPaths.IsDataRootOverridden)
            return false;

        return LauncherPaths.TryImportLegacyFile(
            targetPath ?? DefaultPath,
            legacyPaths ?? LauncherPaths.LegacyAppDataFiles("onboarding.json"));
    }

    public static OnboardingState Load(string? path = null)
    {
        if (path is null)
            EnsureImported();
        string file = path ?? DefaultPath;
        OnboardingState defaults = CreateDefault();
        if (!File.Exists(file)) return defaults;

        try
        {
            var loaded = JsonSerializer.Deserialize<OnboardingState>(File.ReadAllText(file), JsonOptions);
            if (loaded is null)
            {
                defaults.LoadFailed = true;
                return defaults;
            }

            var doneById = (loaded.Steps ?? new List<OnboardingStep>())
                .Where(s => !string.IsNullOrWhiteSpace(s.Id))
                .GroupBy(s => s.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Done, StringComparer.Ordinal);

            var mergedSteps = defaults.Steps
                .Select(d => doneById.TryGetValue(d.Id, out bool done) ? d with { Done = done } : d)
                .ToList();

            var goals = (loaded.Goals ?? new List<OnboardingGoal>())
                .Where(g => !string.IsNullOrWhiteSpace(g.Id) && !string.IsNullOrWhiteSpace(g.Title))
                .ToList();

            return new OnboardingState { Steps = mergedSteps, Goals = goals, LoadFailed = false };
        }
        catch
        {
            defaults.LoadFailed = true;
            return defaults;
        }
    }

    public static string? Save(OnboardingState state, string? path = null)
    {
        if (state.LoadFailed)
            return "Saved onboarding data could not be loaded; use Reset defaults to replace it, or repair the file on disk.";
        string file = path ?? DefaultPath;
        try
        {
            string? dir = Path.GetDirectoryName(file);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(tmp, file, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public static OnboardingState ToggleStep(OnboardingState state, string id, bool done)
    {
        state.Steps = state.Steps
            .Select(s => s.Id == id ? s with { Done = done } : s)
            .ToList();
        return state;
    }

    public static OnboardingState AddGoal(OnboardingState state, string title)
    {
        string trimmed = (title ?? "").Trim();
        if (string.IsNullOrEmpty(trimmed)) return state;
        state.Goals.Add(new OnboardingGoal(Guid.NewGuid().ToString("N")[..8], trimmed, false));
        return state;
    }

    public static OnboardingState ToggleGoal(OnboardingState state, string id, bool done)
    {
        state.Goals = state.Goals
            .Select(g => g.Id == id ? g with { Done = done } : g)
            .ToList();
        return state;
    }

    public static OnboardingState RemoveGoal(OnboardingState state, string id)
    {
        state.Goals.RemoveAll(g => g.Id == id);
        return state;
    }

    public static OnboardingState ClearCompletedGoals(OnboardingState state)
    {
        state.Goals.RemoveAll(g => g.Done);
        return state;
    }
}

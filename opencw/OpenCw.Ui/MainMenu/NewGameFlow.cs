using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Terrain;

namespace OpenCommonwealth.Services.Ui.MainMenuFlow;

public enum NewGamePhase
{
    Idle,
    PlayingIntro,
    LaunchingWorld,
    Completed,
    Failed,
}

public sealed record NewGameSpawn(float X, float Y, float Z, float Heading);

public sealed record NewGameStartTarget(string ScenePath, string WorldspaceName, string OpeningQuestKey, NewGameSpawn? Spawn, string? SpawnMarkerKey = null);

public sealed record SceneStart(NewGameStartTarget? Target, string? Refusal, bool FromSave = false);

public static class SceneStartGate
{
    public static SceneStart Resolve(string? pendingSlot, Func<string, SceneStart> fromSave, Func<SceneStart> newGame,
        Action<string> warn)
    {
        if (pendingSlot is not { } slot) return newGame();
        var saved = fromSave(slot);
        if (saved.Target is not null) return saved with { FromSave = true };
        warn($"{slot} gives no start ({saved.Refusal}); the scene starts at the New Game start until the save is applied");
        return newGame();
    }
}

public static class NewGameRecordsGate
{
    public static string? Standing(string? preparationFailure, int failedSession, bool recordsActive, int session) =>
        recordsActive && session != failedSession ? null : preparationFailure;

    public static bool MustPrepare(bool recordsActive, string? preparationFailure, bool headless) =>
        !headless && (!recordsActive || preparationFailure is not null);

    public static string? Refusal(string? preparationFailure, bool headless) =>
        headless || preparationFailure is null ? null : $"the game records could not be loaded: {preparationFailure}";

    public static string? WorldRefusal(string worldspace, Func<string, bool> compiled) =>
        worldspace.Length > 0 && compiled(worldspace) ? null : $"the opening worldspace '{worldspace}' is not compiled";
}

public static class SavedSceneStartRules
{
    private sealed record Cell(int[]? Grid, string? Scene);
    private sealed record Manifest(Cell?[]? Cells);

    public static SceneStart Resolve(SavedStart start, (double X, double Y, double Z, double Yaw) saved, string scenePath,
        Func<string, string?> manifestFor, Func<string, string> readManifest)
    {
        if (start.World is not { } world) return new SceneStart(null, start.Failure);
        if (manifestFor(world) is not { } path) return new SceneStart(null, $"the save's worldspace {world} is not compiled");
        var spawn = start.Door is { } door
            ? new NewGameSpawn(door.X, door.Y, door.Z, door.Heading)
            : new NewGameSpawn((float)saved.X / WorldScale.Fo4ToGodot, (float)-saved.Z / WorldScale.Fo4ToGodot,
                (float)saved.Y / WorldScale.Fo4ToGodot, (float)-saved.Yaw);
        var x = (int)Math.Floor(spawn.X / TerrainLodConstants.CellSizeFo4);
        var y = (int)Math.Floor(spawn.Y / TerrainLodConstants.CellSizeFo4);
        Manifest? manifest;
        try { manifest = JsonConvert.DeserializeObject<Manifest>(readManifest(path)); }
        catch (JsonException error) { return new SceneStart(null, $"the manifest of {world} is unreadable: {error.Message}"); }
        var cell = manifest?.Cells?.LastOrDefault(entry => entry?.Grid is [var gx, var gy, ..] && gx == x && gy == y);
        if (string.IsNullOrEmpty(cell?.Scene)) return new SceneStart(null, $"{world} has no compiled cell at the saved position");
        var name = Path.GetFileName(Path.GetDirectoryName(path))!;
        return new SceneStart(new NewGameStartTarget(scenePath, name, "", spawn), null);
    }
}

public sealed record NewGameIntroRequest(string VideoPath, string? LibraryPath, IBinkVideoDecoderFactory DecoderFactory, bool Interruptible = true, bool Letterbox = true);

public interface INewGameTargetResolver
{
    NewGameStartTarget Resolve();
}

public sealed class NewGameRuntimeController
{
    private readonly Func<BinkMediaPaths> _locateIntro;
    private readonly IBinkVideoDecoderFactory _decoderFactory;
    private readonly INewGameTargetResolver _targetResolver;
    private readonly Action _resetSaveState;
    private readonly Func<NewGameStartTarget, bool> _launchScene;
    private readonly Action<NewGameIntroRequest, Action>? _playIntro;
    private readonly Action<string>? _reportIntroUnavailable;
    private NewGameStartTarget? _pendingTarget;

    public NewGameRuntimeController(
        Func<BinkMediaPaths> locateIntro,
        IBinkVideoDecoderFactory decoderFactory,
        INewGameTargetResolver targetResolver,
        Action resetSaveState,
        Func<NewGameStartTarget, bool> launchScene,
        Action<NewGameIntroRequest, Action>? playIntro = null,
        Action<string>? reportIntroUnavailable = null)
    {
        _locateIntro = locateIntro ?? throw new ArgumentNullException(nameof(locateIntro));
        _decoderFactory = decoderFactory ?? throw new ArgumentNullException(nameof(decoderFactory));
        _targetResolver = targetResolver ?? throw new ArgumentNullException(nameof(targetResolver));
        _resetSaveState = resetSaveState ?? throw new ArgumentNullException(nameof(resetSaveState));
        _launchScene = launchScene ?? throw new ArgumentNullException(nameof(launchScene));
        _playIntro = playIntro;
        _reportIntroUnavailable = reportIntroUnavailable;
    }

    public NewGamePhase Phase { get; private set; } = NewGamePhase.Idle;

    public bool IsBusy => Phase is NewGamePhase.PlayingIntro or NewGamePhase.LaunchingWorld;

    public bool IntroPlayed { get; private set; }

    public bool IntroSkipped { get; private set; }

    public NewGameStartTarget? LastTarget { get; private set; }

    public bool BeginNewGame()
    {
        if (IsBusy) return false;

        var target = _targetResolver.Resolve();
        if (string.IsNullOrWhiteSpace(target.ScenePath))
        {
            Phase = NewGamePhase.Failed;
            return false;
        }

        _pendingTarget = target;
        IntroPlayed = false;
        IntroSkipped = false;
        if (_playIntro is null) return LaunchPendingTarget();

        BinkMediaPaths media;
        string? locateFailure = null;
        try
        {
            media = _locateIntro();
        }
        catch (Exception ex)
        {
            media = new BinkMediaPaths(null, null);
            locateFailure = $"could not locate {BinkMediaLocator.IntroRelativePath}: {ex.Message}";
        }

        if (string.IsNullOrWhiteSpace(media.VideoPath))
            _reportIntroUnavailable?.Invoke(locateFailure ?? $"{BinkMediaLocator.IntroRelativePath} was not found");

        var canPlayIntro = _playIntro != null
            && !string.IsNullOrWhiteSpace(media.VideoPath)
            && IsDecoderRuntimeReady(media.LibraryPath);

        if (canPlayIntro)
        {
            Phase = NewGamePhase.PlayingIntro;
            IntroPlayed = true;
            try
            {
                _playIntro!(new NewGameIntroRequest(media.VideoPath!, media.LibraryPath, _decoderFactory), CompleteIntro);
            }
            catch (Exception ex)
            {
                if (Phase == NewGamePhase.PlayingIntro)
                {
                    IntroPlayed = false;
                    _reportIntroUnavailable?.Invoke(ex.Message);
                    return LaunchPendingTarget();
                }
                throw;
            }
            return Phase != NewGamePhase.Failed;
        }

        return LaunchPendingTarget();
    }

    public void SkipIntro()
    {
        if (Phase != NewGamePhase.PlayingIntro) return;
        IntroSkipped = true;
        CompleteIntro();
    }

    public void CompleteIntro()
    {
        if (Phase != NewGamePhase.PlayingIntro) return;
        LaunchPendingTarget();
    }

    public void NotifyWorldEntered()
    {
        _resetSaveState();
        _pendingTarget = null;
        Phase = NewGamePhase.Completed;
    }

    public void NotifyLaunchAborted()
    {
        if (Phase != NewGamePhase.LaunchingWorld) return;
        _pendingTarget = null;
        Phase = NewGamePhase.Idle;
    }

    private bool IsDecoderRuntimeReady(string? libraryPath)
    {
        string reason;
        try
        {
            if (_decoderFactory.IsRuntimeAvailable(libraryPath)) return true;
            reason = "Bink 2 runtime not available";
        }
        catch (Exception ex)
        {
            reason = ex.Message;
        }

        _reportIntroUnavailable?.Invoke(reason);
        return false;
    }

    private bool LaunchPendingTarget()
    {
        var target = _pendingTarget;
        if (target == null)
        {
            Phase = NewGamePhase.Failed;
            return false;
        }

        Phase = NewGamePhase.LaunchingWorld;
        LastTarget = target;

        bool launched;
        try
        {
            launched = _launchScene(target);
        }
        catch
        {
            launched = false;
        }

        if (!launched)
        {
            _pendingTarget = null;
            Phase = NewGamePhase.Failed;
        }

        return launched;
    }
}

using System;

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

public sealed record NewGameStartTarget(string ScenePath, string WorldspaceName, string OpeningQuestKey, NewGameSpawn Spawn, string? SpawnMarkerKey = null);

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
    private readonly Action _retirePreviousSession;
    private readonly Action _resetSaveState;
    private readonly Func<NewGameStartTarget, bool> _launchScene;
    private readonly Action<NewGameIntroRequest, Action>? _playIntro;
    private readonly Action<string>? _reportIntroUnavailable;
    private NewGameStartTarget? _pendingTarget;

    public NewGameRuntimeController(
        Func<BinkMediaPaths> locateIntro,
        IBinkVideoDecoderFactory decoderFactory,
        INewGameTargetResolver targetResolver,
        Action retirePreviousSession,
        Action resetSaveState,
        Func<NewGameStartTarget, bool> launchScene,
        Action<NewGameIntroRequest, Action>? playIntro = null,
        Action<string>? reportIntroUnavailable = null)
    {
        _locateIntro = locateIntro ?? throw new ArgumentNullException(nameof(locateIntro));
        _decoderFactory = decoderFactory ?? throw new ArgumentNullException(nameof(decoderFactory));
        _targetResolver = targetResolver ?? throw new ArgumentNullException(nameof(targetResolver));
        _retirePreviousSession = retirePreviousSession ?? throw new ArgumentNullException(nameof(retirePreviousSession));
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

        _retirePreviousSession();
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

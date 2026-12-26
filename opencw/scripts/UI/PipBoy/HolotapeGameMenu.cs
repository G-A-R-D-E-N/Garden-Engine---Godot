using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy.Games;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;

namespace OpenCommonwealth.UI.PipBoy;

public partial class HolotapeGameMenu : MenuView
{
    private const string EmbeddedMovieId = "holotape_movie";

    private static readonly IReadOnlyDictionary<Key, uint> GodotKeyToFlash =
        new Dictionary<Key, uint>
        {
            [Key.Up] = SwfHolotapeInput.KeyUp,
            [Key.Down] = SwfHolotapeInput.KeyDown,
            [Key.Left] = SwfHolotapeInput.KeyLeft,
            [Key.Right] = SwfHolotapeInput.KeyRight,
            [Key.Enter] = SwfHolotapeInput.KeyEnter,
            [Key.KpEnter] = SwfHolotapeInput.KeyEnter,
            [Key.Space] = SwfHolotapeInput.KeySpace,
            [Key.Tab] = SwfHolotapeInput.KeyTab,
            [Key.Backspace] = SwfHolotapeInput.KeyBackspace,
            [Key.Delete] = SwfHolotapeInput.KeyDelete,
            [Key.Shift] = SwfHolotapeInput.KeyShift,
            [Key.Ctrl] = SwfHolotapeInput.KeyControl,
            [Key.Pageup] = SwfHolotapeInput.KeyPageUp,
            [Key.Pagedown] = SwfHolotapeInput.KeyPageDown,
            [Key.Home] = SwfHolotapeInput.KeyHome,
            [Key.End] = SwfHolotapeInput.KeyEnd,
            [Key.A] = 'A',
            [Key.B] = 'B',
            [Key.C] = 'C',
            [Key.D] = 'D',
            [Key.E] = 'E',
            [Key.F] = 'F',
            [Key.G] = 'G',
            [Key.H] = 'H',
            [Key.I] = 'I',
            [Key.J] = 'J',
            [Key.K] = 'K',
            [Key.L] = 'L',
            [Key.M] = 'M',
            [Key.N] = 'N',
            [Key.O] = 'O',
            [Key.P] = 'P',
            [Key.Q] = 'Q',
            [Key.R] = 'R',
            [Key.S] = 'S',
            [Key.T] = 'T',
            [Key.U] = 'U',
            [Key.V] = 'V',
            [Key.W] = 'W',
            [Key.X] = 'X',
            [Key.Y] = 'Y',
            [Key.Z] = 'Z',
            [Key.Key0] = '0',
            [Key.Key1] = '1',
            [Key.Key2] = '2',
            [Key.Key3] = '3',
            [Key.Key4] = '4',
            [Key.Key5] = '5',
            [Key.Key6] = '6',
            [Key.Key7] = '7',
            [Key.Key8] = '8',
            [Key.Key9] = '9',
        };

    private readonly int _index;
    private readonly Label? _screen;
    private readonly Label? _statusLabel;
    private readonly SwfHolotapeCanvas? _swfCanvas;
    private readonly SwfHolotapeSession? _swfSession;
    private readonly HashSet<ushort> _activeSoundIds = new();
    private readonly Dictionary<int, AudioStreamPlayer> _hostSoundPlayers = new();
    private HolotapeGame? _game;
    private bool _shownOver;
    private string? _lastError;

    public HolotapeGameMenu(int index)
    {
        _index = index;
        _game = CreateGame(index);
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.None;

        var background = new Panel { Name = "Background", MouseFilter = MouseFilterEnum.Ignore };
        background.AddThemeStyleboxOverride("panel", PipBoyStyle.Screen());
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var center = new CenterContainer { Name = "Center", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _screen = new Label { Name = "Screen", MouseFilter = MouseFilterEnum.Ignore };
        _screen.AddThemeFontOverride("font", new SystemFont { FontNames = new[] { "Consolas", "Courier New", "monospace" } });
        _screen.AddThemeFontSizeOverride("font_size", 22);
        _screen.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
        center.AddChild(_screen);
        Paint();
    }

    public HolotapeGameMenu(SwfHolotapeSession session, string? programName = null)
    {
        _swfSession = session ?? throw new ArgumentNullException(nameof(session));
        _index = -1;
        MouseFilter = MouseFilterEnum.Stop;
        FocusMode = FocusModeEnum.All;

        var background = new Panel { Name = "Background", MouseFilter = MouseFilterEnum.Ignore };
        background.AddThemeStyleboxOverride("panel", PipBoyStyle.Screen());
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _swfCanvas = new SwfHolotapeCanvas(_swfSession) { Name = "SwfViewport" };
        AddChild(_swfCanvas);
        _swfCanvas.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _statusLabel = new Label
        {
            Name = "SwfStatus",
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
            Text = string.Empty,
        };
        _statusLabel.AddThemeFontSizeOverride("font_size", 14);
        _statusLabel.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
        AddChild(_statusLabel);
        _statusLabel.SetAnchorsPreset(LayoutPreset.BottomWide);
        _statusLabel.OffsetTop = -24;
        _statusLabel.OffsetLeft = 12;
        _statusLabel.OffsetRight = -12;

        if (!string.IsNullOrWhiteSpace(programName))
            Name = "HolotapeGameMenu_" + System.IO.Path.GetFileNameWithoutExtension(programName);
    }

    public bool IsSwfActive => _swfSession is not null && !_swfSession.IsDisposed;

    public override string Id => "holotape_game";

    public override bool IsModal => true;

    public override IReadOnlyList<MenuHint> Hints => _swfSession is not null
        ? [new MenuHint(MenuInputAction.Back, "Close")]
        : _game is { Over: true }
            ? [new MenuHint(MenuInputAction.Accept, "Play again"), new MenuHint(MenuInputAction.Back, "Close")]
            : [new MenuHint(MenuInputAction.Back, "Close")];

    public static bool Open(GameUI? ui, IRecordReader? records, string? program)
    {
        if (ui is null || !IsInstanceValid(ui))
            return false;

        var session = TryOpenSwfSession(program);
        HolotapeGameMenu menu;
        if (session is not null)
        {
            menu = new HolotapeGameMenu(session, program);
        }
        else
        {
            menu = new HolotapeGameMenu(HolotapeGames.IndexFor(records, program));
        }

        if (ui.OpenMenu(menu))
            return true;

        if (IsInstanceValid(menu))
            menu.QueueFree();
        session?.Dispose();
        return false;
    }

    public override bool HandleAction(MenuInputAction action)
    {
        if (action == MenuInputAction.Back)
            return false;

        if (_swfSession is not null && !_swfSession.IsDisposed)
        {
            _swfSession.SendAction(action);
            _swfCanvas?.QueueRedraw();
            return true;
        }

        if (_game is null)
            return false;
        if (_game.Over && action == MenuInputAction.Accept)
        {
            _game.Movies.DestroyMovie(EmbeddedMovieId);
            _game = CreateGame(_index);
        }
        else
        {
            _game.Press(action);
        }
        Paint();
        return true;
    }

    public override void _Input(InputEvent @event)
    {
        if (_swfSession is null || _swfSession.IsDisposed || !Visible)
            return;

        if (@event is InputEventKey keyEvent)
        {
            var key = keyEvent.Keycode == Key.None ? keyEvent.PhysicalKeycode : keyEvent.Keycode;
            if (key == Key.Escape || key == Key.Tab)
                return;
            if (GodotKeyToFlash.TryGetValue(key, out var flashKey))
            {
                if (keyEvent.Pressed)
                {
                    _swfSession.SendKeyDown(flashKey);
                    if (keyEvent.Unicode > 0 && keyEvent.Unicode <= 0xFFFF)
                        _swfSession.SendChar((uint)keyEvent.Unicode);
                }
                else
                {
                    _swfSession.SendKeyUp(flashKey);
                }
                _swfCanvas?.QueueRedraw();
                GetViewport()?.SetInputAsHandled();
            }
            return;
        }

        if (@event is InputEventMouseMotion motion && _swfCanvas is not null)
        {
            var stage = _swfCanvas.ViewportToStage(_swfCanvas.GetLocalMousePosition());
            _swfSession.SendMouseMove(stage.X, stage.Y);
            _swfCanvas.QueueRedraw();
            return;
        }

        if (@event is InputEventMouseButton mouseButton && _swfCanvas is not null)
        {
            var stage = _swfCanvas.ViewportToStage(_swfCanvas.GetLocalMousePosition());
            if (mouseButton.ButtonIndex == MouseButton.WheelUp)
            {
                _swfSession.SendWheel(stage.X, stage.Y, 1);
            }
            else if (mouseButton.ButtonIndex == MouseButton.WheelDown)
            {
                _swfSession.SendWheel(stage.X, stage.Y, -1);
            }
            else if (mouseButton.Pressed)
            {
                _swfSession.SendMouseDown(stage.X, stage.Y, ToFlashMouseButton(mouseButton.ButtonIndex));
            }
            else
            {
                _swfSession.SendMouseUp(stage.X, stage.Y, ToFlashMouseButton(mouseButton.ButtonIndex));
            }
            _swfCanvas.QueueRedraw();
            GetViewport()?.SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_swfSession is not null && !_swfSession.IsDisposed)
        {
            _swfSession.Advance(delta);
            ProcessSwfSounds();
            UpdateSwfStatus();
            _swfCanvas?.QueueRedraw();
            return;
        }

        if (_game is null)
            return;
        _game.Tick(delta);
        Paint();
    }

    public override void _ExitTree()
    {
        foreach (var player in _hostSoundPlayers.Values)
        {
            if (IsInstanceValid(player))
            {
                player.Stop();
                player.QueueFree();
            }
        }
        _hostSoundPlayers.Clear();
        _activeSoundIds.Clear();
        _swfSession?.Dispose();
        _game?.Movies.DestroyMovie(EmbeddedMovieId);
        base._ExitTree();
    }

    private void ProcessSwfSounds()
    {
        if (_swfSession is null)
            return;

        var hostSounds = _swfSession.DrainHostSounds();
        if (hostSounds.Count > 0 && GameUI.Current is { } ui && IsInstanceValid(ui))
        {
            foreach (var command in hostSounds)
            {
                if (command.Action == SwfHostSoundAction.Play)
                {
                    var player = MenuSounds.PlayEditorId(ui, command.EditorId, false, AudioSpatialClass.NonDiegeticPipBoy);
                    if (player is not null && command.Handle > 0)
                        _hostSoundPlayers[command.Handle] = player;
                }
                else if (command.Action == SwfHostSoundAction.Stop && _hostSoundPlayers.Remove(command.Handle, out var stopPlayer))
                {
                    if (IsInstanceValid(stopPlayer))
                    {
                        stopPlayer.Stop();
                        stopPlayer.QueueFree();
                    }
                }
                else if (command.Action == SwfHostSoundAction.Pause && _hostSoundPlayers.TryGetValue(command.Handle, out var pausePlayer))
                {
                    if (IsInstanceValid(pausePlayer))
                        pausePlayer.StreamPaused = !pausePlayer.StreamPaused;
                }
            }
        }

        var sounds = _swfSession.DrainSounds();
        if (sounds.Count == 0)
            return;

        foreach (var soundEvent in sounds)
        {
            if (soundEvent.Kind == 0)
            {
                _activeSoundIds.Add(soundEvent.SoundId);
            }
            else if (soundEvent.Kind == 1)
            {
                _activeSoundIds.Remove(soundEvent.SoundId);
            }
        }
    }

    private void UpdateSwfStatus()
    {
        if (_statusLabel is null || _swfSession is null)
            return;
        var error = _swfSession.FrameError;
        if (string.Equals(_lastError, error, StringComparison.Ordinal))
            return;
        _lastError = error;
        _statusLabel.Visible = !string.IsNullOrWhiteSpace(error);
        _statusLabel.Text = error ?? string.Empty;
    }

    private static SwfHolotapeSession? TryOpenSwfSession(string? program)
    {
        var candidates = SwfHolotapePaths.CandidatePaths(program);
        if (candidates.Count == 0)
            return null;

        foreach (var candidate in candidates)
        {
            byte[]? bytes;
            try
            {
                bytes = SwfMovieSource.OpenBytes(candidate);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[Holotape] Could not read '{candidate}': {ex.Message}");
                continue;
            }
            if (bytes is null || bytes.Length == 0)
                continue;

            try
            {
                return SwfHolotapeSession.Open(
                    bytes,
                    programPath: candidate,
                    assetResolver: MovieSourceAssetResolver.Instance,
                    movieDirectory: SwfHolotapePaths.DirectoryOf(candidate),
                    bgsHost: true);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"[Holotape] Failed to start AVM2 holotape '{candidate}': {ex.Message}");
                return null;
            }
        }

        return null;
    }

    private sealed class MovieSourceAssetResolver : ISwfHolotapeAssetResolver
    {
        public static readonly MovieSourceAssetResolver Instance = new();

        public byte[]? ResolveAsset(string path) => SwfMovieSource.OpenBytes(path);
    }

    private static int ToFlashMouseButton(MouseButton button)
    {
        if (button == MouseButton.Right)
            return 2;
        if (button == MouseButton.Middle)
            return 1;
        return 0;
    }

    private static HolotapeGame CreateGame(int index)
    {
        var game = HolotapeGames.Create(index, Random.Shared);
        game.Movies.RegisterMovie(EmbeddedMovieId, game.Title);
        game.Movies.SetScreenInfo(EmbeddedMovieId, 1280, 720);
        return game;
    }

    private void Paint()
    {
        if (_game is null || _screen is null)
            return;
        var foot = !_game.Over ? _game.Help : _game.Won ? "YOU WIN" : "GAME OVER";
        var text = $"{_game.Title}\nScore {_game.Score}\n\n{_game.Render()}\n\n{foot}";
        if (_screen.Text != text)
            _screen.Text = text;
        if (_shownOver == _game.Over)
            return;
        _shownOver = _game.Over;
        RaiseHintsChanged();
    }
}

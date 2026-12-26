using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Dialogue;

namespace OpenCommonwealth.Services.Audio;

public partial class CategoryVoices : Node
{
    public const string SoundPathMeta = "gp_sound_path";
    public const string OwnedMixMeta = "gp_mix_owned";

    private static readonly ConcurrentDictionary<string, string> CategoryByPath = new(StringComparer.OrdinalIgnoreCase);
    private static CategoryVoices? _active;

    private sealed class Tracked(Node player)
    {
        public readonly Node Player = player;
        public CategoryPause Held;
        public float BaseDb;
        public double Gain;
        public AudioStream? Stream;
        public double Mix;
    }

    private readonly List<Tracked> _players = new();
    private GameUI _ui = null!;
    private MenuAudioPause _state;
    private string? _playerVoiceCategory;
    private double _fadeOut;
    private double _fadeIn;
    private ulong _effectsAtMs;
    private ulong _lastMs;
    private bool _watching;

    public static bool EffectsPaused { get; private set; }

    public static void Note(string path, string? category)
    {
        if (category is not null) CategoryByPath[path] = category;
    }

    public static void SetSubmerged(bool submerged)
    {
        if (_active is { } active && IsInstanceValid(active))
            active.ApplySubmerged(submerged);
        else
            SoundCategoryMix.Shared.Submerged = submerged;
    }

    private void ApplySubmerged(bool submerged)
    {
        if (SoundCategoryMix.Shared.Submerged == submerged) return;
        if (!_watching)
        {
            Watch();
            FollowMix();
        }
        SoundCategoryMix.Shared.Submerged = submerged;
        FollowMix();
        if (!_state.Any && !HasHeldPlayer() && !submerged && !SoundSnapshots.Changing) Unwatch();
    }

    private bool HasHeldPlayer()
    {
        foreach (var tracked in _players)
            if (IsInstanceValid(tracked.Player) && tracked.Held != CategoryPause.None) return true;
        return false;
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        _ui = GetParent<GameUI>();
        _active = this;
    }

    public override void _ExitTree()
    {
        if (ReferenceEquals(_active, this)) _active = null;
        EffectsPaused = false;
        SoundCategoryMix.Shared.InMenu = false;
        SoundCategoryMix.Shared.InStartMenu = false;
        Unwatch();
    }

    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksMsec();
        double dt = (now - _lastMs) / 1000.0;
        _lastMs = now;
        var next = MenuAudioPause.From(OpenMenus());
        bool menuChanged = next.Any != _state.Any || next.StartMenu != _state.StartMenu;
        if (next.Effects != _state.Effects) _effectsAtMs = now;
        _state = next;
        EffectsPaused = next.Effects;
        SoundSnapshots.Refresh();
        if (!_watching)
        {
            if (!next.Any && !menuChanged && !SoundCategoryMix.Shared.Submerged && !SoundSnapshots.Changing)
            {
                SoundCategoryMix.Shared.InMenu = next.Any;
                SoundCategoryMix.Shared.InStartMenu = next.StartMenu;
                return;
            }
            Watch();
            dt = 0;
            if (menuChanged) FollowMix();
        }
        SoundCategoryMix.Shared.InMenu = next.Any;
        SoundCategoryMix.Shared.InStartMenu = next.StartMenu;
        bool changing = SoundSnapshots.Changing;
        if (changing || menuChanged) FollowMix();
        SoundSnapshots.Step(dt);
        if (changing) FollowMix();
        double sinceEffects = (now - _effectsAtMs) / 1000.0;
        bool holding = false;
        for (int i = _players.Count - 1; i >= 0; i--)
        {
            var tracked = _players[i];
            if (!IsInstanceValid(tracked.Player)) { _players.RemoveAt(i); continue; }
            Apply(tracked, dt, sinceEffects);
            holding |= tracked.Held != CategoryPause.None;
        }
        if (!next.Any && !holding && !SoundCategoryMix.Shared.Submerged && !SoundSnapshots.Changing) Unwatch();
    }

    private void FollowMix()
    {
        foreach (var tracked in _players)
        {
            if (!IsInstanceValid(tracked.Player) || tracked.Player.GetParent() is SoundMarkerEmitter) continue;
            bool owned = tracked.Player.HasMeta(OwnedMixMeta) || tracked.Player.GetParent()?.HasMeta(OwnedMixMeta) == true;
            if (tracked.Player.Get("stream").As<AudioStream>() is not { } stream || CategoryOf(stream) is not { } category) continue;
            double mix = SoundCategoryMix.Shared.Volume(category);
            if (tracked.Stream == stream && mix != tracked.Mix)
            {
                float change = GainDb(mix) - GainDb(tracked.Mix);
                if (!owned && (tracked.Player is not AudioStreamPlayer3D voice || !RayTracedAudioEngine.Shared.ShiftBaseVolumeDb(voice, change)))
                    tracked.Player.Set("volume_db", (float)tracked.Player.Get("volume_db") + change);
                tracked.BaseDb += change;
            }
            tracked.Stream = stream;
            tracked.Mix = mix;
        }
    }

    public static float MixChangeDb(string? category, double planned) =>
        GainDb(SoundCategoryMix.Shared.Volume(category)) - GainDb(planned);

    private static float GainDb(double volume) => volume > 0 ? (float)Mathf.LinearToDb(volume) : SoundVariationPool.SilentDb;

    private IEnumerable<string> OpenMenus()
    {
        foreach (var menu in _ui.Menus.Stack.Menus) yield return menu.Id;
        if (_ui.MessageBox.IsOpen || _ui.TextPrompt.IsOpen) yield return "message_box";
        if (_ui.Wait.IsOpen) yield return "wait";
    }

    private void Watch()
    {
        _watching = true;
        var ini = Fo4IniService.Instance.LoadLayered(Fo4IniPaths.DefaultDirectory());
        _fadeOut = AudioSeconds(ini, "fMenuModeFadeOutTime");
        _fadeIn = AudioSeconds(ini, "fMenuModeFadeInTime");
        _playerVoiceCategory = SoundDescriptors.PlayerVoiceCategory();
        var root = GetTree().Root;
        foreach (var type in new[] { "AudioStreamPlayer", "AudioStreamPlayer3D" })
            foreach (var node in root.FindChildren("*", type, true, false)) Track(node);
        GetTree().NodeAdded += Track;
    }

    private void Unwatch()
    {
        if (!_watching) return;
        _watching = false;
        GetTree().NodeAdded -= Track;
        _players.Clear();
    }

    internal static double AudioSeconds(Fo4IniDocument ini, string key) =>
        ini.TryGetDouble("Audio", key, out var own) && double.IsFinite(own) && own >= 0
            ? own
            : EngineDefaultSettings.Number(key + ":Audio") ?? 0;

    private void Track(Node node)
    {
        if (node is AudioStreamPlayer or AudioStreamPlayer3D) _players.Add(new Tracked(node));
    }

    private void Apply(Tracked tracked, double dt, double sinceEffects)
    {
        var player = tracked.Player;
        var rule = RuleFor(player);
        if (rule != CategoryPause.None)
        {
            if (!(bool)player.Get("playing")) return;
            if (tracked.Held == CategoryPause.None)
            {
                tracked.BaseDb = (float)player.Get("volume_db");
                tracked.Gain = rule == CategoryPause.Fade && _fadeOut > 0 ? Math.Clamp(1 - sinceEffects / _fadeOut, 0, 1) : 0;
            }
            else
            {
                tracked.Gain = rule == CategoryPause.Fade && _fadeOut > 0 ? Math.Max(0, tracked.Gain - dt / _fadeOut) : 0;
            }
            tracked.Held = rule;
            player.Set("volume_db", tracked.Gain > 0 ? tracked.BaseDb + (float)Mathf.LinearToDb(tracked.Gain) : tracked.BaseDb);
            if (tracked.Gain <= 0) player.Set("stream_paused", true);
        }
        else if (tracked.Held != CategoryPause.None)
        {
            if (player.CanProcess()) player.Set("stream_paused", false);
            tracked.Gain = tracked.Held == CategoryPause.Fade && _fadeIn > 0 && player.CanProcess() ? Math.Min(1, tracked.Gain + dt / _fadeIn) : 1;
            player.Set("volume_db", tracked.Gain < 1 ? tracked.BaseDb + (float)Mathf.LinearToDb(Math.Max(tracked.Gain, 0.0001)) : tracked.BaseDb);
            if (tracked.Gain >= 1) tracked.Held = CategoryPause.None;
        }
    }

    private CategoryPause RuleFor(Node player) =>
        player.Get("stream").As<AudioStream>() is { } stream && CategoryOf(stream) is { } category
            ? _state.Rule(SoundCategoryMix.Shared.Flags(category), category == _playerVoiceCategory)
            : CategoryPause.None;

    private string? CategoryOf(AudioStream stream)
    {
        if (!stream.HasMeta(SoundPathMeta)) return null;
        string path = stream.GetMeta(SoundPathMeta).AsString();
        bool voiceLine = path.Contains(VoiceFiles.PlayerVoiceMale, StringComparison.OrdinalIgnoreCase)
            || path.Contains(VoiceFiles.PlayerVoiceFemale, StringComparison.OrdinalIgnoreCase);
        return voiceLine ? _playerVoiceCategory : CategoryByPath.GetValueOrDefault(path);
    }
}

using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Terminals;

public static class TerminalOpener
{
    private sealed class Host(GameUI ui) : ITerminalActivationHost
    {
        public bool Show(TerminalFlowModel flow)
        {
            Playable.Clear();
            var menu = new TerminalMenu(flow);
            menu.ViewClosed += _ => StopTape();
            return ui.OpenMenu(menu);
        }

        public void Refuse(string reason) => ui.OpenMessage(reason, new[] { ("OK", 0) }, _ => { });
    }

    private sealed class RecordHost : IRecordTerminalHost
    {
        public double Seconds() => Clock();
        public int Seed() => Random.Shared.Next();
        public bool IsValid(string terminalId) => true;
        public ITagResolver? Tags(string terminalId) => UiRuntimeHost.AliasFor(terminalId);
        public void RunEntry(TerminalEntryRun entry) => TerminalFragmentRunner.RunEntry(entry);

        public double Guesses(string terminalId, double value)
        {
            using (LoadSession.Hold())
            {
                if (!GameLoader.HasLoadOrder)
                    return value;
                var perks = new RadicleBarterPerks(
                    LoadSession.Records,
                    PlayerPerks.Current,
                    string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current));
                return PlayerPerkValues.Apply(perks, PlayerPerkValues.HackingGuesses, value);
            }
        }
    }

    public const string HolotapeInSound = "UITerminalHolotapeIn";

    private static TerminalActivation? _handler;
    private static int _session = -1;

    public static IActivationHandler Handler() => new DelegateActivationHandler(
        target => target.Groups.Contains("terminals") && target.RefKey.Length > 0, Activate);

    public static double Clock() => Time.GetTicksMsec() / 1000.0;

    private static AudioStreamPlayer? _tape;
    private static (SceneRuntime Scenes, string Scene)? _tapeScene;

    private static void PlayTape(GameUI ui, IRecordReader reader, Holotape tape)
    {
        MenuSounds.PlayEditorId(ui, HolotapeInSound);
        if (tape is { Kind: HolotapeKind.Scene, Target: { } scene } && PlayHost.RuntimeOf(ui)?.Scenes is { } scenes)
        {
            StopTape();
            var start = scenes.Start(scene);
            if (start.Outcome == SceneStartOutcome.Started)
                _tapeScene = (scenes, scene);
            else
                GD.PushWarning($"[Terminal] holotape {tape.Key}: {start.Detail}");
            return;
        }
        if (tape is not { Kind: HolotapeKind.Sound, Target: { } target })
            return;
        StopTape();
        _tape = reader.EditorId(target) is { } sound ? MenuSounds.PlayEditorId(ui, sound) : null;
        if (_tape is null)
            GD.PushWarning($"[Terminal] holotape {tape.Key}: sound {target} could not be played");
    }

    public static void StopTape()
    {
        if (GodotObject.IsInstanceValid(_tape))
        {
            _tape!.Stop();
            _tape.QueueFree();
        }
        _tape = null;
        _tapeScene?.Scenes.Stop(_tapeScene.Value.Scene);
        _tapeScene = null;
    }

    private static readonly Dictionary<string, bool> Playable = new(StringComparer.Ordinal);

    private static bool CanPlay(Holotape tape)
    {
        if (tape.Kind == HolotapeKind.Sound)
            return true;
        if (tape is not { Kind: HolotapeKind.Scene, Target: { } scene })
            return false;
        if (Playable.TryGetValue(scene, out bool known))
            return known;
        if (PlayHost.RuntimeOf(GameUI.Current)?.Scenes is not { } scenes)
            return false;
        try
        {
            known = scenes.RunsAsTape(scene);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            GD.PushWarning($"[Terminal] holotape {tape.Key}: scene {scene} cannot be read: {ex.Message}");
            known = false;
        }
        return Playable[scene] = known;
    }

    private static ActivationResult Activate(ActivationTarget target)
    {
        var ui = GameUI.Current;
        if (ui is null)
            return new ActivationResult(ActivationStatus.Unhandled);
        try
        {
            if (_handler is null || _session != PlayHost.RecordSessionId)
            {
                var facts = UiRecordSources.Current() is { } sources
                    ? new RadicleLockFacts(sources.Records, key => PlayerItems.Current.CountOf(key) > 0)
                    : null;
                var records = PlayHost.CreateTerminalRecords(facts);
                var conditions = new PlayerTerminalConditions(new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current));
                string? dictionary = TerminalFragmentRunner.ReadDictionary();
                var options = dictionary is null ? new RecordTerminalOptions { NoWords = RecordTerminalOptions.MissingDictionaryText } : null;
                var source = new RecordTerminalSource(
                    records,
                    HackingDictionary.Parse(dictionary ?? string.Empty),
                    new RecordHost(),
                    options: options,
                    ledger: ContainerLedger.Current,
                    conditions: conditions);
                var reader = new RadicleRecordReader(GameLoader.Records);
                var withTapes = new HolotapeTerminalSource(source, reader,
                    () => PlayerItems.Current.Entries.Select(entry => entry.Id), tape => PlayTape(ui, reader, tape), playable: CanPlay);
                _handler = new TerminalActivation(withTapes, new Host(ui));
                _session = PlayHost.RecordSessionId;
            }
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Terminal] {target.RefKey}: record-backed terminal unavailable: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
        try
        {
            return _handler.Activate(target);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[Terminal] {target.RefKey}: {ex.Message}");
            return new ActivationResult(ActivationStatus.Unhandled);
        }
    }
}

using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Lockpick;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI.Bootstrap;
using System;
using System.Linq;

namespace OpenCommonwealth.UI.Terminals;

public static class TerminalSourceFactory
{
    private const string DictionaryPath = "Interface/FalloutDict.txt";

    private sealed class RecordHost(GameUI ui, Func<double> clock, Action<TerminalEntryRun> runEntry) : IRecordTerminalHost
    {
        public double Seconds() => clock();
        public int NextRecordSeed() => Random.Shared.Next();
        public bool IsValid(string terminalId) => true;
        public ITagResolver? Tags(string terminalId) => new TokenTextResolver(token => TokenName(terminalId, token),
            UiRuntimeHost.AliasFor(terminalId), new QuestTextResolver(_ => null, QuestHudSubscription.GlobalValue));

        private string? TokenName(string terminalId, string token)
        {
            if (ScriptRuntimeAccess.Of(ui)?.QuestAliases?.Grants.TextData.Form(terminalId, token) is not { } form) return null;
            if (UiRecordSources.Current() is not { } sources) return null;
            using (LoadSession.Hold()) return new RadicleReferenceNames(sources.Records).Name(form);
        }

        public void RunEntry(TerminalEntryRun entry) => runEntry(entry);

        public TerminalGmstSettings? Gmst()
        {
            if (UiRecordSources.Current() is not { } sources) return null;
            var directory = Fo4IniPaths.DefaultDirectory();
            if (!GameSettings.Fo4Ini.TryLoadLayered(directory, out var ini))
                GD.PushWarning($"[Terminal] a Fallout4 INI in {directory} could not be read; using the remaining settings.");
            using (LoadSession.Hold()) return TerminalGmstSettings.Read(sources.Records, ini);
        }

        public int HackerRank(string terminalId)
        {
            if (UiRecordSources.Current() is not { } sources) return 3;
            using (LoadSession.Hold())
                return DevicePerkGates.RankOf(sources.Records, DevicePerkGates.HackerPerks, PlayerPerks.Current.RankOf);
        }

        public double Guesses(string terminalId, double value) => WithPerks(PlayerPerkValues.HackingGuesses, value);

        public double Lockout(string terminalId, double seconds) => WithPerks(PlayerPerkValues.TerminalLockoutTime, seconds);

        private static double WithPerks(byte entry, double value)
        {
            using (LoadSession.Hold())
            {
                if (!GameLoader.HasLoadOrder)
                    return value;
                var perks = new RadicleBarterPerks(
                    LoadSession.Records,
                    PlayerPerks.Current,
                    string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => UiRecordSources.Current()?.Records, keywords: () => EngineLiveState.Store.Keywords));
                return PlayerPerkValues.Apply(perks, entry, value);
            }
        }

        public float Intelligence(string terminalId)
        {
            var node = ActorRegistry.Player?.Node is { } held && GodotObject.IsInstanceValid(held) ? held : null;
            var actors = ScriptRuntimeAccess.Of(node)?.Session?.Services?.ActorState;
            var playerBase = node?.GetMeta("fo4_base_form_key", "").AsString() ?? "";
            if (!PlayRecordAccess.TryReadActiveRecords(records =>
            {
                var avKey = ActorValues.KeyFor(records, "Intelligence");
                double? recordBase = PlayRecordAccess.TryParseFormKey(playerBase, out var key)
                    ? ActorValues.RecordBase(records, key, "Intelligence")
                    : null;
                return ResolvePlayerIntelligence(actors, avKey, recordBase);
            }, out var value, ex => GD.PushWarning($"[Terminal] player Intelligence read failed: {ex.Message}")))
                return float.NaN;
            return value;
        }
    }

    public static float ResolvePlayerIntelligence(IActorStateService? actors, string? avKey, double? recordBase)
    {
        if (actors is not null && !string.IsNullOrWhiteSpace(avKey)
            && actors.TryGetActorValue(PlayerIdentity.PlayerRefKey, avKey, out var entry)
            && double.IsFinite(entry.CurrentValue))
            return (float)entry.CurrentValue;
        return recordBase is { } fallback && double.IsFinite(fallback) ? (float)fallback : float.NaN;
    }

    public static ITerminalSource CreateSource(GameUI ui, Func<double> clock, Action<TerminalEntryRun> runEntry)
    {
        var facts = UiRecordSources.Current() is { } sources
            ? new RadicleLockFacts(sources.Records, key => PlayerItems.Current.CountOf(key) > 0)
            : null;
        var records = PlayRecordAccess.CreateTerminalRecords(facts);
        var conditions = new PlayerTerminalConditions(
            new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => UiRecordSources.Current()?.Records, keywords: () => EngineLiveState.Store.Keywords),
            () => EngineLiveState.Store.CurrentQuests,
            () => PlayRecordAccess.TryReadRecords(records => RadiclePackageSource.LivePlayerSex(records.Environment), out var sex, ex => GD.PushWarning($"[Terminal] player sex read failed: {ex.Message}")) ? sex : null);
        string? dictionary = ReadDictionary();
        // Requires: main thread only, under a load-session hold; the GMST tuning is read live and a missing row keeps the existing hacking rules untouched.
        HackingTuning? tuning = null;
        using (LoadSession.Hold())
        {
            if (UiRecordSources.Current() is { } held && GameLoader.HasLoadOrder)
                tuning = held.HackingTuning();
        }
        var options = dictionary is null
            ? new RecordTerminalOptions { NoWords = RecordTerminalOptions.MissingDictionaryText, Tuning = tuning }
            : new RecordTerminalOptions { Tuning = tuning };
        var source = new RecordTerminalSource(
            records,
            HackingDictionary.Parse(dictionary ?? string.Empty),
            new RecordHost(ui, clock, runEntry),
            options: options,
            ledger: ContainerLedger.Current,
            conditions: conditions);
        source.HackXpAwarded += award => PlayerXp.Reward(award.Xp, true);
        RadicleRecordReader reader;
        using (var scope = new RecordReadScope())
            reader = new RadicleRecordReader(scope.Records);
        return new HolotapeTerminalSource(
            source,
            reader,
            () => PlayerItems.Current.Entries.Select(entry => entry.Id),
            tape => TerminalHolotapePlayer.PlayTape(ui, reader, tape),
            playable: TerminalHolotapePlayer.CanPlay);
    }

    public static string? ReadDictionary()
    {
        string? text = PlayRecordAccess.ReadDataText(DictionaryPath, out var archiveError);
        if (archiveError is not null)
            GD.PushWarning($"[Terminal] {DictionaryPath}: archive read failed: {archiveError.Message}");
        else if (text is null)
            GD.PushWarning($"[Terminal] {DictionaryPath} was not found in the data roots or the game archives; locked terminals cannot be hacked.");
        return text;
    }
}

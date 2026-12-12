using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Terminals;
using OpenCommonwealth.Services.Ui.TextTags;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using System;
using System.Linq;

namespace OpenCommonwealth.UI.Terminals;

internal static class TerminalSourceFactory
{
    private const string DictionaryPath = "Interface/FalloutDict.txt";

    private sealed class RecordHost(Func<double> clock, Action<TerminalEntryRun> runEntry) : IRecordTerminalHost
    {
        public double Seconds() => clock();
        public int NextRecordSeed() => Random.Shared.Next();
        public bool IsValid(string terminalId) => true;
        public ITagResolver? Tags(string terminalId) => UiRuntimeHost.AliasFor(terminalId);
        public void RunEntry(TerminalEntryRun entry) => runEntry(entry);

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
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => UiRecordSources.Current()?.Records));
                return PlayerPerkValues.Apply(perks, PlayerPerkValues.HackingGuesses, value);
            }
        }
    }

    public static ITerminalSource CreateSource(GameUI ui, Func<double> clock, Action<TerminalEntryRun> runEntry)
    {
        var facts = UiRecordSources.Current() is { } sources
            ? new RadicleLockFacts(sources.Records, key => PlayerItems.Current.CountOf(key) > 0)
            : null;
        var records = PlayRecordAccess.CreateTerminalRecords(facts);
        var conditions = new PlayerTerminalConditions(new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, records: () => UiRecordSources.Current()?.Records));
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
            new RecordHost(clock, runEntry),
            options: options,
            ledger: ContainerLedger.Current,
            conditions: conditions);
        var reader = new RadicleRecordReader(GameLoader.Records);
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

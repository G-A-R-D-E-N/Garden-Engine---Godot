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
            UiRuntimeHost.AliasFor(terminalId), new QuestTextResolver(ResolveQuestAlias, QuestHudSubscription.GlobalValue));

        private string? ResolveQuestAlias(string aliasName)
        {
            var session = ScriptRuntimeAccess.Of(ui)?.Session;
            if (session?.Services?.QuestScenes is not { } live)
                return null;
            var quests = session.QuestStages.Capture().Quests;
            if (quests.Count == 0)
                return null;
            return PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var refNames = new RadicleReferenceNames(reader);
                foreach (var quest in quests)
                {
                    if (quest.State != Services.Papyrus.Quest.QuestState.Running)
                        continue;
                    if (!GameLoader.TryParseKey(quest.Quest, out var key) || records.ReadQuestStructure(key) is not { } read)
                        continue;
                    var alias = read.Structure.Aliases.FirstOrDefault(entry => entry.NameBytes is { } bytes
                        && aliasName.Equals(GameText.Decode(bytes).TrimEnd('\0'), StringComparison.OrdinalIgnoreCase));
                    if (alias?.Id is not { } id)
                        continue;
                    if (alias.Kind == Radicle.Interop.Native.QuestAliasKind.Location)
                    {
                        if (live.TryGetAliasLocation(quest.Quest, (int)id, out var loc) && loc is { Length: > 0 }
                            && reader.Name(loc) is { Length: > 0 } locName)
                            return locName;
                    }
                    else if (live.ResolveAlias(quest.Quest, id.ToString(System.Globalization.CultureInfo.InvariantCulture)) is { Length: > 0 } refKey
                        && refNames.Name(refKey) is { Length: > 0 } targetName)
                    {
                        return targetName;
                    }
                }
                return (string?)null;
            }, out var found, ex => GD.PushWarning($"[Terminal] quest alias token '{aliasName}' failed: {ex.Message}")) ? found : null;
        }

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

        public IPerkTierGate PerkTiers(string terminalId) =>
            UiRecordSources.Current() is null ? UnrestrictedPerkTiers.Instance : new SessionTiers();

        private sealed class SessionTiers : IPerkTierGate
        {
            private EntryPointPerkTiers? _inner;

            public double LockpickReach(string playerKey) => Read(tiers => tiers.LockpickReach(playerKey));

            public double HackingReach(string playerKey) => Read(tiers => tiers.HackingReach(playerKey));

            public bool EvidenceComplete(string playerKey, byte entry) => Read(tiers => tiers.EvidenceComplete(playerKey, entry));

            private T Read<T>(Func<EntryPointPerkTiers, T> read)
            {
                using (LoadSession.Hold())
                    return read(_inner ??= new EntryPointPerkTiers(Perks(), UiRecordSources.Current()?.Records));
            }
        }

        public double Guesses(string terminalId, double value) => WithPerks(PlayerPerkValues.HackingGuesses, value);

        public double Lockout(string terminalId, double seconds) => WithPerks(PlayerPerkValues.TerminalLockoutTime, seconds);

        private static RadicleBarterPerks? Perks() =>
            GameLoader.HasLoadOrder
                ? new RadicleBarterPerks(
                    LoadSession.Records,
                    PlayerPerks.Current,
                    string.Empty,
                    new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current, records: () => UiRecordSources.Current()?.Records, keywords: () => EngineLiveState.Store.Keywords))
                : null;

        private static double WithPerks(byte entry, double value)
        {
            using (LoadSession.Hold())
                return PlayerPerkValues.Apply(Perks(), entry, value);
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
        byte[]? dictionary = ReadDictionary();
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
            HackingDictionary.Parse(dictionary),
            new RecordHost(ui, clock, runEntry),
            options: options,
            ledger: ContainerLedger.Current,
            conditions: conditions);
        source.HackXpAwarded += award => PlayerXp.Reward(award.Xp, false);
        source.TerminalUnlocked += OnTerminalUnlocked;
        RadicleRecordReader reader;
        using (var scope = new RecordReadScope())
            reader = new RadicleRecordReader(scope.Records);
        return new HolotapeTerminalSource(
            source,
            reader,
            () => PlayerItems.Current.Entries.Select(entry => entry.Id),
            tape => TerminalHolotapePlayer.PlayTape(ui, reader, tape),
            playable: TerminalHolotapePlayer.CanPlay,
            inserted: terminalId => InsertedHolotapes(reader, records, terminalId),
            tryEject: (terminalId, tape) => EjectHolotape(records, reader, terminalId, tape));
    }

    public static bool TryTransferEjectedHolotape(
        ContainerLedger ledger,
        PlayerItems playerItems,
        IRecordReader reader,
        ITerminalRecords records,
        string terminalId,
        string tapeKey)
    {
        if (string.IsNullOrWhiteSpace(tapeKey)) return false;
        var stored = ledger.Find(terminalId);
        if (stored is null)
        {
            if (records.Placement(terminalId)?.BaseKey is not { Length: > 0 } baseKey
                || reader.ContainerItems(baseKey) is not { } baseItems)
                return false;
            stored = ledger.Freeze(terminalId, baseItems);
        }
        var match = stored.Entries.FirstOrDefault(entry =>
            entry.Count > 0 && string.Equals(entry.Id, tapeKey, StringComparison.OrdinalIgnoreCase));
        if (match is null) return false;
        if (!playerItems.CanAdd(match.Id, match.State, 1)) return false;
        if (!stored.Remove(match.Id, match.State, 1)) return false;
        playerItems.Add(match.Id, match.State, 1);
        return true;
    }

    private static bool EjectHolotape(ITerminalRecords records, IRecordReader reader, string terminalId, Holotape tape) =>
        TryTransferEjectedHolotape(ContainerLedger.Current, PlayerItems.Current, reader, records, terminalId, tape.Key);

    private static void OnTerminalUnlocked(string refKey)
    {
        PlayerStats.Current.Add(PlayerStats.TerminalsHacked);
        if (ReferenceEnable.Find(refKey) is not { } node || !GodotObject.IsInstanceValid(node))
            return;
        var runtime = ScriptRuntimeAccess.Of(node);
        if (runtime?.Session is not { } session)
            return;
        if (ScriptRuntimeAccess.OwnerOf?.Invoke(node, out var owner) != true)
            return;
        var args = new[] { Services.Papyrus.Vm.PapyrusValue.FromObject(new Services.Papyrus.Vm.EngineObjectReference(PlayerIdentity.PlayerRefKey)) };
        Callable.From(() =>
        {
            if (!ReferenceEquals(runtime.Session, session))
                return;
            session.SendToReferenceAndAliases("OnUnlock", owner, args);
        }).CallDeferred();
    }

    private static System.Collections.Generic.IEnumerable<string> InsertedHolotapes(IRecordReader reader, ITerminalRecords records, string terminalId)
    {
        if (ContainerLedger.Current.Find(terminalId) is { } stored)
            return stored.Entries.Where(entry => entry.Count > 0).Select(entry => entry.Id);
        if (records.Placement(terminalId)?.BaseKey is { Length: > 0 } baseKey
            && reader.ContainerItems(baseKey) is { Count: > 0 } baseItems)
            return baseItems.Where(stack => stack.Count > 0).Select(stack => stack.Id);
        return Array.Empty<string>();
    }

    public static byte[]? ReadDictionary()
    {
        byte[]? bytes = PlayRecordAccess.ReadDataBytes(DictionaryPath, out var archiveError);
        if (archiveError is not null)
            GD.PushWarning($"[Terminal] {DictionaryPath}: archive read failed: {archiveError.Message}");
        else if (bytes is null)
            GD.PushWarning($"[Terminal] {DictionaryPath} was not found in the data roots or the game archives; locked terminals cannot be hacked.");
        return bytes;
    }
}

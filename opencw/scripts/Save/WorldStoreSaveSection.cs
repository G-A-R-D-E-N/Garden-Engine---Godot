using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI.Menus;

namespace OpenCommonwealth;

internal interface IWorldStoreSaveProvider
{
    int PlayerLevel { get; }
    void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections);
    void ValidateSections(IReadOnlyDictionary<string, byte[]> sections);
    Dictionary<string, byte[]> CaptureSections(double nowSeconds);
    void ApplySections(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds);
    bool HasAutosaveContent(double nowSeconds);
    void ResetForNewGame();
    void EnsureExperienceCurve();
}

internal sealed class WorldStoreSaveSection : IWorldStoreSaveProvider
{
    private const string ScriptMusicSection = "audio.scriptmusic.json";

    public int PlayerLevel => PlayerExperience.Current.Level;

    public void EnsureExperienceCurve() => PlayerXp.EnsureCurve();

    public void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections)
    {
        Copy(ContainerStateSave.Sections(ContainerLedger.Current, PlayerItems.Current, nowSeconds), sections);
        Copy(PlayerPerks.Current.Sections(), sections);
        Copy(PlayerFactions.Current.Sections(), sections);
        Copy(ActorFactions.Current.Sections(), sections);
        Copy(GlobalVariables.Current.Sections(), sections);
        Copy(PlayerStats.Current.Sections(), sections);
        Copy(PlayerExperience.Current.Sections(), sections);
        Copy(PlayerSettlements.Current.Sections(), sections);
        Copy(CrimeLedger.Current.Sections(), sections);
        Copy(BuiltObjectLedger.Current.Sections(), sections);
        Copy(WorkshopPowerGrid.Current.Sections(), sections);
        Copy(SettlerAssignments.Current.Sections(), sections);
        Copy(SupplyLineGraph.Current.Sections(), sections);
        Copy(SettlementRoutes.Current.Sections(), sections);
        Copy(SettlementHappinessLedger.Current.Sections(), sections);
        Copy(DroppedItemStates.Current.Sections(), sections);
        Copy(SpeechChallenges.Current.Sections(), sections);
        Copy(BookAndSleepHost.Current.Ledger.Sections(), sections);
        Copy(PlayerFavourites.Current.Sections(), sections);
        Copy(AutosaveCellResetHost.Service.Sections(), sections);
        Copy(HarvestedPlants.Current.Sections(), sections);
        Copy(WorldRadioReceivers.Sections(), sections);
        Copy(ScriptedLockLevels.Current.Sections(), sections);
        Copy(DestroyedReferences.Current.Sections(), sections);
        Copy(PlacedRows.Actors.Sections(), sections);
        Copy(PlacedRows.Mines.Sections(), sections);
        var music = ScriptMusic.Shared.OldestFirst().Select(type => type.Key).ToArray();
        if (music.Length > 0) sections[ScriptMusicSection] = JsonSerializer.SerializeToUtf8Bytes(music);
    }

    public void ValidateSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        ContainerStateSave.Apply(sections, new ContainerLedger(), new PlayerItems());
        new PlayerPerks().Apply(sections);
        new OpenCommonwealth.Services.Ui.Menus.BookReadLedger().Apply(sections);
        new PlayerFactions().Apply(sections);
        ActorFactions.Parse(sections);
        GlobalVariables.Parse(sections);
        new PlayerStats().Apply(sections);
        new PlayerExperience().Apply(sections);
        new PlayerSettlements().Apply(sections);
        new CrimeLedger().Apply(sections);
        new BuiltObjectLedger().Apply(sections);
        new WorkshopPowerGrid().Apply(sections);
        new SettlerAssignments().Apply(sections);
        new SupplyLineGraph().Apply(sections);
        new SettlementRoutes().Apply(sections);
        new SettlementHappinessLedger().Apply(sections);
        new DroppedItemStates().Apply(sections);
        new SpeechChallenges().Apply(sections);
        new BookReadLedger().Apply(sections);
        new PlayerFavourites().Apply(sections);
        new OpenCommonwealth.Services.Simulation.AutosaveCellResetService(null).Apply(sections);
        new HarvestedPlants().Apply(sections);
        RequireShape(sections, WorldRadioReceivers.SectionName, root => root is JsonArray rows && rows.All(row =>
            row is JsonObject fields && Is<string>(fields["ref"]) && Is<bool>(fields["on"]) && (fields["tuned"] is null || Is<string>(fields["tuned"]))));
        RequireShape(sections, WorldRadioReceivers.ChoiceSectionName, root => root is JsonObject map && map.All(pair => Is<bool>(pair.Value)));
        RequireShape(sections, ScriptedLockLevels.SectionName, root => root is JsonObject map && map.All(pair => Is<int>(pair.Value)));
        RequireShape(sections, DestroyedReferences.SectionName, root => root is JsonArray rows && rows.All(Is<string>));
        RequireShape(sections, ScriptMusicSection, root => root is JsonArray rows && rows.All(Is<string>));
        PlacedRows.NewActors().Validate(sections);
        PlacedRows.NewMines().Validate(sections);
    }

    private static bool Is<T>(JsonNode? node) => node is JsonValue value && value.TryGetValue(out T? _);

    // Their Apply skips damaged data without a word, so a damaged section has to refuse the load here.
    private static void RequireShape(IReadOnlyDictionary<string, byte[]> sections, string name, Func<JsonNode?, bool> shape)
    {
        if (!sections.TryGetValue(name, out var payload)) return;
        try
        {
            if (shape(JsonNode.Parse(payload))) return;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new FormatException($"{name} is malformed", ex);
        }
        throw new FormatException($"{name} is malformed");
    }

    public Dictionary<string, byte[]> CaptureSections(double nowSeconds)
    {
        var snapshot = new Dictionary<string, byte[]>();
        WriteSections(nowSeconds, snapshot);
        return snapshot;
    }

    public void ApplySections(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds)
    {
        ContainerStateSave.Apply(sections, ContainerLedger.Current, PlayerItems.Current, nowSeconds);
        PlayerPerks.Current.Apply(sections);
        PlayerFactions.Current.Apply(sections);
        ActorFactions.Current.Apply(sections);
        GlobalVariables.Current.Apply(sections);
        PlayerStats.Current.Apply(sections);
        PlayerExperience.Current.Apply(sections);
        PlayerSettlements.Current.Apply(sections);
        CrimeLedger.Current.Apply(sections);
        BuiltObjectLedger.Current.Apply(sections);
        WorkshopPowerGrid.Current.Apply(sections);
        SettlerAssignments.Current.Apply(sections);
        SupplyLineGraph.Current.Apply(sections);
        SettlementRoutes.Current.Apply(sections);
        SettlementHappinessLedger.Current.Apply(sections);
        DroppedItemStates.Current.Apply(sections);
        SpeechChallenges.Current.Apply(sections);
        BookAndSleepHost.Current.Ledger.Apply(sections);
        PlayerFavourites.Current.Apply(sections);
        AutosaveCellResetHost.Service.Apply(sections);
        HarvestedPlants.Current.Apply(sections);
        WorldRadioReceivers.Apply(sections);
        ScriptedLockLevels.Current.Apply(sections);
        DestroyedReferences.Current.Apply(sections);
        PlacedRows.Actors.Apply(sections);
        PlacedRows.Mines.Apply(sections);
        StopScriptMusic();
        if (sections.TryGetValue(ScriptMusicSection, out var music))
            foreach (var key in JsonSerializer.Deserialize<string[]>(music)!) CellAudio.SetScriptMusic(key, true);
    }

    public bool HasAutosaveContent(double nowSeconds) =>
        !ContainerLedger.Current.IsEmpty
        || ContainerLedger.Current.Lockouts.Any(pair => pair.Value > nowSeconds)
        || PlayerItems.Current.Stacks.Count > 0
        || !PlayerPerks.Current.IsEmpty
        || !OpenCommonwealth.UI.Menus.BookAndSleepHost.Current.Ledger.IsEmpty
        || !PlayerFactions.Current.IsEmpty
        || !ActorFactions.Current.IsEmpty
        || !GlobalVariables.Current.IsEmpty
        || !PlayerStats.Current.IsEmpty
        || !PlayerExperience.Current.IsEmpty
        || !PlayerSettlements.Current.IsEmpty
        || !CrimeLedger.Current.IsEmpty
        || !BuiltObjectLedger.Current.IsEmpty
        || !WorkshopPowerGrid.Current.IsEmpty
        || !SettlerAssignments.Current.IsEmpty
        || !SupplyLineGraph.Current.IsEmpty
        || !SettlementRoutes.Current.IsEmpty
        || !SettlementHappinessLedger.Current.IsEmpty
        || !DroppedItemStates.Current.IsEmpty
        || !SpeechChallenges.Current.IsEmpty
        || !BookAndSleepHost.Current.Ledger.IsEmpty
        || PlayerFavourites.Current.Slots.Any(slot => slot is not null)
        || !HarvestedPlants.Current.IsEmpty
        || !WorldRadioReceivers.IsEmpty
        || !ScriptedLockLevels.Current.IsEmpty
        || !DestroyedReferences.Current.IsEmpty
        || !PlacedRows.Actors.IsEmpty
        || !PlacedRows.Mines.IsEmpty
        || ScriptMusic.Shared.Top is not null;

    public void ResetForNewGame()
    {
        CrimeLedger.Current.Clear();
        PlayerFactions.Current.Clear();
        ActorFactions.Current.Clear();
        GlobalVariables.Current.Clear();
        PlayerStats.Current.Clear();
        PlayerExperience.Current.Clear();
        PlayerSettlements.Current.Clear();
        SettlerAssignments.Current.Clear();
        SupplyLineGraph.Current.Clear();
        SettlementRoutes.Current.Clear();
        SettlementHappinessLedger.Current.Clear();
        DroppedItemStates.Current.Clear();
        SpeechChallenges.Current.Clear();
        BookAndSleepHost.Current.Ledger.Clear();
        ContainerLedger.Current.Clear();
        PlayerItems.Current.Clear();
        PlayerPerks.Current.Clear();
        BuiltObjectLedger.Current.Clear();
        WorkshopPowerGrid.Current.Clear();
        PlayerFavourites.Current.Clear();
        AutosaveCellResetHost.Service.Clear();
        HarvestedPlants.Current.Clear();
        WorldRadioReceivers.Clear();
        ScriptedLockLevels.Current.Clear();
        DestroyedReferences.Current.Clear();
        PlacedRows.Actors.Clear();
        PlacedRows.Mines.Clear();
        StopScriptMusic();
    }

    private static void StopScriptMusic()
    {
        foreach (var type in ScriptMusic.Shared.OldestFirst()) CellAudio.SetScriptMusic(type.Key, false);
    }

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}

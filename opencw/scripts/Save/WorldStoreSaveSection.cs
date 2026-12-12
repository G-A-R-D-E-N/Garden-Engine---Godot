using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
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
        || !BookAndSleepHost.Current.Ledger.IsEmpty;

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
    }

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}

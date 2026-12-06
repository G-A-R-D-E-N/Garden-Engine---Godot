using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;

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
        Copy(SettlerAssignments.Current.Sections(), sections);
        Copy(DroppedItemStates.Current.Sections(), sections);
    }

    public void ValidateSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        ContainerStateSave.Apply(sections, new ContainerLedger(), new PlayerItems());
        new PlayerPerks().Apply(sections);
        new PlayerFactions().Apply(sections);
        ActorFactions.Parse(sections);
        GlobalVariables.Parse(sections);
        new PlayerStats().Apply(sections);
        new PlayerExperience().Apply(sections);
        new PlayerSettlements().Apply(sections);
        new CrimeLedger().Apply(sections);
        new BuiltObjectLedger().Apply(sections);
        new SettlerAssignments().Apply(sections);
        new DroppedItemStates().Apply(sections);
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
        SettlerAssignments.Current.Apply(sections);
        DroppedItemStates.Current.Apply(sections);
    }

    public bool HasAutosaveContent(double nowSeconds) =>
        !ContainerLedger.Current.IsEmpty
        || ContainerLedger.Current.Lockouts.Any(pair => pair.Value > nowSeconds)
        || PlayerItems.Current.Stacks.Count > 0
        || !PlayerPerks.Current.IsEmpty
        || !PlayerFactions.Current.IsEmpty
        || !ActorFactions.Current.IsEmpty
        || !GlobalVariables.Current.IsEmpty
        || !PlayerStats.Current.IsEmpty
        || !PlayerExperience.Current.IsEmpty
        || !PlayerSettlements.Current.IsEmpty
        || !CrimeLedger.Current.IsEmpty
        || !BuiltObjectLedger.Current.IsEmpty
        || !SettlerAssignments.Current.IsEmpty
        || !DroppedItemStates.Current.IsEmpty;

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
        DroppedItemStates.Current.Clear();
        ContainerLedger.Current.Clear();
        PlayerItems.Current.Clear();
        PlayerPerks.Current.Clear();
        BuiltObjectLedger.Current.Clear();
    }

    private static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}

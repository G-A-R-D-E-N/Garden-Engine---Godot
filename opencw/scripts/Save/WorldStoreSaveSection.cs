using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Simulation.Services;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.UI.Menus;
using ActorTemplateChoices = OpenCommonwealth.Services.Ui.Records.ActorTemplateChoices;

namespace OpenCommonwealth;

internal interface IWorldStoreSaveProvider
{
    int PlayerLevel { get; }
    void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections);
    void ValidateSections(IReadOnlyDictionary<string, byte[]> sections);
    Dictionary<string, byte[]> CaptureSections(double nowSeconds);
    Action CaptureShaderRollback();
    void ApplySections(IReadOnlyDictionary<string, byte[]> sections, double nowSeconds);
    bool HasAutosaveContent(double nowSeconds);
    void ResetForNewGame();
    void EnsureExperienceCurve();
}

internal sealed class WorldStoreSaveSection : IWorldStoreSaveProvider
{
    private const string ScriptMusicSection = "audio.scriptmusic.json";
    private const string EffectShaderSection = "world.effectshaders.json";

    private static AudioVisualService? Effects => LiveVisualEffects.Active?.Service as AudioVisualService;

    public Action CaptureShaderRollback() => Effects?.CaptureShadersForRollback(Has3D) ?? (() => { });

    private static bool Has3D(string reference) => NifAnimationClipSource.NodeOf(reference) is { } node && node.IsInsideTree();

    public int PlayerLevel => PlayerExperience.Current.Level;

    public void EnsureExperienceCurve() => PlayerXp.EnsureCurve();

    private static double BuffClockSeconds() => System.Environment.TickCount64 / 1000.0;

    private static double BuffGameHours() => OpenCommonwealth.Lighting.EnvironmentController.Active?.Clock?.TotalHours ?? double.NaN;

    public void WriteSections(double nowSeconds, IDictionary<string, byte[]> sections)
    {
        Copy(ContainerStateSave.Sections(ContainerLedger.Current, PlayerItems.Current, nowSeconds), sections);
        Copy(PlayerPerks.Current.Sections(), sections);
        Copy(ActorPerks.Current.Sections(), sections);
        Copy(DynamicFormIdAllocator.Current.Sections(), sections);
        Copy(PlayerFactions.Current.Sections(), sections);
        Copy(ActorFactions.Current.Sections(), sections);
        Copy(GlobalVariables.Current.Sections(), sections);
        Copy(GameSettingOverrides.Current.Sections(), sections);
        Copy(PlayerStats.Current.Sections(), sections);
        Copy(PlayerExperience.Current.Sections(), sections);
        Copy(IdiotSavantState.Current.Sections(BuffClockSeconds(), BuffGameHours()), sections);
        Copy(CompanionAffinityStore.Current.Sections(), sections);
        Copy(PlayerSettlements.Current.Sections(), sections);
        Copy(CrimeLedger.Current.Sections(), sections);
        Copy(BuiltObjectLedger.Current.Sections(), sections);
        Copy(WorkshopDeletedItems.Current.Sections(), sections);
        Copy(WorkshopPowerGrid.Current.Sections(), sections);
        Copy(SettlerAssignments.Current.Sections(), sections);
        Copy(SupplyLineGraph.Current.Sections(), sections);
        Copy(SettlementRoutes.Current.Sections(), sections);
        Copy(SettlementHappinessLedger.Current.Sections(), sections);
        Copy(SettlementProgressLedger.Current.Sections(), sections);
        Copy(SettlementAttackService.Current.Sections(), sections);
        Copy(DroppedItemStates.Current.Sections(), sections);
        Copy(SpeechChallenges.Current.Sections(), sections);
        Copy(SaidLines.Current.Sections(), sections);
        Copy(BookAndSleepHost.Current.Ledger.Sections(), sections);
        Copy(PlayerFavourites.Current.Sections(), sections);
        Copy(AutosaveCellResetHost.Service.Sections(), sections);
        Copy(HarvestedPlants.Current.Sections(), sections);
        Copy(WorldRadioReceivers.Sections(), sections);
        Copy(ScriptedLockLevels.Current.Sections(), sections);
        Copy(DestroyedReferences.Current.Sections(), sections);
        Copy(NativeWorldState.Current.Sections(), sections);
        Copy(PlacedRows.Actors.Sections(), sections);
        Copy(PlacedRows.Objects.Sections(), sections);
        Copy(PlacedRows.Mines.Sections(), sections);
        Copy(ActorTemplateChoices.Current.Sections(), sections);
        Copy(DiseaseLedger.Current.Sections(), sections);
        Copy(OffscreenSimulation.Sections(), sections);
        var music = ScriptMusic.Shared.SavedKeys();
        if (music.Length > 0) sections[ScriptMusicSection] = JsonSerializer.SerializeToUtf8Bytes(music);
        if (Effects?.SaveEffectShaders(Has3D) is { Count: > 0 } shaders) sections[EffectShaderSection] = JsonSerializer.SerializeToUtf8Bytes(shaders);
    }

    public void ValidateSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        ContainerStateSave.Apply(sections, new ContainerLedger(), new PlayerItems());
        new PlayerPerks().Apply(sections);
        new OpenCommonwealth.Services.ActorPerks().Apply(sections);
        new OpenCommonwealth.Services.DynamicFormIdAllocator().Apply(sections);
        new OpenCommonwealth.Services.Ui.Menus.BookReadLedger().Apply(sections);
        new PlayerFactions().Apply(sections);
        ActorFactions.Parse(sections);
        GlobalVariables.Parse(sections);
        GameSettingOverrides.Parse(sections);
        new PlayerStats().Apply(sections);
        new PlayerExperience().Apply(sections);
        new IdiotSavantState().Apply(sections, BuffClockSeconds(), BuffGameHours());
        new CompanionAffinityStore().Apply(sections);
        new PlayerSettlements().Apply(sections);
        new CrimeLedger().Apply(sections);
        new BuiltObjectLedger().Apply(sections);
        new WorkshopDeletedItems().Apply(sections);
        new WorkshopPowerGrid().Apply(sections);
        new SettlerAssignments().Apply(sections);
        new SupplyLineGraph().Apply(sections);
        new SettlementRoutes().Apply(sections);
        new SettlementHappinessLedger().Apply(sections);
        new SettlementProgressLedger().Apply(sections);
        new SettlementAttackService().Apply(sections);
        new DroppedItemStates().Apply(sections);
        new SpeechChallenges().Apply(sections);
        new SaidLines().Apply(sections);
        new BookReadLedger().Apply(sections);
        new PlayerFavourites().Apply(sections);
        new OpenCommonwealth.Services.Simulation.AutosaveCellResetService(null).Apply(sections);
        new HarvestedPlants().Apply(sections);
        new NativeWorldState().Apply(sections);
        new ActorTemplateChoices().Apply(sections);
        new DiseaseLedger().Apply(sections);
        OpenCommonwealth.Services.Offscreen.OffscreenSave.Read(sections);
        RequireShape(sections, WorldRadioReceivers.SectionName, root => root is JsonArray rows && rows.All(row =>
            row is JsonObject fields && Is<string>(fields["ref"]) && Is<bool>(fields["on"]) && (fields["tuned"] is null || Is<string>(fields["tuned"]))));
        RequireShape(sections, WorldRadioReceivers.ChoiceSectionName, root => root is JsonObject map && map.All(pair => Is<bool>(pair.Value)));
        RequireShape(sections, ScriptedLockLevels.SectionName, root => root is JsonObject map && map.All(pair => Is<int>(pair.Value)));
        RequireShape(sections, DestroyedReferences.SectionName, root => root is JsonArray rows && rows.All(Is<string>));
        RequireShape(sections, ScriptMusicSection, root => root is JsonArray rows && rows.All(Is<string>));
        RequireShape(sections, EffectShaderSection, root => root is JsonArray rows && rows.All(row =>
            row is JsonObject fields && Is<string>(fields["Target"]) && Is<string>(fields["Shader"]) && Is<double>(fields["Seconds"])));
        PlacedRows.NewActors().Validate(sections);
        PlacedRows.NewObjects().Validate(sections);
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
        SettlementLiveStats.Current.Clear();
        SettlementSim.Clear();
        ContainerStateSave.Apply(sections, ContainerLedger.Current, PlayerItems.Current, nowSeconds);
        PlayerPerks.Current.Apply(sections);
        ActorPerks.Current.Apply(sections);
        DynamicFormIdAllocator.Current.Apply(sections);
        PlayerFactions.Current.Apply(sections);
        ActorFactions.Current.Apply(sections);
        GlobalVariables.Current.Apply(sections);
        GameSettingOverrides.Current.Apply(sections);
        PlayerStats.Current.Apply(sections);
        PlayerExperience.Current.Apply(sections);
        IdiotSavantState.Current.Apply(sections, BuffClockSeconds(), BuffGameHours());
        CompanionAffinityStore.Current.Apply(sections);
        PlayerSettlements.Current.Apply(sections);
        CrimeLedger.Current.Apply(sections);
        BuiltObjectLedger.Current.Apply(sections);
        WorkshopDeletedItems.Current.Apply(sections);
        WorkshopPowerGrid.Current.Apply(sections);
        SettlerAssignments.Current.Apply(sections);
        SupplyLineGraph.Current.Apply(sections);
        SettlementRoutes.Current.Apply(sections);
        SettlementHappinessLedger.Current.Apply(sections);
        SettlementProgressLedger.Current.Apply(sections);
        SettlementAttackService.Current.Apply(sections);
        DroppedItemStates.Current.Apply(sections);
        SpeechChallenges.Current.Apply(sections);
        SaidLines.Current.Apply(sections);
        BookAndSleepHost.Current.Ledger.Apply(sections);
        PlayerFavourites.Current.Apply(sections);
        AutosaveCellResetHost.Service.Apply(sections);
        HarvestedPlants.Current.Apply(sections);
        WorldRadioReceivers.Apply(sections);
        ScriptedLockLevels.Current.Apply(sections);
        DestroyedReferences.Current.Apply(sections);
        NativeWorldState.Current.Apply(sections);
        PlacedRows.Actors.Apply(sections);
        PlacedRows.Objects.Apply(sections);
        PlacedRows.Mines.Apply(sections);
        ActorTemplateChoices.Current.Apply(sections);
        DiseaseLedger.Current.Apply(sections);
        OffscreenSimulation.Restore(sections);
        Effects?.LoadEffectShaders(sections.TryGetValue(EffectShaderSection, out var shaders)
            ? JsonSerializer.Deserialize<SavedShaderEffect[]>(shaders)! : [], Has3D);
        StopScriptMusic();
        if (sections.TryGetValue(ScriptMusicSection, out var music))
            foreach (var key in JsonSerializer.Deserialize<string[]>(music)!) CellAudio.SetScriptMusic(key, true);
    }

    public bool HasAutosaveContent(double nowSeconds) =>
        !ContainerLedger.Current.IsEmpty
        || ContainerLedger.Current.Lockouts.Any(pair => pair.Value > nowSeconds)
        || PlayerItems.Current.Stacks.Count > 0
        || !PlayerPerks.Current.IsEmpty
        || !ActorPerks.Current.IsEmpty
        || !DynamicFormIdAllocator.Current.IsEmpty
        || !OpenCommonwealth.UI.Menus.BookAndSleepHost.Current.Ledger.IsEmpty
        || !PlayerFactions.Current.IsEmpty
        || !ActorFactions.Current.IsEmpty
        || !GlobalVariables.Current.IsEmpty
        || !GameSettingOverrides.Current.IsEmpty
        || !PlayerStats.Current.IsEmpty
        || !PlayerExperience.Current.IsEmpty
        || IdiotSavantState.Current.HasActiveBuff(BuffClockSeconds(), BuffGameHours())
        || !CompanionAffinityStore.Current.IsEmpty
        || !PlayerSettlements.Current.IsEmpty
        || !CrimeLedger.Current.IsEmpty
        || !BuiltObjectLedger.Current.IsEmpty
        || !WorkshopDeletedItems.Current.IsEmpty
        || !WorkshopPowerGrid.Current.IsEmpty
        || !SettlerAssignments.Current.IsEmpty
        || !SupplyLineGraph.Current.IsEmpty
        || !SettlementRoutes.Current.IsEmpty
        || !SettlementHappinessLedger.Current.IsEmpty
        || !SettlementProgressLedger.Current.IsEmpty
        || !SettlementAttackService.Current.IsEmpty
        || !DroppedItemStates.Current.IsEmpty
        || !SpeechChallenges.Current.IsEmpty
        || !SaidLines.Current.IsEmpty
        || !BookAndSleepHost.Current.Ledger.IsEmpty
        || PlayerFavourites.Current.Slots.Any(slot => slot is not null)
        || !HarvestedPlants.Current.IsEmpty
        || !WorldRadioReceivers.IsEmpty
        || !ScriptedLockLevels.Current.IsEmpty
        || !DestroyedReferences.Current.IsEmpty
        || !NativeWorldState.Current.IsEmpty
        || !PlacedRows.Actors.IsEmpty
        || !PlacedRows.Objects.IsEmpty
        || !PlacedRows.Mines.IsEmpty
        || !DiseaseLedger.Current.IsEmpty
        || OffscreenSimulation.Actors.Count > 0
        || ScriptMusic.Shared.SavedKeys().Length > 0;

    public void ResetForNewGame()
    {
        CrimeLedger.Current.Clear();
        LiveCrimeAlarms.ForgetFriendHits();
        PlayerFactions.Current.Clear();
        ActorFactions.Current.Clear();
        GlobalVariables.Current.Clear();
        GameSettingOverrides.Current.Clear();
        PlayerStats.Current.Clear();
        PlayerExperience.Current.Clear();
        IdiotSavantState.Current.Clear();
        CompanionAffinityStore.Current.Clear();
        PlayerSettlements.Current.Clear();
        SettlerAssignments.Current.Clear();
        SupplyLineGraph.Current.Clear();
        SettlementRoutes.Current.Clear();
        SettlementHappinessLedger.Current.Clear();
        SettlementProgressLedger.Current.Clear();
        SettlementAttackService.Current.Clear();
        SettlementLiveStats.Current.Clear();
        SettlementSim.Clear();
        DroppedItemStates.Current.Clear();
        SpeechChallenges.Current.Clear();
        SaidLines.Current.Clear();
        BookAndSleepHost.Current.Ledger.Clear();
        ContainerLedger.Current.Clear();
        PlayerItems.Current.Clear();
        PlayerPerks.Current.Clear();
        ActorPerks.Current.Clear();
        DynamicFormIdAllocator.Current.Clear();
        PlayerBaseSeed.Current.NewGame();
        BuiltObjectLedger.Current.Clear();
        WorkshopDeletedItems.Current.Clear();
        WorkshopPowerGrid.Current.Clear();
        PlayerFavourites.Current.Clear();
        AutosaveCellResetHost.Service.Clear();
        HarvestedPlants.Current.Clear();
        WorldRadioReceivers.Clear();
        ScriptedLockLevels.Current.Clear();
        DestroyedReferences.Current.Clear();
        NativeWorldState.Current.Clear();
        PlacedRows.Actors.Clear();
        PlacedRows.Objects.Clear();
        PlacedRows.Mines.Clear();
        ActorTemplateChoices.Current.Clear();
        DiseaseLedger.Current.Clear();
        OffscreenSimulation.Restore(new Dictionary<string, byte[]>());
        Effects?.LoadEffectShaders([], Has3D);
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

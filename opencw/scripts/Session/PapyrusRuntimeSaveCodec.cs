using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Companions;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusRuntimeSaveCodec
{
    internal static bool HasFormListSection(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.ContainsKey(FormListRuntime.SectionName);

    internal static bool HasActorRuntimeSections(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.ContainsKey(ActorValuesSave.SectionName)
        || sections.ContainsKey(ActorLimbsSave.SectionName)
        || sections.ContainsKey(ActiveMagicEffectsSave.SectionName)
        || sections.ContainsKey(ActorEquipmentSave.SectionName)
        || sections.ContainsKey(ActorRuntimeSave.SectionName)
        || sections.ContainsKey(ScriptKeywordsSave.SectionName);

    internal static bool HasTeammateSection(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.ContainsKey(PlayerTeammates.SectionName);

    internal static bool HasActivationSection(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.ContainsKey(ActivationBlocks.SectionName);

    internal static bool HasVmSection(IReadOnlyDictionary<string, byte[]> sections) =>
        sections.ContainsKey(PapyrusVmSave.SectionName);

    internal static void WriteRuntimeSections(Node? cellRoot, IDictionary<string, byte[]> sections)
    {
        var runtime = PapyrusRuntime.Of(cellRoot);
        if (runtime is not null) Copy(runtime.Blocks.Sections(), sections);
        if (runtime is not null) Copy(runtime.Teammates.Sections(), sections);
        Copy(ReferenceOverrides.Current.Sections(), sections);
        if (runtime is { Session: not null })
        {
            Copy(runtime.SceneState.SceneStateSections(), sections);
            Copy(runtime.SceneState.ScriptEventSections(), sections);
            Copy(runtime.SceneState.GameTimerSections(), sections);
            Copy(runtime.SceneState.VmEventSections(), sections);
            Copy(ActorValuesSave.Sections(runtime.ActorValueOverlay), sections);
            Copy(ActorLimbsSave.Sections(runtime.ActorLimbs), sections);
            Copy(ActiveMagicEffectsSave.Sections(runtime.ActiveMagicEffects), sections);
            Copy(ActorEquipmentSave.Sections(runtime.Equipment), sections);
            Copy(ActorRuntimeSave.Sections(runtime.ActorRuntimeOverlay), sections);
            Copy(ScriptKeywordsSave.Sections(runtime.Keywords), sections);
        }
        Copy(ActorEnableState.Sections(), sections);
        Copy(PlayerControlLock.Current.Sections(), sections);
        Copy(PlayImageSpaceHost.Modifiers.Sections(), sections);
        Copy(TalkedToPcSave.Sections(EngineLiveState.Store), sections);
        Copy(SquadSaveSection.Write(SquadRoster.Current), sections);
    }

    internal static PapyrusRuntimeSnapshot ParseRuntimeSections(IReadOnlyDictionary<string, byte[]> sections)
    {
        var snapshot = new PapyrusRuntimeSnapshot(
            SceneStateSave.Read(sections),
            ScriptEventsSave.Read(sections),
            GameTimersSave.Read(sections),
            ActorValuesSave.Read(sections),
            ActiveMagicEffectsSave.Read(sections),
            ActorEquipmentSave.Read(sections),
            ActorRuntimeSave.Read(sections),
            ActorRuntimeSave.ReadOutfits(sections),
            ActorRuntimeSave.ReadAnimStyles(sections),
            ScriptKeywordsSave.Read(sections),
            ActorLimbsSave.Read(sections),
            PapyrusVmSave.Read(sections),
            ActorRuntimeSave.ReadGhosts(sections),
            TalkedToPcSave.Read(sections));
        new ActivationBlocks().Apply(sections);
        new PlayerTeammates().Apply(sections);
        new ReferenceOverrides().Apply(sections);
        ActorEnableState.Parse(sections);
        new PlayerControlLock().Apply(sections);
        new ImageSpaceModifierBlender().Apply(sections);
        FormListRuntime.Parse(sections);
        SquadSaveSection.Apply(sections, SquadRoster.Current);
        return snapshot;
    }

    internal static bool HasAutosaveContent(Node cellRoot)
    {
        if (EngineLiveState.Store.HasAnyTalkedToPC) return true;
        if (SquadRoster.Current.Count > 0) return true;
        var runtime = PapyrusRuntime.Of(cellRoot);
        if (!ReferenceOverrides.Current.IsEmpty) return true;
        if (runtime is { Session: not null } liveRuntime && HasLiveRuntimeContent(liveRuntime)) return true;
        if (runtime?.Session?.FormLists is { } lists && (lists.ListsWithAdditions > 0 || lists.HasMutations)) return true;
        if (runtime?.Session?.LeveledLists is { } leveled && (leveled.ListsWithAdditions > 0 || leveled.Zones.LockedZones > 0 || leveled.Zones.TrackedCells > 0)) return true;
        return runtime?.Session?.QuestStages is { } machine && !machine.Capture().IsEmpty;
    }

    private static bool HasLiveRuntimeContent(PapyrusRuntime runtime) =>
        HasActorOverlayContent(runtime) || HasEventTableContent(runtime);

    private static bool HasActorOverlayContent(PapyrusRuntime runtime) =>
        runtime.ActorValueOverlay.Capture().Count > 0
        || runtime.ActorLimbs.Capture().Count > 0
        || runtime.ActiveMagicEffects.CaptureAll().Count > 0
        || runtime.ActorRuntimeOverlay.AnyAiDisabled
        || runtime.Teammates.Count > 0
        || runtime.ActorRuntimeOverlay.CaptureOutfits().Count > 0
        || runtime.ActorRuntimeOverlay.CaptureAnimStyles().Count > 0
        || runtime.ActorRuntimeOverlay.CaptureGhosts().Count > 0
        || runtime.Keywords.Capture().Count > 0
        || HasEquipmentContent(runtime);

    private static bool HasEquipmentContent(PapyrusRuntime runtime) =>
        runtime.Equipment.Capture() is { } equipment && (equipment.Worn.Count > 0 || equipment.Blocked.Count > 0 || equipment.Removed.Count > 0);

    private static bool HasEventTableContent(PapyrusRuntime runtime) =>
        runtime.SceneState.HasVmEventContent
        || runtime.Timers.Scheduled.Count > 0
        || runtime.GameTimers.Scheduled.Count > 0
        || runtime.Registrations.Count > 0
        || runtime.CustomEvents.Receivers.Count > 0
        || runtime.Session?.ObjectMods?.HasMods == true;
    internal static void Copy(IReadOnlyDictionary<string, byte[]> source, IDictionary<string, byte[]> target)
    {
        foreach (var (sectionName, payload) in source) target[sectionName] = payload;
    }
}

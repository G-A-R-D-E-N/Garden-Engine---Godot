using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Quest;
using OpenCommonwealth.Services.Papyrus.Save;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusSaveCoordinator
{
    internal static string? SaveRefusal(Node? cellRoot, bool bedSave = false)
    {
        if (SaveGate.SurvivalSaveRefusal(bedSave) is { } survival) return survival;
        var runtime = PapyrusRuntime.Of(cellRoot);
        return SaveGate.SaveRefusal(runtime?.LoadFailure, runtime is { Loading: true });
    }

    internal static string? LoadRefusal(Node cellRoot)
    {
        var runtime = PapyrusRuntime.Of(cellRoot);
        return SaveGate.LoadRefusal(runtime?.LoadFailure, runtime is { Loading: true });
    }

    internal static bool HasLiveSession(Node? cellRoot) => PapyrusRuntime.Of(cellRoot)?.Session is not null;

    internal static void InspectCoSave(Node? cellRoot, string filePath)
    {
        var session = PapyrusRuntime.Of(cellRoot)?.Session;
        if (session is null) return;
        var snapshot = F4seCoSaveGateway.LoadForSave(filePath);
        if (snapshot.IsLoaded) session.InspectedF4seCoSave = snapshot;
        if (snapshot.Status is F4seCoSaveStatus.Corrupt or F4seCoSaveStatus.Unavailable)
            GD.PushWarning($"[Save] {snapshot.ToLine()}");
    }

    internal static string? ValidateSaveSession(Node? cellRoot, string? carrySlot, string slot, string filePath)
    {
        var runtime = PapyrusRuntime.Of(cellRoot);
        if (runtime?.Session is null)
        {
            if (SaveGate.OtherSlotQuestSaveRefusal(carrySlot, slot) is { } otherSlot)
                return otherSlot;
            if (!SaveGate.CarriesSlotQuests(false, carrySlot, slot) && NoSessionWouldDropQuests(filePath) is { } wipe)
                return wipe;
        }
        if (runtime?.Session is { FormLists: null })
        {
            var existing = GeSaveContainer.ReadFile(filePath);
            if (existing.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing) || PapyrusRuntimeSaveCodec.HasFormListSection(existing.Sections))
                return "form list runtime is unavailable and existing state cannot be preserved";
        }
        if (runtime?.Session is null)
        {
            var existing = GeSaveContainer.ReadFile(filePath);
            if (existing.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing)
                || PapyrusRuntimeSaveCodec.HasActorRuntimeSections(existing.Sections))
                return "actor value, magic effect, or equipment runtime is unavailable and existing state cannot be preserved";
            if (runtime is null && PapyrusRuntimeSaveCodec.HasTeammateSection(existing.Sections))
                return "teammate runtime is unavailable and existing state cannot be preserved";
            if (existing.Status is GeSaveStatus.Ok && PapyrusRuntimeSaveCodec.HasVmSection(existing.Sections) && !SaveGate.CarriesSlotQuests(false, carrySlot, slot))
                return "papyrus vm state cannot be preserved without a live Papyrus session";
        }
        return null;
    }

    internal static void WriteQuestSections(Node? cellRoot, string? carrySlot, string slot, string filePath, IDictionary<string, byte[]> sections)
    {
        var runtime = PapyrusRuntime.Of(cellRoot);
        var quests = runtime?.Session is { } liveSession ? SessionSave.Sections(liveSession)
            : SaveGate.CarriesSlotQuests(false, carrySlot, slot) ? CarriedQuestSections(filePath)
            : new Dictionary<string, byte[]>();
        PapyrusRuntimeSaveCodec.Copy(quests, sections);
    }

    internal static bool TryBuildLoadPlan(
        Node cellRoot,
        string slot,
        IReadOnlyDictionary<string, byte[]> sections,
        IPapyrusRuntimeSnapshot runtimeSnapshot,
        out IPapyrusLoadPlan? plan,
        out string? error)
    {
        plan = null;
        var papyrus = PapyrusRuntime.Of(cellRoot);
        var session = papyrus?.Session;
        if (PapyrusRuntimeSaveCodec.HasActivationSection(sections) && papyrus is null)
        {
            error = "activation state runtime is unavailable";
            return false;
        }
        if (PapyrusRuntimeSaveCodec.HasTeammateSection(sections) && papyrus is null)
        {
            error = "teammate state runtime is unavailable";
            return false;
        }
        if (SessionSave.LoadRefusal(sections, session is not null) is { } refusal)
        {
            error = refusal;
            return false;
        }
        if (PapyrusRuntimeSaveCodec.HasActorRuntimeSections(sections) && session is null)
        {
            error = "actor value, magic effect, or equipment runtime is unavailable";
            return false;
        }
        if (PapyrusRuntimeSaveCodec.HasFormListSection(sections) && session?.FormLists is null)
        {
            error = "form list runtime is unavailable";
            return false;
        }
        if (PapyrusRuntimeSaveCodec.HasVmSection(sections) && papyrus is null)
        {
            error = "papyrus vm state runtime is unavailable";
            return false;
        }
        QuestStateSnapshot? stages;
        QuestScriptSnapshot? scripts;
        PapyrusStateSnapshot? instances;
        IReadOnlyList<QuestStartupInput> decodedStartup;
        PersistentReferencesSnapshot? persistentRefs;
        try
        {
            stages = sections.ContainsKey(QuestStateSave.SectionName) ? QuestStateSave.Read(sections) : null;
            scripts = sections.ContainsKey(QuestScriptSave.SectionName) ? QuestScriptSave.Read(sections) : null;
            instances = PapyrusStateSave.Read(sections);
            decodedStartup = QuestDecodedStartupSave.Read(sections);
            persistentRefs = PersistentReferencesSave.Read(sections);
        }
        catch (FormatException ex)
        {
            error = $"quest section: {ex.Message}";
            return false;
        }
        plan = new PapyrusLoadPlan(slot, papyrus, sections, (PapyrusRuntimeSnapshot)runtimeSnapshot, stages, scripts, instances, decodedStartup, persistentRefs);
        error = null;
        return true;
    }

    private static string? NoSessionWouldDropQuests(string filePath)
    {
        var read = GeSaveContainer.ReadFile(filePath);
        if (read.Status is GeSaveStatus.Missing)
            return null;
        if (read.Status != GeSaveStatus.Ok)
            return $"existing save cannot be read: {read.Message}";
        return SessionSave.LoadRefusal(read.Sections, false) is { } refusal ? $"would drop saved quest state: {refusal}" : null;
    }

    private static IReadOnlyDictionary<string, byte[]> CarriedQuestSections(string filePath)
    {
        var read = GeSaveContainer.ReadFile(filePath);
        if (read.Status is not (GeSaveStatus.Ok or GeSaveStatus.Missing))
            throw new FormatException($"existing save cannot be read: {read.Message}");
        return SaveCarry.QuestSections(read.Sections);
    }
}

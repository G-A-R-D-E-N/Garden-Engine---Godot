using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Lists;
using OpenCommonwealth.Services.Papyrus.Quest;

namespace OpenCommonwealth.Services.Papyrus.Save;

public static class SaveCarry
{
    private static readonly string[] SessionSectionNames =
    {
        QuestStateSave.SectionName, QuestScriptSave.SectionName, QuestDecodedStartupSave.SectionName, PapyrusStateSave.SectionName, PapyrusVmSave.SectionName,
        OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.SectionName, FormListRuntime.SectionName, LeveledListRuntime.SectionName, EncounterZoneRuntime.SectionName, PersistentReferencesSave.SectionName, GameTimersSave.SectionName, SceneStateSave.SectionName, ScriptEventsSave.SectionName, OpenCommonwealth.Services.Papyrus.World.FastTravelState.SectionName, RadioStateSave.SectionName, SoundSnapshotSave.SectionName, F4seCoSaveSave.SectionName, StoryRadiantTracker.SectionName,
    };

    public static IReadOnlyDictionary<string, byte[]> QuestSections(IReadOnlyDictionary<string, byte[]> saved)
    {
        if (saved.ContainsKey(QuestStateSave.SectionName)) QuestStateSave.Read(saved);
        if (saved.ContainsKey(QuestScriptSave.SectionName)) QuestScriptSave.Read(saved);
        if (saved.ContainsKey(QuestDecodedStartupSave.SectionName)) QuestDecodedStartupSave.Read(saved);
        PapyrusStateSave.Read(saved);
        PapyrusVmSave.Read(saved);
        PersistentReferencesSave.Read(saved);
        FormListRuntime.Parse(saved);
        LeveledListRuntime.Parse(saved);
        EncounterZoneRuntime.Parse(saved);
        OpenCommonwealth.Services.Papyrus.Natives.ObjectModStack.Parse(saved);
        GameTimersSave.Read(saved);
        SceneStateSave.Read(saved);
        ScriptEventsSave.Read(saved);
        new OpenCommonwealth.Services.Papyrus.World.FastTravelState(_ => null).Apply(saved);
        RadioStateSave.Read(saved);
        SoundSnapshotSave.Read(saved);
        F4seCoSaveSave.Read(saved);
        StoryRadiantTracker.Parse(saved);
        return SessionSectionNames.Where(saved.ContainsKey).ToDictionary(name => name, name => saved[name]);
    }
}

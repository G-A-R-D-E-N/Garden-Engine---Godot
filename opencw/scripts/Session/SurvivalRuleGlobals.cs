using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth;

internal static class SurvivalRuleGlobals
{
    public static void Apply(bool on) =>
        PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if ((BenchRules.DefaultObjectLink(reader, "HardcoreModeSettingsFormList_DO") ?? reader.FindEditorId("HC_Rules", "FLST")) is not { } list)
            {
                GD.PushWarning("[Survival] the survival rules list was not found; survival globals were not set");
                return;
            }
            foreach (var global in reader.FormLinks(list, "LNAM")) GlobalVariables.Current.Set(global, on ? 1 : 0);
        }, ex => GD.PushWarning($"[Survival] the HC_Rules globals were not set: {ex.Message}"));
}

using System.Linq;
using Godot;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;

namespace OpenCommonwealth;

internal static class PlayerPerkEntry
{
    public static EffectScaling Scaling(IRecordReader reader) => new(
        new RecordMagicEffects(reader),
        (entryPoint, value, formKey, targetKey) => ApplyForItem(entryPoint, value, formKey, targetKey),
        (entryPoint, value, formKey, targetKey) => string.IsNullOrEmpty(targetKey) || string.Equals(targetKey, PlayerIdentity.PlayerRefKey, System.StringComparison.OrdinalIgnoreCase)
            ? ApplyForItem(entryPoint, value, formKey, targetKey)
            : value,
        setting => GmstSettings.FloatOrNull(reader, setting),
        OpenCommonwealth.Core.GameDifficulty.Level);

    public static void SettleSpells()
    {
        if (Runtime() is { } runtime) PapyrusActorServiceWiring.SettleSpellTime(runtime.ActiveMagicEffects);
    }

    private static PapyrusRuntime? Runtime() =>
        OpenCommonwealth.Lighting.EnvironmentController.Active is { } environment ? PapyrusRuntime.Find(environment) : null;

    public static double Apply(byte entryPoint, double value) => ApplyForItem(entryPoint, value, null, null);

    public static double ApplyForItem(byte entryPoint, double value, string? itemId, string? targetKey = null)
    {
        SettleSpells();
        var runtime = Runtime();
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var facts = new PlayerRecipeFacts(PlayerItems.Current, () => PlayerLevelSource.Current, PlayerPerks.Current,
                records: () => reader, keywords: () => EngineLiveState.Store.Keywords, live: new PlayerLiveConditionFacts(reader));
            var source = new RadicleBarterPerks(reader, PlayerPerks.Current, string.Empty, facts);
            HeldPerk[] granted = runtime is not null
                ? ActiveSpellEffects.GrantedPerks(reader, runtime.ActiveMagicEffects, PlayerIdentity.PlayerRefKey)
                : [];
            var held = BarterPerks.ChainHeld(source, reader).Concat(granted).ToArray();
            var evaluator = PerkEntryPointEvaluator.ForPlayer(source, (_, actorValue) => PlayerWeaponRecords.PlayerStatValue(reader.EditorId(actorValue) ?? actorValue), held);
            evaluator.OtherFacts = PlayerTargetPerks.Facts;
            if (!string.IsNullOrWhiteSpace(itemId))
            {
                var itemFacts = new WeaponConditionFacts(itemId, reader.KeywordsOf(itemId));
                evaluator.WeaponFacts = () => itemFacts;
                evaluator.ItemFacts = () => itemFacts;
                evaluator.SpellFacts = () => itemFacts;
            }
            return evaluator.ApplyOr(entryPoint, "Player", value, targetKey);
        }, out var result, ex => GD.PushWarning($"PlayerPerkEntry.Apply record read failed: {ex.Message}")) ? result : value;
    }
}

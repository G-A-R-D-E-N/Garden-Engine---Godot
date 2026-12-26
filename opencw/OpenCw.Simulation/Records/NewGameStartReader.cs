using System.Globalization;
using OpenCommonwealth.Services.Ui.Records;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Papyrus;

public sealed record NewGamePlacement(float X, float Y, float Z, float Heading, string? Worldspace, string? InteriorCell);

public sealed record NewGameStart(string? Quest, string? Marker, NewGamePlacement? Placement, string? Failure);

public static class NewGameStartReader
{
    public const string CharGenQuestSetting = "sCharGenQuest:General";

    public static void UseGameSettings(string dataFolder, System.Func<string, System.Func<string, object?>> openExe,
        System.Action<string> warn)
    {
        EngineSettingDefaults.UseGame(new[] { dataFolder }, openExe);
        if (EngineSettingDefaults.Text(CharGenQuestSetting) is null)
            warn($"the game setting {CharGenQuestSetting} could not be read from Fallout4.exe or the ini files beside {dataFolder}; "
                + "the opening quest is left out of the quest start data");
    }

    public static NewGameStart Read(RadicleEnvironment env) =>
        Read(env, EngineSettingDefaults.Text(CharGenQuestSetting));

    public static NewGameStart Read(RadicleEnvironment env, string? setting)
    {
        System.ArgumentNullException.ThrowIfNull(env);
        var (quest, failure) = QuestOf(env, setting);
        if (quest is null) return new NewGameStart(null, null, null, failure);

        var marker = RadicleQuestStartupCore.StartMarkerOf(env, quest);
        if (marker is null)
            return new NewGameStart(quest, null, null,
                $"opening quest {quest} names no player start marker; a quest that does not move the player is not supported");

        NewGameStart Unplaced(string reason) => new(quest, marker, null, $"start marker {marker} of {quest} {reason}");

        if (!RecordKey.TryParse(marker, out var plugin, out var local)
            || env.Winner(new FormKey(plugin, local)) is not { } record
            || env.Info(record).Signature is not ("REFR" or "ACHR"))
            return Unplaced("is not a placed reference in this load order");

        var placed = env.PlacedReference(record);
        if (placed.Position is not { } position) return Unplaced("has no position");
        var heading = placed.Rotation?.Z ?? 0f;
        var container = env.Container(record);

        if (container.Worldspace is { } world)
        {
            var name = env.Winner(world) is { } worldRecord ? env.Info(worldRecord).EditorId : null;
            return string.IsNullOrWhiteSpace(name)
                ? Unplaced($"is in worldspace {world}, which has no editor id in this load order")
                : new NewGameStart(quest, marker,
                    new NewGamePlacement(position.X, position.Y, position.Z, heading, name, null), null);
        }

        return container.Cell is { } cell
            ? new NewGameStart(quest, marker,
                new NewGamePlacement(position.X, position.Y, position.Z, heading, null, cell.ToString()), null)
            : Unplaced("is not inside a cell");
    }

    public static string? OpeningQuest(RadicleEnvironment env)
    {
        System.ArgumentNullException.ThrowIfNull(env);
        return QuestOf(env, EngineSettingDefaults.Text(CharGenQuestSetting)).Key;
    }

    private static (string? Key, string? Failure) QuestOf(RadicleEnvironment env, string? setting)
    {
        if (string.IsNullOrWhiteSpace(setting))
            return (null, $"the game setting {CharGenQuestSetting} has no value in the ini files or Fallout4.exe");
        var text = setting.Trim();
        if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var form) || form == 0)
            return (null, $"{CharGenQuestSetting}={text} is not a form id");

        var rows = env.SearchRecords(new RecordSearchQuery(
            FormId: form.ToString("X8", CultureInfo.InvariantCulture), Signatures: new[] { "QUST" }, Limit: 1)).Rows;
        return rows.Count > 0 && RecordKey.TryParse(rows[0].Split('\t')[0], out var plugin, out var local)
            ? (new FormKey(plugin, local).ToString(), null)
            : (null, $"{CharGenQuestSetting}={text} is not a quest in this load order");
    }
}

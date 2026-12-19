using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PlayerWornEffects
{
    private const ulong PollMs = 250;

    private static IReadOnlyDictionary<string, double> _bonuses = new Dictionary<string, double>();
    private static string? _key;
    private static ulong _next;

    public static void Sync()
    {
        var now = Time.GetTicksMsec();
        if (now < _next) return;
        _next = now + PollMs;
        if (ActorRegistry.Player?.Node is not PlayerController player || !GodotObject.IsInstanceValid(player)
            || PlayerHealth.Current is not { } vitals || !PlayRecordAccess.HasRecords) return;
        var worn = player.Equipment.Armor;
        var key = GameLoader.SessionId + ";" + string.Join(";", worn.Select(piece => piece.Id + "|" + string.Join(",", piece.State.Mods)));
        if (key != _key)
        {
            if (!PlayRecordAccess.TryReadRecords(records =>
                {
                    var reader = new RadicleRecordReader(records);
                    var read = WornEnchantments.Read(reader, new RecordMagicEffects(reader), worn);
                    if (reader.FailureCount == 0) return read;
                    GD.PushWarning($"PlayerWornEffects.Sync: {reader.FailureCount} record reads failed; retrying.");
                    return null;
                }, out var bonuses, ex => GD.PushWarning($"PlayerWornEffects.Sync record read failed: {ex.Message}"))
                || bonuses is null) return;
            _bonuses = bonuses;
            _key = key;
        }
        WornEnchantments.Apply(vitals, _bonuses);
    }
}

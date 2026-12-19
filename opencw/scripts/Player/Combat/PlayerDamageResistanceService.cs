using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public static class PlayerDamageResistanceService
{
    private static DamageMitigationSettings? _settings;
    private static int _settingsSession = -1;
    private static readonly Dictionary<string, DamageResistanceProfile> ArmorCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, bool> ArmorFailures = new(StringComparer.OrdinalIgnoreCase);
    private static int _armorSession = -1;

    [ModuleInitializer]
    internal static void Register()
    {
        PlayerHealth.ResistanceProfileSource = PlayerProfile;
        PlayerHealth.MitigationSettingsSource = Settings;
        ActorResistance.MitigationSettings = null;
        ActorResistance.ProfileReader = NpcProfile;
    }

    internal static DamageMitigationSettings? Settings()
    {
        EnsureSettings();
        return _settings;
    }

    internal static DamageResistanceProfile? PlayerProfile()
    {
        if (!PlayRecordAccess.HasRecords || PlayerControllerOf() is not { } player) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            var total = DamageResistanceProfile.Zero;
            foreach (var piece in player.Equipment.Armor) total = total.Plus(ArmorOf(reader, piece));
            if (player.ArmorSession?.InArmor == true) total = total.Plus(PowerArmorProfile(reader, records, player.ArmorSession));
            return total;
        }, out var profile, ex => GD.PushWarning($"PlayerDamageResistanceService.PlayerProfile record read failed: {ex.Message}")) ? profile : null;
    }

    private static void SyncArmorSession()
    {
        if (_armorSession != GameLoader.SessionId)
        {
            _armorSession = GameLoader.SessionId;
            ArmorCache.Clear();
            ArmorFailures.Clear();
        }
    }

    internal static DamageResistanceProfile? NpcProfile(string npcKey)
    {
        if (!PlayRecordAccess.HasRecords || !PlayRecordAccess.TryParseFormKey(npcKey, out var key)) return null;
        _ = Settings();
        return PlayRecordAccess.TryReadRecords(records => ActorHealth.ReadResistanceProfile(records, key), out var profile, ex => GD.PushWarning($"PlayerDamageResistanceService.NpcProfile record read failed: {ex.Message}")) ? profile : null;
    }

    internal static DamageResistanceProfile? NpcWornProfile(string refKey, string npcKey, uint playerLevel)
    {
        if (!PlayRecordAccess.HasRecords) return null;
        return PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records) { OnFailure = ex => GD.PushWarning($"PlayerDamageResistanceService.NpcWornProfile record read failed: {ex.Message}") };
            var worn = new RadicleNpcInventoryRecords(reader, playerLevel, false, LeveledSpawnHost.Current, LeveledSpawnHost.Hours).WornResistance(refKey, npcKey);
            return reader.FailureCount == 0 ? worn : null;
        }, out var profile, ex => GD.PushWarning($"PlayerDamageResistanceService.NpcWornProfile record read failed: {ex.Message}")) ? profile : null;
    }

    private static PlayerController? PlayerControllerOf()
    {
        if (ActorRegistry.Player?.Node is not { } node || !GodotObject.IsInstanceValid(node)) return null;
        return node as PlayerController;
    }

    private static DamageResistanceProfile PowerArmorProfile(IRecordReader reader, RecordSource records, PowerArmorSession session)
    {
        if (session.Occupied is not { } frame) return DamageResistanceProfile.Zero;
        var activeKeys = ActivePieceKeys(reader, records, frame);
        var total = DamageResistanceProfile.Zero;
        for (int i = 0; i < activeKeys.Count; i++)
            total = total.Plus(ArmorOf(reader, new EquippedArmor(activeKeys[i], ItemState.Plain, 0)));
        return total;
    }

    internal static IReadOnlyList<string> ActivePieceKeys(IRecordReader reader, RecordSource records, PowerArmorFrame frame, Action<Exception>? failed = null) =>
        ResolveActivePieceKeys(frame, ReadFurniturePieces(reader, records, frame, failed));

    public static IReadOnlyList<string> ResolveActivePieceKeys(
        PowerArmorFrame frame,
        IReadOnlyDictionary<PowerArmorPartId, string>? fallbackFurniturePieces)
    {
        var keys = new List<string>(PowerArmorParts.Count);
        foreach (var present in frame.Parts)
        {
            if (present.IsBroken) continue;
            var installed = frame.PieceOf(present.Id);
            if (!string.IsNullOrWhiteSpace(installed))
            {
                keys.Add(installed);
            }
            else if (fallbackFurniturePieces is not null && fallbackFurniturePieces.TryGetValue(present.Id, out var fallback) && !string.IsNullOrWhiteSpace(fallback))
            {
                keys.Add(fallback);
            }
        }
        return keys;
    }

    private static Dictionary<PowerArmorPartId, string>? ReadFurniturePieces(IRecordReader reader, RecordSource records, PowerArmorFrame frame, Action<Exception>? failed)
    {
        string? baseKey = !string.IsNullOrWhiteSpace(frame.BaseKey) ? frame.BaseKey : null;
        if (baseKey is null && PlayRecordAccess.TryParseFormKey(frame.RefKey, out var placed))
        {
            try
            {
                if (records.Winner(placed) is { } record && records.Environment.PlacedReference(record).Base is { } basis)
                    baseKey = basis.ToString();
            }
            catch (Exception ex) { failed?.Invoke(ex); return null; }
        }
        if (baseKey is null || !PlayRecordAccess.TryParseFormKey(baseKey, out var furniture)) return null;
        if (records.Winner(furniture) is not { } furnRecord || records.Info(furnRecord).Signature != "FURN") return null;
        var map = new Dictionary<PowerArmorPartId, string>();
        try
        {
            foreach (var item in records.Environment.Furniture(furnRecord).Items)
            {
                if (PowerArmorParts.PartOf(KeywordsOf(reader, records, item.Item)) is { } part && !map.ContainsKey(part))
                    map[part] = item.Item.ToString();
            }
        }
        catch (Exception ex) { failed?.Invoke(ex); return map; }
        return map;
    }

    private static IReadOnlyList<string> KeywordsOf(IRecordReader reader, RecordSource records, Radicle.Interop.FormKey item)
    {
        var names = new List<string>();
        if (records.Winner(item) is not { } winner) return names;
        foreach (var keyword in records.Keywords(winner))
            names.Add(reader.EditorId(keyword.ToString()) ?? "");
        return names;
    }

    private static DamageResistanceProfile ArmorOf(IRecordReader reader, EquippedArmor piece)
    {
        SyncArmorSession();
        var armorKey = piece.Id;
        var cacheKey = armorKey + "|" + string.Join(",", piece.State.Mods);
        if (ArmorCache.TryGetValue(cacheKey, out var cached)) return cached;
        try
        {
            var profile = DamageResistanceRecords.OfArmor(reader, armorKey, piece.State.Mods);
            ArmorCache[cacheKey] = profile;
            return profile;
        }
        catch (Exception ex)
        {
            if (ArmorFailures.TryAdd(cacheKey, true))
                GD.PushWarning($"PlayerDamageResistanceService armor {armorKey} unread: {ex.Message}");
            return DamageResistanceProfile.Zero;
        }
    }

    private static void EnsureSettings()
    {
        if (_settings is not null && _settingsSession == GameLoader.SessionId)
        {
            ActorResistance.MitigationSettings = _settings.HasCurve ? _settings : null;
            return;
        }
        if (!PlayRecordAccess.HasRecords) return;
        _settingsSession = GameLoader.SessionId;
        _settings = PlayRecordAccess.TryReadRecords(records => DamageResistanceRecords.Settings(new RadicleRecordReader(records)), out var settings, ex => GD.PushWarning($"PlayerDamageResistanceService.Settings record read failed: {ex.Message}")) ? settings : null;
        ActorResistance.MitigationSettings = _settings is { HasCurve: true } ? _settings : null;
    }
}

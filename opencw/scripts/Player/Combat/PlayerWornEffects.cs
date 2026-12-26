using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth;

internal static class PlayerWornEffects
{
    private const long PollMs = 250;

    private static IReadOnlyDictionary<string, double> _bonuses = new Dictionary<string, double>();
    private static int _lastSession = -1;
    private static bool _hasSnapshot;
    private static readonly List<string> _lastIds = new();
    private static readonly List<int> _lastModCounts = new();
    private static readonly List<string> _lastMods = new();
    private static long _next;
    private static bool _enchanted;

    public static void Sync()
    {
        var now = System.Environment.TickCount64;
        if (now < _next) return;
        _next = now + PollMs;
        NpcWornEffects.Sync();
        if (ActorRegistry.Player?.Node is not PlayerController player || !GodotObject.IsInstanceValid(player)
            || PlayerHealth.Current is not { } vitals || !PlayRecordAccess.HasRecords) return;
        var worn = player.Equipment.Armor;
        int session = GameLoader.SessionId;
        if (!_hasSnapshot || _enchanted || session != _lastSession || !MatchesSnapshot(worn))
        {
            if (!TryRead(player, vitals, worn, session))
            {
                if (!_hasSnapshot || session != _lastSession) return;
                var kept = worn.Where(WasRead).ToArray();
                if (kept.Length == _lastIds.Count || !TryRead(player, vitals, kept, session)) return;
            }
        }
        WornEnchantments.Apply(vitals, _bonuses);
    }

    private static bool TryRead(PlayerController player, PlayerVitals vitals, IReadOnlyList<EquippedArmor> worn, int session)
    {
        if (!PlayRecordAccess.TryReadRecords(records =>
            {
                var reader = new RadicleRecordReader(records);
                var runtime = OpenCommonwealth.Lighting.EnvironmentController.Active is { } environment ? PapyrusRuntime.Find(environment) : null;
                var subject = PapyrusActorServiceWiring.Subject(PlayerIdentity.PlayerRefKey, runtime?.ActiveMagicEffects, runtime?.Session?.Services?.ActorState) with
                {
                    HealthFraction = who => who == PlayerIdentity.PlayerRefKey && vitals.MaxHealth > 0 ? vitals.Health / vitals.MaxHealth : null,
                    HasKeyword = (who, keyword) => who == PlayerIdentity.PlayerRefKey && FurnitureClipSource.ActorKeywords(player) is { } keywords ? keywords.Contains(keyword) : null,
                };
                var enchantments = new List<WornEnchantment>();
                var read = WornEnchantments.Read(reader, new RecordMagicEffects(reader), worn,
                    WornActiveEffects.Collect(reader, id => RadicleEffectConditions.Read(records, id), subject, enchantments));
                var perks = ActiveSpellEffects.GrantedPerks(reader, enchantments.SelectMany(enchantment => enchantment.Effects).Select(effect => effect.EffectId));
                if (reader.FailureCount == 0)
                {
                    _enchanted = enchantments.Count > 0;
                    if (runtime is not null) WornActiveEffects.Sync(reader, runtime.ActiveMagicEffects, PlayerIdentity.PlayerRefKey, enchantments);
                    PlayerPerks.Current.Grant(PlayerPerks.WornGrant, perks);
                    return read;
                }
                GD.PushWarning($"PlayerWornEffects.Sync: {reader.FailureCount} record reads failed; retrying.");
                return null;
            }, out var bonuses, ex => GD.PushWarning($"PlayerWornEffects.Sync record read failed: {ex.Message}"))
            || bonuses is null) return false;
        _bonuses = bonuses;
        _lastSession = session;
        RecordSnapshot(worn);
        return true;
    }

    private static bool WasRead(EquippedArmor piece)
    {
        var at = _lastIds.IndexOf(piece.Id);
        return at >= 0 && _lastMods.Skip(_lastModCounts.Take(at).Sum()).Take(_lastModCounts[at]).SequenceEqual(piece.State.Mods, StringComparer.Ordinal);
    }

    private static bool MatchesSnapshot(IReadOnlyList<EquippedArmor> worn)
    {
        if (worn.Count != _lastIds.Count) return false;
        int modOffset = 0;
        for (int i = 0; i < worn.Count; i++)
        {
            var piece = worn[i];
            if (!string.Equals(piece.Id, _lastIds[i], StringComparison.Ordinal)) return false;
            var mods = piece.State.Mods;
            if (mods.Count != _lastModCounts[i]) return false;
            for (int m = 0; m < mods.Count; m++)
            {
                if (!string.Equals(mods[m], _lastMods[modOffset++], StringComparison.Ordinal)) return false;
            }
        }
        return modOffset == _lastMods.Count;
    }

    private static void RecordSnapshot(IReadOnlyList<EquippedArmor> worn)
    {
        _lastIds.Clear();
        _lastModCounts.Clear();
        _lastMods.Clear();
        for (int i = 0; i < worn.Count; i++)
        {
            var piece = worn[i];
            _lastIds.Add(piece.Id);
            var mods = piece.State.Mods;
            _lastModCounts.Add(mods.Count);
            for (int m = 0; m < mods.Count; m++) _lastMods.Add(mods[m]);
        }
        _hasSnapshot = true;
    }
}

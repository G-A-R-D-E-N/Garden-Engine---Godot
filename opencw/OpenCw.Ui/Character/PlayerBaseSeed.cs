using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Character;

public enum PlayerBaseSeedResult
{
    Skipped,
    Unreadable,
    Seeded,
}

public sealed class PlayerBaseSeed(PlayerItems items, PlayerPerks perks)
{
    private readonly List<EquippedArmor> _unworn = [];
    private readonly List<string> _refused = [];
    private bool _settled;
    private int _loads;

    public static PlayerBaseSeed Current { get; } = new(PlayerItems.Current, PlayerPerks.Current);

    public IReadOnlyList<string> Refused => _refused;

    public void NewGame()
    {
        _settled = false;
        _loads = perks.LoadCount;
        _unworn.Clear();
    }

    public PlayerBaseSeedResult Seed(IRecordReader reader, bool loadingSave, uint level, ILeveledSpawnService? leveled = null, Func<double>? gameHours = null)
    {
        _unworn.Clear();
        _refused.Clear();
        if (_settled || loadingSave || perks.LoadCount != _loads || items.Entries.Count > 0 || !perks.IsEmpty)
        {
            _settled = true;
            return PlayerBaseSeedResult.Skipped;
        }
        var failures = reader.FailureCount;
        if (PlayerIdentity.ResolveBaseKey(reader) is not { } baseKey
            || new RadicleNpcInventoryRecords(reader, level, false, leveled, gameHours).Loadout(PlayerIdentity.PlayerRefKey, baseKey) is not { } loadout
            || reader.NpcPerks(baseKey) is not { } listed)
            return PlayerBaseSeedResult.Unreadable;

        var mods = new DefaultItemMods();
        var carried = loadout.Carried.Select(stack => (stack.Id, State: mods.For(reader, stack.Id), stack.Count)).ToList();
        var outfit = loadout.Outfit.Select(stack => (stack.Id, State: mods.For(reader, stack.Id), stack.Count, Mask: ArmorMaskOf(reader, stack.Id))).ToList();
        var held = listed.Select(perk => RecordKey.Format(perk.Perk))
            .Zip(listed, (id, perk) => (Id: id, perk.Rank, Records: RankRecordsOf(reader, id, perk.Rank)))
            .ToList();
        if (reader.FailureCount > failures) return PlayerBaseSeedResult.Unreadable;

        foreach (var stack in carried) Give(stack.Id, stack.State, stack.Count);
        foreach (var stack in outfit)
        {
            Give(stack.Id, stack.State, stack.Count);
            if (stack.Mask is { } mask) _unworn.Add(new EquippedArmor(stack.Id, stack.State, mask));
        }
        foreach (var perk in held) perks.Add(perk.Id, perk.Rank, perk.Records);
        _settled = true;
        return PlayerBaseSeedResult.Seeded;
    }

    public void DropPending() => _unworn.Clear();

    public void Wear(PlayerEquipment equipment)
    {
        foreach (var piece in _unworn)
            if (items.CountOf(piece.Id, piece.State) > 0 && !equipment.Armor.Any(worn => (worn.Mask & piece.Mask) != 0))
                equipment.Wear(piece.Id, piece.State, piece.Mask);
        _unworn.Clear();
    }

    private void Give(string id, ItemState state, int count)
    {
        if (items.CanAdd(id, state, count)) items.Add(id, state, count);
        else _refused.Add(id);
    }

    private static List<string> RankRecordsOf(IRecordReader reader, string head, int rank)
    {
        var records = new List<string>();
        var step = head;
        for (var i = 1; i < Math.Min(rank, RecordPlayerStatusSource.MaxPerkRanks); i++)
        {
            if (!RecordKey.TryParse(reader.Scalar(step, RecordPlayerStatusSource.NextPerkPath), out var plugin, out var local) || local == 0) break;
            step = RecordKey.Format(plugin, local);
            records.Add(step);
        }
        return records;
    }

    private static uint? ArmorMaskOf(IRecordReader reader, string id) =>
        reader.Signature(id) == "ARMO" && uint.TryParse(reader.Scalar(id, PlayerInventoryItems.ArmorMaskPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask) && mask != 0
            ? mask
            : null;
}

using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Natives;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Ui.PipBoy;

public sealed class PlayerGearSync
{
    public static PlayerGearSync? Current { get; set; }

    public Func<bool> SeparateGrenadeSlot { get; init; } = () => ThrowHold.UserDelay() is not null;

    private readonly ActorEquipment _script;
    private readonly string _playerKey;
    private readonly Func<string, bool> _isPlayer;
    private readonly Func<PlayerEquipment?> _gear;
    private readonly Func<InventoryEquipBinding?> _binding;
    private readonly HashSet<string> _knownWorn = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    public PlayerGearSync(ActorEquipment script, string playerKey, Func<string, bool> isPlayer,
        Func<PlayerEquipment?> gear, Func<InventoryEquipBinding?> binding)
    {
        _script = script;
        _playerKey = playerKey;
        _isPlayer = isPlayer;
        _gear = gear;
        _binding = binding;
        script.Changed += OnScriptChanged;
    }

    public static void Release(ActorEquipment script)
    {
        if (Current is not { } current || current._script != script) return;
        script.Changed -= current.OnScriptChanged;
        Current = null;
    }

    public void Pull()
    {
        if (_busy || _gear() is not { } gear) return;
        if (gear.Weapon is null && gear.Throwable is null && gear.Armor.Count == 0 && _script.WornBy(_playerKey).Count == 0)
        {
            _knownWorn.Clear();
            return;
        }
        _busy = true;
        try
        {
            if (!SeparateGrenadeSlot()) _script.DropPinnedGrenades(_playerKey);
            if (_binding() is not { } binding)
            {
                StripBlockedDirect(gear);
                Mirror(gear);
                return;
            }
            StripBlocked(gear, binding);
            StripBlockedDirect(gear);
            RestorePinned(gear, binding);
            StripBlocked(gear, binding);
            Mirror(gear);
        }
        finally
        {
            _busy = false;
        }
    }

    private void RestorePinned(PlayerEquipment gear, InventoryEquipBinding binding)
    {
        foreach (var id in _script.WornBy(_playerKey).Where(id => _script.IsRemovalPrevented(_playerKey, id)
            && !_script.IsEquipBlocked(_playerKey, id) && !gear.IsEquipped(id)).ToArray())
        {
            var result = binding.Handle(new InventoryEvent(InventoryEventKind.Equip, id));
            if (result is { Done: false }) _script.Unequip(_playerKey, id);
        }
    }

    private void StripBlockedDirect(PlayerEquipment gear)
    {
        foreach (var id in GearIds(gear).Where(MustStripBlocked).ToArray())
        {
            if (gear.Weapon is { } weapon && Same(weapon.Id, id)) gear.ClearWeapon();
            if (gear.Throwable is { } thrown && Same(thrown.Id, id)) gear.ClearThrowable();
            gear.Remove(id);
        }
    }

    private void OnScriptChanged(string actor)
    {
        if (_busy || !_isPlayer(actor) || _gear() is not { } gear || _binding() is not { } binding) return;
        _busy = true;
        try
        {
            var worn = _script.WornBy(actor);
            foreach (var id in worn.Where(id => _script.CanEquipTo(_playerKey, id, SlotOfScript(gear, id)) && !gear.IsEquipped(id)).ToArray())
                binding.Handle(new InventoryEvent(InventoryEventKind.Equip, id));
            foreach (var id in GearIds(gear).Where(id => !worn.Any(piece => Same(piece, id))
                && (_knownWorn.Contains(id) || _script.IsEquipBlocked(_playerKey, id)
                    || EquipBlockedByPinnedOnGear(gear, id))).ToArray())
                binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, id));
            StripBlocked(gear, binding);
            StripBlockedDirect(gear);
            RestorePinned(gear, binding);
            Mirror(gear);
            StripBlocked(gear, binding);
            StripBlockedDirect(gear);
            Mirror(gear);
        }
        finally
        {
            _busy = false;
        }
    }

    private void StripBlocked(PlayerEquipment gear, InventoryEquipBinding binding)
    {
        var stripped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Strip(string id)
        {
            if (stripped.Add(id)) binding.Handle(new InventoryEvent(InventoryEventKind.Unequip, id));
        }
        foreach (var piece in gear.Armor.ToArray())
            if (MustStrip(piece.Id, new EquipSlot(piece.Mask, false)) || MustStripBlocked(piece.Id))
                Strip(piece.Id);
        if (gear.Weapon is { } weapon && (MustStrip(weapon.Id, new EquipSlot(0, true)) || MustStripBlocked(weapon.Id)))
            Strip(weapon.Id);
        if (gear.Throwable is { } thrown && (MustStrip(thrown.Id, ThrowableSlot) || MustStripBlocked(thrown.Id)))
            Strip(thrown.Id);
    }

    private static EquipSlot ThrowableSlot => new(0, false) { Grenade = true };

    private bool MustStripBlocked(string id) =>
        _script.IsEquipBlocked(_playerKey, id) && !_script.IsRemovalPrevented(_playerKey, id);

    private EquipSlot SlotOfScript(PlayerEquipment gear, string id) =>
        _script.TrySlotOf(_playerKey, id, out var slot) ? slot : SlotOf(gear, id);

    private bool MustStrip(string id, EquipSlot slot)
    {
        if (_script.IsRemovalPrevented(_playerKey, id)) return false;
        if (_script.IsEquipped(_playerKey, id)) return false;
        return _script.IsEquipBlocked(_playerKey, id) || _script.EquipBlockedByPinnedPiece(_playerKey, slot);
    }

    private static IEnumerable<string> GearIds(PlayerEquipment gear) =>
        gear.Armor.Select(piece => piece.Id).Concat(gear.Weapon is { } weapon ? new[] { weapon.Id } : Array.Empty<string>())
            .Concat(gear.Throwable is { } thrown ? new[] { thrown.Id } : Array.Empty<string>());

    private static EquipSlot SlotOf(PlayerEquipment gear, string id)
    {
        if (gear.Weapon is { } weapon && Same(weapon.Id, id)) return new EquipSlot(0, true);
        if (gear.Throwable is { } thrown && Same(thrown.Id, id)) return ThrowableSlot;
        foreach (var piece in gear.Armor)
            if (Same(piece.Id, id)) return new EquipSlot(piece.Mask, false);
        return new EquipSlot(0, false);
    }

    private void Mirror(PlayerEquipment gear)
    {
        var want = gear.Armor.Where(worn => worn.Mask != 0).Select(worn => (worn.Id, Slot: new EquipSlot(worn.Mask, false))).ToList();
        if (gear.Weapon is { } weapon) want.Add((weapon.Id, new EquipSlot(0, true)));
        if (gear.Throwable is { } thrown) want.Add((thrown.Id, ThrowableSlot));
        foreach (var item in _script.WornBy(_playerKey).Where(item => !want.Exists(piece => Same(piece.Id, item)) && !_script.IsRemovalPrevented(_playerKey, item)))
            _script.Unequip(_playerKey, item);
        foreach (var (id, slot) in want.Where(piece => !_script.IsEquipped(_playerKey, piece.Id)
            && _script.CanEquipTo(_playerKey, piece.Id, piece.Slot)).ToArray())
            _script.Equip(_playerKey, id, slot, false);
        _knownWorn.Clear();
        foreach (var id in _script.WornBy(_playerKey)) _knownWorn.Add(id);
        foreach (var id in GearIds(gear))
            if (!_script.IsEquipped(_playerKey, id) && !_script.IsEquipBlocked(_playerKey, id)) _knownWorn.Add(id);
    }

    private bool EquipBlockedByPinnedOnGear(PlayerEquipment gear, string id)
    {
        if (gear.Weapon is { } weapon && Same(weapon.Id, id))
            return _script.EquipBlockedByPinnedPiece(_playerKey, new EquipSlot(0, true));
        if (gear.Throwable is { } thrown && Same(thrown.Id, id))
            return _script.EquipBlockedByPinnedPiece(_playerKey, ThrowableSlot);
        foreach (var piece in gear.Armor)
            if (Same(piece.Id, id))
                return _script.EquipBlockedByPinnedPiece(_playerKey, new EquipSlot(piece.Mask, false));
        return false;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

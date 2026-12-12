namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

public sealed class PlacedContainerInventory : IContainerInventory
{
    public const string LockedText = "Locked";
    public const string MissingText = "That container could not be read.";
    public const string NotEnoughText = "Not enough.";

    private readonly string _title;
    private readonly bool _owned;
    private readonly PlayerItems _contents;
    private readonly PlayerItems _player;
    private readonly string _refKey;
    private readonly string? _owner;
    private readonly CrimeLedger? _crimes;
    private readonly InventoryRevision _revision;

    private PlacedContainerInventory(string title, bool owned, PlayerItems contents, PlayerItems player, double carryLimit, string refKey, string? owner, CrimeLedger? crimes)
    {
        _title = title;
        _owned = owned;
        _refKey = refKey;
        _owner = owner;
        _crimes = crimes;
        _contents = contents;
        _player = player;
        _revision = new InventoryRevision(player, contents);
        CarryLimit = carryLimit;
    }

    public ContainerMode Mode => _owned ? ContainerMode.Steal : ContainerMode.Loot;

    public string Title => _title;

    public double CarryLimit { get; }

    public int Revision => _revision.Value;

    public IReadOnlyList<InventoryStack> ContainerStacks => _contents.Stacks;

    public IReadOnlyList<InventoryStack> PlayerStacks => _player.Stacks;

    public static PlacedContainerInventory? Open(
        string refKey, string baseKey, IContainerRecords records, ContainerLedger ledger, PlayerItems player,
        out string refusal, double carryLimit = 0, CrimeLedger? crimes = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(player);
        refusal = string.Empty;
        var held = ledger.Find(refKey);
        var setup = records.Read(refKey, baseKey);
        if (setup is null)
        {
            refusal = MissingText;
            return null;
        }
        if (setup.Locked && !ledger.IsUnlocked(refKey))
        {
            refusal = LockedText;
            return null;
        }
        return new PlacedContainerInventory(setup.Title, setup.Owned, held ?? ledger.Freeze(refKey, setup.Stacks), player, carryLimit, refKey, setup.Owner, crimes);
    }

    public string Refusal(ContainerSide from, string itemId, int count)
    {
        var source = from == ContainerSide.Container ? _contents : _player;
        return count <= 0 || source.CountOf(itemId) < count ? NotEnoughText : string.Empty;
    }

    public int Chance(ContainerSide from, string itemId) => 0;

    public int Chance(ContainerSide from, string itemId, int count) => Chance(from, itemId);

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
    {
        var (source, target) = from == ContainerSide.Container ? (_contents, _player) : (_player, _contents);
        var mark = _revision.Mark();
        if (!source.MoveTo(target, itemId, count)) return new ContainerTransferResult(TransferStatus.Refused, NotEnoughText);
        if (_owned && from == ContainerSide.Container && !string.IsNullOrWhiteSpace(_owner) && !string.IsNullOrWhiteSpace(itemId)) _crimes?.Report(CrimeKind.Theft, _owner, itemId, count, _refKey, witnessed: false);
        _revision.Bump(mark);
        return new ContainerTransferResult(TransferStatus.Done);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

public sealed class RecordContainerRules : IContainerRules
{
    public const string MissingHeader = "";

    private readonly IContainerInventory _inventory;
    private readonly IItemRecords _items;
    private readonly Func<string?>? _playerListHeader;

    public RecordContainerRules(IContainerInventory inventory, IItemRecords items, Func<string?>? playerListHeader = null)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(items);
        _inventory = inventory;
        _items = items;
        _playerListHeader = playerListHeader;
    }

    public ContainerMode Mode => _inventory.Mode;

    public string Title => _inventory.Title;

    public string PlayerListHeader => _playerListHeader?.Invoke() is { Length: > 0 } header ? header : MissingHeader;

    public double CarryLimit => _inventory.CarryLimit;

    public int Revision => _inventory.Revision;

    public IReadOnlyList<ContainerStack> ContainerStacks => DescribeAll(_inventory.ContainerStacks);

    public IReadOnlyList<ContainerStack> PlayerStacks => DescribeAll(_inventory.PlayerStacks);

    public string Refusal(ContainerSide from, string itemId, int count) => _inventory.Refusal(from, itemId, count);

    public int Chance(ContainerSide from, string itemId) => _inventory.Chance(from, itemId);

    public int Chance(ContainerSide from, string itemId, int count) => _inventory.Chance(from, itemId, count);

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count) => _inventory.Transfer(from, itemId, count);

    private ContainerStack[] DescribeAll(IReadOnlyList<InventoryStack> stacks)
    {
        var result = new ContainerStack[stacks.Count];
        for (var i = 0; i < stacks.Count; i++) result[i] = Describe(stacks[i]);
        return result;
    }

    private ContainerStack Describe(InventoryStack stack) => _items.Find(stack.Id) is { } item
        ? new ContainerStack(stack.Id, item.Name, stack.Count, item.Weight ?? 0, item.Value ?? 0)
        : new ContainerStack(stack.Id, stack.Id, stack.Count);
}
}

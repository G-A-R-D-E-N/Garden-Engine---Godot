namespace OpenCommonwealth.Services.Ui.Trade
{
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

public enum ContainerMode
{
    Loot,
    Steal,
    Pickpocket,
    Teammate,
    PowerArmor,
    Reload,
    Workbench,
}

public enum ContainerSide
{
    Container,
    Player,
}

public enum ContainerOutcome
{
    Open,
    Closed,
    Caught,
}

public enum TransferStatus
{
    Done,
    Refused,
    Caught,
}

public sealed record ContainerStack(string Id, string Name, int Count, double Weight = 0, int Value = 0, bool MoveWholeStack = false, ItemState? State = null)
{
    public TradeCategory Category { get; init; } = TradeCategory.Misc;
}

public sealed record ContainerTransferResult(TransferStatus Status, string Reason = "", bool Stolen = false, int? MovedCount = null);

public interface IContainerInventory
{
    ContainerMode Mode { get; }

    string Title { get; }

    double CarryLimit { get; }

    int Revision { get; }

    IReadOnlyList<InventoryStack> ContainerStacks { get; }

    IReadOnlyList<InventoryStack> PlayerStacks { get; }

    IReadOnlyList<ItemEntry> ContainerEntries => ToEntries(ContainerSide.Container, ContainerStacks);

    IReadOnlyList<ItemEntry> PlayerEntries => ToEntries(ContainerSide.Player, PlayerStacks);

    string? CustomNameOf(ContainerSide side, string itemId) => null;

    string Refusal(ContainerSide from, string itemId, int count);

    string Refusal(ContainerSide from, string itemId, ItemState? state, int count) => Refusal(from, itemId, count);

    int Chance(ContainerSide from, string itemId);

    int Chance(ContainerSide from, string itemId, int count);

    ContainerTransferResult Transfer(ContainerSide from, string itemId, int count);

    ContainerTransferResult Transfer(ContainerSide from, string itemId, ItemState? state, int count) => Transfer(from, itemId, count);

    private ItemEntry[] ToEntries(ContainerSide side, IReadOnlyList<InventoryStack> stacks)
    {
        var result = new ItemEntry[stacks.Count];
        for (var i = 0; i < stacks.Count; i++)
        {
            var custom = CustomNameOf(side, stacks[i].Id);
            var state = !string.IsNullOrWhiteSpace(custom) ? ItemState.Plain.WithCustomName(custom) : ItemState.Plain;
            result[i] = new ItemEntry(stacks[i].Id, state, stacks[i].Count);
        }
        return result;
    }
}

public interface IContainerRules
{
    ContainerMode Mode { get; }

    string Title { get; }

    string PlayerListHeader { get; }

    double CarryLimit { get; }

    int Revision { get; }

    IReadOnlyList<ContainerStack> ContainerStacks { get; }

    IReadOnlyList<ContainerStack> PlayerStacks { get; }

    string Refusal(ContainerSide from, string itemId, int count);

    string Refusal(ContainerSide from, string itemId, ItemState? state, int count) => Refusal(from, itemId, count);

    int Chance(ContainerSide from, string itemId);

    int Chance(ContainerSide from, string itemId, int count) => Chance(from, itemId);

    ContainerTransferResult Transfer(ContainerSide from, string itemId, int count);

    ContainerTransferResult Transfer(ContainerSide from, string itemId, ItemState? state, int count) => Transfer(from, itemId, count);
}
}

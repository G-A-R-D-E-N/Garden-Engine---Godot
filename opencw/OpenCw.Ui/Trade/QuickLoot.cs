using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Hud;

namespace OpenCommonwealth.Services.Ui.Trade;

public sealed class QuickLoot(IContainerRules rules, object target, Action<Exception>? report = null)
{
    private int _revision = -1;
    private List<string> _shown = [];

    public object Target => target;

    public IContainerRules Rules => rules;

    public bool IsEmpty => Stacks().Count == 0;

    public static string RowText(ContainerStack stack) =>
        ContainerController.TextOf(new ContainerRow(ContainerSide.Container, stack.Id, stack.Name, stack.Count));

    public bool Fill(QuickContainerModel model, bool force = false)
    {
        if (!force && _revision == rules.Revision) return false;
        _revision = rules.Revision;
        var stacks = Stacks();
        _shown = stacks.Select(stack => stack.Id).ToList();
        model.Set(rules.Title, stacks.Select(RowText), model.Selected);
        return true;
    }

    public string? ShownId(int row) => row >= 0 && row < _shown.Count ? _shown[row] : null;

    public int RowOf(string? id, int preferred)
    {
        var stacks = Stacks();
        return preferred >= 0 && preferred < stacks.Count && stacks[preferred].Id == id ? preferred : stacks.FindIndex(stack => stack.Id == id);
    }

    public ContainerTransferResult Take(int selected, out string itemId)
    {
        itemId = string.Empty;
        var stacks = Stacks();
        if (stacks.Count == 0) return new ContainerTransferResult(TransferStatus.Refused, ContainerController.EmptyText);
        var stack = stacks[Math.Clamp(selected, 0, stacks.Count - 1)];
        itemId = stack.Id;
        try
        {
            var refusal = rules.Refusal(ContainerSide.Container, stack.Id, stack.Count) ?? string.Empty;
            if (refusal.Length > 0) return new ContainerTransferResult(TransferStatus.Refused, refusal);
            return rules.Transfer(ContainerSide.Container, stack.Id, stack.Count)
                ?? new ContainerTransferResult(TransferStatus.Refused, ContainerController.UnavailableText);
        }
        catch (Exception ex)
        {
            report?.Invoke(ex);
            return new ContainerTransferResult(TransferStatus.Refused, ContainerController.UnavailableText);
        }
    }

    private List<ContainerStack> Stacks() =>
        rules.ContainerStacks.Where(stack => stack.Count > 0 && !string.IsNullOrWhiteSpace(stack.Id)).ToList();
}

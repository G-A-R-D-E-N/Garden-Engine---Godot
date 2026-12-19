namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Xunit;

public sealed class QuestAliasCreateIndexTests
{
    [Fact]
    public void RetryCreatesForTargetOnlyRetriesMatchingCellAndPreservesOtherCells()
    {
        const string questA = "000100:Fallout4.esm";
        const string questB = "000200:Fallout4.esm";
        const string anchorA = "001001:Fallout4.esm";
        const string anchorB = "002001:Fallout4.esm";
        const string cellA = "00A000:Fallout4.esm";
        const string cellB = "00B000:Fallout4.esm";

        var fills = new Dictionary<string, IReadOnlyList<AliasFillDef>>(StringComparer.OrdinalIgnoreCase)
        {
            [questA] = [new AliasFillDef(questA, 0, true, anchorA)],
            [questB] = [new AliasFillDef(questB, 0, true, anchorB)],
        };
        var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [anchorA] = cellA,
            [anchorB] = cellB,
        };

        var resolver = new QuestAliasResolver(
            q => fills.TryGetValue(q, out var list) ? list : [],
            fill => fill.Target,
            version: null,
            cellOfAnchor: anchor => cells.TryGetValue(anchor, out var cell) ? cell : null);

        var loadedCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attempts = new List<string>();
        Func<string, AliasCreateDef, string?> placeAt = (anchor, create) =>
        {
            attempts.Add($"{create.Quest}:{create.AliasId}");
            return cells.TryGetValue(anchor, out var cell) && loadedCells.Contains(cell)
                ? $"FF000{create.AliasId}:Fallout4.esm"
                : null;
        };

        resolver.CreateReferences([new AliasCreateDef(questA, 1, "000301:Fallout4.esm", 0, false, false, false)], placeAt);
        resolver.CreateReferences([new AliasCreateDef(questB, 2, "000302:Fallout4.esm", 0, false, false, false)], placeAt);

        Assert.Equal(1, resolver.PendingCreateCountForTarget(cellA));
        Assert.Equal(1, resolver.PendingCreateCountForTarget(cellB));
        attempts.Clear();

        loadedCells.Add(cellA);
        resolver.RetryCreatesForTarget(cellA);

        Assert.Equal([$"{questA}:1"], attempts);
        Assert.Equal(0, resolver.PendingCreateCountForTarget(cellA));
        Assert.Equal(1, resolver.PendingCreateCountForTarget(cellB));
        Assert.Equal("FF0001:Fallout4.esm", resolver.Resolve(questA, 1));
        Assert.Null(resolver.Resolve(questB, 2));
    }

    [Fact]
    public void RetryCreatesForTargetRespectsMaxPlacementsBudget()
    {
        const string quest = "000100:Fallout4.esm";
        const string anchor = "001001:Fallout4.esm";
        const string cell = "00A000:Fallout4.esm";

        var resolver = new QuestAliasResolver(
            _ => [new AliasFillDef(quest, 0, true, anchor)],
            fill => fill.Target,
            version: null,
            cellOfAnchor: _ => cell);

        var loaded = false;
        Func<string, AliasCreateDef, string?> placeAt = (_, create) =>
            loaded ? $"FF000{create.AliasId}:Fallout4.esm" : null;

        resolver.CreateReferences(
        [
            new AliasCreateDef(quest, 1, "000301:Fallout4.esm", 0, false, false, false),
            new AliasCreateDef(quest, 2, "000302:Fallout4.esm", 0, false, false, false),
            new AliasCreateDef(quest, 3, "000303:Fallout4.esm", 0, false, false, false),
        ], placeAt);

        Assert.Equal(3, resolver.PendingCreateCountForTarget(cell));

        loaded = true;
        resolver.RetryCreatesForTarget(cell, maxPlacements: 2);
        Assert.Equal(1, resolver.PendingCreateCountForTarget(cell));

        resolver.RetryCreatesForTarget(cell, maxPlacements: 2);
        Assert.Equal(0, resolver.PendingCreateCountForTarget(cell));
    }

    [Fact]
    public void RetryCreatesForTargetRetriesAndReindexesUnresolvedAnchorCreates()
    {
        const string quest = "000100:Fallout4.esm";
        const string anchor = "001001:Fallout4.esm";
        const string cell = "00A000:Fallout4.esm";
        var anchorLive = false;
        var cellLoaded = false;

        var resolver = new QuestAliasResolver(
            _ => [new AliasFillDef(quest, 0, false, "")],
            _ => anchorLive ? anchor : null,
            version: null,
            cellOfAnchor: key => string.Equals(key, anchor, StringComparison.OrdinalIgnoreCase) ? cell : null);

        Func<string, AliasCreateDef, string?> placeAt = (_, create) =>
            cellLoaded ? $"FF000{create.AliasId}:Fallout4.esm" : null;

        resolver.CreateReferences([new AliasCreateDef(quest, 1, "000301:Fallout4.esm", 0, false, false, false)], placeAt);
        Assert.Equal(0, resolver.PendingCreateCountForTarget(cell));
        Assert.Null(resolver.Resolve(quest, 1));

        anchorLive = true;
        resolver.RetryCreatesForTarget("00FFFF:Fallout4.esm");
        Assert.Equal(1, resolver.PendingCreateCountForTarget(cell));
        Assert.Null(resolver.Resolve(quest, 1));

        cellLoaded = true;
        resolver.RetryCreatesForTarget(cell);
        Assert.Equal("FF0001:Fallout4.esm", resolver.Resolve(quest, 1));
        Assert.Equal(0, resolver.PendingCreateCountForTarget(cell));
    }

    [Fact]
    public void AnchorChangeRefreshesTargetMembershipsAndSharesPlacementBudgetWithWaiters()
    {
        const string quest = "000100:Fallout4.esm";
        const string anchorA = "001001:Fallout4.esm";
        const string anchorB = "001002:Fallout4.esm";
        const string cellA = "00A000:Fallout4.esm";
        const string cellB = "00B000:Fallout4.esm";
        var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [anchorA] = cellA,
            [anchorB] = cellB,
        };
        var loadedCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var resolver = new QuestAliasResolver(
            _ => [new AliasFillDef(quest, 0, true, anchorA)],
            fill => fill.Target,
            version: null,
            cellOfAnchor: key => cells.TryGetValue(key, out var c) ? c : null);

        Func<string, AliasCreateDef, string?> placeAt = (anchor, create) =>
            (cells.TryGetValue(anchor, out var c) && loadedCells.Contains(c))
            || (anchor.StartsWith("Dynamic:", StringComparison.Ordinal) && loadedCells.Contains(cellB))
                ? (create.AliasId == 1 ? "Dynamic:1" : $"Dynamic:{create.AliasId}")
                : null;

        resolver.CreateReferences(
        [
            new AliasCreateDef(quest, 1, "000301:Fallout4.esm", 0, false, false, false),
            new AliasCreateDef(quest, 2, "000302:Fallout4.esm", 1, false, false, false),
            new AliasCreateDef(quest, 3, "000303:Fallout4.esm", 1, false, false, false),
        ], placeAt);

        Assert.Equal(1, resolver.PendingCreateCountForTarget(cellA));

        resolver.ForceRefTo(quest, 0, anchorB);
        Assert.Equal(0, resolver.PendingCreateCountForTarget(cellA));
        Assert.Equal(1, resolver.PendingCreateCountForTarget(cellB));

        loadedCells.Add(cellB);
        var placed = resolver.RetryCreatesForTarget(cellB, maxPlacements: 2);
        Assert.Equal(2, placed);
        Assert.Equal("Dynamic:1", resolver.Resolve(quest, 1));
        Assert.True(resolver.Resolve(quest, 2) is null || resolver.Resolve(quest, 3) is null);
        Assert.False(resolver.HasPendingCreatesForTarget("00C000:Fallout4.esm"));
        Assert.True(resolver.HasPendingCreatesForRetry(cellB));

        var rest = resolver.RetryCreatesForTarget(cellB, maxPlacements: 2);
        Assert.Equal(1, rest);
        Assert.Equal("Dynamic:2", resolver.Resolve(quest, 2));
        Assert.Equal("Dynamic:3", resolver.Resolve(quest, 3));
        Assert.False(resolver.HasPendingCreatesForRetry(cellB));
    }
}
}

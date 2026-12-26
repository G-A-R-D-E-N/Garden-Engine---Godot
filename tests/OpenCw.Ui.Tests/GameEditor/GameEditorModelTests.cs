using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.GameEditor;
using OpenCommonwealth.Services.Ui.Mcm;
using Xunit;

namespace OpenCw.Ui.Tests.GameEditor;

public sealed class GameEditorModelTests
{
    private sealed class FakeGameEditorBridge : IGameEditorBridge
    {
        public Dictionary<GameEditorCategoryId, List<GameEditorItem>> ItemsByCategory { get; } = new();
        public List<McmChangeLogEntry> Logs { get; } = new();
        public string? LastCategoryQuery { get; private set; }
        public GameEditorCategoryId? LastLoadedCategory { get; private set; }
        public bool ShouldFailWrites { get; set; }
        public List<(string Id, string? Arg)> ExecutedActions { get; } = new();
        public List<string> ConsoleCommands { get; } = new();
        public Dictionary<string, object?> AppliedValues { get; } = new();

        public IReadOnlyList<GameEditorItem> LoadCategoryItems(GameEditorCategoryId category, string searchQuery)
        {
            LastLoadedCategory = category;
            LastCategoryQuery = searchQuery;
            if (!ItemsByCategory.TryGetValue(category, out var list))
            {
                return Array.Empty<GameEditorItem>();
            }

            if (string.IsNullOrWhiteSpace(searchQuery))
            {
                return list.ToList();
            }

            return list
                .Where(item => item.Label.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                    || item.Subtitle.Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        public bool ApplyToggle(GameEditorItem item, bool value)
        {
            if (ShouldFailWrites) return false;
            AppliedValues[item.Id] = value;
            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "GameEditor", item.SourceTag, item.Id, "Toggle",
                item.CurrentValue?.ToString(), value.ToString(), value.ToString(), true, "Applied toggle"));
            return true;
        }

        public bool ApplyNumber(GameEditorItem item, double value)
        {
            if (ShouldFailWrites) return false;
            AppliedValues[item.Id] = value;
            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "GameEditor", item.SourceTag, item.Id, "Number",
                item.CurrentValue?.ToString(), value.ToString(), value.ToString(), true, "Applied number"));
            return true;
        }

        public bool ApplyOption(GameEditorItem item, int optionIndex)
        {
            if (ShouldFailWrites) return false;
            AppliedValues[item.Id] = optionIndex;
            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "GameEditor", item.SourceTag, item.Id, "Option",
                item.CurrentValue?.ToString(), optionIndex.ToString(), optionIndex.ToString(), true, "Applied option"));
            return true;
        }

        public GameEditorActionResult ExecuteAction(GameEditorItem item, string? argument = null)
        {
            if (ShouldFailWrites)
            {
                return new GameEditorActionResult(false, $"Failed: {item.Id}");
            }

            ExecutedActions.Add((item.Id, argument));
            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "GameEditor", item.SourceTag, item.Id, "Action",
                null, argument, null, true, $"Executed {item.Label}"));
            return new GameEditorActionResult(true, $"Executed {item.Label} ({argument ?? "default"})");
        }

        public bool ResetItem(GameEditorItem item)
        {
            if (ShouldFailWrites) return false;
            AppliedValues[item.Id] = item.DefaultValue;
            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "GameEditor", item.SourceTag, item.Id, "Reset",
                item.CurrentValue?.ToString(), item.DefaultValue?.ToString(), item.DefaultValue?.ToString(), true, "Reset"));
            return true;
        }

        public GameEditorActionResult RunConsoleCommand(string command)
        {
            ConsoleCommands.Add(command);
            if (ShouldFailWrites)
            {
                return new GameEditorActionResult(false, $"Command failed: {command}");
            }

            Logs.Add(new McmChangeLogEntry(
                DateTimeOffset.UtcNow, "Console", "CONSOLE", command, "ConsoleCommand",
                null, command, "OK", true, "Ran command"));
            return new GameEditorActionResult(true, $"OK: {command}");
        }

        public IReadOnlyList<McmChangeLogEntry> GetRecentLogs() => Logs.ToArray();
    }

    [Fact]
    public void Categories_ContainsAllNineCanonicalCategories()
    {
        var model = new GameEditorModel(new FakeGameEditorBridge());

        Assert.Equal(9, model.Categories.Count);
        var expected = new[]
        {
            (GameEditorCategoryId.PlayerCheats, "Player & Cheats"),
            (GameEditorCategoryId.SpecialPerks, "S.P.E.C.I.A.L. & Perks"),
            (GameEditorCategoryId.ItemsSpawner, "Items & Spawner"),
            (GameEditorCategoryId.WorldWeather, "World, Time & Weather"),
            (GameEditorCategoryId.CombatPhysics, "Combat & Physics"),
            (GameEditorCategoryId.QuestsFactions, "Quests & Factions"),
            (GameEditorCategoryId.TeleportLocations, "Teleport & Locations"),
            (GameEditorCategoryId.GlobalsGmsts, "Globals & GMSTs"),
            (GameEditorCategoryId.ConsoleLog, "Console & Log"),
        };

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Item1, model.Categories[i].Id);
            Assert.Equal(expected[i].Item2, model.Categories[i].Title);
        }
    }

    [Fact]
    public void PaginationAndSearch_SlicesIntoFortyFiveRowPages()
    {
        var bridge = new FakeGameEditorBridge();
        var items = new List<GameEditorItem>();
        for (var i = 0; i < 100; i++)
        {
            items.Add(new GameEditorItem(
                Id: $"item_{i}",
                Label: i % 10 == 0 ? $"Special Item {i}" : $"Standard Item {i}",
                Subtitle: "Spawnable",
                HelpText: "Help",
                Kind: GameEditorControlKind.SpawnItem,
                SourceTag: "ITEM"));
        }
        bridge.ItemsByCategory[GameEditorCategoryId.ItemsSpawner] = items;

        var model = new GameEditorModel(bridge);
        Assert.Equal(45, model.PageSize);

        model.SelectCategory(GameEditorCategoryId.ItemsSpawner);
        Assert.Equal(3, model.TotalPages);
        Assert.Equal(0, model.PageIndex);
        Assert.Equal(45, model.PagedItems.Count);
        Assert.Equal("item_0", model.SelectedItem?.Id);

        Assert.True(model.NextPage());
        Assert.Equal(1, model.PageIndex);
        Assert.Equal(45, model.PagedItems.Count);
        Assert.Equal("item_45", model.SelectedItem?.Id);

        Assert.True(model.NextPage());
        Assert.Equal(2, model.PageIndex);
        Assert.Equal(10, model.PagedItems.Count);
        Assert.Equal("item_90", model.SelectedItem?.Id);
        Assert.False(model.NextPage());

        Assert.True(model.PrevPage());
        Assert.Equal(1, model.PageIndex);

        model.SetSearch("Special");
        Assert.Equal(0, model.PageIndex);
        Assert.Equal(1, model.TotalPages);
        Assert.Equal(10, model.PagedItems.Count);
        Assert.Equal("Special", bridge.LastCategoryQuery);
    }

    [Fact]
    public void ToggleSliderStepperAndReset_UpdateStateAndRaiseEvents()
    {
        var bridge = new FakeGameEditorBridge();
        bridge.ItemsByCategory[GameEditorCategoryId.PlayerCheats] = new List<GameEditorItem>
        {
            new("tgm", "God Mode", "Invulnerable", "Toggle god mode", GameEditorControlKind.Toggle, "PLAYER",
                DefaultValue: false, CurrentValue: false),
            new("speed", "Speed Mult", "Movement speed", "Adjust speed", GameEditorControlKind.Slider, "PLAYER",
                Min: 50, Max: 300, Step: 25, ValueFormat: "0", DefaultValue: 100.0, CurrentValue: 100.0),
            new("weather", "Weather Mode", "Preset", "Pick preset", GameEditorControlKind.Stepper, "WEATHER",
                Options: new[] { "Clear", "Rain", "Radstorm" }, DefaultValue: 0, CurrentValue: 0),
        };

        var model = new GameEditorModel(bridge);
        var stateChanges = 0;
        model.StateChanged += () => stateChanges++;

        Assert.True(model.ToggleSelected());
        Assert.Equal(true, model.SelectedItem?.CurrentValue);
        Assert.True(model.SelectedItem?.IsModified);
        Assert.True(model.HasSessionModifications);

        Assert.True(model.SelectItem(1));
        Assert.True(model.StepSelected(2));
        Assert.Equal(150.0, model.SelectedItem?.CurrentValue);
        Assert.True(model.SelectedItem?.IsModified);

        Assert.True(model.SetItemValue("speed", 999.0));
        Assert.Equal(300.0, model.SelectedItem?.CurrentValue);

        Assert.True(model.ResetSelected());
        Assert.Equal(100.0, model.SelectedItem?.CurrentValue);
        Assert.False(model.SelectedItem?.IsModified);

        Assert.True(model.SelectItem(2));
        Assert.True(model.StepSelected(1));
        Assert.Equal(1, model.SelectedItem?.CurrentValue);
        Assert.True(model.SetItemValue("weather", "Radstorm"));
        Assert.Equal(2, model.SelectedItem?.CurrentValue);

        Assert.True(stateChanges >= 6);
        Assert.True(model.RecentLogs.Count >= 5);
    }

    [Fact]
    public void RunItemAction_AndConsoleHistory_RecordLogsAndStatus()
    {
        var bridge = new FakeGameEditorBridge();
        bridge.ItemsByCategory[GameEditorCategoryId.QuestsFactions] = new List<GameEditorItem>
        {
            new("mq101", "War Never Changes", "Main Quest", "Advance stage", GameEditorControlKind.Quest, "QUEST",
                FormKey: "0001ED86", StageValue: 100, ActionLabel: "Set Stage", SecondaryActionLabel: "Start"),
        };

        var model = new GameEditorModel(bridge);
        model.SelectCategory(GameEditorCategoryId.QuestsFactions);

        var actionResult = model.RunItemAction("mq101", "100");
        Assert.True(actionResult.Succeeded);
        Assert.Contains(bridge.ExecutedActions, entry => entry.Id == "mq101" && entry.Arg == "100");
        Assert.True(model.HasSessionModifications);

        var emptyResult = model.RunConsole("   ");
        Assert.False(emptyResult.Succeeded);
        Assert.Empty(model.ConsoleHistory);

        var consoleResult = model.RunConsole("player.additem f 500");
        Assert.True(consoleResult.Succeeded);
        Assert.Single(model.ConsoleHistory);
        Assert.Equal("player.additem f 500", model.ConsoleHistory[0]);
        Assert.Equal("OK: player.additem f 500", model.StatusMessage);
        Assert.Equal(2, model.RecentLogs.Count);
    }
}

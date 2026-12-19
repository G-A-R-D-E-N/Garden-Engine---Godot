using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class WorldStateStoreSaveTests
{
    private const string Radio = "000100:Test.esm";
    private const string Other = "000200:Test.esm";

    [Fact]
    public void RestoredRadiosKeepTheirSwitchAndTuneAndASaveWithoutTheSectionResetsThem()
    {
        WorldRadioReceivers.Clear();
        try
        {
            var receiver = WorldRadioReceivers.GetOrAdd(Radio);
            receiver.SetOn(true);
            receiver.Tune(Other);
            var sections = WorldRadioReceivers.Sections();

            WorldRadioReceivers.Clear();
            WorldRadioReceivers.Apply(sections);
            var restored = WorldRadioReceivers.GetOrAdd(Radio, [new RadioStationFacts(Radio, "000001:Test.esm", 98.0)]);
            Assert.True(restored.IsOn);
            Assert.Equal(Other, restored.TunedTransmitter);

            WorldRadioReceivers.Apply(new Dictionary<string, byte[]>());
            Assert.True(WorldRadioReceivers.IsEmpty);
            Assert.False(WorldRadioReceivers.IsOn(Radio));
            Assert.Null(WorldRadioReceivers.GetOrAdd(Radio).TunedTransmitter);
        }
        finally
        {
            WorldRadioReceivers.Clear();
        }
    }

    [Fact]
    public void APlacedRadioIsSavedOnlyWhenItsSwitchDiffersFromItsRecord()
    {
        WorldRadioReceivers.Clear();
        try
        {
            WorldRadioReceivers.Placed(Radio, true);
            WorldRadioReceivers.Placed(Other, false).Tune(Radio);
            Assert.True(WorldRadioReceivers.IsEmpty);
            Assert.Empty(WorldRadioReceivers.Sections());

            WorldRadioReceivers.Set(Radio, false);
            var sections = WorldRadioReceivers.Sections();
            WorldRadioReceivers.Clear();
            WorldRadioReceivers.Apply(sections);
            var resaved = WorldRadioReceivers.Sections();
            WorldRadioReceivers.Clear();
            WorldRadioReceivers.Apply(resaved);
            Assert.False(WorldRadioReceivers.Placed(Radio, true).IsOn);
        }
        finally
        {
            WorldRadioReceivers.Clear();
        }
    }

    [Fact]
    public void AnUntouchedRadioOnItsOwnStationWritesNothing()
    {
        WorldRadioReceivers.Clear();
        try
        {
            WorldRadioReceivers.GetOrAdd(Radio).Tune(Radio);
            Assert.True(WorldRadioReceivers.IsEmpty);
            Assert.Empty(WorldRadioReceivers.Sections());
        }
        finally
        {
            WorldRadioReceivers.Clear();
        }
    }

    [Fact]
    public void AScriptRadioChoiceWithoutAReceiverSurvivesALoadAndAnOldSaveDropsIt()
    {
        WorldRadioReceivers.Clear();
        try
        {
            WorldRadioReceivers.Choose(Radio, false);
            WorldRadioReceivers.Choose(Other, true);
            Assert.False(WorldRadioReceivers.IsEmpty);
            var sections = WorldRadioReceivers.Sections();

            WorldRadioReceivers.Clear();
            WorldRadioReceivers.Apply(sections);
            var loops = new LoopingRefs();
            loops.Set(Radio, true);
            Assert.False(loops.IsOn(Radio));
            Assert.True(loops.IsOn(Other));
            Assert.True(WorldRadioReceivers.GetOrAdd(Other).IsOn);

            WorldRadioReceivers.Apply(new Dictionary<string, byte[]>());
            Assert.True(WorldRadioReceivers.IsEmpty);
            Assert.False(loops.IsOn(Other));
        }
        finally
        {
            WorldRadioReceivers.Clear();
        }
    }

    [Fact]
    public void ScriptedLockLevelsRoundTripAndASaveWithoutTheSectionResetsThem()
    {
        var levels = new ScriptedLockLevels();
        levels.Set(Radio, 75, recordLevel: 25);

        var loaded = new ScriptedLockLevels();
        loaded.Apply(levels.Sections());
        Assert.True(loaded.TryGet(Radio, out var level));
        Assert.Equal(75, level);

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
    }

    [Fact]
    public void SpawnedActorRowsRoundTripAndASaveWithoutTheSectionResetsThem()
    {
        var actors = PlacedRows.NewActors();
        var row = new SpawnedActorRow("Dynamic:00000001", Radio, Other, Other, ulong.MaxValue, 1.5, -2, 3, 0, 1, 0, 0);
        actors.Add(row);

        var loaded = PlacedRows.NewActors();
        loaded.Apply(actors.Sections());
        Assert.Equal(row, Assert.Single(loaded.All));
        Assert.Equal(actors.Sections().Single().Value, loaded.Sections().Single().Value);

        loaded.Apply(new Dictionary<string, byte[]>());
        Assert.True(loaded.IsEmpty);
        Assert.Empty(loaded.Sections());
    }

    [Fact]
    public void PlacedMineRowsKeepTheirOwnerItemAndPosition()
    {
        var mines = PlacedRows.NewMines();
        mines.Add(new PlacedMineRow("mine", Radio, "Player", Other, Other, [Radio], 0.5, 2, "Named", 4, 5, -6));

        var loaded = PlacedRows.NewMines();
        loaded.Apply(mines.Sections());

        var row = Assert.Single(loaded.All);
        Assert.Equal((Radio, "Player", Other, Other), (row.Cell, row.Owner, row.WeaponKey, row.ProjectileKey));
        Assert.Equal((0.5, 2, "Named"), (row.Condition, row.Rank, row.CustomName));
        Assert.Equal((4.0, 5.0, -6.0), (row.X, row.Y, row.Z));
        Assert.Equal(Radio, Assert.Single(row.Mods));
    }

    [Fact]
    public void ADamagedPlacedRowIsSkippedAndNeverThrows()
    {
        var mines = PlacedRows.NewMines();
        var section = PlacedRows.NewMines();
        section.Add(new PlacedMineRow("mine", Radio, "Player", Other, Other, [], 1, 0, null, 0, 0, 0));
        var name = section.Sections().Single().Key;
        var good = System.Text.Encoding.UTF8.GetString(section.Sections().Single().Value).Trim('[', ']');

        mines.Apply(new Dictionary<string, byte[]> { [name] = System.Text.Encoding.UTF8.GetBytes($"[{{\"X\":\"oops\"}},null,{{}},{good}]") });
        Assert.Equal("mine", Assert.Single(mines.All).Token);

        mines.Apply(new Dictionary<string, byte[]> { [name] = System.Text.Encoding.UTF8.GetBytes("not json") });
        Assert.True(mines.IsEmpty);
    }
}

using System;
using System.Collections.Generic;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Worldspace;
using Xunit;

namespace OpenCw.Ui.Tests;

public class SceneStartTests
{
    private const string Refused = "the opening quest could not be resolved";

    private static readonly NewGameStartTarget Saved =
        new("res://scene.tscn", "SavedWorld", "", new NewGameSpawn(1, 2, 3, 0));

    private static readonly Dictionary<string, string[]> NoDoors = new();

    private static IReadOnlyList<string> Doors(Dictionary<string, string[]> doors, string cell) =>
        doors.TryGetValue(cell, out var found) ? found : Array.Empty<string>();

    private const string Cells = """
        {"cells":[{"grid":[0,0],"scene":"origin.tscn"},{"grid":[2,-3],"scene":"saved.tscn"},{"grid":[5,5],"scene":null}]}
        """;

    private static SceneStart FromSave(SavedStart start, double fo4X, double fo4Y, string manifest = Cells, bool compiled = true) =>
        SavedSceneStartRules.Resolve(start,
            (fo4X * WorldScale.Fo4ToGodot, 100 * WorldScale.Fo4ToGodot, -fo4Y * WorldScale.Fo4ToGodot, 1.5), "res://scene.tscn",
            _ => compiled ? "res://worldspaces/Probe/worldspace.json" : null, _ => manifest);

    [Fact]
    public void ASavedExteriorPositionStartsInTheCompiledCellThatHoldsIt()
    {
        var start = FromSave(new SavedStart("000001:Probe.esm", null, null), 10240, -10240);

        Assert.Null(start.Refusal);
        var target = Assert.IsType<NewGameStartTarget>(start.Target);
        Assert.Equal(("res://scene.tscn", "Probe"), (target.ScenePath, target.WorldspaceName));
        var spawn = Assert.IsType<NewGameSpawn>(target.Spawn);
        Assert.Equal(10240f, spawn.X, 0.01f);
        Assert.Equal(-10240f, spawn.Y, 0.01f);
        Assert.Equal(100f, spawn.Z, 0.01f);
        Assert.Equal(-1.5f, spawn.Heading);
    }

    [Fact]
    public void AnInteriorSaveStartsAtItsDoor()
    {
        var door = new PlacementLocation(10300, -10300, 7, 2, null, false, "000001:Probe.esm");

        var start = FromSave(new SavedStart("000001:Probe.esm", door, null), 0, 0);

        Assert.Equal(new NewGameSpawn(10300, -10300, 7, 2), start.Target?.Spawn);
    }

    [Theory]
    [InlineData(22000.0, 22000.0, Cells, true, "no compiled cell")]
    [InlineData(-10240.0, 10240.0, Cells, true, "no compiled cell")]
    [InlineData(10240.0, -10240.0, "not json", true, "unreadable")]
    [InlineData(10240.0, -10240.0, "", true, "no compiled cell")]
    [InlineData(10240.0, -10240.0, Cells, false, "is not compiled")]
    public void ASavedPositionWithNothingCompiledUnderItIsRefused(double x, double y, string manifest, bool compiled, string reason)
    {
        var start = FromSave(new SavedStart("000001:Probe.esm", null, null), x, y, manifest, compiled);

        Assert.Null(start.Target);
        Assert.Contains(reason, start.Refusal);
    }

    [Fact]
    public void ANewGameIsRefusedWhenItsWorldspaceIsNotCompiled()
    {
        Assert.Null(NewGameRecordsGate.WorldRefusal("Probe", name => name == "Probe"));
        Assert.Contains("Other", NewGameRecordsGate.WorldRefusal("Other", name => name == "Probe"));
        Assert.NotNull(NewGameRecordsGate.WorldRefusal("", _ => true));
    }

    [Theory]
    [InlineData(true, true, 1)]
    [InlineData(false, true, 2)]
    [InlineData(false, false, null)]
    public void AStartWithNoFloorLooksBelowItBeforeItLooksAbove(bool below, bool above, int? expected) =>
        Assert.Equal(expected, SanctuaryPlacementRules.SurfaceInColumn<int>((from, to) =>
            from == 0f && to < 0f ? (below ? 1 : null)
            : from > 0f && to == 0f && above ? 2 : null));

    [Fact]
    public void ASaveLoadProceedsWhenTheOpeningQuestCannotBeResolved()
    {
        var newGameAsked = false;

        var start = SceneStartGate.Resolve("slot1", _ => new SceneStart(Saved, null), () =>
        {
            newGameAsked = true;
            return new SceneStart(null, Refused);
        }, _ => Assert.Fail("a derived start needs no warning"));

        Assert.Same(Saved, start.Target);
        Assert.True(start.FromSave);
        Assert.Null(start.Refusal);
        Assert.False(newGameAsked);
    }

    [Fact]
    public void ANewGameIsRefusedWhenTheOpeningQuestCannotBeResolved()
    {
        var start = SceneStartGate.Resolve(null,
            _ => new SceneStart(Saved, null), () => new SceneStart(null, Refused), _ => { });

        Assert.Null(start.Target);
        Assert.Equal(Refused, start.Refusal);
    }

    [Fact]
    public void ASaveWithNoPlayerPlaceStillLoadsFromTheNewGameStart()
    {
        var warnings = new List<string>();
        var fallback = new SceneStart(Saved, null);

        var start = SceneStartGate.Resolve("old",
            _ => new SceneStart(null, "the save records no player place"), () => fallback, warnings.Add);

        Assert.Same(fallback, start);
        Assert.False(start.FromSave);
        Assert.Contains("the save records no player place", Assert.Single(warnings));
    }

    [Fact]
    public void ASaveInAnInteriorWithNoDoorChainStillLoadsFromTheNewGameStart()
    {
        var warnings = new List<string>();
        var fallback = new SceneStart(Saved, null);

        var start = SceneStartGate.Resolve("vault", _ =>
        {
            var derived = SavedStartResolver.Resolve("sealed", null, cell => Doors(NoDoors, cell), _ => null);
            return new SceneStart(null, derived.Failure);
        }, () => fallback, warnings.Add);

        Assert.Same(fallback, start);
        Assert.Contains("sealed", Assert.Single(warnings));
    }

    [Fact]
    public void AFailedRecordPreparationRefusesANewGameExceptHeadless()
    {
        Assert.Contains("no data folder", NewGameRecordsGate.Refusal("no data folder", headless: false));
        Assert.Null(NewGameRecordsGate.Refusal(null, headless: false));
        Assert.Null(NewGameRecordsGate.Refusal("no data folder", headless: true));
    }

    [Fact]
    public void ARecordFailureStopsStandingOnceALaterActivationSucceeds()
    {
        Assert.Equal("no data folder", NewGameRecordsGate.Standing("no data folder", failedSession: 3, recordsActive: false, session: 4));
        Assert.Equal("no data folder", NewGameRecordsGate.Standing("no data folder", failedSession: 3, recordsActive: true, session: 3));
        Assert.Null(NewGameRecordsGate.Standing("no data folder", failedSession: 3, recordsActive: true, session: 4));
    }

    [Fact]
    public void AFailedRecordPreparationIsTriedAgainOnTheNextNewGame()
    {
        Assert.True(NewGameRecordsGate.MustPrepare(recordsActive: false, null, headless: false));
        Assert.True(NewGameRecordsGate.MustPrepare(recordsActive: true, "no data folder", headless: false));
        Assert.False(NewGameRecordsGate.MustPrepare(recordsActive: true, null, headless: false));
        Assert.False(NewGameRecordsGate.MustPrepare(recordsActive: false, null, headless: true));
    }

    [Fact]
    public void AnExteriorSaveStartsInTheWorldspaceItRecords()
    {
        var start = SavedStartResolver.Resolve(null, "000001:Probe.esm", cell => Doors(NoDoors, cell), _ => null);

        Assert.Equal("000001:Probe.esm", start.World);
        Assert.Null(start.Door);
        Assert.Null(start.Failure);
    }

    [Fact]
    public void AnInteriorSaveFindsItsWorldspaceThroughTheLoadDoors()
    {
        var doors = new Dictionary<string, string[]> { ["inner"] = ["toHall"], ["hall"] = ["toOutside"] };
        var outside = new PlacementLocation(10, 20, 30, 1, "outsideCell", false, "000001:Probe.esm");
        var placements = new Dictionary<string, PlacementLocation>
        {
            ["toHall"] = new(0, 0, 0, 0, "hall", true, null),
            ["toOutside"] = outside,
        };

        var start = SavedStartResolver.Resolve("inner", null, cell => Doors(doors, cell),
            door => placements.GetValueOrDefault(door));

        Assert.Equal("000001:Probe.esm", start.World);
        Assert.Equal(outside, start.Door);
        Assert.Null(start.Failure);
    }

    [Fact]
    public void AnInteriorSaveWithNoWayOutSaysWhy()
    {
        var start = SavedStartResolver.Resolve("sealed", null, cell => Doors(NoDoors, cell), _ => null);

        Assert.Null(start.World);
        Assert.Contains("sealed", start.Failure);
    }

    [Fact]
    public void AnExteriorSaveWithNoWorldspaceSaysWhy()
    {
        var start = SavedStartResolver.Resolve(null, null, cell => Doors(NoDoors, cell), _ => null);

        Assert.Null(start.World);
        Assert.NotNull(start.Failure);
    }
}

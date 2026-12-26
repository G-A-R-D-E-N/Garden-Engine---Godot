namespace OpenCw.Papyrus.Tests
{
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Xunit;

public class MovementClipDirsTests
{
    private static readonly FormKey Female = new("Fallout4.esm", 0x084486);
    private static readonly FormKey Scared = new("Test.esm", 1);
    private static readonly FormKey Shocked = new("Test.esm", 2);
    private const string Root = "meshes/actors/character/animations/mt/";

    private static RaceSubgraphRow Row(string[] folders, params FormKey[] keywords) =>
        new(keywords.Select(k => (FormKey?)k).ToArray(), new FormKey?[0], null,
            folders.Select(f => @"Actors\Character\Animations\MT\" + f).ToArray(), 0, 0);

    private static readonly RaceSubgraphRow[] Rows =
    {
        Row(new[] { "Neutral" }),
        Row(new[] { @"Neutral\Female", "Neutral" }, Female),
        Row(new[] { "Shocked", "Neutral" }, Shocked),
        Row(new[] { "Scared", "Neutral" }, Scared),
        Row(new[] { @"Scared\Female", @"Neutral\Female", "Neutral" }, Scared, Female),
    };

    private static string First(params FormKey[] held) => MovementClipDirs.Directories(Rows, held, Female)[0];

    [Fact]
    public void The_row_naming_the_most_held_keywords_wins()
    {
        Assert.Equal(Root + "neutral", First());
        Assert.Equal(Root + "neutral/female", First(Female));
        Assert.Equal(Root + "scared", First(Scared));
        Assert.Equal(Root + "scared/female", First(Scared, Female));
    }

    [Fact]
    public void A_tie_with_the_female_row_goes_to_the_other_row() =>
        Assert.Equal(Root + "shocked", First(Shocked, Female));

    [Fact]
    public void A_neutral_clip_moves_to_the_first_styled_folder_that_has_it_and_stays_neutral_otherwise()
    {
        var files = new HashSet<string> { Root + "scared/posea_idle1.hkx", Root + "neutral/posea_idle1.hkx", Root + "neutral/walkforward.hkx" };
        var dirs = MovementClipDirs.Directories(Rows, new[] { Scared }, Female);

        Assert.Equal(Root + "scared/posea_idle1.hkx", MovementClipDirs.Styled(Root + "neutral/posea_idle1.hkx", dirs, files.Contains));
        Assert.Equal(Root + "neutral/walkforward.hkx", MovementClipDirs.Styled(Root + "neutral/walkforward.hkx", dirs, files.Contains));
        Assert.Equal("meshes/actors/dogmeat/animations/idle.hkx", MovementClipDirs.Styled("meshes/actors/dogmeat/animations/idle.hkx", dirs, _ => true));
        Assert.Null(MovementClipDirs.Styled(null, dirs, _ => true));
    }

    [Fact]
    public void A_healthy_fallback_in_the_injured_folders_is_not_an_injured_clip()
    {
        string walk = Root + "neutral/walkforward.hkx", idle = Root + "neutral/idle.hkx";
        var files = new HashSet<string> { walk, idle, Root + "injured/idle.hkx" };
        string[] injured = [Root + "injured", Root + "neutral"], sound = [Root + "neutral"];

        Assert.Null(MovementClipDirs.Only(walk, injured, sound, files.Contains));
        Assert.Equal(Root + "injured/idle.hkx", MovementClipDirs.Only(idle, injured, sound, files.Contains));
        Assert.Null(MovementClipDirs.Only(walk, injured, [], files.Contains));
    }
}
}

using OpenCommonwealth.Services.Interaction;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class ScriptActivationTests
{
    private static ActivationTarget Target(string type, params string[] groups) =>
        new("000800:A.esp", "000801:A.esp", type, new HashSet<string>(groups));

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_non_player_opens_a_swing_door_only_when_it_is_not_locked(bool locked, bool expected)
    {
        var toggled = new List<string>();

        var ran = ScriptActivation.ByNonPlayer(Target("Door", "doors"), _ => locked, key => { toggled.Add(key); return true; }, []);

        Assert.Equal(expected, ran);
        Assert.Equal(expected ? 1 : 0, toggled.Count);
    }

    [Theory]
    [InlineData("Door", "teleport_doors")]
    [InlineData("Container", "containers")]
    [InlineData("Terminal", "terminals")]
    public void A_non_player_gets_no_travel_or_player_screen(string type, string group)
    {
        var ran = ScriptActivation.ByNonPlayer(Target(type, group), _ => false, _ => true, [new("any", _ => true)]);

        Assert.False(ran);
    }

    [Fact]
    public void A_non_player_runs_the_activator_openers_until_one_answers()
    {
        var tried = new List<string>();

        var ran = ScriptActivation.ByNonPlayer(Target("Activator", "activators"), _ => false, _ => false,
            [new("radio", _ => { tried.Add("radio"); return false; }), new("switch", _ => { tried.Add("switch"); return true; })]);

        Assert.True(ran);
        Assert.Equal(["radio", "switch"], tried);
    }
}

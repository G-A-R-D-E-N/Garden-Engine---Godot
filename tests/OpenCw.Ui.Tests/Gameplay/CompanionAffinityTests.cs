using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;
using Xunit;

namespace OpenCw.Ui.Tests
{
public sealed class CompanionAffinityTests
{
    const string Ann = "00AA:A.esm";
    const string Base = "000A:A.esm";

    [Theory]
    [InlineData(CompanionMenuEntry.Follow)]
    [InlineData(CompanionMenuEntry.Wait)]
    [InlineData(CompanionMenuEntry.Dismiss)]
    public void ACommandLeavesAffinityAlone(CompanionMenuEntry command)
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        roster.SetAffinity(Ann, 600);

        CompanionCommands.Apply(command, roster, Ann, Base, true);

        Assert.True(roster.Current is null || roster.Current.Affinity == 600);
    }

    [Fact]
    public void RosterAffinitySurvivesSaveRoundTrip()
    {
        var ledger = new ContainerLedger();
        var restored = new ContainerLedger();
        ledger.Companions.Recruit(Ann, Base);
        ledger.Companions.SetAffinity(Ann, 130);
        var sections = ContainerStateSave.Sections(ledger, new PlayerItems());
        ContainerStateSave.Apply(sections, restored, new PlayerItems());
        Assert.Equal(130.0, restored.Companions.Current!.Affinity);
    }

    [Fact]
    public void LegacyAffinityRowsInASaveAreIgnored()
    {
        var ledger = new ContainerLedger();
        var restored = new ContainerLedger();
        ledger.Companions.Recruit(Ann, Base);
        ledger.Companions.SetAffinity(Ann, 130);
        var sections = new Dictionary<string, byte[]>(ContainerStateSave.Sections(ledger, new PlayerItems()));
        var root = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(sections[ContainerStateSave.SectionName]))!;
        root["affinities"] = new JsonArray(new JsonObject { ["ref"] = Ann, ["value"] = 999.0, ["perk"] = "000B:A.esm" });
        sections[ContainerStateSave.SectionName] = Encoding.UTF8.GetBytes(root.ToJsonString());
        ContainerStateSave.Apply(sections, restored, new PlayerItems());
        Assert.Equal(130.0, restored.Companions.Current!.Affinity);
        var resaved = (JsonObject)JsonNode.Parse(Encoding.UTF8.GetString(ContainerStateSave.Sections(restored, new PlayerItems())[ContainerStateSave.SectionName]))!;
        Assert.False(resaved.ContainsKey("affinities"));
    }

    [Fact]
    public void CommandFollowSetsFollowState()
    {
        var roster = new CompanionRoster();
        roster.Recruit(Ann, Base);
        Assert.True(CompanionCommands.Apply(CompanionMenuEntry.Follow, roster, Ann, Base, true));
        Assert.Equal(CompanionState.Follow, roster.Current!.State);
    }
}
}

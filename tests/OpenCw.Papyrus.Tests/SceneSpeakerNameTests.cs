using OpenCommonwealth.Services.Dialogue;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class SceneSpeakerNameTests
{
    [Fact]
    public void EmptyPlayerSceneSpeakerFallsBackToPlayerName()
    {
        Assert.Equal("Nate", DialogueRules.FallbackPlayerSpeakerName("", actorIsPlayer: true, speakerMatchesActor: true, "  Nate  ", "Player"));
        Assert.Equal("Player", DialogueRules.FallbackPlayerSpeakerName("  ", actorIsPlayer: true, speakerMatchesActor: true, null, "Player"));
        Assert.Equal("Alias Name", DialogueRules.FallbackPlayerSpeakerName("Alias Name", actorIsPlayer: true, speakerMatchesActor: true, "Nate", "Player"));
        Assert.Equal("", DialogueRules.FallbackPlayerSpeakerName("", actorIsPlayer: true, speakerMatchesActor: false, "Nate", "Player"));
        Assert.Equal("", DialogueRules.FallbackPlayerSpeakerName("", actorIsPlayer: false, speakerMatchesActor: true, "Nate", "Player"));
    }
}

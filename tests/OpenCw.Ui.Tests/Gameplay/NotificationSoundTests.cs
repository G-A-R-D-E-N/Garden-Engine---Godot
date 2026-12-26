using OpenCommonwealth.Services.Audio;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class NotificationSoundTests
{
    [Theory]
    [InlineData(0, "MUSDiscoveryDungeon")]
    [InlineData(2, "MUSDiscoveryCity")]
    [InlineData(70, "MUSDiscoveryTown")]
    [InlineData(12, "MUSDiscoveryTownSanctuaryReturn")]
    [InlineData(59, "MUSDiscoveryBrotherhood")]
    [InlineData(5, "MUSDiscoveryGeneric")]
    [InlineData(-1, "MUSDiscoveryGeneric")]
    public void Discovery_sound_follows_the_marker_type(int markerType, string sound) =>
        Assert.Equal(sound, NotificationSounds.Discovery(markerType));

    [Theory]
    [InlineData(1, "MUSQuestCompleteMainQuest")]
    [InlineData(5, "MUSQuestCompleteRailroad")]
    [InlineData(0, "UIQuestComplete")]
    [InlineData(-1, "UIQuestComplete")]
    public void Completion_sound_follows_the_quest_type(int questType, string sound) =>
        Assert.Equal(sound, NotificationSounds.Completed(questType));
}

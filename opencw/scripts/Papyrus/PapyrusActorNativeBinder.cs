using OpenCommonwealth.Services.Papyrus.LiveServices;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal static class PapyrusActorNativeBinder
{
    internal static void Bind(GameSession session)
    {
        NpcSpawnStats.ResetBaseFlags();
        var facts = Facts();
        PapyrusBinderLog.PrintUnbound(new ActorBaseNativeAdapters(session.Host, session.Gate, facts.Base).Bind());
        PapyrusBinderLog.PrintUnbound(new ActorRecordNativeAdapters(session.Host, session.Gate, facts.Records).Bind());
        PapyrusBinderLog.PrintUnbound(new ActorMovementNativeAdapters(session.Host, session.Gate, facts.Movement).Bind());
    }

    internal static LiveActorFacts Facts() => new(NpcSpawnStats.BaseFlags, new LiveActorRecordFacts(), new LivePlayerMovement());
}

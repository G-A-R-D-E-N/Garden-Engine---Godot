using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class LiveCrimeReactions
{
    [ModuleInitializer]
    internal static void Install() => CrimeReactions.Witnessed = React;

    private static void React(CrimeEvent crime)
    {
        if (crime.Faction is { } faction)
            LiveCrimeAlarms.Alarm(CrimeLedger.Current, faction, PlayerIdentity.PlayerRefKey, crime.Kind);
        if (crime.Kind == CrimeKind.Pickpocket && ActorRegistry.Find(crime.Ref)?.Node is { } node && GodotObject.IsInstanceValid(node))
            node.GetNodeOrNull<ActorDetection>(ActorDetection.NodeName)?.Engage(PlayerIdentity.PlayerRefKey);
    }
}

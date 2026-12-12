using System;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.UI;

namespace OpenCommonwealth;

public static class DoorInteractionFactory
{
    public static DoorInteraction? Create(DoorInteraction? current)
    {
        if (UiRecordSources.Current() is not { } sources) return null;
        if (current != null && current.IsBoundTo(sources)) return current;
        return NewInteraction(sources);
    }

    private static DoorInteraction? NewInteraction(UiDataSources sources)
    {
        var created = new DoorInteraction(NewController(sources));
        created.BindSources(sources);
        return created;
    }

    private static DoorController NewController(UiDataSources sources) =>
        new(NewFacts(sources), ContainerLedger.Current, RandomChoice());

    private static RadicleDoorFacts NewFacts(UiDataSources sources) =>
        new(sources.Records, RadicleDoorLegs.Read, key => DoorInteraction.HoldsItem(key), RadicleDoorLegs.RandomDestinations,
            RadicleRandomDoors.Space, RadicleRandomDoors.Self, RadicleRandomDoors.Candidates);

    private static Func<int, int>? RandomChoice() =>
        DoorInteraction.RandomDestinationsVerified ? new Func<int, int>(System.Random.Shared.Next) : null;
}

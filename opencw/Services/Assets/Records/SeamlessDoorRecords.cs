using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Worldspace.Seamless;

namespace OpenCommonwealth.Services;

public static class SeamlessDoorRecords
{
    public static List<SeamlessCensusCell>? ReadDoorLinks() =>
        GameLoader.Environment is { } env
            ? RadicleSeamlessDoorDoorway.Create(env).ReadDoorLinks(GardenLog.Warn)
            : null;
}

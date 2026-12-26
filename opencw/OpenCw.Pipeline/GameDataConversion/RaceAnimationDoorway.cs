using System;
using System.Collections.Generic;
using System.Linq;
using Radicle.Interop;

namespace OpenCommonwealth.Services.GameDataConversion;

public interface IRaceAnimationDoorway
{
    List<RaceAnimationFolders> ReadRaces(Action<string>? warn = null);
}

public sealed class RadicleRaceAnimationDoorway : IRaceAnimationDoorway
{
    private readonly RadicleEnvironment _env;

    private RadicleRaceAnimationDoorway(RadicleEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        _env = env;
    }

    public static IRaceAnimationDoorway Create(RadicleEnvironment env) => new RadicleRaceAnimationDoorway(env);

    public List<RaceAnimationFolders> ReadRaces(Action<string>? warn = null)
    {
        var races = new List<RaceAnimationFolders>();
        foreach (var record in _env.WinnersOf("RACE"))
        {
            try
            {
                var paths = _env.RaceSubgraphs(record).SelectMany(row => row.PathPrefixes).ToList();
                if (paths.Count == 0) continue;
                var models = new List<string>();
                for (var i = 0; _env.GetField(record, @"RACE\SkeletalModelPath", i) is { } model; i++)
                    models.Add(model);
                races.Add(new RaceAnimationFolders(models, paths));
            }
            catch (RadicleException ex)
            {
                warn?.Invoke($"race {_env.Info(record).FormKey} is skipped when matching animation skeletons: {ex.Message}");
            }
        }
        return races;
    }
}

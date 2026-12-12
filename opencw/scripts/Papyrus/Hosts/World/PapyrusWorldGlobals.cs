using System;
using System.IO;
using System.Linq;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Simulation.Services;

namespace OpenCommonwealth;

internal sealed class PapyrusWorldGlobals
{
    internal double GetGlobalValue(string key) =>
        GlobalVariables.Current.Get(key) ?? RadicleFormLookup.GlobalValue(key) ?? 0;

    internal bool SetGlobalValue(string key, double value) =>
        RadicleFormLookup.Resolve(key)?.Signature == "GLOB" && GlobalVariables.Current.Set(key, value);

    internal bool? IsPluginInstalled(string name)
    {
        if (!GameLoader.HasLoadOrder)
            throw new InvalidOperationException("Game.IsPluginInstalled: no load order is loaded");
        return GameLoader.PluginPaths.Any(path =>
            string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
    }
}

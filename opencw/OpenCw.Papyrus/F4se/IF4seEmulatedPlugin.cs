using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Host;

namespace OpenCommonwealth.Services.Papyrus.F4se;

/// <summary>
/// Contract for built-in emulated F4SE plugins that expose Papyrus natives
/// without loading native Windows DLL binaries.
/// </summary>
public interface IF4seEmulatedPlugin
{
    string PluginName { get; }

    int EmulatedVersion { get; }

    void RegisterPapyrusNatives(RadicleScriptHost host, IEngineServices services);
}

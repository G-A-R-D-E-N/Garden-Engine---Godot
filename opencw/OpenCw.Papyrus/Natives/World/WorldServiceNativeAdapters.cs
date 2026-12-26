using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class WorldServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "IsPluginInstalled"),
        new("FormList", "GetSize"),
        new("FormList", "Revert"),
    };

    [PapyrusNative("Game", "IsPluginInstalled", IsGlobal = true)]
    public static bool IsPluginInstalled(IWorldQueryService world, EngineValue name)
    {
        if (name.Kind != EngineValueKind.String)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Game.IsPluginInstalled", "expected a plugin name", RefusalReason.InvalidArgument);
        var text = name.Text;
        return !string.IsNullOrWhiteSpace(text) && world.IsPluginInstalled(text);
    }

    [PapyrusNative("FormList", "GetSize")]
    public static int GetSize(IScriptHostStateService state, EngineRefHandle receiver) => state.FormListSize(receiver.RefKey);

    [PapyrusNative("FormList", "Revert")]
    public static void Revert(IScriptHostStateService state, EngineRefHandle receiver) => state.FormListRevert(receiver.RefKey);
}

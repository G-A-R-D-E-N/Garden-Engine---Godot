using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class WorldStateServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Game", "Warning"),
        new("Game", "Error"),
        new("Debug", "TraceStack"),
        new("Utility", "GetCurrentGameTime"),
        new("Game", "PassTime"),
        new("GlobalVariable", "GetValue"),
        new("GlobalVariable", "SetValue"),
        new("GlobalVariable", "Mod"),
        new("Game", "RequestAutoSave"),
        new("Game", "RequestSave"),
        new("Game", "IsInMenuMode"),
        new("ObjectReference", "PreloadTargetArea"),
        new("ObjectReference", "HasDirectLOS"),
        new("ObjectReference", "Lock"),
        new("ObjectReference", "IsLocked"),
        new("ObjectReference", "GetLockLevel"),
        new("ObjectReference", "AddKeyword"),
        new("ObjectReference", "RemoveKeyword"),
        new("ObjectReference", "HasKeyword"),
        new("Form", "HasKeyword"),
        new("Form", "HasKeywordInFormList"),
        new("ObjectReference", "ClearFromOldLocations"),
        new("ObjectReference", "SetLocRefType"),
        new("ObjectReference", "IsWithinBuildableArea"),
        new("Game", "GetPlayer"),
        new("Game", "GetFormFromFile"),
        new("FormList", "GetAt"),
    };

    public static bool IsSupported(WorldNativeHost world, NativeId native) =>
        (native.Script + "." + native.Function).ToUpperInvariant() switch
        {
            "GAME.REQUESTAUTOSAVE" => world.Startup.HasRequestAutoSave,
            "GAME.REQUESTSAVE" => world.Startup.HasRequestSave,
            "GAME.ISINMENUMODE" => world.Startup.HasIsInMenuMode,
            "OBJECTREFERENCE.PRELOADTARGETAREA" => world.Startup.HasPreloadTargetArea,
            "OBJECTREFERENCE.HASDIRECTLOS" => world.Startup.HasHasDirectLos,
            "OBJECTREFERENCE.LOCK" => world.ObjectState.CanSetLocked,
            "OBJECTREFERENCE.ISLOCKED" => world.ObjectState.CanReadLocked,
            "OBJECTREFERENCE.GETLOCKLEVEL" => world.ObjectState.CanReadLockLevel,
            "GAME.GETPLAYER" => world.PlayerRef is not null,
            "GAME.GETFORMFROMFILE" or "FORMLIST.GETAT" => world.ResolveForm is not null,
            _ => true,
        };

    [PapyrusNative("Game", "Warning", IsGlobal = true)]
    public static void Warning(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.WorldLog("warning: " + (arguments.Count > 0 ? FormatValue(arguments[0]) : ""));

    [PapyrusNative("Game", "Error", IsGlobal = true)]
    public static void Error(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.WorldLog("error: " + (arguments.Count > 0 ? FormatValue(arguments[0]) : ""));

    [PapyrusNative("Debug", "TraceStack", IsGlobal = true)]
    public static void TraceStack(IScriptHostStateService state, IReadOnlyList<EngineValue> arguments) =>
        state.WorldLog("trace: " + (arguments.Count > 0 ? FormatValue(arguments[0]) : ""));

    [PapyrusNative("Utility", "GetCurrentGameTime", IsGlobal = true)]
    public static double GetCurrentGameTime(IScriptHostStateService state) =>
        state.WorldGameDays() ?? throw new InvalidOperationException("no game clock is running");

    [PapyrusNative("Game", "PassTime", IsGlobal = true)]
    public static void PassTime(IScriptHostStateService state, int hours)
    {
        if (hours < 0) throw new InvalidOperationException($"Game.PassTime cannot pass {hours} hours");
        state.WorldPassTime(hours);
    }

    [PapyrusNative("GlobalVariable", "GetValue")]
    public static double GetValue(IScriptHostStateService state, EngineRefHandle receiver)
    {
        var key = receiver.Identity ?? receiver.RefKey;
        return state.WorldGlobalValue(key) ?? throw new InvalidOperationException($"{key} is not a global variable in the load order");
    }

    [PapyrusNative("GlobalVariable", "SetValue")]
    public static void SetValue(IScriptHostStateService state, EngineRefHandle receiver, double value) =>
        state.WorldSetGlobalValue(receiver.Identity ?? receiver.RefKey, value);

    [PapyrusNative("GlobalVariable", "Mod")]
    public static double Mod(IScriptHostStateService state, EngineRefHandle receiver, double delta)
    {
        var key = receiver.Identity ?? receiver.RefKey;
        var updated = GetValue(state, receiver) + delta;
        state.WorldSetGlobalValue(key, updated);
        return updated;
    }

    [PapyrusNative("Game", "RequestAutoSave", IsGlobal = true)]
    public static void RequestAutoSave(IScriptHostStateService state) => state.WorldRequestSave(true);

    [PapyrusNative("Game", "RequestSave", IsGlobal = true)]
    public static void RequestSave(IScriptHostStateService state) => state.WorldRequestSave(false);

    [PapyrusNative("Game", "IsInMenuMode", IsGlobal = true)]
    public static bool IsInMenuMode(IScriptHostStateService state) => state.WorldIsInMenuMode();

    [PapyrusNative("ObjectReference", "PreloadTargetArea")]
    public static void PreloadTargetArea(IScriptHostStateService state, EngineRefHandle receiver) =>
        state.WorldPreloadTargetArea(RefKey(receiver));

    [PapyrusNative("ObjectReference", "HasDirectLOS")]
    public static bool HasDirectLos(IScriptHostStateService state, EngineRefHandle receiver, EngineValue target, EngineValue sourceNode, EngineValue targetNode)
    {
        var viewer = RefKey(receiver);
        if (target.Kind == EngineValueKind.None)
            throw new InvalidOperationException("ObjectReference.HasDirectLOS needs a target reference, not None");
        if (target.Kind != EngineValueKind.Reference || !target.Reference.IsValid)
            throw new InvalidOperationException("the receiver is not an object reference");
        return state.WorldHasDirectLos(viewer, RefKey(target.Reference), sourceNode.Text ?? "", targetNode.Text ?? "");
    }

    [PapyrusNative("ObjectReference", "Lock")]
    public static void Lock(IScriptHostStateService state, EngineRefHandle receiver, bool locked = true, bool asOwner = false) =>
        state.WorldSetLocked(RefKey(receiver), locked, asOwner);

    [PapyrusNative("ObjectReference", "IsLocked")]
    public static bool IsLocked(IScriptHostStateService state, EngineRefHandle receiver) =>
        state.WorldIsLocked(RefKey(receiver));

    [PapyrusNative("ObjectReference", "GetLockLevel")]
    public static int GetLockLevel(IScriptHostStateService state, EngineRefHandle receiver) =>
        state.WorldLockLevel(RefKey(receiver));

    [PapyrusNative("ObjectReference", "AddKeyword")]
    public static void AddKeyword(IScriptHostStateService state, EngineRefHandle receiver, EngineValue keyword) =>
        state.WorldSetKeyword(receiver.RefKey, KeywordKey(keyword), true);

    [PapyrusNative("ObjectReference", "RemoveKeyword")]
    public static void RemoveKeyword(IScriptHostStateService state, EngineRefHandle receiver, EngineValue keyword) =>
        state.WorldSetKeyword(receiver.RefKey, KeywordKey(keyword), false);

    [PapyrusNative("ObjectReference", "HasKeyword")]
    public static bool HasKeyword(IScriptHostStateService state, EngineRefHandle receiver, EngineValue keyword) =>
        state.WorldHasKeyword(receiver.RefKey, KeywordKey(keyword));

    [PapyrusNative("Form", "HasKeyword")]
    public static bool FormHasKeyword(IScriptHostStateService state, EngineRefHandle receiver, EngineValue keyword) =>
        state.WorldHasKeyword(receiver.RefKey, KeywordKey(keyword));

    [PapyrusNative("Form", "HasKeywordInFormList")]
    public static bool HasKeywordInFormList(IScriptHostStateService state, EngineRefHandle receiver, EngineValue list)
    {
        if (list.Kind == EngineValueKind.None) return false;
        if (list.Kind != EngineValueKind.Reference || !list.Reference.IsValid)
            throw new InvalidOperationException("HasKeywordInFormList needs a form list");
        return state.WorldHasKeywordInList(receiver.RefKey, list.Reference.Identity ?? list.Reference.RefKey);
    }

    [PapyrusNative("ObjectReference", "ClearFromOldLocations")]
    public static void ClearFromOldLocations(IScriptHostStateService state, EngineRefHandle receiver) => state.WorldClearFromOldLocations(receiver.RefKey);

    [PapyrusNative("ObjectReference", "SetLocRefType")]
    public static void SetLocRefType(IScriptHostStateService state, EngineRefHandle receiver, EngineValue location, EngineValue refType)
    {
        if (location.Kind == EngineValueKind.None) return;
        if (location.Kind != EngineValueKind.Reference || !location.Reference.IsValid)
            throw new InvalidOperationException("the receiver is not an object reference");
        state.WorldSetLocRefType(receiver.RefKey, location.Reference.RefKey, refType.Kind == EngineValueKind.None ? null : refType.Reference.RefKey);
    }

    [PapyrusNative("ObjectReference", "IsWithinBuildableArea")]
    public static bool IsWithinBuildableArea(IScriptHostStateService state, EngineRefHandle receiver, EngineValue target)
    {
        if (target.Kind == EngineValueKind.None) return false;
        if (target.Kind != EngineValueKind.Reference || !target.Reference.IsValid)
            throw new InvalidOperationException("the receiver is not an object reference");
        return state.WorldIsWithinBuildableArea(receiver.RefKey, target.Reference.RefKey);
    }

    [PapyrusNative("Game", "GetPlayer", IsGlobal = true)]
    public static EngineRefHandle GetPlayer(IScriptHostStateService state) =>
        state.WorldPlayerRefKey() is { Length: > 0 } key
            ? NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = "Actor" })
            : throw new InvalidOperationException("the PlayerRef record is not resolved");

    [PapyrusNative("Game", "GetFormFromFile", IsGlobal = true)]
    public static EngineRefHandle GetFormFromFile(IScriptHostStateService state, int localId, EngineValue plugin)
    {
        var id = unchecked((uint)localId) & 0xFFFFFFu;
        var key = $"{id.ToString("X6", CultureInfo.InvariantCulture)}:{plugin.Text}";
        return state.WorldResolveForm(key, out var formKey, out var signature) && formKey is not null
            ? NativeReferenceKeys.Handle(new EngineObjectReference(formKey) { ScriptType = signature is null ? null : FormScriptTypes.For(signature) })
            : EngineRefHandle.Empty;
    }

    [PapyrusNative("FormList", "GetAt")]
    public static EngineRefHandle FormListGetAt(IScriptHostStateService state, EngineRefHandle receiver, int index)
    {
        var list = receiver.RefKey;
        if (!state.IsFormList(list)) state.WorldLog($"FormList.GetAt on {list}: Radicle has no FormList with that key");
        if (state.FormListAt(list, index) is not { } key) return EngineRefHandle.Empty;
        var scriptType = state.WorldResolveForm(key, out _, out var signature) && signature is not null
            ? FormScriptTypes.For(signature)
            : null;
        return NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = scriptType });
    }

    private static string RefKey(EngineRefHandle handle)
    {
        if (handle.FormOwner == true)
            throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        if (handle.OwnerKind is null && (!handle.RefKey.Contains(':') || handle.RefKey.Contains('#')))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return handle.RefKey;
    }

    private static string KeywordKey(EngineValue keyword) =>
        keyword.Kind == EngineValueKind.Reference && keyword.Reference.IsValid
            ? keyword.Reference.Identity ?? keyword.Reference.RefKey
            : throw new InvalidOperationException("a keyword native takes a form and one keyword");

    private static string FormatValue(EngineValue value) => value.Kind switch
    {
        EngineValueKind.None => "None",
        EngineValueKind.Int => value.Integer.ToString(CultureInfo.InvariantCulture),
        EngineValueKind.Float => value.Real.ToString("R", CultureInfo.InvariantCulture),
        EngineValueKind.Bool => value.Flag ? "True" : "False",
        EngineValueKind.String => value.Text ?? "",
        EngineValueKind.Array => $"Array[{value.Elements?.Count ?? 0}]",
        EngineValueKind.Struct => $"Struct[{value.Members?.Count ?? 0}]",
        EngineValueKind.Reference => value.Reference.Identity ?? (value.Reference.IsValid ? value.Reference.RefKey : "Object"),
        _ => "Object",
    };
}

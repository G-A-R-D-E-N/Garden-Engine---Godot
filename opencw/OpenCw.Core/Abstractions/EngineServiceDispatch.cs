using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Core;

public readonly record struct PapyrusNativeContext(
    EngineValue Receiver,
    IEngineServices? Services,
    string? OwnerKind = null,
    ulong? InstanceId = null,
    object? ScriptInstanceContext = null,
    object? CallerScriptInstanceContext = null);

public interface IEngineServices
{
    IWorldQueryService WorldQuery { get; }
    IWorldMutationService WorldMutation { get; }
    IActorStateService ActorState { get; }
    IActorPresentationService ActorPresentation { get; }
    IFactionService Factions { get; }
    IInputLayerService InputLayers { get; }
    IInventoryService Inventory { get; }
    IQuestSceneService QuestScenes { get; }
    IAudioVisualService AudioVisual { get; }
    IUiMenuService UiMenus { get; }
    ILeveledSpawnService? LeveledSpawns => null;
    IScriptHostStateService ScriptHostState => MissingScriptHostState.Instance;
    IVolumetricLightingService VolumetricLighting => MissingVolumetricLightingService.Instance;
    bool TryGetService(EngineServiceSlot slot, out object? service);
}

public static class CompatibilityDispatch
{
    public static T RequireService<T>(IEngineServices? services, EngineServiceSlot? slot, string operationKey) where T : class
    {
        if (services is T direct) return direct;
        if (services is not null && slot is { } known)
        {
            if (services.TryGetService(known, out var resolved) && resolved is T typed)
            {
                return typed;
            }
            var fallback = ResolveSlot(services, known);
            if (fallback is T propertyTyped)
            {
                return propertyTyped;
            }
        }
        throw StrictRefusal.Create(
            CompatibilitySurfaceKind.PapyrusNative,
            operationKey,
            $"required service {typeof(T).Name} is unavailable",
            RefusalReason.MissingService);
    }

    private static object? ResolveSlot(IEngineServices services, EngineServiceSlot slot) => slot switch
    {
        EngineServiceSlot.WorldQuery => services.WorldQuery,
        EngineServiceSlot.WorldMutation => services.WorldMutation,
        EngineServiceSlot.ActorState => services.ActorState,
        EngineServiceSlot.ActorPresentation => services.ActorPresentation,
        EngineServiceSlot.Faction => services.Factions,
        EngineServiceSlot.InputLayer => services.InputLayers,
        EngineServiceSlot.Inventory => services.Inventory,
        EngineServiceSlot.QuestScene => services.QuestScenes,
        EngineServiceSlot.AudioVisual => services.AudioVisual,
        EngineServiceSlot.UiMenu => services.UiMenus,
        EngineServiceSlot.LeveledSpawn => services.LeveledSpawns,
        EngineServiceSlot.ScriptHostState => services.ScriptHostState,
        EngineServiceSlot.VolumetricLighting => services.VolumetricLighting,
        _ => null,
    };

    public static EngineValue RequireArg(IReadOnlyList<EngineValue> args, int index, string key)
    {
        if (index < 0 || index >= args.Count)
        {
            throw StrictRefusal.Create(
                CompatibilitySurfaceKind.PapyrusNative,
                key,
                string.Create(CultureInfo.InvariantCulture, $"missing required argument at index {index}"),
                RefusalReason.InvalidArgument);
        }
        return args[index];
    }

    public static bool ArgBool(IReadOnlyList<EngineValue> args, int index, bool hasDefault, bool defaultValue, string key) =>
        index < args.Count ? args[index].AsBool() : hasDefault ? defaultValue : RequireArg(args, index, key).AsBool();

    public static int ArgInt32(IReadOnlyList<EngineValue> args, int index, bool hasDefault, int defaultValue, string key) =>
        index < args.Count ? unchecked((int)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((int)RequireArg(args, index, key).AsInt64());

    public static uint ArgUInt32(IReadOnlyList<EngineValue> args, int index, bool hasDefault, uint defaultValue, string key) =>
        index < args.Count ? unchecked((uint)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((uint)RequireArg(args, index, key).AsInt64());

    public static long ArgInt64(IReadOnlyList<EngineValue> args, int index, bool hasDefault, long defaultValue, string key) =>
        index < args.Count ? args[index].AsInt64() : hasDefault ? defaultValue : RequireArg(args, index, key).AsInt64();

    public static ulong ArgUInt64(IReadOnlyList<EngineValue> args, int index, bool hasDefault, ulong defaultValue, string key) =>
        index < args.Count ? unchecked((ulong)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((ulong)RequireArg(args, index, key).AsInt64());

    public static short ArgInt16(IReadOnlyList<EngineValue> args, int index, bool hasDefault, short defaultValue, string key) =>
        index < args.Count ? unchecked((short)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((short)RequireArg(args, index, key).AsInt64());

    public static ushort ArgUInt16(IReadOnlyList<EngineValue> args, int index, bool hasDefault, ushort defaultValue, string key) =>
        index < args.Count ? unchecked((ushort)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((ushort)RequireArg(args, index, key).AsInt64());

    public static byte ArgByte(IReadOnlyList<EngineValue> args, int index, bool hasDefault, byte defaultValue, string key) =>
        index < args.Count ? unchecked((byte)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((byte)RequireArg(args, index, key).AsInt64());

    public static sbyte ArgSByte(IReadOnlyList<EngineValue> args, int index, bool hasDefault, sbyte defaultValue, string key) =>
        index < args.Count ? unchecked((sbyte)args[index].AsInt64()) : hasDefault ? defaultValue : unchecked((sbyte)RequireArg(args, index, key).AsInt64());

    public static float ArgSingle(IReadOnlyList<EngineValue> args, int index, bool hasDefault, float defaultValue, string key) =>
        index < args.Count ? (float)args[index].AsDouble() : hasDefault ? defaultValue : (float)RequireArg(args, index, key).AsDouble();

    public static double ArgDouble(IReadOnlyList<EngineValue> args, int index, bool hasDefault, double defaultValue, string key) =>
        index < args.Count ? args[index].AsDouble() : hasDefault ? defaultValue : RequireArg(args, index, key).AsDouble();

    public static decimal ArgDecimal(IReadOnlyList<EngineValue> args, int index, bool hasDefault, decimal defaultValue, string key) =>
        index < args.Count ? (decimal)args[index].AsDouble() : hasDefault ? defaultValue : (decimal)RequireArg(args, index, key).AsDouble();

    public static string ArgString(IReadOnlyList<EngineValue> args, int index, bool hasDefault, string? defaultValue, string key) =>
        index < args.Count ? args[index].AsString() : hasDefault ? (defaultValue ?? string.Empty) : RequireArg(args, index, key).AsString();

    public static string? ArgNullableString(IReadOnlyList<EngineValue> args, int index, bool hasDefault, string? defaultValue, string key) =>
        index < args.Count
            ? (args[index].Kind == EngineValueKind.None ? null : args[index].AsString())
            : hasDefault ? defaultValue : (RequireArg(args, index, key).Kind == EngineValueKind.None ? null : RequireArg(args, index, key).AsString());

    public static EngineValue ArgValue(IReadOnlyList<EngineValue> args, int index, bool hasDefault, EngineValue defaultValue, string key) =>
        index < args.Count ? args[index] : hasDefault ? defaultValue : RequireArg(args, index, key);

    public static EngineRefHandle ArgRefHandle(IReadOnlyList<EngineValue> args, int index, bool hasDefault, string key)
    {
        var value = index < args.Count ? args[index] : hasDefault ? EngineValue.None : RequireArg(args, index, key);
        if (value.Kind == EngineValueKind.Reference) return value.Reference;
        if (value.Kind == EngineValueKind.String && !string.IsNullOrWhiteSpace(value.Text))
        {
            return new EngineRefHandle(value.Text);
        }
        return EngineRefHandle.Empty;
    }

    public static EngineFormKey ArgFormKey(IReadOnlyList<EngineValue> args, int index, bool hasDefault, string key)
    {
        var value = index < args.Count ? args[index] : hasDefault ? EngineValue.None : RequireArg(args, index, key);
        if (value.Kind == EngineValueKind.None || (value.Kind == EngineValueKind.String && string.IsNullOrWhiteSpace(value.Text)))
        {
            return EngineFormKey.Empty;
        }
        if (value.Kind == EngineValueKind.Reference && value.Reference.IsQuestAlias)
        {
            throw StrictRefusal.Create(
                CompatibilitySurfaceKind.PapyrusNative,
                key,
                string.Create(CultureInfo.InvariantCulture, $"argument {index} is a quest alias, not a form"),
                RefusalReason.InvalidArgument);
        }
        if (EngineFormKey.TryParse(value.AsString(), out var formKey))
        {
            return formKey;
        }
        throw StrictRefusal.Create(
            CompatibilitySurfaceKind.PapyrusNative,
            key,
            string.Create(CultureInfo.InvariantCulture, $"argument {index} is not a valid form key"),
            RefusalReason.InvalidArgument);
    }

    public static EngineVector3 ArgVector3(IReadOnlyList<EngineValue> args, int index, bool hasDefault, string key)
    {
        var value = index < args.Count ? args[index] : hasDefault ? EngineValue.None : RequireArg(args, index, key);
        if (value.Kind == EngineValueKind.Array && value.Elements is { Count: >= 3 } items)
        {
            return new EngineVector3(items[0].AsDouble(), items[1].AsDouble(), items[2].AsDouble());
        }
        if (value.Kind == EngineValueKind.None && hasDefault)
        {
            return EngineVector3.Zero;
        }
        throw StrictRefusal.Create(
            CompatibilitySurfaceKind.PapyrusNative,
            key,
            string.Create(CultureInfo.InvariantCulture, $"argument {index} is not a 3-element vector"),
            RefusalReason.InvalidArgument);
    }
}

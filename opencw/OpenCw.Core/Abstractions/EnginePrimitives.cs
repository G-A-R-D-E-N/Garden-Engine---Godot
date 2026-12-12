using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace OpenCommonwealth.Core;

public enum CompatibilitySurfaceKind
{
    PapyrusNative,
    CtdaCondition,
    ConsoleCommand,
}

public enum RefusalReason
{
    Unimplemented,
    UnsupportedTarget,
    MissingService,
    InvalidArgument,
    BlockedByState,
}

public enum EngineServiceSlot
{
    WorldQuery,
    WorldMutation,
    ActorState,
    ActorPresentation,
    Faction,
    InputLayer,
    Inventory,
    QuestScene,
    AudioVisual,
    UiMenu,
    LeveledSpawn,
    ScriptHostState,
    VolumetricLighting,
}

public enum EngineValueKind
{
    None,
    Int,
    Float,
    Bool,
    String,
    Reference,
    Array,
    Struct,
}

public readonly record struct EngineVector3(double X, double Y, double Z)
{
    public static EngineVector3 Zero => new(0.0, 0.0, 0.0);

    public double LengthSquared => (X * X) + (Y * Y) + (Z * Z);

    public double Length => Math.Sqrt(LengthSquared);

    public double DistanceTo(EngineVector3 other)
    {
        var dx = X - other.X;
        var dy = Y - other.Y;
        var dz = Z - other.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    public EngineVector3 Lerp(EngineVector3 target, double t) =>
        new(X + ((target.X - X) * t), Y + ((target.Y - Y) * t), Z + ((target.Z - Z) * t));
}

public readonly record struct EngineTransform(
    EngineVector3 Origin,
    EngineVector3 BasisX,
    EngineVector3 BasisY,
    EngineVector3 BasisZ)
{
    public static EngineTransform Identity => new(
        EngineVector3.Zero,
        new EngineVector3(1.0, 0.0, 0.0),
        new EngineVector3(0.0, 1.0, 0.0),
        new EngineVector3(0.0, 0.0, 1.0));
}

public readonly record struct EngineFormKey(string PluginName, uint LocalId)
{
    public static EngineFormKey Empty => new(string.Empty, 0u);

    public bool IsEmpty => string.IsNullOrWhiteSpace(PluginName);

    public override string ToString() =>
        IsEmpty ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{LocalId:X6}:{PluginName}");

    public static bool TryParse(string? text, out EngineFormKey key)
    {
        key = Empty;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon >= text.Length - 1) return false;
        var idPart = text.AsSpan(0, colon).Trim();
        var pluginPart = text.AsSpan(colon + 1).Trim();
        if (pluginPart.IsEmpty || !uint.TryParse(idPart, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var localId))
        {
            return false;
        }
        key = new EngineFormKey(pluginPart.ToString(), localId);
        return true;
    }

    public const uint LocalIdMask = (1u << 24) - 1u;
}

public readonly record struct EngineRefHandle(string RefKey, string? BaseKey = null, ulong RuntimeId = 0, bool? FormOwner = null)
{
    private const string AliasIdentityPrefix = "alias:";

    public static EngineRefHandle Empty => new(string.Empty, null, 0UL);

    public string? Identity { get; init; }

    public string? ScriptType { get; init; }

    public string? OwnerKind { get; init; }

    public bool IsQuestAlias => Identity is { } identity && identity.StartsWith(AliasIdentityPrefix, StringComparison.Ordinal);

    public bool IsValid => !string.IsNullOrWhiteSpace(RefKey);

    public bool Equals(EngineRefHandle other) =>
        RefKey == other.RefKey && BaseKey == other.BaseKey && RuntimeId == other.RuntimeId && FormOwner == other.FormOwner;

    public override int GetHashCode() => HashCode.Combine(RefKey, BaseKey, RuntimeId, FormOwner);

    public override string ToString() => RefKey ?? string.Empty;
}

public sealed class UnimplementedNativeException : NotSupportedException
{
    public UnimplementedNativeException(string key)
        : this(CompatibilitySurfaceKind.PapyrusNative, key, null, null, RefusalReason.Unimplemented)
    {
    }

    public UnimplementedNativeException(
        CompatibilitySurfaceKind surface,
        string key,
        string? detail = null,
        RefusalReason reason = RefusalReason.Unimplemented)
        : this(surface, key, detail, null, reason)
    {
    }

    public UnimplementedNativeException(
        CompatibilitySurfaceKind surface,
        string key,
        string? detail,
        Exception? innerException,
        RefusalReason reason = RefusalReason.Unimplemented)
        : base(StrictRefusal.FormatMessage(surface, key, detail, reason), innerException)
    {
        Surface = surface;
        Key = key ?? string.Empty;
        Detail = detail;
        Reason = reason;
    }

    public CompatibilitySurfaceKind Surface { get; }

    public string Key { get; }

    public string? Detail { get; }

    public RefusalReason Reason { get; }
}

public static class StrictRefusal
{
    public static event Action<CompatibilitySurfaceKind, string, string>? RefusalObserved;

    public static string FormatMessage(
        CompatibilitySurfaceKind surface,
        string key,
        string? detail,
        RefusalReason reason = RefusalReason.Unimplemented)
    {
        var safeKey = string.IsNullOrWhiteSpace(key) ? "<unknown>" : key;
        var prefix = reason switch
        {
            RefusalReason.UnsupportedTarget => $"[{surface}] {safeKey} target is not supported",
            RefusalReason.MissingService => $"[{surface}] {safeKey} has no backing service connected",
            RefusalReason.InvalidArgument => $"[{surface}] {safeKey} received an invalid argument",
            RefusalReason.BlockedByState => $"[{surface}] {safeKey} is blocked by current engine state",
            _ => $"[{surface}] {safeKey} is not implemented",
        };
        return string.IsNullOrWhiteSpace(detail) ? prefix : $"{prefix}: {detail}";
    }

    public static UnimplementedNativeException Create(
        CompatibilitySurfaceKind surface,
        string key,
        string? detail = null,
        RefusalReason reason = RefusalReason.Unimplemented)
    {
        var exception = new UnimplementedNativeException(surface, key, detail, reason);
        RefusalObserved?.Invoke(surface, key ?? string.Empty, exception.Message);
        return exception;
    }

    [DoesNotReturn]
    public static void ThrowUnimplemented(CompatibilitySurfaceKind surface, string key, string? detail = null) =>
        throw Create(surface, key, detail, RefusalReason.Unimplemented);

    [DoesNotReturn]
    public static T ReturnUnimplemented<T>(CompatibilitySurfaceKind surface, string key, string? detail = null) =>
        throw Create(surface, key, detail, RefusalReason.Unimplemented);

    [DoesNotReturn]
    public static void ThrowUnsupportedTarget(CompatibilitySurfaceKind surface, string key, string? targetDescription) =>
        throw Create(surface, key, targetDescription, RefusalReason.UnsupportedTarget);

    [DoesNotReturn]
    public static void ThrowMissingService(string serviceName, string operationKey) =>
        throw Create(CompatibilitySurfaceKind.PapyrusNative, operationKey, serviceName, RefusalReason.MissingService);

    [DoesNotReturn]
    public static void ThrowInvalidArgument(CompatibilitySurfaceKind surface, string key, string? detail = null) =>
        throw Create(surface, key, detail, RefusalReason.InvalidArgument);

    public static bool IsStrictRefusal(Exception? exception) => exception is UnimplementedNativeException;
}

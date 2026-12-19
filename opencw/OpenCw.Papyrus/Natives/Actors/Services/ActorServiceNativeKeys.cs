using System;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

internal static class ActorServiceNativeKeys
{
    public static string ObjectKey(EngineValue value) =>
        value.Kind == EngineValueKind.Reference && value.Reference.IsValid
            ? value.Reference.RefKey
            : value.Kind == EngineValueKind.Reference && value.Reference.OwnerKind is { } kind
                ? throw new InvalidOperationException($"the receiver owner kind {kind} has no reference key")
                : throw new InvalidOperationException("the receiver is not an object reference");

    public static string RefKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (value.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? value.Reference.RefKey
                : throw new InvalidOperationException($"the receiver owner kind {ownerKind} is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    public static bool TryRefKey(EngineValue value, out string key)
    {
        if (value.Kind == EngineValueKind.Reference)
        {
            if (value.Reference.OwnerKind is { } ownerKind)
            {
                if (ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference))
                {
                    key = value.Reference.RefKey;
                    return true;
                }
            }
            else if (value.Reference.RefKey is { Length: > 0 } raw && raw.Contains(':') && !raw.Contains('#'))
            {
                key = raw;
                return true;
            }
        }
        key = string.Empty;
        return false;
    }

    public static EngineRefHandle Typed(string? key, string scriptType) =>
        key is null ? EngineRefHandle.Empty : NativeReferenceKeys.Handle(new EngineObjectReference(key) { ScriptType = scriptType });
}

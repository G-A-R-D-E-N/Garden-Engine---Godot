using System;
using System.Collections.Generic;
using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class WorldInteractionServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("ObjectReference", "BlockActivation"),
        new("ObjectReference", "IsActivationBlocked"),
        new("ObjectReference", "SetNoFavorAllowed"),
        new("Game", "FastTravel"),
        new("ObjectReference", "AddToMap"),
        new("ObjectReference", "CanFastTravelToMarker"),
        new("ObjectReference", "CanFastTravelToMapMarker"),
        new("ObjectReference", "EnableFastTravel"),
        new("ObjectReference", "CountLinkedRefChain"),
        new("ObjectReference", "GetOpenState"),
        new("ObjectReference", "SetActivateTextOverride"),
    };

    [PapyrusNative("ObjectReference", "BlockActivation")]
    public static void BlockActivation(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: true);
        if (arguments.Count > 2)
            throw new InvalidOperationException("BlockActivation takes up to two bool arguments");
        for (var i = 0; i < arguments.Count; i++)
            if (arguments[i].Kind != EngineValueKind.Bool)
                throw new InvalidOperationException("BlockActivation takes up to two bool arguments");
        world.SetActivationBlocked(refKey, arguments.Count < 1 || arguments[0].Flag, arguments.Count > 1 && arguments[1].Flag);
    }

    [PapyrusNative("ObjectReference", "IsActivationBlocked")]
    public static bool IsActivationBlocked(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: true);
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        return world.IsActivationBlocked(refKey);
    }

    [PapyrusNative("ObjectReference", "SetNoFavorAllowed")]
    public static void SetNoFavorAllowed(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: true);
        world.SetNoFavorAllowed(refKey, OptionalBool(arguments, true));
    }

    [PapyrusNative("ObjectReference", "SetActivateTextOverride")]
    public static void SetActivateTextOverride(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("SetActivateTextOverride takes one message argument");
        var refKey = RefKey(receiver, allowAlias: true);
        var message = KeywordKey(arguments[0]);
        if (!world.SetActivateTextOverride(refKey, message))
            GardenLog.Warn($"ObjectReference.SetActivateTextOverride on {refKey} ({message ?? "None"}): the reference is not available; nothing changed");
    }

    [PapyrusNative("Game", "FastTravel", IsGlobal = true)]
    public static void FastTravel(IWorldMutationService world, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("Game.FastTravel takes one destination reference");
        var key = RefKey(arguments[0], allowAlias: true);
        if (!world.RequestFastTravel(key))
            throw new InvalidOperationException($"fast travel destination {key} could not be scheduled");
    }

    [PapyrusNative("ObjectReference", "AddToMap")]
    public static void AddToMap(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var flag = OptionalBool(arguments, false);
        world.AddMapMarkerToMap(RefKey(receiver, allowAlias: true), flag);
    }

    [PapyrusNative("ObjectReference", "EnableFastTravel")]
    public static void EnableFastTravel(IWorldMutationService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var flag = OptionalBool(arguments, true);
        world.SetMapMarkerFastTravel(RefKey(receiver, allowAlias: true), flag);
    }

    [PapyrusNative("ObjectReference", "CanFastTravelToMarker")]
    public static bool CanFastTravelToMarker(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("expected no arguments");
        return world.CanFastTravelToMarker(RefKey(receiver, allowAlias: true));
    }

    [PapyrusNative("ObjectReference", "CanFastTravelToMapMarker")]
    public static bool CanFastTravelToMapMarker(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("expected no arguments");
        return world.CanFastTravelToMarker(RefKey(receiver, allowAlias: true));
    }

    [PapyrusNative("ObjectReference", "CountLinkedRefChain")]
    public static int CountLinkedRefChain(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: false);
        if (arguments.Count > 2)
            throw new InvalidOperationException("GetLinkedRefChain takes at most a keyword and maxExpected argument");
        var keyword = arguments.Count == 0 ? null : KeywordKey(arguments[0]);
        long maxExpected = ReferenceLinkNativeAdapters.DefaultMaxChain;
        if (arguments.Count == 2)
        {
            if (arguments[1].Kind != EngineValueKind.Int)
                throw new InvalidOperationException("GetLinkedRefChain maxExpected must be an int");
            maxExpected = arguments[1].Integer;
        }
        var limit = maxExpected <= 0 ? 0 : (int)Math.Min(maxExpected, ReferenceLinkNativeAdapters.MaxChainCap);
        var count = 0;
        var startNorm = NormalizeRefKey(refKey);
        var startBareHex = refKey.IndexOf(':') < 0 ? startNorm : null;
        var visited = new HashSet<string>(StringComparer.Ordinal) { startNorm };
        var current = refKey;
        while (count < limit)
        {
            var next = world.GetLinkedReference(current, keyword);
            if (string.IsNullOrWhiteSpace(next)) break;
            var nextNorm = NormalizeRefKey(next);
            if (startBareHex is not null && LocalHexOf(nextNorm) == startBareHex) break;
            if (!visited.Add(nextNorm)) break;
            count++;
            current = next;
        }
        return 1 + count;
    }

    [PapyrusNative("ObjectReference", "GetOpenState")]
    public static int GetOpenState(IWorldQueryService world, [PapyrusReceiver] EngineValue receiver, IReadOnlyList<EngineValue> arguments)
    {
        var refKey = RefKey(receiver, allowAlias: false);
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        return world.GetOpenState(refKey);
    }

    private static bool OptionalBool(IReadOnlyList<EngineValue> arguments, bool fallback)
    {
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != EngineValueKind.Bool))
            throw new InvalidOperationException("expected an optional bool");
        return arguments.Count == 0 ? fallback : arguments[0].Flag;
    }

    private static string RefKey(EngineValue value, bool allowAlias)
    {
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!allowAlias && value.Reference.IsQuestAlias)
            throw new InvalidOperationException("the receiver owner kind QuestAlias is unsupported");
        if (value.Reference.FormOwner == true)
            throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || (value.Reference.FormOwner is null && (!key.Contains(':') || key.Contains('#'))))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static string? KeywordKey(EngineValue value)
    {
        if (value.Kind == EngineValueKind.None) return null;
        if (value.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the keyword is not a form");
        if (value.Reference.FormOwner == false)
            throw new InvalidOperationException($"the keyword owner kind {value.Reference.OwnerKind ?? "Reference"} is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the keyword identity is not a form key");
        return key;
    }

    private static string NormalizeRefKey(string refKey)
    {
        var colon = refKey.IndexOf(':');
        if (colon <= 0 || colon == refKey.Length - 1)
        {
            return uint.TryParse(refKey, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var bareId)
                ? $"{bareId:X8}"
                : refKey.ToLowerInvariant();
        }
        var idSpan = refKey.AsSpan(0, colon);
        if (!uint.TryParse(idSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var localId))
            return refKey.ToLowerInvariant();
        return $"{localId:X8}:{refKey[(colon + 1)..].ToLowerInvariant()}";
    }

    private static string LocalHexOf(string normalizedKey)
    {
        var colon = normalizedKey.IndexOf(':');
        return colon > 0 ? normalizedKey[..colon] : normalizedKey;
    }
}

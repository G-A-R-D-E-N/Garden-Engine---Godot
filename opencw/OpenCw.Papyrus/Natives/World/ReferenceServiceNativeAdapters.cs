using System.Globalization;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ReferenceServiceNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Guarded = new HashSet<NativeId>
    {
        new("Actor", "UnequipAll"),
        new("Actor", "UnequipItemSlot"),
        new("Actor", "WornHasKeyword"),
        new("ObjectReference", "AttachMod"),
        new("ObjectReference", "AttachModToInventoryItem"),
        new("ObjectReference", "RemoveMod"),
        new("ObjectReference", "RemoveAllMods"),
        new("ObjectReference", "GetAllMods"),
        new("ObjectReference", "PlaceAtMe"),
    };

    public static readonly IReadOnlySet<NativeId> LinkedRefs = new HashSet<NativeId>
    {
        new("ObjectReference", "GetLinkedRef"),
        new("ObjectReference", "GetNthLinkedRef"),
        new("ObjectReference", "GetLinkedRefChain"),
        new("ObjectReference", "EnableLinkChain"),
        new("ObjectReference", "DisableLinkChain"),
    };

    public static readonly IReadOnlySet<NativeId> LinkedRefChildren = new HashSet<NativeId>
    {
        new("ObjectReference", "GetLinkedRefChildren"),
    };

    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>(Guarded.Concat(LinkedRefs).Concat(LinkedRefChildren))
    {
        new("ScriptObject", "UnregisterForAnimationEvent"),
        new("ObjectReference", "GetParentCell"),
        new("ObjectReference", "GetCurrentLocation"),
        new("ObjectReference", "GetWorldSpace"),
        new("Actor", "GetSitState"),
    };

    [PapyrusNative("ObjectReference", "GetParentCell")]
    public static EngineRefHandle GetParentCell(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        state.ReadParentCell(RequiredRefKey(receiver)) is { } cell ? new EngineRefHandle(cell) { ScriptType = "Cell" } : EngineRefHandle.Empty;

    [PapyrusNative("ObjectReference", "GetCurrentLocation")]
    public static EngineRefHandle GetCurrentLocation(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        state.ReadCurrentLocation(RequiredRefKey(receiver)) is { } location ? new EngineRefHandle(location) { ScriptType = "Location" } : EngineRefHandle.Empty;

    [PapyrusNative("ObjectReference", "GetWorldSpace")]
    public static EngineRefHandle GetWorldSpace(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        state.ReadWorldSpace(RequiredRefKey(receiver)) is { Length: > 0 } worldSpace
            ? new EngineRefHandle(worldSpace) { ScriptType = "WorldSpace" }
            : EngineRefHandle.Empty;

    [PapyrusNative("Actor", "GetSitState")]
    public static int GetSitState(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        state.ReadSitState(RequiredRefKey(receiver));

    [PapyrusNative("ObjectReference", "EnableLinkChain")]
    public static void EnableLinkChain(IScriptHostStateService state, IWorldMutationService world, [PapyrusReceiver] EngineValue receiver,
        EngineValue keyword = default, bool fadeIn = false) => SetLinkChain(state, world, receiver, keyword, true, fadeIn);

    [PapyrusNative("ObjectReference", "DisableLinkChain")]
    public static void DisableLinkChain(IScriptHostStateService state, IWorldMutationService world, [PapyrusReceiver] EngineValue receiver,
        EngineValue keyword = default, bool fadeOut = false) => SetLinkChain(state, world, receiver, keyword, false, fadeOut);

    private static void SetLinkChain(IScriptHostStateService state, IWorldMutationService world, EngineValue receiver, EngineValue keyword, bool enable, bool fade)
    {
        foreach (var link in GetLinkedRefChain(state, receiver, keyword).Elements!)
            world.SetReferenceEnabled(link.Reference.RefKey, enable, fade);
    }

    [PapyrusNative("Actor", "UnequipAll")]
    public static void UnequipAll(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver)
    {
        if (RefKey(receiver) is { } actor) inventory.UnequipAll(actor);
    }

    [PapyrusNative("Actor", "UnequipItemSlot")]
    public static void UnequipItemSlot(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, int slot)
    {
        if (RefKey(receiver) is { } actor) inventory.UnequipSlot(actor, Math.Clamp(slot, -1, 32));
    }

    [PapyrusNative("Actor", "WornHasKeyword")]
    public static bool WornHasKeyword(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue keyword) =>
        FormKey(keyword) is { } key && RefKey(receiver) is { } actor && inventory.WornHasKeyword(actor, key);

    [PapyrusNative("ObjectReference", "AttachMod")]
    public static bool AttachMod(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue mod, int attachIndex = 0) =>
        FormKey(mod) is { } key && RefKey(receiver) is { } holder && state.AttachObjectMod(holder, ObjectModStack.Self, key);

    [PapyrusNative("ObjectReference", "AttachModToInventoryItem")]
    public static bool AttachModToInventoryItem(IInventoryService inventory, [PapyrusReceiver] EngineValue receiver, EngineValue item, EngineValue mod) =>
        FormKey(item) is { } itemKey && FormKey(mod) is { } modKey && RefKey(receiver) is { } holder
        && inventory.AttachModToInventoryItem(holder, itemKey, modKey);

    [PapyrusNative("ObjectReference", "RemoveMod")]
    public static void RemoveMod(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue mod)
    {
        if (FormKey(mod) is { } key && RefKey(receiver) is { } holder) state.RemoveObjectMod(holder, ObjectModStack.Self, key);
    }

    [PapyrusNative("ObjectReference", "RemoveAllMods")]
    public static void RemoveAllMods(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver)
    {
        if (RefKey(receiver) is { } holder) state.RemoveAllObjectMods(holder, ObjectModStack.Self);
    }

    [PapyrusNative("ObjectReference", "GetAllMods")]
    public static EngineValue GetAllMods(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver) =>
        EngineValue.FromArray((RefKey(receiver) is { } holder ? state.ObjectModsOf(holder, ObjectModStack.Self) : Array.Empty<string>())
            .Select(mod => EngineValue.FromReference(new EngineRefHandle(mod) { ScriptType = "ObjectMod" })).ToArray());

    [PapyrusNative("ObjectReference", "GetLinkedRef")]
    public static EngineRefHandle GetLinkedRef(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue keyword = default)
    {
        var refKey = RequiredRefKey(receiver);
        var kw = KeywordKey(keyword);
        return state.ReadLinkedRef(refKey, kw) is { } target
            ? new EngineRefHandle(target) { ScriptType = "ObjectReference" }
            : EngineRefHandle.Empty;
    }

    [PapyrusNative("ObjectReference", "GetNthLinkedRef")]
    public static EngineRefHandle GetNthLinkedRef(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, int count, EngineValue keyword = default)
    {
        var current = RequiredRefKey(receiver);
        if (count is < 0 or > ReferenceLinkNativeAdapters.MaxChainCap)
            throw new InvalidOperationException($"GetNthLinkedRef link count {count} is outside 0..{ReferenceLinkNativeAdapters.MaxChainCap}");
        var kw = KeywordKey(keyword);
        for (var step = 0; step < count; step++)
        {
            var next = state.ReadLinkedRef(current, kw);
            if (string.IsNullOrWhiteSpace(next)) return EngineRefHandle.Empty;
            current = next;
        }
        return new EngineRefHandle(current) { ScriptType = "ObjectReference" };
    }

    [PapyrusNative("ObjectReference", "GetLinkedRefChain")]
    public static EngineValue GetLinkedRefChain(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver,
        EngineValue keyword = default, int maxExpected = ReferenceLinkNativeAdapters.DefaultMaxChain)
    {
        var refKey = RequiredRefKey(receiver);
        var kw = KeywordKey(keyword);
        var limit = maxExpected <= 0 ? 0 : Math.Min(maxExpected, ReferenceLinkNativeAdapters.MaxChainCap);
        var chain = new List<EngineValue>();
        var startNorm = NormalizeRefKey(refKey);
        var startBareHex = refKey.IndexOf(':') < 0 ? startNorm : null;
        var visited = new HashSet<string>(StringComparer.Ordinal) { startNorm };
        var current = refKey;
        while (chain.Count < limit)
        {
            var next = state.ReadLinkedRef(current, kw);
            if (string.IsNullOrWhiteSpace(next)) break;
            var nextNorm = NormalizeRefKey(next);
            if (startBareHex is not null && LocalHexOf(nextNorm) == startBareHex) break;
            if (!visited.Add(nextNorm)) break;
            chain.Add(EngineValue.FromReference(new EngineRefHandle(next) { ScriptType = "ObjectReference" }));
            current = next;
        }
        return EngineValue.FromArray(chain);
    }

    [PapyrusNative("ObjectReference", "GetLinkedRefChildren")]
    public static EngineValue GetLinkedRefChildren(IScriptHostStateService state, [PapyrusReceiver] EngineValue receiver, EngineValue keyword = default)
    {
        var refKey = LinkedChildrenRefKey(receiver);
        var kw = KeywordKey(keyword);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var children = new List<EngineValue>();
        foreach (var child in state.ReadLinkedRefChildren(refKey, kw))
        {
            if (string.IsNullOrWhiteSpace(child)) continue;
            if (!seen.Add(NormalizeRefKey(child))) continue;
            children.Add(EngineValue.FromReference(new EngineRefHandle(child) { ScriptType = "ObjectReference" }));
        }
        return EngineValue.FromArray(children);
    }

    [PapyrusNative("ObjectReference", "PlaceAtMe")]
    public static EngineRefHandle PlaceAtMe(IWorldMutationService world, IScriptHostStateService state, PapyrusNativeContext context,
        [PapyrusReceiver] EngineValue receiver, EngineValue form, int count = 1,
        bool forcePersist = false, bool initiallyDisabled = false, bool deleteWhenAble = true)
    {
        var refKey = RequiredRefKey(receiver);
        var baseKey = FormKey(form) ?? throw new InvalidOperationException("PlaceAtMe takes a form with a plugin-qualified key");
        var clamped = Math.Clamp(count, 0, PlaceAtMeNativeAdapters.MaxCount);
        if (state.HasFormPlacer())
        {
            if (!state.FormPlacerSupports(baseKey))
                throw new InvalidOperationException("PlaceAtMe does not support this form");
            if (clamped <= 0) return EngineRefHandle.Empty;
            var token = world.PlaceAtReference(refKey, baseKey, clamped, forcePersist, initiallyDisabled);
            /* Ordering: scripts cannot attach inside this call, so a scripted actor resumes the caller after they have; OnInit cannot wait. */
            if (token is not null && context.CallerScriptInstanceContext is not ScriptInstance { Lifecycle: ScriptLifecycle.Initializing }
                && state.BeginScriptedPlacement(token) is { } wait)
                throw new NativeWait(wait);
            return DynamicHandle(baseKey, token, state.FormPlacerScriptType(baseKey));
        }
        if (clamped <= 0) return EngineRefHandle.Empty;
        return DynamicHandle(baseKey, world.PlaceAtReference(refKey, baseKey, clamped, forcePersist, initiallyDisabled));
    }

    [PapyrusNative("ScriptObject", "UnregisterForAnimationEvent")]
    public static void UnregisterForAnimationEvent(IScriptHostStateService state, PapyrusNativeContext context, EngineValue sender, string eventName)
    {
        if (sender.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the animation event natives take a sender reference and an event name");
        var script = context.ScriptInstanceContext ?? throw new InvalidOperationException("the receiver is not an attached script");
        state.UnregisterAnimationEvent(script, AnimationSourceKey(sender.Reference), eventName);
    }

    private static string AnimationSourceKey(EngineRefHandle sender)
    {
        var key = sender.RefKey;
        if (sender.FormOwner == true) throw new InvalidOperationException("the receiver owner kind Form is unsupported");
        if (sender.FormOwner == false) return key;
        if (key == "player") return OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey;
        if (!key.Contains(':') || key.Contains('#')) throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static string? RefKey(EngineValue receiver)
    {
        if (receiver.Kind != EngineValueKind.Reference || receiver.Reference.FormOwner == true) return null;
        var key = receiver.Reference.RefKey;
        return receiver.Reference.FormOwner is null && (!key.Contains(':') || key.Contains('#')) ? null : key;
    }

    private static string? FormKey(EngineValue value)
    {
        if (value.Kind != EngineValueKind.Reference || value.Reference.FormOwner == false) return null;
        var key = value.Reference.RefKey;
        return string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#') ? null : key;
    }

    private static string LinkedChildrenRefKey(EngineValue receiver) =>
        receiver is { Kind: EngineValueKind.Reference, Reference: { OwnerKind: nameof(PapyrusOwnerKind.QuestAlias), FormOwner: false, RefKey.Length: > 0 } handle }
            ? handle.RefKey
            : RequiredRefKey(receiver);

    private static string RequiredRefKey(EngineValue receiver)
    {
        if (receiver.Kind != EngineValueKind.Reference)
            throw new InvalidOperationException("the receiver is not an object reference");
        if (receiver.Reference.OwnerKind is { } ownerKind)
            return ownerKind is nameof(PapyrusOwnerKind.PlacedReference) or nameof(PapyrusOwnerKind.DynamicReference)
                ? receiver.Reference.RefKey
                : throw new InvalidOperationException($"the receiver owner kind {ownerKind} is unsupported");
        var key = receiver.Reference.RefKey;
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("the receiver is not an object reference");
        if (!key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the receiver identity is not a reference form key");
        return key;
    }

    private static string? KeywordKey(EngineValue value)
    {
        if (value.Kind == EngineValueKind.None) return null;
        if (value.Kind != EngineValueKind.Reference) throw new InvalidOperationException("the keyword is not a form");
        if (value.Reference.OwnerKind is { } ownerKind && ownerKind != nameof(PapyrusOwnerKind.Form))
            throw new InvalidOperationException("the keyword owner kind is unsupported");
        var key = value.Reference.RefKey;
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the keyword identity is not a form key");
        return key;
    }

    private static EngineRefHandle DynamicHandle(string baseKey, string? token, string? scriptType = null) =>
        token is null
            ? EngineRefHandle.Empty
            : NativeReferenceKeys.Handle(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(baseKey, token)) { ScriptType = scriptType });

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

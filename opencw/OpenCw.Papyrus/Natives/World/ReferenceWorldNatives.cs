namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class PlaceAtMeNativeAdapters(IScriptHost host, EvidenceGate gate, IFormPlacer? placer, IWorldMutationService? world = null)
{
    public const string SystemKey = "system.placeatme";
    public const int MaxCount = 32;
    public static readonly GameplayNativeFamily PlaceFamily =
        NativeBinding.Family("placeatme", SystemKey, "ObjectReference", "PlaceAtMe");

    public PlaceAtMeNativeAdapters(IScriptHost host, EvidenceGate gate, IWorldMutationService world)
        : this(host, gate, null, world)
    {
    }

    public PlaceAtMeNativeAdapters(IScriptHost host, EvidenceGate gate, IEngineServices services)
        : this(host, gate, null, services.WorldMutation)
    {
    }

    public int Refused { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the form placer, spawning through the world mutation service when set; a form the placer does not support is refused as an unbound native is, or placed by the service when there is no placer",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(PlaceFamily, Place));

    private PapyrusValue Place(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count is < 1 or > 5 || arguments[0].Kind != PapyrusValueKind.Object)
            throw new InvalidOperationException("PlaceAtMe takes a form and up to four optional arguments");
        if (arguments.Count > 1 && arguments[1].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("the PlaceAtMe count is not an int");
        if (FormKey(arguments[0]) is not { } baseKey)
        {
            Refused++;
            throw new InvalidOperationException("PlaceAtMe takes a form with a plugin-qualified key");
        }
        var count = arguments.Count > 1 ? (int)Math.Clamp(arguments[1].Integer, 0, MaxCount) : 1;
        for (var i = 2; i < arguments.Count; i++)
            if (arguments[i].Kind != PapyrusValueKind.Bool)
                throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.PlaceAtMe", "the PlaceAtMe flags are not bools", RefusalReason.InvalidArgument);
        string? last = null;
        if (placer is not null && placer.Supports(baseKey))
        {
            if (count <= 0) return PapyrusValue.None;
            var forcePersistFlag = arguments.Count > 2 && arguments[2].Flag;
            var disabled = arguments.Count > 3 && arguments[3].Flag;
            if (forcePersistFlag && world is null)
                throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.PlaceAtMe", "persistent placement needs the world mutation service", RefusalReason.InvalidArgument);
            if (disabled && world is null)
                throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "ObjectReference.PlaceAtMe", "initially disabled placement needs the world mutation service", RefusalReason.InvalidArgument);
            if (world is not null) last = world.PlaceAtReference(refKey, baseKey, count, forcePersistFlag, disabled);
            else for (var i = 0; i < count; i++) last = placer.Place(refKey, baseKey) ?? last;
            return Dynamic(baseKey, last, placer.ScriptType(baseKey));
        }
        if (placer is not null || world is null)
        {
            Refused++;
            throw new InvalidOperationException("PlaceAtMe does not support this form");
        }
        if (count <= 0) return PapyrusValue.None;
        var forcePersist = arguments.Count > 2 && arguments[2].Flag;
        var initiallyDisabled = arguments.Count > 3 && arguments[3].Flag;
        return Dynamic(baseKey, world.PlaceAtReference(refKey, baseKey, count, forcePersist, initiallyDisabled));
    }

    private static PapyrusValue Dynamic(string baseKey, string? token, string? scriptType = null) =>
        token is null ? PapyrusValue.None : PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(baseKey, token)) { ScriptType = scriptType });

    private static string? FormKey(PapyrusValue value)
    {
        if (value.Reference is not EngineObjectReference reference) return null;
        var key = reference.Owner is { Kind: PapyrusOwnerKind.Form } owner ? owner.BaseFormKey : reference.Owner is null ? reference.Identity : null;
        return string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#') ? null : key;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ReferenceActivateNativeAdapters
{
    private readonly IScriptHost host;
    private readonly EvidenceGate gate;
    private readonly DeferredActivations queue;
    private readonly IReferenceActivationHost activationHost;

    public ReferenceActivateNativeAdapters(IScriptHost host, EvidenceGate gate, IReferenceActivationHost activationHost, DeferredActivations queue)
    {
        this.host = host;
        this.gate = gate;
        this.queue = queue;
        this.activationHost = activationHost ?? throw new ArgumentNullException(nameof(activationHost));
    }

    public ReferenceActivateNativeAdapters(IScriptHost host, EvidenceGate gate, DeferredActivations queue, Func<string, int, string?>? resolveAlias = null, Func<string, PapyrusValue, bool, bool>? processDefault = null)
        : this(host, gate, new DelegateReferenceActivationHost(resolveAlias, processDefault), queue) { }

    public const string SystemKey = "system.refactivate";
    public static readonly GameplayNativeFamily ActivateFamily =
        NativeBinding.Family("refactivate", SystemKey, "ObjectReference", "Activate");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the deferred OnActivate queue",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(ActivateFamily, Activate));

    private PapyrusValue Activate(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver,
            activationHost is DelegateReferenceActivationHost { CanResolveAlias: false } ? null : activationHost.ResolveAlias);
        if (arguments.Count is < 1 or > 2 || (arguments[0].Kind != PapyrusValueKind.Object && arguments[0].Kind != PapyrusValueKind.None)
            || (arguments.Count == 2 && arguments[1].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("Activate takes an activator reference and an optional bool");
        var defaultOnly = arguments.Count == 2 && arguments[1].Flag;
        if (!defaultOnly) queue.Enqueue(refKey, arguments[0]);
        return PapyrusValue.FromBool(activationHost.ProcessDefault(refKey, arguments[0], defaultOnly));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ReferenceAnimationEventNativeAdapters(IScriptHost host, EvidenceGate gate, ReferenceAnimations animations, Func<string, int, string?>? resolveAlias = null)
{
    public const string ReceiverScript = "ObjectReference";
    public static readonly GameplayNativeFamily RegisterFamily =
        NativeBinding.Family("refanimation", ReferenceAnimationNativeAdapters.SystemKey, "ScriptObject", "RegisterForAnimationEvent");
    public static readonly GameplayNativeFamily UnregisterFamily =
        NativeBinding.Family("refanimation", ReferenceAnimationNativeAdapters.SystemKey, "ScriptObject", "UnregisterForAnimationEvent");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, ReferenceAnimationNativeAdapters.SystemKey, "bound to the per-script animation event registrations",
        NativeTargetKind.ScriptInstance, null, new NativeBinding.Native(RegisterFamily, Register), new NativeBinding.Native(UnregisterFamily, Unregister));

    private PapyrusValue Register(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (instance, sender, sourceKey, eventName) = Parse(receiver, arguments);
        return PapyrusValue.FromBool(animations.Register(instance, sender, sourceKey, eventName));
    }

    private PapyrusValue Unregister(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var (instance, _, sourceKey, eventName) = Parse(receiver, arguments);
        animations.Unregister(instance, sourceKey, eventName);
        return PapyrusValue.None;
    }

    private (ScriptInstance Instance, PapyrusValue Sender, string SourceKey, string EventName) Parse(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2 || arguments[0].Kind != PapyrusValueKind.Object || arguments[1].Kind != PapyrusValueKind.String)
            throw new InvalidOperationException("the animation event natives take a sender reference and an event name");
        var instance = receiver.Reference as ScriptInstance ?? throw new InvalidOperationException("the receiver is not an attached script");
        var sourceKey = arguments[0].Reference is EngineObjectReference { Owner: null, Identity: "player" }
            ? OpenCommonwealth.Services.Papyrus.Scenes.SceneRuntime.PlayerRefKey
            : EnableNativeAdapters.RefKey(arguments[0], resolveAlias);
        var sender = arguments[0].Reference is ScriptInstance || arguments[0].Reference is EngineObjectReference { Owner.Kind: OpenCommonwealth.Services.Papyrus.Owners.PapyrusOwnerKind.QuestAlias }
            ? PapyrusValue.FromObject(new EngineObjectReference(sourceKey)) : arguments[0];
        return (instance, sender, sourceKey, arguments[1].Text ?? "");
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Host;
using OpenCommonwealth.Services.Papyrus.Vm;
using AliasResolver = System.Func<string, int, string?>;

public readonly record struct AnimationRequest(string RefKey, string Animation, string? EventName);

public sealed class ReferenceAnimationNativeAdapters
{
    public const string SystemKey = "system.refanimation";
    public const int Capacity = 64;
    public static readonly GameplayNativeFamily PlayFamily =
        NativeBinding.Family("refanimation", SystemKey, "ObjectReference", "PlayAnimation");
    public static readonly GameplayNativeFamily PlayAndWaitFamily =
        NativeBinding.Family("refanimation", SystemKey, "ObjectReference", "PlayAnimationAndWait");
    public static readonly GameplayNativeFamily WaitForEventFamily =
        NativeBinding.Family("refanimation", SystemKey, "ObjectReference", "WaitForAnimationEvent");

    private readonly IScriptHost host;
    private readonly EvidenceGate gate;
    private readonly ReferenceAnimations? animations;
    private readonly AliasResolver? resolveAlias;
    private readonly List<AnimationRequest> _requests = new();

    public ReferenceAnimationNativeAdapters(IScriptHost host, EvidenceGate gate, ReferenceAnimations? animations = null, AliasResolver? resolveAlias = null)
    {
        this.host = host;
        this.gate = gate;
        this.animations = animations;
        this.resolveAlias = resolveAlias;
    }

    public IReadOnlyList<AnimationRequest> Requests => _requests;

    public int RequestCount { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the animation table, or to a no-op that records the request when none is set",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(PlayFamily, Play), new NativeBinding.Native(PlayAndWaitFamily, PlayAndWait),
        new NativeBinding.Native(WaitForEventFamily, WaitForEvent));

    private PapyrusValue Play(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) => Record(receiver, arguments, 1);

    private PapyrusValue PlayAndWait(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) => Record(receiver, arguments, 2);

    internal bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, out long? waitToken) =>
        TryPlayAnimationAndWait(refKey, animation, eventName, host is RadicleScriptHost { InitializingInstance: not null }, out waitToken);

    internal bool TryPlayAnimationAndWait(string refKey, string animation, string? eventName, bool callerIsInitializing, out long? waitToken)
    {
        AppendRequest(refKey, animation, eventName);
        if (animations is null || animations.RefusesWaitingPlay(refKey, animation))
        {
            waitToken = null;
            return false;
        }
        var token = callerIsInitializing ? 0 : ReferenceAnimations.NextToken();
        var started = animations.Play(refKey, animation, eventName, token);
        waitToken = started && !callerIsInitializing ? token : null;
        return started;
    }

    internal bool TryPlaySyncedAnimationAndWait(string refKey, string animation, string eventName, string? otherKey, string otherAnimation, string otherEvent,
        bool callerIsInitializing, out long? waitToken)
    {
        AppendRequest(refKey, animation, eventName);
        if (otherKey is not null) AppendRequest(otherKey, otherAnimation, otherEvent);
        var token = callerIsInitializing ? 0 : ReferenceAnimations.NextToken();
        var started = animations?.PlaySyncedAndWait(refKey, animation, eventName, otherKey, otherAnimation, otherEvent, token) == true;
        waitToken = started && !callerIsInitializing ? token : null;
        return started;
    }

    internal bool TryWaitForAnimationEvent(string refKey, string eventName, bool callerIsInitializing, out long? waitToken)
    {
        waitToken = null;
        if (animations is null || callerIsInitializing) return false;
        var token = ReferenceAnimations.NextToken();
        if (animations.WaitForEvent(refKey, eventName, token)) waitToken = token;
        return true;
    }

    internal void CancelWait(long token) => animations?.CancelWait(token);

    internal void BindCaller(long token, ulong caller) => animations?.Claim(token, caller);

    private PapyrusValue WaitForEvent(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1 || arguments[0].Kind != PapyrusValueKind.String)
            throw new InvalidOperationException("ObjectReference.WaitForAnimationEvent takes the event name");
        var waiting = TryWaitForAnimationEvent(EnableNativeAdapters.RefKey(receiver, resolveAlias), arguments[0].Text ?? "",
            host is RadicleScriptHost { InitializingInstance: not null }, out var token);
        if (token is { } waitToken)
            throw new NativeWait(waitToken) { Refused = () => CancelWait(waitToken), Parked = caller => BindCaller(waitToken, caller) };
        return PapyrusValue.FromBool(waiting);
    }

    private PapyrusValue Record(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, int count)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver, resolveAlias);
        ValidateAnimationArguments(arguments, count);
        return count == 2 ? RecordAndWait(refKey, arguments) : RecordOnce(refKey, arguments);
    }

    private static void ValidateAnimationArguments(IReadOnlyList<PapyrusValue> arguments, int count)
    {
        if (arguments.Count != count || arguments[0].Kind != PapyrusValueKind.String || (count == 2 && arguments[1].Kind != PapyrusValueKind.String))
            throw new InvalidOperationException("the animation natives take the animation name and, for the waiting form, the event name");
    }

    private PapyrusValue RecordAndWait(string refKey, IReadOnlyList<PapyrusValue> arguments)
    {
        var started = TryPlayAnimationAndWait(refKey, arguments[0].Text ?? "", arguments[1].Text, out var token);
        if (token is { } waitToken) throw new NativeWait(waitToken) { Parked = caller => BindCaller(waitToken, caller) };
        return PapyrusValue.FromBool(started);
    }

    private PapyrusValue RecordOnce(string refKey, IReadOnlyList<PapyrusValue> arguments)
    {
        AppendRequest(refKey, arguments[0].Text ?? "", null);
        return animations is null ? PapyrusValue.FromBool(false) : PapyrusValue.FromBool(animations.PlayFromScript(refKey, arguments[0].Text ?? ""));
    }

    private void AppendRequest(string refKey, string animation, string? eventName)
    {
        RequestCount++;
        if (_requests.Count >= Capacity) _requests.RemoveAt(0);
        _requests.Add(new AnimationRequest(refKey, animation, eventName));
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

public delegate string? LinkedRefReader(string refKey, string? keywordKey);
public delegate IReadOnlyList<string> LinkedRefChildrenReader(string refKey, string? keywordKey);

public sealed class ReferenceLinkNativeAdapters(IScriptHost host, EvidenceGate gate, LinkedRefReader read)
{
    public const string SystemKey = "system.reflinks";
    public const int DefaultMaxChain = 100;
    public const int MaxChainCap = 1000;
    public static readonly GameplayNativeFamily GetFamily =
        NativeBinding.Family("reflinks", SystemKey, "ObjectReference", "GetLinkedRef");
    public static readonly GameplayNativeFamily GetChainFamily =
        NativeBinding.Family("reflinks", SystemKey, "ObjectReference", "GetLinkedRefChain");

    public static readonly GameplayNativeFamily GetNthFamily =
        NativeBinding.Family("reflinks", SystemKey, "ObjectReference", "GetNthLinkedRef");

    public static readonly GameplayNativeFamily CountChainFamily =
        NativeBinding.Family("reflinks", SystemKey, "ObjectReference", "CountLinkedRefChain");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the placed reference's linked reference list",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(GetFamily, Get),
        new NativeBinding.Native(GetChainFamily, GetChain),
        new NativeBinding.Native(GetNthFamily, GetNth),
        new NativeBinding.Native(CountChainFamily, (receiver, arguments) => PapyrusValue.FromInt(1 + GetChain(receiver, arguments).Elements!.Count)));

    private PapyrusValue Get(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count > 1) throw new InvalidOperationException("GetLinkedRef takes at most one keyword argument");
        var keyword = arguments.Count == 0 ? null : KeywordKey(arguments[0]);
        return read(refKey, keyword) is { } target ? PapyrusValue.FromObject(new EngineObjectReference(target) { ScriptType = "ObjectReference" }) : PapyrusValue.None;
    }

    private PapyrusValue GetNth(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var current = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("GetNthLinkedRef takes a link count and at most one keyword argument");
        var count = arguments[0].Integer;
        if (count is < 0 or > MaxChainCap) throw new InvalidOperationException($"GetNthLinkedRef link count {count} is outside 0..{MaxChainCap}");
        var keyword = arguments.Count == 1 ? null : KeywordKey(arguments[1]);
        for (var step = 0; step < count; step++)
        {
            var next = read(current, keyword);
            if (string.IsNullOrWhiteSpace(next)) return PapyrusValue.None;
            current = next;
        }
        return PapyrusValue.FromObject(new EngineObjectReference(current) { ScriptType = "ObjectReference" });
    }

    private PapyrusValue GetChain(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count > 2) throw new InvalidOperationException("GetLinkedRefChain takes at most a keyword and maxExpected argument");
        var keyword = arguments.Count == 0 ? null : KeywordKey(arguments[0]);
        long maxExpected = DefaultMaxChain;
        if (arguments.Count == 2)
        {
            if (arguments[1].Kind != PapyrusValueKind.Int)
                throw new InvalidOperationException("GetLinkedRefChain maxExpected must be an int");
            maxExpected = arguments[1].Integer;
        }
        var limit = maxExpected <= 0 ? 0 : (int)Math.Min(maxExpected, MaxChainCap);
        var chain = new List<PapyrusValue>();
        var startNorm = NormalizeRefKey(refKey);
        var startBareHex = refKey.IndexOf(':') < 0 ? startNorm : null;
        var visited = new HashSet<string>(StringComparer.Ordinal) { startNorm };
        var current = refKey;
        while (chain.Count < limit)
        {
            var next = read(current, keyword);
            if (string.IsNullOrWhiteSpace(next)) break;
            var nextNorm = NormalizeRefKey(next);
            if (startBareHex is not null && LocalHexOf(nextNorm) == startBareHex) break;
            if (!visited.Add(nextNorm)) break;
            chain.Add(PapyrusValue.FromObject(new EngineObjectReference(next) { ScriptType = "ObjectReference" }));
            current = next;
        }
        return PapyrusValue.FromArray(chain);
    }

    private static string NormalizeRefKey(string refKey)
    {
        var colon = refKey.IndexOf(':');
        if (colon <= 0 || colon == refKey.Length - 1)
        {
            return uint.TryParse(refKey, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var bareId)
                ? $"{bareId:X8}"
                : refKey.ToLowerInvariant();
        }
        var idSpan = refKey.AsSpan(0, colon);
        if (!uint.TryParse(idSpan, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var localId))
            return refKey.ToLowerInvariant();
        return $"{localId:X8}:{refKey[(colon + 1)..].ToLowerInvariant()}";
    }

    private static string LocalHexOf(string normalizedKey)
    {
        var colon = normalizedKey.IndexOf(':');
        return colon > 0 ? normalizedKey[..colon] : normalizedKey;
    }

    private static string? KeywordKey(PapyrusValue value)
    {
        if (value.Kind == PapyrusValueKind.None || (value.Kind == PapyrusValueKind.Object && value.Reference is null)) return null;
        if (value.Kind != PapyrusValueKind.Object || value.Reference is not EngineObjectReference reference)
            throw new InvalidOperationException("the keyword is not a form");
        var key = reference.Identity;
        if (reference.Owner is { } owner)
        {
            if (owner.Kind != PapyrusOwnerKind.Form) throw new InvalidOperationException($"the keyword owner kind {owner.Kind} is unsupported");
            key = owner.BaseFormKey;
        }
        if (string.IsNullOrWhiteSpace(key) || !key.Contains(':') || key.Contains('#'))
            throw new InvalidOperationException("the keyword identity is not a form key");
        return key;
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Events;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IReferenceOpenAccess
{
    bool TrySetOpen(string refKey, bool open);
    bool TryGetOpen(string refKey, out bool open);
}

public sealed class ReferenceOpenNativeAdapters(IScriptHost host, EvidenceGate gate, IReferenceOpenAccess access, ReferenceAnimations? animations = null)
{
    public const string SystemKey = "system.refopen";
    public const int StateNone = 0;
    public const int StateOpen = ReferenceOpenStates.Open;
    public const int StateOpening = ReferenceOpenStates.Opening;
    public const int StateClosed = ReferenceOpenStates.Closed;
    public const int StateClosing = ReferenceOpenStates.Closing;
    public static readonly GameplayNativeFamily SetFamily =
        NativeBinding.Family("refopen", SystemKey, "ObjectReference", "SetOpen");
    public static readonly GameplayNativeFamily GetFamily =
        NativeBinding.Family("refopen", SystemKey, "ObjectReference", "GetOpenState");

    public int Unapplied { get; private set; }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the door open state",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(SetFamily, Set), new NativeBinding.Native(GetFamily, Get));

    private PapyrusValue Set(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count > 1 || (arguments.Count == 1 && arguments[0].Kind != PapyrusValueKind.Bool))
            throw new InvalidOperationException("SetOpen takes at most one bool argument");
        if (!access.TrySetOpen(refKey, arguments.Count == 0 || arguments[0].Flag)) Unapplied++;
        return PapyrusValue.None;
    }

    private PapyrusValue Get(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var refKey = EnableNativeAdapters.RefKey(receiver);
        if (arguments.Count != 0) throw new InvalidOperationException("the native has an extra argument");
        if (!access.TryGetOpen(refKey, out var open)) return PapyrusValue.FromInt(animations?.OpenState(refKey) ?? StateNone);
        return PapyrusValue.FromInt(open ? StateOpen : StateClosed);
    }
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Vm;

public sealed class ReferencePositionNativeAdapters(IScriptHost host, EvidenceGate gate, Func<string, (double X, double Y, double Z)?> position)
{
    public const string SystemKey = "system.reference_position";
    public static readonly GameplayNativeFamily XFamily = NativeBinding.Family("position", SystemKey, "ObjectReference", "GetPositionX");
    public static readonly GameplayNativeFamily YFamily = NativeBinding.Family("position", SystemKey, "ObjectReference", "GetPositionY");
    public static readonly GameplayNativeFamily ZFamily = NativeBinding.Family("position", SystemKey, "ObjectReference", "GetPositionZ");

    [PapyrusNative("ObjectReference", "GetPositionX")]
    public static double GetPositionX(PapyrusNativeContext context, IEngineServices services) => Position(context, services).X;

    [PapyrusNative("ObjectReference", "GetPositionY")]
    public static double GetPositionY(PapyrusNativeContext context, IEngineServices services) => Position(context, services).Y;

    [PapyrusNative("ObjectReference", "GetPositionZ")]
    public static double GetPositionZ(PapyrusNativeContext context, IEngineServices services) => Position(context, services).Z;

    private static EngineVector3 Position(PapyrusNativeContext context, IEngineServices services)
    {
        if (context.Receiver.Kind != EngineValueKind.Reference || !context.Receiver.Reference.IsValid)
            throw new InvalidOperationException("the receiver is not a reference");
        var key = context.Receiver.Reference.RefKey;
        return services.WorldQuery.TryGetReferencePosition(key, out var position)
            ? position
            : throw new InvalidOperationException($"{key} has no placed node, so it has no position");
    }

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "answered from the placed node of the reference",
        NativeTargetKind.EngineObject, null,
        new NativeBinding.Native(XFamily, (receiver, _) => Axis(receiver, p => p.X)),
        new NativeBinding.Native(YFamily, (receiver, _) => Axis(receiver, p => p.Y)),
        new NativeBinding.Native(ZFamily, (receiver, _) => Axis(receiver, p => p.Z)));

    private PapyrusValue Axis(PapyrusValue receiver, Func<(double X, double Y, double Z), double> axis)
    {
        var key = EnableNativeAdapters.ObjectKey(receiver);
        return position(key) is { } found
            ? PapyrusValue.FromFloat(axis(found))
            : throw new InvalidOperationException($"{key} has no placed node, so it has no position");
    }
}
}

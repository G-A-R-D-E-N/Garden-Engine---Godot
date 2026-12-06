namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;


public sealed class CoreNativeAdapters(IScriptHost host, EvidenceGate gate, Func<double> randomUnit, Func<double?> gameDays, Func<string?> playerRef, Action<string> log)
{
    public const string SystemKey = NativeReferenceKeys.CoreSystemKey;
    public static readonly GameplayNativeFamily AbsFamily = NativeBinding.Family("core", SystemKey, "Math", "abs");
    public static readonly GameplayNativeFamily RandomFamily = NativeBinding.Family("core", SystemKey, "Utility", "RandomFloat");
    public static readonly GameplayNativeFamily RandomIntFamily = NativeBinding.Family("core", SystemKey, "Utility", "RandomInt");
    public static readonly GameplayNativeFamily TimeFamily = NativeBinding.Family("core", SystemKey, "Utility", "GetCurrentGameTime");
    public static readonly GameplayNativeFamily PlayerFamily = NativeBinding.Family("core", SystemKey, "Game", "GetPlayer");
    public static readonly GameplayNativeFamily WarningFamily = NativeBinding.Family("core", SystemKey, "Game", "Warning");
    public static readonly GameplayNativeFamily ErrorFamily = NativeBinding.Family("core", SystemKey, "Game", "Error");
    public static readonly GameplayNativeFamily StackFamily = NativeBinding.Family("core", SystemKey, "Debug", "TraceStack");

    private static readonly (string Name, Func<double, double> Body, bool Whole)[] MathUnary =
    {
        ("sqrt", Math.Sqrt, false), ("floor", Math.Floor, true), ("Ceiling", Math.Ceiling, true),
        ("sin", degrees => Math.Sin(degrees * Math.PI / 180), false), ("cos", degrees => Math.Cos(degrees * Math.PI / 180), false),
        ("tan", degrees => Math.Tan(degrees * Math.PI / 180), false),
        ("asin", value => Math.Asin(value) * 180 / Math.PI, false), ("acos", value => Math.Acos(value) * 180 / Math.PI, false),
        ("atan", value => Math.Atan(value) * 180 / Math.PI, false),
        ("DegreesToRadians", degrees => degrees * Math.PI / 180, false), ("RadiansToDegrees", radians => radians * 180 / Math.PI, false),
    };

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to Garden's clock, random source and log",
        NativeTargetKind.Static, null,
        MathUnary.Select(math => new NativeBinding.Native(NativeBinding.Family("core", SystemKey, "Math", math.Name), Unary(math.Name, math.Body, math.Whole)))
            .Concat(new[]
            {
                new NativeBinding.Native(NativeBinding.Family("core", SystemKey, "Math", "pow"), Pow),
                new NativeBinding.Native(AbsFamily, Abs), new NativeBinding.Native(RandomFamily, RandomFloat), new NativeBinding.Native(RandomIntFamily, RandomInt), new NativeBinding.Native(TimeFamily, GameTime),
                new NativeBinding.Native(PlayerFamily, Player), new NativeBinding.Native(WarningFamily, Sink("warning")),
                new NativeBinding.Native(ErrorFamily, Sink("error")), new NativeBinding.Native(StackFamily, Sink("trace")),
            }).ToArray());

    private static Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Unary(string name, Func<double, double> body, bool whole) => (receiver, arguments) =>
    {
        if (arguments.Count != 1) throw new InvalidOperationException($"Math.{name} takes one number");
        var result = body(Real(arguments, 0));
        if (!double.IsFinite(result)) throw new InvalidOperationException($"Math.{name} of {Real(arguments, 0)} is not a finite number");
        return whole ? PapyrusValue.FromInt((long)result) : PapyrusValue.FromFloat(result);
    };

    private static PapyrusValue Pow(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("Math.pow takes a base and an exponent");
        var result = Math.Pow(Real(arguments, 0), Real(arguments, 1));
        return double.IsFinite(result) ? PapyrusValue.FromFloat(result) : throw new InvalidOperationException($"Math.pow of {Real(arguments, 0)} and {Real(arguments, 1)} is not a finite number");
    }

    private static double Real(IReadOnlyList<PapyrusValue> arguments, int index)
    {
        var value = arguments[index];
        var number = value.Kind switch
        {
            PapyrusValueKind.Float => value.Real,
            PapyrusValueKind.Int => value.Integer,
            _ => double.NaN,
        };
        return double.IsFinite(number) ? number : throw new InvalidOperationException("the argument is not a finite number");
    }

    private PapyrusValue Abs(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 1) throw new InvalidOperationException("Math.abs takes one number");
        return PapyrusValue.FromFloat(Math.Abs(Real(arguments, 0)));
    }

    private PapyrusValue RandomFloat(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("Utility.RandomFloat takes a minimum and a maximum");
        double min = Real(arguments, 0), max = Real(arguments, 1);
        return PapyrusValue.FromFloat(min + Math.Clamp(randomUnit(), 0, 1) * (max - min));
    }

    private PapyrusValue RandomInt(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2 || arguments[0].Kind != PapyrusValueKind.Int || arguments[1].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Utility.RandomInt takes an integer minimum and maximum");
        long min = arguments[0].Integer, max = arguments[1].Integer;
        if (min > max) throw new InvalidOperationException("Utility.RandomInt needs a minimum that is not above the maximum");
        return PapyrusValue.FromInt(Math.Min(max, min + (long)Math.Floor(Math.Clamp(randomUnit(), 0, 1) * (max - min + 1))));
    }

    private PapyrusValue GameTime(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        gameDays() is { } days ? PapyrusValue.FromFloat(days) : throw new InvalidOperationException("no game clock is running");

    private PapyrusValue Player(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments) =>
        playerRef() is { Length: > 0 } key ? PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = "Actor" }) : throw new InvalidOperationException("the PlayerRef record is not resolved");

    private Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> Sink(string level) => (receiver, arguments) =>
    {
        log($"{level}: {(arguments.Count > 0 ? arguments[0].ToString() : "")}");
        return PapyrusValue.None;
    };
}
}

namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;


public sealed class CustomEventRegistry
{
    private readonly Dictionary<(string Sender, string Event), List<ScriptInstance>> _receivers = new();

    public const int Capacity = 256;

    private readonly Queue<(PapyrusValue Sender, string Key, string Event, PapyrusValue Args)> _sends = new();

    public int Pending => _sends.Count;

    public int Dropped { get; private set; }

    public int NoReceivers { get; private set; }

    public int Delivered { get; private set; }

    public int Failed { get; private set; }

    public bool Send(PapyrusValue sender, string eventName, PapyrusValue args)
    {
        var key = CustomEventNativeAdapters.SenderKey(sender);
        if (_sends.Count >= Capacity)
        {
            Dropped++;
            return false;
        }
        _sends.Enqueue((sender, key, eventName, args));
        return true;
    }

    public int Drain(IScriptHost host)
    {
        var sent = 0;
        if (_sends.Count != 0) Prune(host.Instances);
        for (var left = _sends.Count; left > 0; left--)
        {
            var (sender, key, eventName, args) = _sends.Dequeue();
            var receivers = ReceiversOf(key, eventName);
            if (receivers.Count == 0) NoReceivers++;
            foreach (var receiver in receivers)
            {
                var result = host.RunEvent(receiver, HandlerPrefix + eventName, sender, args);
                if (result.Completed || result.Reason == VmStopReason.Waiting) Delivered++;
                else Failed++;
                sent++;
            }
        }
        return sent;
    }

    public void Clear() => _sends.Clear();

    public IReadOnlyList<(ScriptInstance Receiver, string Sender, string Event)> Receivers =>
        _receivers.SelectMany(pair => pair.Value.Where(receiver => !receiver.Detached).Select(receiver => (receiver, pair.Key.Sender, pair.Key.Event))).ToArray();

    public void ForgetAll() => _receivers.Clear();

    public const string HandlerPrefix = "::remote_";

    public void Register(ScriptInstance receiver, string sender, string eventName)
    {
        var key = (sender.ToLowerInvariant(), eventName.ToLowerInvariant());
        if (!_receivers.TryGetValue(key, out var list)) _receivers[key] = list = new List<ScriptInstance>();
        if (!list.Contains(receiver)) list.Add(receiver);
    }

    public void Unregister(ScriptInstance receiver, string sender, string eventName)
    {
        var key = (sender.ToLowerInvariant(), eventName.ToLowerInvariant());
        if (_receivers.TryGetValue(key, out var list) && list.Remove(receiver) && list.Count == 0) _receivers.Remove(key);
    }

    public IReadOnlyList<ScriptInstance> ReceiversOf(string sender, string eventName) =>
        _receivers.TryGetValue((sender.ToLowerInvariant(), eventName.ToLowerInvariant()), out var list)
            ? list.Where(receiver => !receiver.Detached).ToArray()
            : Array.Empty<ScriptInstance>();

    public void Prune(IReadOnlyCollection<ScriptInstance> live)
    {
        foreach (var key in _receivers.Keys.ToArray())
        {
            _receivers[key].RemoveAll(receiver => !live.Contains(receiver));
            if (_receivers[key].Count == 0) _receivers.Remove(key);
        }
    }
}

public sealed class CustomEventNativeAdapters(IScriptHost host, EvidenceGate gate, CustomEventRegistry registry)
{
    public const string SystemKey = "system.custom_events";
    public static readonly GameplayNativeFamily RegisterFamily = NativeBinding.Family("custom-event", SystemKey, "ScriptObject", "RegisterForCustomEvent");
    public static readonly GameplayNativeFamily UnregisterFamily = NativeBinding.Family("custom-event", SystemKey, "ScriptObject", "UnregisterForCustomEvent");
    public static readonly GameplayNativeFamily SendFamily = NativeBinding.Family("custom-event", SystemKey, "ScriptObject", "SendCustomEvent");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "registrations are kept and a sent event is queued, then delivered to each receiver outside the native",
        NativeTargetKind.ScriptInstance, null,
        new NativeBinding.Native(RegisterFamily, (receiver, arguments) => Change(receiver, arguments, registry.Register)),
        new NativeBinding.Native(UnregisterFamily, (receiver, arguments) => Change(receiver, arguments, registry.Unregister)),
        new NativeBinding.Native(SendFamily, (sender, arguments) => Send(sender, arguments)));

    private PapyrusValue Send(PapyrusValue sender, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2 || arguments[0].Text is not { Length: > 0 } eventName)
            throw new InvalidOperationException("SendCustomEvent takes an event name and an optional argument array");
        if (!registry.Send(sender, eventName, arguments.Count == 2 ? arguments[1] : PapyrusValue.None))
            throw new InvalidOperationException($"SendCustomEvent {eventName} was refused: {CustomEventRegistry.Capacity} custom events are already queued");
        return PapyrusValue.None;
    }

    private static PapyrusValue Change(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, Action<ScriptInstance, string, string> change)
    {
        if (receiver.Reference is not ScriptInstance instance || arguments.Count != 2 || arguments[1].Text is not { Length: > 0 } eventName)
            throw new InvalidOperationException("a custom event registration takes a sender and an event name");
        change(instance, SenderKey(arguments[0]), eventName);
        return PapyrusValue.None;
    }

    public static string SenderKey(PapyrusValue sender) => NativeReferenceKeys.SenderKey(sender);
}
}

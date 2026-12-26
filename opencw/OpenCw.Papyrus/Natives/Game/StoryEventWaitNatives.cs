namespace OpenCommonwealth.Services.Papyrus.Natives
{
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Vm;

public interface IStoryEventWaiter
{
    bool TrySend(string keyword, IReadOnlyList<PapyrusValue> arguments, long token);
}

public sealed class StoryEventWaitNatives(IScriptHost host, EvidenceGate gate, IStoryEventWaiter waiter)
{
    public const string SystemKey = "system.story_events";

    private static long s_lastToken = 4L << 40;

    public static readonly GameplayNativeFamily WaitFamily = NativeBinding.Family("story-events", SystemKey, "Keyword", "SendStoryEventAndWait");

    public AdapterReport Bind() => NativeBinding.Bind(host, gate, SystemKey, "bound to the story event queue; the script waits for the drain that answers whether a quest started",
        NativeTargetKind.EngineObject, null, new NativeBinding.Native(WaitFamily, SendAndWait));

    internal long BeginSendAndWait(string keyword, IReadOnlyList<PapyrusValue> arguments)
    {
        var wait = gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed) throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        var token = Interlocked.Increment(ref s_lastToken);
        if (!waiter.TrySend(keyword, arguments, token))
            throw new InvalidOperationException("Keyword.SendStoryEventAndWait has no story manager route in the load order, so the answer would be a guess");
        return token;
    }

    private PapyrusValue SendAndWait(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 5 || arguments.Take(3).Any(value => value.Kind != PapyrusValueKind.None && value.Reference is not EngineObjectReference)
            || arguments[3].Kind != PapyrusValueKind.Int || arguments[4].Kind != PapyrusValueKind.Int)
            throw new InvalidOperationException("Keyword.SendStoryEventAndWait takes a location, two references, and two integers");
        throw new NativeWait(BeginSendAndWait(EnableNativeAdapters.ObjectKey(receiver), arguments));
    }
}
}

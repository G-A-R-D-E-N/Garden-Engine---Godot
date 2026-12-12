using System.Runtime.CompilerServices;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Session;

namespace OpenCommonwealth;

internal sealed class PapyrusNativeBinder(PapyrusRuntime runtime) : IPapyrusNativeBinder
{
    private readonly ScriptedDoorLocks _doorLocks = PapyrusInventoryHost.CreateDoorLocks();
    private readonly CarryState _carriedForms = new();
    private readonly LoopingRefs _refLoops = LoopingRefs.Shared;
    private GameSession? Session => runtime.Session;

    [ModuleInitializer]
    internal static void RegisterFactory() =>
        PapyrusNativeBinderFactory.Create = node => new PapyrusNativeBinder((PapyrusRuntime)node);

    public void BindActorSystems()
    {
        if (Session is null || runtime.Flow.ActorEventsBound) return;
        PapyrusWorldSystemBinder.BindAll(runtime, Session, _doorLocks, _carriedForms, _refLoops);
        runtime.Flow.BindActorEvents(Session);
    }

    public void AdoptQuestNatives() => PapyrusWorldSystemBinder.AdoptQuestNatives(Session);
}

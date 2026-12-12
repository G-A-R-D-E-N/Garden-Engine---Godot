using System.Linq;
using System.Runtime.CompilerServices;
using Godot;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

internal static class LowerLayerPortBindings
{
    [ModuleInitializer]
    internal static void BindLowerLayerPorts()
    {
        PlayerCombatActions.ImpactSurfaceLookup = CellAudio.SurfaceAt;
        NifAnimationClipSource.ActorNodeOf = static refKey => ActorRegistry.Find(refKey)?.Node;
        MovingPartRig.NpcNodes = static () => ActorRegistry.Npcs().Select(actor => actor.Node);
        DoorOpenAccess.DoorOpenChangedPort = static (node, open) => ScriptRuntimeAccess.Of(node)?.OpenStateChanged(node, open, null);
    }

    internal static void BindLockEvents()
    {
        ContainerLedger.Current.LockStateChanged -= SendLockStateChanged;
        ContainerLedger.Current.LockStateChanged += SendLockStateChanged;
    }

    private static void SendLockStateChanged(string refKey)
    {
        if (ReferenceEnable.Find(refKey) is not { } node || ScriptRuntimeAccess.Of(node) is not { Session: { } session } runtime
            || ScriptRuntimeAccess.OwnerOf?.Invoke(node, out var owner) != true)
        {
            GD.Print($"[Papyrus] OnLockStateChanged {refKey} not sent: reference not loaded, no Papyrus session or no reference identity");
            return;
        }
        Callable.From(() =>
        {
            if (ReferenceEquals(runtime.Session, session)) session.SendToReferenceAndAliases("OnLockStateChanged", owner, []);
        }).CallDeferred();
    }
}

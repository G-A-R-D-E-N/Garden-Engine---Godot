using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed record ScriptPlacement(string BaseKey, string Token, string ScriptType);

public interface IScriptPlacementHost : IScriptNativeHost
{
    ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey);
    ScriptPlacement? PlaceActor(string anchorKey, string actorBaseKey, int levelMod, string? encounterZoneKey) =>
        PlaceActor(anchorKey, actorBaseKey);
    ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool disabled);
    ScriptPlacement? PlaceAtNode(string anchorKey, string node, string formKey, int count, bool forcePersist, bool disabled, bool deleteWhenAble, bool attach) =>
        PlaceAtNode(anchorKey, node, formKey, count, disabled);
    ScriptPlacement? Drop(string holderKey, string? itemKey, int count, bool disabled);
}

public sealed class PlacementNativeAdapters(IScriptHost host, IScriptPlacementHost placements, NativeWorldState world)
    : ScriptNativeBinding(host, placements)
{
    public void Bind()
    {
        var none = PapyrusValue.None;
        Member("ObjectReference", "PlaceActorAtMe", none, (self, args) =>
        {
            var levelMod = args.Count > 1 ? (int)Math.Truncate(Number(args[1])) : 4;
            var zone = args.Count > 2 && args[2].Kind != PapyrusValueKind.None ? Form(args[2]) : null;
            return Placed(placements.PlaceActor(Ref(self), Form(Argument(args, 0)), levelMod, zone));
        });
        Member("ObjectReference", "PlaceAtNode", none, (self, args) =>
        {
            var node = Argument(args, 0).Text is { Length: > 0 } name ? name : throw new InvalidOperationException("the node name is empty");
            var form = Form(Argument(args, 1));
            var count = args.Count > 2 ? (int)Number(args[2]) : 1;
            if (count <= 0) return none;
            return Placed(placements.PlaceAtNode(Ref(self), node, form, count, Set(args, 3), Set(args, 4), Set(args, 5), Set(args, 6)));
        });
        Member("ObjectReference", "DropObject", none, (self, args) =>
        {
            var item = Form(Argument(args, 0));
            var count = args.Count > 1 ? (int)Number(args[1]) : 1;
            return count <= 0 ? none : Placed(placements.Drop(Ref(self), item, count, false));
        });
        Member("ObjectReference", "DropFirstObject", none, (self, args) =>
            Placed(placements.Drop(Ref(self), null, 1, Set(args, 0))));
        Member("ObjectReference", "SetPlayerHasTaken", none, (self, args) =>
        {
            world.SetPlayerHasTaken(Ref(self), args.Count == 0 || args[0].Flag);
            return none;
        });
    }

    private static bool Set(IReadOnlyList<PapyrusValue> arguments, int index) => index < arguments.Count && arguments[index].Flag;

    private static PapyrusValue Placed(ScriptPlacement? placed) => placed is null
        ? PapyrusValue.None
        : PapyrusValue.FromObject(new EngineObjectReference(PapyrusOwnerId.ForDynamicReference(placed.BaseKey, placed.Token)) { ScriptType = placed.ScriptType });
}

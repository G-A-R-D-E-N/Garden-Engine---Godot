using System;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptActorBodyHost : IScriptNativeHost
{
    bool HasBodyPart(string actorKey, string part);
    bool Dismember(string actorKey, string part, bool explode);
    void SetAlpha(string actorKey, double alpha);
    void SwitchToPowerArmor(string actorKey, string? furnitureKey);
    void ApplyCriticalStage(string actorKey, int stage) { }
}

public sealed class ActorBodyNativeAdapters(IScriptHost host, IScriptActorBodyHost body, NativeWorldState world)
    : ScriptNativeBinding(host, body)
{
    private const int LastCriticalStage = 6;

    public void Bind()
    {
        var none = PapyrusValue.None;
        Member("Actor", "Dismember", none, (self, args) =>
        {
            var actor = Ref(self);
            var part = Argument(args, 0).Text ?? "";
            if (body.Dismember(actor, part, args.Count > 1 && args[1].Flag)) world.SetDismembered(actor, part);
            return none;
        });
        Member("Actor", "IsDismembered", PapyrusValue.FromBool(false), (self, args) =>
        {
            var actor = Ref(self);
            var part = args.Count > 0 ? args[0].Text ?? "" : "";
            if (part.Length > 0 && !body.HasBodyPart(actor, part)) throw new InvalidOperationException($"{actor} has no body part named {part}");
            return PapyrusValue.FromBool(world.IsDismembered(actor, part));
        });
        Member("Actor", "SetCriticalStage", none, (self, args) =>
        {
            var stage = (int)Number(Argument(args, 0));
            if (stage < 0 || stage > LastCriticalStage) throw new InvalidOperationException($"{stage} is not a critical stage");
            var actorKey = Ref(self);
            world.SetCriticalStage(actorKey, stage);
            body.ApplyCriticalStage(actorKey, stage);
            return none;
        });
        Member("Actor", "SwitchToPowerArmor", none, (self, args) =>
        {
            body.SwitchToPowerArmor(Ref(self), args.Count > 0 && args[0].Kind != PapyrusValueKind.None ? Ref(args[0]) : null);
            return none;
        });
        Member("Actor", "SetAlpha", none, (self, args) =>
        {
            body.SetAlpha(Ref(self), Math.Clamp(Number(Argument(args, 0)), 0, 1));
            return none;
        });
    }
}

using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptVisualEffectHost : IScriptNativeHost
{
    void Play(string effectKey, string targetKey, double seconds, string? facingKey);
    void Stop(string effectKey, string targetKey);
    bool SetSubGraphFloatVariable(string actorKey, string variableName, double value) => false;
    bool PlaySubGraphAnimation(string actorKey, string eventName) => false;
}

public sealed class VisualEffectNativeAdapters(IScriptHost host, IScriptVisualEffectHost effects)
    : ScriptNativeBinding(host, effects)
{
    // Constraint: replaces the log-only chargen answer, so this binds after it.
    public void Bind()
    {
        Member("VisualEffect", "Play", PapyrusValue.None, (self, args) =>
        {
            var facing = args.Count > 2 && args[2].Kind != PapyrusValueKind.None ? Ref(args[2]) : null;
            effects.Play(Form(self), Ref(Argument(args, 0)), args.Count > 1 ? Number(args[1]) : -1, facing);
            return PapyrusValue.None;
        });
        Member("VisualEffect", "Stop", PapyrusValue.None, (self, args) =>
        {
            effects.Stop(Form(self), Ref(Argument(args, 0)));
            return PapyrusValue.None;
        });
        var warned = new HashSet<string>();
        Member("Actor", "SetSubGraphFloatVariable", PapyrusValue.None, (self, args) =>
        {
            var actorKey = Ref(self);
            var variable = args.Count > 0 ? args[0].Text ?? string.Empty : string.Empty;
            var value = args.Count > 1 ? Number(args[1]) : 0.0;
            if (!effects.SetSubGraphFloatVariable(actorKey, variable, value) && warned.Add("SetSubGraphFloatVariable"))
                effects.Warn($"Actor.SetSubGraphFloatVariable: rejected {variable}={value} on {actorKey}");
            return PapyrusValue.None;
        });
        Member("Actor", "PlaySubGraphAnimation", PapyrusValue.None, (self, args) =>
        {
            var actorKey = Ref(self);
            var eventName = args.Count > 0 ? args[0].Text ?? string.Empty : string.Empty;
            if (!effects.PlaySubGraphAnimation(actorKey, eventName) && warned.Add("PlaySubGraphAnimation"))
                effects.Warn($"Actor.PlaySubGraphAnimation: rejected {eventName} on {actorKey}");
            return PapyrusValue.None;
        });
    }
}

using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class ActorSpellNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Actor", "HasSpell"),
        new("Actor", "RemoveSpell"),
    };

    [PapyrusNative("Actor", "HasSpell")]
    public static bool HasSpell(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue spell) =>
        spell.Kind == EngineValueKind.Reference && actors.HasActorSpell(ActorServiceNativeKeys.ObjectKey(receiver), ActorServiceNativeKeys.ObjectKey(spell));

    [PapyrusNative("Actor", "RemoveSpell")]
    public static bool RemoveSpell(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue spell) =>
        spell.Kind == EngineValueKind.Reference && actors.RemoveActorSpell(ActorServiceNativeKeys.ObjectKey(receiver), ActorServiceNativeKeys.ObjectKey(spell));
}

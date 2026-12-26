using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Owners;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public static class SpellCastNativeAdapters
{
    public static readonly IReadOnlySet<NativeId> Adopted = new HashSet<NativeId>
    {
        new("Spell", "Cast"),
    };

    [PapyrusNative("Spell", "Cast")]
    public static void Cast(IActorStateService actors, [PapyrusReceiver] EngineValue receiver, EngineValue source, EngineValue target = default)
    {
        if (source.Kind != EngineValueKind.Reference)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Spell.Cast", "the source is not a reference", RefusalReason.InvalidArgument);
        if (target.Kind != EngineValueKind.None && target.Kind != EngineValueKind.Reference)
            throw StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, "Spell.Cast", "the target is not a reference", RefusalReason.InvalidArgument);
        actors.CastSpell(ActorServiceNativeKeys.ObjectKey(receiver), ActorServiceNativeKeys.ObjectKey(source),
            target.Kind == EngineValueKind.None ? "" : ActorServiceNativeKeys.ObjectKey(target));
    }
}

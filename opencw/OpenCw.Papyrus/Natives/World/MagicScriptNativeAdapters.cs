using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptMagicHost : IScriptNativeHost
{
    void Cast(string spellKey, string casterKey, string targetKey);
    void InterruptCast(string refKey) { }
    IReadOnlyList<string> KeywordsOf(string effectKey);
    IReadOnlyList<string> CarriedEffectsOf(string refKey);
}

public sealed class MagicScriptNativeAdapters(IScriptHost host, IScriptMagicHost magic, ActiveMagicEffects active, ActiveEffectBindings bindings)
    : ScriptNativeBinding(host, magic)
{
    public void Bind()
    {
        Register("ActiveMagicEffect", "Dispel", NativeTargetKind.ScriptInstance, PapyrusValue.None, (self, _) =>
        {
            Dispel(self);
            return PapyrusValue.None;
        });
        Register("ActiveMagicEffect", "GetBaseObject", NativeTargetKind.ScriptInstance, PapyrusValue.None, (self, _) =>
            PapyrusValue.FromObject(new EngineObjectReference(EffectOf(self).Owner!.Value.BaseFormKey) { ScriptType = "MagicEffect" }));
        Member("Actor", "DoCombatSpellApply", PapyrusValue.None, (self, args) =>
        {
            magic.Cast(Form(Argument(args, 0)), Ref(self), Ref(Argument(args, 1)));
            return PapyrusValue.None;
        });
        Member("Spell", "RemoteCast", PapyrusValue.None, (self, args) =>
        {
            var source = Ref(Argument(args, 0));
            var target = args.Count > 2 && args[2].Kind != PapyrusValueKind.None ? Ref(args[2]) : "";
            // Constraint: with no target the caster is the source, so a self delivered spell lands on the source.
            var caster = target.Length > 0 && args.Count > 1 && args[1].Kind != PapyrusValueKind.None ? Ref(args[1]) : source;
            magic.Cast(Form(self), caster, target);
            return PapyrusValue.None;
        });
        Member("ObjectReference", "InterruptCast", PapyrusValue.None, (self, _) =>
        {
            magic.InterruptCast(Ref(self));
            return PapyrusValue.None;
        });
        Member("Actor", "HasMagicEffectWithKeyword", PapyrusValue.FromBool(false), HasKeyword);
        Member("ObjectReference", "HasEffectKeyword", PapyrusValue.FromBool(false), HasKeyword);
    }

    private static ScriptInstance EffectOf(PapyrusValue self) =>
        self.Reference is ScriptInstance { Owner: not null } script
            ? script
            : throw new InvalidOperationException("the script is not running on a magic effect");

    private void Dispel(PapyrusValue self)
    {
        var script = EffectOf(self);
        if (bindings.TargetOf(script) is not { } target) return;
        var effect = script.Owner!.Value.BaseFormKey;
        foreach (var source in active.Capture()
                     .Where(row => Same(row.Target, target) && Same(row.Effect, effect))
                     .Select(row => row.Source).Distinct(StringComparer.OrdinalIgnoreCase))
            active.Dispel(target, source);
    }

    private PapyrusValue HasKeyword(PapyrusValue self, IReadOnlyList<PapyrusValue> arguments)
    {
        var target = Ref(self);
        var keyword = Form(Argument(arguments, 0));
        return PapyrusValue.FromBool(active.Capture().Where(row => Same(row.Target, target)).Select(row => row.Effect)
            .Concat(magic.CarriedEffectsOf(target))
            .Any(effect => magic.KeywordsOf(effect).Contains(keyword, StringComparer.OrdinalIgnoreCase)));
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

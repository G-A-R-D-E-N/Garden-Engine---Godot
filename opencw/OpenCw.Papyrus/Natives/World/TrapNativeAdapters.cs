using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed record TrapHit(double Damage, double Pushback, (double X, double Y, double Z) Velocity, (double X, double Y, double Z) Position, double Stagger, string? TrapKey = null, int MaterialType = 0);

public interface ITrapNativeHost
{
    string? ResolveAlias(string questKey, int aliasId);
    void Warn(string message);
    void TrapHit(string victimKey, TrapHit hit);
    void KnockArea(string sourceKey, double magnitude, double radius);
    bool FireWeapon(string weaponKey, string sourceKey, string? ammoKey);
}

public sealed class TrapNativeAdapters(IScriptHost host, ITrapNativeHost world)
{
    private delegate void Handler(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments);

    public static int AreaStagger(double distance, double magnitude, double radius) =>
        radius > 0 && distance <= radius ? (int)((radius * radius - distance * distance) / (radius * radius) * magnitude) : 0;

    public void Bind()
    {
        Register("ObjectReference", "ProcessTrapHit", NativeTargetKind.EngineObject, ProcessTrapHit);
        Register("ObjectReference", "KnockAreaEffect", NativeTargetKind.EngineObject, KnockAreaEffect);
        Register("Game", "SetPlayerOnElevator", NativeTargetKind.Static, (_, args) =>
            OpenCommonwealth.Services.Papyrus.LiveState.NativeWorldState.Current.SetPlayerOnElevator(args.Count == 0 || args[0].Flag));
        Register("Weapon", "Fire", NativeTargetKind.EngineObject, Fire);
    }

    private void Register(string script, string function, NativeTargetKind kind, Handler body) =>
        host.RegisterNative(new NativeId(script, function), (receiver, arguments) =>
        {
            try
            {
                body(receiver, arguments);
            }
            catch (InvalidOperationException ex)
            {
                world.Warn($"{script}.{function}: {ex.Message}");
            }
            return PapyrusValue.None;
        }, kind);

    private void ProcessTrapHit(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 11 || arguments[0].Kind == PapyrusValueKind.None)
            throw new InvalidOperationException("a trap hit takes the trap and ten values");
        world.TrapHit(Ref(receiver), new TrapHit(Number(arguments[1]), Number(arguments[2]),
            (Number(arguments[3]), Number(arguments[4]), Number(arguments[5])),
            (Number(arguments[6]), Number(arguments[7]), Number(arguments[8])),
            Number(arguments[10]),
            Ref(arguments[0]),
            (int)Number(arguments[9])));
    }

    private void KnockAreaEffect(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count != 2) throw new InvalidOperationException("an area knock takes a magnitude and a radius");
        world.KnockArea(Ref(receiver), Number(arguments[0]), Number(arguments[1]));
    }

    private void Fire(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count is < 1 or > 2 || arguments[0].Kind == PapyrusValueKind.None)
            throw new InvalidOperationException("firing takes a source and optional ammo");
        var ammo = arguments.Count == 2 && arguments[1].Kind != PapyrusValueKind.None ? Form(arguments[1]) : null;
        if (!world.FireWeapon(Form(receiver), Ref(arguments[0]), ammo))
            throw new InvalidOperationException("the source is not loaded or the weapon has no projectile");
    }

    private static string Form(PapyrusValue value) =>
        NativeReferenceKeys.ObjectKey(value.Reference is ScriptInstance { Owner: { } owner }
            ? PapyrusValue.FromObject(new EngineObjectReference(owner))
            : value);

    private string Ref(PapyrusValue value) =>
        value.Reference is EngineObjectReference { Owner: null, Identity: "player" }
            ? SceneRuntime.PlayerRefKey
            : NativeReferenceKeys.RefKey(value, world.ResolveAlias);

    private static double Number(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Float when double.IsFinite(value.Real) => value.Real,
        PapyrusValueKind.Int => value.Integer,
        _ => throw new InvalidOperationException("the argument is not a finite number"),
    };
}

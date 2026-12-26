using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptNativeHost
{
    string? ResolveAlias(string questKey, int aliasId);
    void Warn(string message);
}

public abstract class ScriptNativeBinding(IScriptHost host, IScriptNativeHost scripts)
{
    protected delegate PapyrusValue Handler(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments);

    protected void Member(string script, string function, PapyrusValue fallback, Handler handler) =>
        Register(script, function, NativeTargetKind.EngineObject, fallback, handler);

    protected void Register(string script, string function, NativeTargetKind kind, PapyrusValue fallback, Handler handler) =>
        host.RegisterNative(new NativeId(script, function), (receiver, arguments) =>
        {
            try
            {
                return handler(receiver, arguments);
            }
            catch (InvalidOperationException ex)
            {
                scripts.Warn($"{script}.{function}: {ex.Message}");
                return fallback;
            }
        }, kind);

    protected string Ref(PapyrusValue value) =>
        value.Reference is EngineObjectReference { Owner: null, Identity: "player" }
            ? SceneRuntime.PlayerRefKey
            : NativeReferenceKeys.RefKey(value, scripts.ResolveAlias);

    protected static string Form(PapyrusValue value) =>
        NativeReferenceKeys.ObjectKey(value.Reference is ScriptInstance { Owner: { } owner }
            ? PapyrusValue.FromObject(new EngineObjectReference(owner))
            : value);

    protected static PapyrusValue Argument(IReadOnlyList<PapyrusValue> arguments, int index) =>
        index < arguments.Count && arguments[index].Kind != PapyrusValueKind.None
            ? arguments[index]
            : throw new InvalidOperationException("a required argument is None");

    protected static double Number(PapyrusValue value) => value.Kind switch
    {
        PapyrusValueKind.Float when double.IsFinite(value.Real) => value.Real,
        PapyrusValueKind.Int => value.Integer,
        _ => throw new InvalidOperationException("the argument is not a finite number"),
    };
}

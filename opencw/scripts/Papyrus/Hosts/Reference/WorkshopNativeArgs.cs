using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal static class WorkshopNativeArgs
{
    public static PapyrusValue Done(Action action)
    {
        action();
        return PapyrusValue.None;
    }

    public static Exception Refused(string key, string detail, RefusalReason reason = RefusalReason.BlockedByState) =>
        StrictRefusal.Create(CompatibilitySurfaceKind.PapyrusNative, key, detail, reason);

    public static PapyrusValue Form(string key, string? scriptType) =>
        PapyrusValue.FromObject(new EngineObjectReference(key) { ScriptType = scriptType });

    public static string LocationKey(PapyrusValue receiver) => NativeReferenceKeys.FormKey(receiver, "location");

    public static string AvKey(IReadOnlyList<PapyrusValue> arguments) =>
        arguments.Count > 0 ? NativeReferenceKeys.FormKey(arguments[0], "actor value") : throw Refused("argument", "the actor value is missing", RefusalReason.InvalidArgument);

    public static string? OptionalForm(IReadOnlyList<PapyrusValue> arguments, int index, string label) =>
        index < arguments.Count && arguments[index].Kind == PapyrusValueKind.Object ? NativeReferenceKeys.FormKey(arguments[index], label) : null;

    public static string Text(IReadOnlyList<PapyrusValue> arguments, int index) =>
        index < arguments.Count && arguments[index].Kind == PapyrusValueKind.String ? arguments[index].Text ?? "" : "";

    public static bool Flag(IReadOnlyList<PapyrusValue> arguments, int index, bool fallback) =>
        index < arguments.Count && arguments[index].Kind == PapyrusValueKind.Bool ? arguments[index].Flag : fallback;

    public static double Number(IReadOnlyList<PapyrusValue> arguments, int index, double fallback) =>
        index >= arguments.Count ? fallback : arguments[index].Kind switch
        {
            PapyrusValueKind.Float => arguments[index].Real,
            PapyrusValueKind.Int => arguments[index].Integer,
            _ => fallback,
        };
}

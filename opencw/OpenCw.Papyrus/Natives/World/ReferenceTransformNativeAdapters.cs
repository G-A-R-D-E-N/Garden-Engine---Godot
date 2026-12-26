using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Scenes;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IReferenceTransformHost
{
    bool SetPosition(string refKey, double x, double y, double z);
    bool SetAngle(string refKey, double x, double y, double z);
    bool SetScale(string refKey, double scale);
    double? ScaleOf(string refKey);
    string? ResolveAlias(string questKey, int aliasId);
    void Warn(string message);
}

public sealed class ReferenceTransformNativeAdapters(IScriptHost host, IReferenceTransformHost transforms)
{
    public static readonly IReadOnlyList<string> Functions = ["SetPosition", "SetAngle", "SetScale", "GetScale"];

    public void Bind()
    {
        foreach (var function in Functions)
            host.TryRegisterNative(new NativeId("ObjectReference", function),
                (receiver, arguments) => Call(function, receiver, arguments), NativeTargetKind.EngineObject);
    }

    private PapyrusValue Call(string function, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        try
        {
            var self = receiver.Reference is EngineObjectReference { Owner: null, Identity: "player" }
                ? SceneRuntime.PlayerRefKey
                : NativeReferenceKeys.RefKey(receiver, transforms.ResolveAlias);
            if (function == "GetScale") return PapyrusValue.FromFloat(transforms.ScaleOf(self)
                ?? throw new InvalidOperationException($"{self} has no placed record or stored scale"));
            var applied = function switch
            {
                "SetPosition" => transforms.SetPosition(self, Number(arguments, 0), Number(arguments, 1), Number(arguments, 2)),
                "SetAngle" => transforms.SetAngle(self, Number(arguments, 0), Number(arguments, 1), Number(arguments, 2)),
                _ => transforms.SetScale(self, Number(arguments, 0)),
            };
            if (!applied) transforms.Warn($"ObjectReference.{function}: {self} was not changed");
        }
        catch (InvalidOperationException ex)
        {
            transforms.Warn($"ObjectReference.{function}: {ex.Message}");
        }
        return PapyrusValue.None;
    }

    private static double Number(IReadOnlyList<PapyrusValue> arguments, int index)
    {
        if (index >= arguments.Count) throw new InvalidOperationException("an argument is missing");
        var value = arguments[index].Kind switch
        {
            PapyrusValueKind.Float => arguments[index].Real,
            PapyrusValueKind.Int => arguments[index].Integer,
            _ => throw new InvalidOperationException("the argument is not a number"),
        };
        return double.IsFinite(value) ? value : throw new InvalidOperationException("the argument is not a finite number");
    }
}

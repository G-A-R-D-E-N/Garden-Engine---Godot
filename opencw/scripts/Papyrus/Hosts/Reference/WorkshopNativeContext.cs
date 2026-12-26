using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed record WorkshopNativeContext(IScriptHost Host, IEngineServices Services, IReferenceOwnerRecords Owners, Node HostNode)
{
    public void Reg(string script, string function, Func<PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> body, NativeTargetKind kind = NativeTargetKind.EngineObject)
    {
        if (!Host.TryRegisterNative(new NativeId(script, function), body, kind))
            GD.PushWarning($"[Papyrus] {script}.{function} was already registered, the existing handler was kept");
    }

    public string Self(PapyrusValue receiver) => NativeReferenceKeys.RefKey(receiver, Owners.ResolveAlias);
}

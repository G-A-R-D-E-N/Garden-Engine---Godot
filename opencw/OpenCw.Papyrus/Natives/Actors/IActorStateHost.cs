using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IActorStateHost
{
    bool ReevaluatePackage(string actorKey) => false;
    double? ReadActorValueBase(string reference, string value, out string source)
    {
        source = "";
        return null;
    }
    IReadOnlyList<EngineObjectReference> CombatTargetsOf(string actorKey) => Array.Empty<EngineObjectReference>();
    void Log(string message) { }
}

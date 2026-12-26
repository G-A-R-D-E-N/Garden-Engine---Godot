using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

internal static class ChargenAnimationVariableApply
{
    public static bool Apply(IActorPresentationHost presentation, string actor, string function,
        IReadOnlyList<PapyrusValue> arguments, out PapyrusValue answer)
    {
        string Arg(int index) => index < arguments.Count && arguments[index].Kind == PapyrusValueKind.String
            ? arguments[index].Text ?? ""
            : "";
        answer = PapyrusValue.None;
        if (function == "SetAnimationVariableFloat")
            return arguments.Count > 1 && presentation.SetAnimationVariableFloat(actor, Arg(0),
                arguments[1].Kind == PapyrusValueKind.Int ? arguments[1].Integer : arguments[1].Real);
        if (function == "SetAnimationVariableInt")
            return arguments.Count > 1 && presentation.SetAnimationVariableInt(actor, Arg(0),
                arguments[1].Kind == PapyrusValueKind.Float ? (int)arguments[1].Real : (int)arguments[1].Integer);
        if (function == "SetAnimationVariableBool")
            return arguments.Count > 1 && presentation.SetAnimationVariableBool(actor, Arg(0),
                arguments[1].Kind == PapyrusValueKind.Bool ? arguments[1].Flag : arguments[1].Integer != 0);
        if (function == "SendAnimationEvent")
            return presentation.SendAnimationEvent(actor, Arg(0));
        if (function == "GetAnimationVariableFloat")
        {
            if (!presentation.TryGetAnimationVariable(actor, Arg(0), out var f)) return false;
            answer = PapyrusValue.FromFloat(f);
            return true;
        }
        if (function == "GetAnimationVariableInt")
        {
            if (!presentation.TryGetAnimationVariable(actor, Arg(0), out var i)) return false;
            answer = PapyrusValue.FromInt((int)i);
            return true;
        }
        if (function == "GetAnimationVariableBool")
        {
            if (!presentation.TryGetAnimationVariable(actor, Arg(0), out var b)) return false;
            answer = PapyrusValue.FromBool(b != 0);
            return true;
        }
        return false;
    }
}

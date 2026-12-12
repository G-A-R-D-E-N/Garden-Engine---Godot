using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.Services.Audio;

public static class ObjectLoopSounds
{
    private static readonly Dictionary<string, string> SignatureByBaseType = new(StringComparer.Ordinal)
    {
        ["MovableStatic"] = "MSTT",
        ["Activator"] = "ACTI",
        ["TalkingActivator"] = "TACT",
    };

    public static bool MayLoop(string? baseType) => baseType is not null && SignatureByBaseType.ContainsKey(baseType);

    public static string? FieldPath(string? signature) =>
        signature is not null && SignatureByBaseType.Values.Contains(signature, StringComparer.Ordinal) ? signature + "\\LoopingSound" : null;
}

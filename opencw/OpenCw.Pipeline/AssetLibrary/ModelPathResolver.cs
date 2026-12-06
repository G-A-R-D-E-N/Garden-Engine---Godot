using System;

namespace OpenCommonwealth.Services;

// Invariant: the converter and the cell compiler must agree on this mapping, so both call here.
public static class ModelPathResolver
{
    public static string? PrimaryModelPath(Radicle.Interop.RadicleEnvironment env, Radicle.Interop.Record rec) =>
        env.PrimaryModelPath(rec);

    public static bool IsNif(string? file) =>
        !string.IsNullOrWhiteSpace(file) && file!.EndsWith(".nif", StringComparison.OrdinalIgnoreCase);
}

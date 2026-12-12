using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Records;

public static class ConverterRecordReads
{
    public static string RecordId(Radicle.Interop.RadicleEnvironment env, Radicle.Interop.Record rec) =>
        RecordKey.Format(env.Info(rec).FormKey);

    public static string? ModelPath(IRecordReader reader, string id, Func<string?> nativeModelPath)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(nativeModelPath);
        var signature = reader.Signature(id);
        var scalar = signature is { } sig ? reader.Scalar(id, sig + "\\Model") : null;
        return !string.IsNullOrWhiteSpace(scalar) ? scalar : nativeModelPath();
    }

    public static string SignatureOr(IRecordReader reader, string id, Func<string?> nativeSignature)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(nativeSignature);
        return reader.Signature(id) ?? nativeSignature();
    }

    public static void AddStaticLodMeshes(IRecordReader reader, string id, HashSet<string> set, Func<string, IEnumerable<string>> lodMeshes)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(lodMeshes);
        if (reader.Signature(id) != "STAT") return;
        foreach (var mesh in lodMeshes(id))
            if (!string.IsNullOrWhiteSpace(mesh)) set.Add(mesh);
    }
}

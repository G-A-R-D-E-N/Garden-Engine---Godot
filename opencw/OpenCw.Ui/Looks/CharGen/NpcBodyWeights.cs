using System;
using OpenCommonwealth.Services.Ui.Records;

namespace OpenCommonwealth.Services.Ui.Looks;

internal static class NpcBodyWeights
{
    internal static BodyWeights? Read(IRecordReader reader, string id)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return RadicleBodyWeights.Read(reader, id) is { } raw ? BodyTriangleMath.Normalize(raw.Thin, raw.Muscular, raw.Large) : null;
    }
}

namespace OpenCommonwealth.Services.Combat
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Records;
using global::OpenCommonwealth.Services.Ui.Vats;
using global::Radicle.Interop;

public static class RagdollRecordSettings
{
    public static RagdollGmsts Read(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return RagdollGmsts.Read(editorId => reader.FindEditorId(editorId, "GMST") is { } id ? reader.Scalar(id, GmstSettings.FloatPath) : null);
    }

    public static IReadOnlyList<BodyPartData>? Parts(IBodyPartSource source, string actorBaseKey)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Parts(actorBaseKey) is not { } rows) return null;
        return rows.Select(row => new BodyPartData(row.PartType, row.Node, row.Name, row.DamageMult, row.Flags, row.HealthPercent, row.GeometrySegmentIndex)).ToArray();
    }

    public static IRagdollDismemberService Create(IBodyPartSource? source, IRecordReader? reader)
    {
        if (source is null || reader is null) return RagdollDismemberService.Unavailable;
        var gmsts = Read(reader);
        return new RagdollDismemberService(actorBaseKey => Parts(source, actorBaseKey), gmsts);
    }
}
}

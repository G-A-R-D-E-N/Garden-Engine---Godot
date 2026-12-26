using System;
using OpenCommonwealth.Services.Physics;

namespace OpenCommonwealth.Services.Ui.Records;

public static class SwimRecordSettings
{
    public static SwimSettings ReadSwim(IRecordReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return SwimSettings.Read(editorId => GmstSettings.FloatValue(reader, editorId));
    }
}

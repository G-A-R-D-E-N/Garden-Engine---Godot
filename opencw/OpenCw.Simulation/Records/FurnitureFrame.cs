using System;
using Radicle.Interop;

namespace OpenCommonwealth.Services.Ui.Records;

public static class FurnitureFrame
{
    public const string KeywordEditorId = "FurnitureTypePowerArmor";

    public static bool IsPowerArmorFrame(uint recordFlags, bool frameKeyword) =>
        frameKeyword || ((FurnitureRecordFlag)recordFlags & FurnitureRecordFlag.PowerArmor) != 0;

    public static bool Of(RadicleEnvironment env, Record record)
    {
        var info = env.Info(record);
        return info.Signature == "FURN" && IsPowerArmorFrame(info.RecordFlags, HasFrameKeyword(env, record));
    }

    private static bool HasFrameKeyword(RadicleEnvironment env, Record record)
    {
        if (RadicleEditorIdIndex.Find(env, KeywordEditorId, "KYWD") is not { } keyword)
            return false;
        try { return env.RecordKeywords(record).Contains(env.Info(keyword).FormKey); }
        catch (RadicleException) { return false; }
    }
}

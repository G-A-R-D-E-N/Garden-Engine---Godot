using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workshop;

namespace OpenCommonwealth.Services.Ui.Workbench;

public static class CraftingXp
{
    public const string Cooking = "fCookingExp";
    public const string Mod = "fWorkbenchExperience";
    public const string Workshop = "fWorkshopExperience";

    // Constraint: Fallout4.exe 1.10.163 0x1401FC400 (workshop, 0..Max) and 0x140B1A6F0 (bench, none for value 0, else 1..Max); a missing GMST awards nothing.
    public static int For(IRecordReader reader, string setting, IReadOnlyList<WorkshopMaterial> materials)
    {
        if (GmstSettings.FloatOrNull(reader, setting + "Base") is not { } start
            || GmstSettings.FloatOrNull(reader, setting + "Mult") is not { } mult
            || GmstSettings.FloatOrNull(reader, setting + "Max") is not { } max) return 0;
        var items = new RecordItems(reader);
        var value = 0L;
        foreach (var material in materials) value = Math.Min(value + (long)(items.Find(material.Id)?.Value ?? 0) * material.Needed, int.MaxValue);
        return Of(value, start, mult, max, setting == Workshop ? 0 : 1);
    }

    public static int Of(long value, float start, float mult, float max, int floor) =>
        value == 0 && floor > 0 ? 0 : (int)Math.Min(Math.Max(MathF.Floor(value * mult + start), floor), max);
}

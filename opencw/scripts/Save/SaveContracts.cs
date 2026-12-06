using Godot;
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Save;

namespace OpenCommonwealth;

internal static class SaveSlotConstants
{
    public const string DefaultDirectory = "user://saves";
    public const string QuickSlot = OpenCommonwealth.Core.SaveSlotNames.QuickSlot;
    public const string AutoSlot = "autosave";
}

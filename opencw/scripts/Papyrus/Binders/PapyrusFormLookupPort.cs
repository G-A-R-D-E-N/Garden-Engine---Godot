using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;

namespace OpenCommonwealth;

internal readonly record struct PapyrusFormLookupPort(
    Func<string, (string Key, string? Signature)?> Resolve,
    Func<string, double?> GlobalValue,
    EquipSlotReader EquipSlot,
    Func<string, IReadOnlyCollection<string>?> Keywords);

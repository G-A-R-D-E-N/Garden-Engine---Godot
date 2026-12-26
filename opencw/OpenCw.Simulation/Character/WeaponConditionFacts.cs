namespace OpenCommonwealth.Services.Ui.Character
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Papyrus.LiveState;
    using global::OpenCommonwealth.Services.Ui.Records;
    using FormKey = global::Radicle.Interop.FormKey;

    public sealed class WeaponConditionFacts(string? id, IReadOnlyList<string> keywords) : IConditionFacts
    {
        public bool? HasKeyword(FormKey keyword) => keywords.Contains(RecordKey.Format(keyword), StringComparer.OrdinalIgnoreCase);

        public bool? IsId(FormKey form) => id is null ? null : string.Equals(RecordKey.Format(form), id, StringComparison.OrdinalIgnoreCase);
    }
}

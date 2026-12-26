namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::System.Linq;
    using global::OpenCommonwealth.Services.Interaction;
    using global::Radicle.Interop;

    public static class PackageRecordRows
    {
        public const string PackageSignature = "PACK";
        public const string NpcSignature = "NPC_";
        private const byte UseGlobalFlag = 0x04;
        private static readonly ushort GetGlobalValueFunction =
            Radicle.Interop.ConditionFunctions.Id("GetGlobalValue") ?? 0;

        public static bool IsPackage(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return reader.Signature(id) == PackageSignature;
        }

        public static bool HasRecord(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return reader.Signature(id) is not null;
        }

        public static FormKey? PlayerBaseKey(IRecordReader reader)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return reader.FindEditorId(PlayerIdentity.BaseEditorId, NpcSignature) is { } id
                && RecordKey.TryParse(id, out var plugin, out var local)
                ? new FormKey(plugin, local)
                : null;
        }

        public static IReadOnlyList<RecordCondition>? PackageConditions(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return reader.Conditions(id);
        }

        public static FormKey[] ConditionGlobals(IReadOnlyList<RecordCondition> conditions)
        {
            ArgumentNullException.ThrowIfNull(conditions);
            var globals = new HashSet<FormKey>();
            foreach (var condition in conditions)
            {
                if (condition.Row.Function == GetGlobalValueFunction && condition.Param1 is { } param)
                    globals.Add(param);
                if ((condition.Row.FlagsByte & UseGlobalFlag) != 0 && condition.Global is { } global)
                    globals.Add(global);
            }
            return globals.ToArray();
        }
    }
}

namespace OpenCommonwealth.Services.Ui.Records
{
    using global::System;
    using global::System.Collections.Generic;
    using global::Radicle.Interop;

    public static class BakerRecordFacts
    {
        public const string NpcSignature = "NPC_";
        public const string ArmorSignature = "ARMO";
        public const string OutfitSignature = "OTFT";
        public const string WorldspaceSignature = "WRLD";
        public const string RacePath = "NPC_\\Race";
        public const string RaceLinkSubrecord = "RNAM";

        public static bool IsNpc(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return string.Equals(reader.Signature(id), NpcSignature, StringComparison.Ordinal);
        }

        public static bool IsArmor(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return string.Equals(reader.Signature(id), ArmorSignature, StringComparison.Ordinal);
        }

        public static bool IsOutfit(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return string.Equals(reader.Signature(id), OutfitSignature, StringComparison.Ordinal);
        }

        public static string? RaceLink(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            var linked = reader.FormLinks(id, RaceLinkSubrecord);
            if (linked is { Count: > 0 } && RecordKey.FormatNonZero(linked[0]) is { } race)
                return race;
            return RecordKey.FormatNonZero(reader.Scalar(id, RacePath));
        }

        public static string? ResolveWorldspace(IRecordReader reader, string idOrEditorId)
        {
            ArgumentNullException.ThrowIfNull(reader);
            if (string.IsNullOrWhiteSpace(idOrEditorId))
                return null;
            var id = idOrEditorId.Trim();
            if (RecordKey.TryParse(id, out var plugin, out var local))
                return RecordKey.Format(plugin, local);
            return reader.FindEditorId(id, WorldspaceSignature);
        }

        public static bool IsKnown(IRecordReader reader, string id)
        {
            ArgumentNullException.ThrowIfNull(reader);
            return reader.Signature(id) is not null;
        }

        public static IReadOnlyList<string> ArmorIds(IRecordReader reader, IEnumerable<string> ids)
        {
            ArgumentNullException.ThrowIfNull(reader);
            ArgumentNullException.ThrowIfNull(ids);
            var armors = new List<string>();
            foreach (var id in ids)
                if (IsArmor(reader, id))
                    armors.Add(id);
            return armors;
        }

        public static NpcVisual NpcVisual(IRecordSource records, Record record, ushort level, ulong seed)
        {
            ArgumentNullException.ThrowIfNull(records);
            return records.Environment.NpcVisual(record, level, seed);
        }

        public static NpcFaceGen NpcFaceGen(IRecordSource records, Record record, ushort level, ulong seed)
        {
            ArgumentNullException.ThrowIfNull(records);
            return records.Environment.NpcFaceGen(record, level, seed);
        }

        public static ArmorAddons ArmorAddons(IRecordSource records, Record record, FormKey race, bool female, bool firstPerson = false)
        {
            ArgumentNullException.ThrowIfNull(records);
            return records.Environment.ArmorAddons(record, race, female, firstPerson);
        }

        public static Record? Winner(IRecordSource records, FormKey key)
        {
            ArgumentNullException.ThrowIfNull(records);
            return records.Environment.Winner(key);
        }

        public static RecordInfo Info(IRecordSource records, Record record)
        {
            ArgumentNullException.ThrowIfNull(records);
            return records.Environment.Info(record);
        }
    }
}

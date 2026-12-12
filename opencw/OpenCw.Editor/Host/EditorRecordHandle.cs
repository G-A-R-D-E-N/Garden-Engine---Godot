#if TOOLS
using System;
using OpenCommonwealth.Services;

namespace OpenCommonwealth.Editor;

public sealed class EditorRecordHandle
{
    private readonly RecordSource _records;

    internal EditorRecordHandle(RecordSource records)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
    }

    public static EditorRecordHandle FromSource(RecordSource records) => new(records);

    public RecordSource Records => _records;

    public static EditorRecordHandle? Active => EditorRecordSession.ActiveRecords is { } records
        ? new EditorRecordHandle(records)
        : null;

    public static EditorRecordHandle Current => new(EditorRecordSession.Records);

    public static bool Same(EditorRecordHandle? left, EditorRecordHandle? right) =>
        left != null && right != null && ReferenceEquals(left._records, right._records);

    public bool IsCurrent => EditorRecordSession.IsCurrent(_records);
}
#endif

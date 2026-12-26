using System;

namespace OpenCommonwealth.Services;

public sealed class DirectProgress<T> : IProgress<T>
{
    private readonly Action<T> _report;

    public DirectProgress(Action<T> report)
    {
        ArgumentNullException.ThrowIfNull(report);
        _report = report;
    }

    public void Report(T value) => _report(value);
}

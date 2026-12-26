using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenCommonwealth.Core.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

public sealed class DiagnosticsRingBufferTests
{
    private static DiagnosticEvent MakeEvent(long seq, DiagnosticCategory category, string code = "Test") =>
        new(seq, DateTimeOffset.UtcNow, category, DiagnosticSeverity.Info, code, $"msg-{seq}", Array.Empty<DiagnosticField>());

    [Fact]
    public void RejectsNonPositiveCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiagnosticsRingBuffer(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DiagnosticsRingBuffer(-5));
    }

    [Fact]
    public void PreservesFifoOrderAndEvictsOldestWhenFull()
    {
        var buffer = new DiagnosticsRingBuffer(3);

        buffer.Add(MakeEvent(1, DiagnosticCategory.FrameHitch));
        buffer.Add(MakeEvent(2, DiagnosticCategory.AiNav));
        buffer.Add(MakeEvent(3, DiagnosticCategory.Anim));
        buffer.Add(MakeEvent(4, DiagnosticCategory.Interact));
        buffer.Add(MakeEvent(5, DiagnosticCategory.Media));

        Assert.Equal(3, buffer.Capacity);
        Assert.Equal(3, buffer.Count);
        Assert.Equal(5, buffer.TotalRecorded);
        Assert.Equal(2, buffer.DroppedCount);

        var snapshot = buffer.Snapshot();
        Assert.Equal(new long[] { 3, 4, 5 }, snapshot.Select(e => e.Sequence).ToArray());
    }

    [Fact]
    public void FiltersByCategoryBitmaskAndRespectsMaxCount()
    {
        var buffer = new DiagnosticsRingBuffer(16);
        buffer.Add(MakeEvent(1, DiagnosticCategory.FrameHitch));
        buffer.Add(MakeEvent(2, DiagnosticCategory.AiNav));
        buffer.Add(MakeEvent(3, DiagnosticCategory.Anim));
        buffer.Add(MakeEvent(4, DiagnosticCategory.AiNav));
        buffer.Add(MakeEvent(5, DiagnosticCategory.Spawn));
        buffer.Add(MakeEvent(6, DiagnosticCategory.AiNav));

        var aiOnly = buffer.Snapshot(DiagnosticCategory.AiNav);
        Assert.Equal(new long[] { 2, 4, 6 }, aiOnly.Select(e => e.Sequence).ToArray());

        var aiLastTwo = buffer.Snapshot(DiagnosticCategory.AiNav, maxCount: 2);
        Assert.Equal(new long[] { 4, 6 }, aiLastTwo.Select(e => e.Sequence).ToArray());

        var combined = buffer.Snapshot(DiagnosticCategory.FrameHitch | DiagnosticCategory.Spawn);
        Assert.Equal(new long[] { 1, 5 }, combined.Select(e => e.Sequence).ToArray());

        Assert.Empty(buffer.Snapshot(DiagnosticCategory.None));
    }

    [Fact]
    public void ClearResetsCountsAndEntries()
    {
        var buffer = new DiagnosticsRingBuffer(2);
        buffer.Add(MakeEvent(1, DiagnosticCategory.Spawn));
        buffer.Add(MakeEvent(2, DiagnosticCategory.Spawn));
        buffer.Add(MakeEvent(3, DiagnosticCategory.Spawn));

        buffer.Clear();

        Assert.Equal(0, buffer.Count);
        Assert.Equal(0, buffer.TotalRecorded);
        Assert.Equal(0, buffer.DroppedCount);
        Assert.Empty(buffer.Snapshot());
    }

    [Fact]
    public async Task HandlesConcurrentWritesSafely()
    {
        var buffer = new DiagnosticsRingBuffer(64);
        var tasks = new List<Task>();
        for (int t = 0; t < 8; t++)
        {
            int worker = t;
            tasks.Add(Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                    buffer.Add(MakeEvent((worker * 100L) + i, DiagnosticCategory.AiNav));
            }));
        }

        await Task.WhenAll(tasks);

        Assert.Equal(64, buffer.Count);
        Assert.Equal(800, buffer.TotalRecorded);
        Assert.Equal(736, buffer.DroppedCount);
        Assert.Equal(64, buffer.Snapshot().Count);
    }
}

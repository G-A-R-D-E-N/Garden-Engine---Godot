using System;
using OpenCommonwealth.Core.Diagnostics;
using Xunit;

namespace OpenCommonwealth.Tests.Diagnostics;

public sealed class DiagnosticCategoryAndFormattingTests
{
    [Theory]
    [InlineData(DiagnosticCategory.None, "None")]
    [InlineData(DiagnosticCategory.FrameHitch, "FrameHitch")]
    [InlineData(DiagnosticCategory.AiNav, "AiNav")]
    [InlineData(DiagnosticCategory.Anim, "Anim")]
    [InlineData(DiagnosticCategory.Interact, "Interact")]
    [InlineData(DiagnosticCategory.Media, "Media")]
    [InlineData(DiagnosticCategory.Spawn, "Spawn")]
    [InlineData(DiagnosticCategory.All, "All")]
    [InlineData(DiagnosticCategory.AiNav | DiagnosticCategory.Spawn, "AiNav,Spawn")]
    public void FormatsCategoriesDeterministically(DiagnosticCategory category, string expected)
    {
        Assert.Equal(expected, DiagnosticCategoryNames.Format(category));
    }

    [Theory]
    [InlineData("all", DiagnosticCategory.All)]
    [InlineData("*", DiagnosticCategory.All)]
    [InlineData("none", DiagnosticCategory.None)]
    [InlineData("off", DiagnosticCategory.None)]
    [InlineData("FrameHitch,AiNav", DiagnosticCategory.FrameHitch | DiagnosticCategory.AiNav)]
    [InlineData("anim | media; interact", DiagnosticCategory.Anim | DiagnosticCategory.Media | DiagnosticCategory.Interact)]
    [InlineData("All,-Anim,-Media", DiagnosticCategory.FrameHitch | DiagnosticCategory.AiNav | DiagnosticCategory.Interact | DiagnosticCategory.Spawn)]
    [InlineData("-FrameHitch", DiagnosticCategory.AiNav | DiagnosticCategory.Anim | DiagnosticCategory.Interact | DiagnosticCategory.Media | DiagnosticCategory.Spawn)]
    public void ParsesValidCategoryExpressions(string raw, DiagnosticCategory expected)
    {
        Assert.True(DiagnosticCategoryNames.TryParse(raw, out var parsed));
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UnknownCategory")]
    [InlineData("AiNav,Bogus")]
    public void RejectsInvalidCategoryExpressions(string? raw)
    {
        Assert.False(DiagnosticCategoryNames.TryParse(raw, out _));
    }

    [Fact]
    public void FormatterProducesSingleLineGreppableOutputWithFields()
    {
        var entry = new DiagnosticEvent(
            1,
            DateTimeOffset.UnixEpoch,
            DiagnosticCategory.Interact,
            DiagnosticSeverity.Warn,
            "InteractRejected",
            "Rejected\nmultiline\r\nmessage",
            [
                new DiagnosticField("target", "CribRef"),
                new DiagnosticField("reason", "NoCollider"),
            ]);

        string formatted = DiagnosticFormatter.Format(entry);

        Assert.Equal(
            "[Diag:Interact] [Warn] InteractRejected: Rejected multiline message | target=CribRef reason=NoCollider",
            formatted);
        Assert.DoesNotContain('\n', formatted);
        Assert.DoesNotContain('\r', formatted);
    }
}

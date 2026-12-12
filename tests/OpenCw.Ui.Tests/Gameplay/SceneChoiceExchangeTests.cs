using OpenCommonwealth.Core;
using Xunit;

namespace OpenCw.Ui.Tests.Gameplay;

public sealed class SceneChoiceExchangeTests
{
    [Fact]
    public void Exchange_waits_for_pick_then_drains_lines_with_completion_and_missing_audio_floor()
    {
        var exchange = new SceneChoiceExchange<string>();
        exchange.Enqueue("player");
        exchange.Enqueue("reply");

        Assert.False(exchange.Picked);
        Assert.False(exchange.TryAdvance(1.0, currentLineCompleted: false, out _, out bool doneBeforePick));
        Assert.False(doneBeforePick);

        exchange.MarkPicked();
        Assert.True(exchange.Picked);
        Assert.True(exchange.TryAdvance(0.1, currentLineCompleted: false, out var first, out bool done1));
        Assert.False(done1);
        Assert.Equal("player", first);

        exchange.ApplyOutcome(endsScene: false, missingAudio: true, seconds: 0.5, hasCompletion: false);
        Assert.False(exchange.TryAdvance(1.5, currentLineCompleted: false, out _, out bool done2));
        Assert.False(done2);

        Assert.True(exchange.TryAdvance(0.5, currentLineCompleted: false, out var second, out bool done3));
        Assert.False(done3);
        Assert.Equal("reply", second);

        exchange.ApplyOutcome(endsScene: false, missingAudio: false, seconds: 0.2, hasCompletion: true);
        Assert.False(exchange.TryAdvance(5.0, currentLineCompleted: false, out _, out bool done4));
        Assert.False(done4);

        Assert.False(exchange.TryAdvance(0.1, currentLineCompleted: true, out var third, out bool done5));
        Assert.Null(third);
        Assert.True(done5);
    }

    [Fact]
    public void EndsScene_clears_remaining_lines_and_rules_resolve_labels_and_text()
    {
        var exchange = new SceneChoiceExchange<string>();
        exchange.Enqueue("first");
        exchange.Enqueue("second");
        exchange.MarkPicked();

        Assert.True(exchange.TryAdvance(0.1, currentLineCompleted: false, out var first, out _));
        Assert.Equal("first", first);
        exchange.ApplyOutcome(endsScene: true, missingAudio: false, seconds: 0.5, hasCompletion: false);

        Assert.False(exchange.TryAdvance(0.5, currentLineCompleted: false, out var next, out bool done));
        Assert.Null(next);
        Assert.True(done);

        Assert.Equal("Prompt", SceneChoiceRules.ResolveReplyLabel("Prompt", "Name", "Key"));
        Assert.Equal("Name", SceneChoiceRules.ResolveReplyLabel("   ", "Name", "Key"));
        Assert.Equal("Key", SceneChoiceRules.ResolveReplyLabel(null, null, "Key"));
        Assert.False(SceneChoiceRules.HasSpokenText(new string?[] { null, "", "   " }));
        Assert.True(SceneChoiceRules.HasSpokenText(new string?[] { null, "Hello" }));
    }
}

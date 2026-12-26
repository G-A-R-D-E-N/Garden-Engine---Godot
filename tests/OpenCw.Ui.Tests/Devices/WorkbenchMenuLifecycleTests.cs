using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Workbench;
using Xunit;

namespace OpenCw.Ui.Tests.Devices;

public sealed class WorkbenchMenuLifecycleTests
{
    [Fact]
    public void Open_WhenRejected_DetachesBeforeCleanupAndSkipsOpenCallbacks()
    {
        var events = new List<string>();
        bool opened = MenuOpenLifecycle.Open(
            () =>
            {
                events.Add("open");
                return false;
            },
            () => events.Add("attach"),
            () => events.Add("detach"),
            () => events.Add("cleanup"),
            _ => events.Add("bindClose"),
            () => events.Add("onOpened"));

        Assert.False(opened);
        Assert.Equal(new[] { "attach", "open", "detach", "cleanup" }, events);
    }

    [Fact]
    public void Open_WhenAccepted_RunsOpenedAndDetachesOnClose()
    {
        var events = new List<string>();
        Action? closeHook = null;
        bool opened = MenuOpenLifecycle.Open(
            () =>
            {
                events.Add("open");
                return true;
            },
            () => events.Add("attach"),
            () => events.Add("detach"),
            () => events.Add("cleanup"),
            detach =>
            {
                events.Add("bindClose");
                closeHook = detach;
            },
            () => events.Add("onOpened"));

        Assert.True(opened);
        Assert.NotNull(closeHook);
        Assert.Equal(new[] { "attach", "open", "onOpened", "bindClose" }, events);

        closeHook!();
        Assert.Equal(new[] { "attach", "open", "onOpened", "bindClose", "detach" }, events);
    }

    [Theory]
    [InlineData("onOpened")]
    [InlineData("bindClose")]
    public void Open_WhenPostOpenCallbackThrows_DetachesWithoutRejectingMenu(string failingCallback)
    {
        var events = new List<string>();
        var failure = new InvalidOperationException(failingCallback);

        void RunCallback(string name)
        {
            events.Add(name);
            if (name == failingCallback) throw failure;
        }

        var thrown = Assert.Throws<InvalidOperationException>(() => MenuOpenLifecycle.Open(
            () => true,
            () => events.Add("attach"),
            () => events.Add("detach"),
            () => events.Add("cleanup"),
            _ => RunCallback("bindClose"),
            () => RunCallback("onOpened")));

        Assert.Same(failure, thrown);
        Assert.Equal(failingCallback == "onOpened"
            ? new[] { "attach", "onOpened", "detach" }
            : new[] { "attach", "onOpened", "bindClose", "detach" }, events);
    }

    [Fact]
    public void Open_WhenOpenThrows_DetachesAndRunsCleanup()
    {
        var events = new List<string>();
        Assert.Throws<InvalidOperationException>(() => MenuOpenLifecycle.Open(
            () =>
            {
                events.Add("open");
                throw new InvalidOperationException("boom");
            },
            () => events.Add("attach"),
            () => events.Add("detach"),
            () => events.Add("cleanup"),
            _ => events.Add("bindClose"),
            () => events.Add("onOpened")));

        Assert.Equal(new[] { "attach", "open", "detach", "cleanup" }, events);
    }
}

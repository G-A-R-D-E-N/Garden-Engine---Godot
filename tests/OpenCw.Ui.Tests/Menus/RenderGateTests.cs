using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Settings;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class RenderGateTests
{
    private sealed class MemoryStore : IFileStore
    {
        private readonly Dictionary<string, string> _files = new();
        public bool Exists(string name) => _files.ContainsKey(name);
        public string? ReadAllText(string name) => _files.GetValueOrDefault(name);
        public bool WriteAllText(string name, string contents)
        {
            _files[name] = contents;
            return true;
        }
    }

    [Fact]
    public void KeyBindingRevisionAdvancesOnEveryRebindAndStaysPutWhenIdle()
    {
        var keys = new KeyBindingModel([new BindableAction("interact", "Interact", "General", KeyboardPrimary: "E")], new MemoryStore());
        var start = keys.Revision;
        Assert.Equal(start, keys.Revision);
        keys.BeginCapture("interact", InputDevice.Keyboard, BindingSlot.Primary);
        keys.Capture("F9");
        Assert.True(keys.Revision > start);
        Assert.Equal("F9", keys.Get("interact", InputDevice.Keyboard, BindingSlot.Primary));
    }

    [Fact]
    public void ChangeGateFiresOnFirstKeyAndEveryRealChangeButNotWhenIdle()
    {
        var gate = new ChangeGate<(int Tab, int First)>();
        Assert.True(gate.Changed((1, 0)));
        Assert.False(gate.Changed((1, 0)));
        Assert.False(gate.Changed((1, 0)));
        Assert.True(gate.Changed((1, 1)));
        Assert.True(gate.Changed((2, 1)));
        Assert.False(gate.Changed((2, 1)));
        Assert.True(gate.Changed((1, 1)));
    }

    [Fact]
    public void RevisionCacheReadsOncePerRevisionAndRereadsOnChange()
    {
        var reads = 0;
        var label = "E";
        var cache = new RevisionCache<string>(() =>
        {
            reads++;
            return label;
        });
        Assert.Equal("E", cache.Get(0));
        Assert.Equal("E", cache.Get(0));
        Assert.Equal(1, reads);
        label = "F";
        Assert.Equal("E", cache.Get(0));
        Assert.Equal("F", cache.Get(1));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void ListContentComparesByContentAndLength()
    {
        Assert.True(ListContent.SameItems(new List<int> { 1, 2 }, new List<int> { 1, 2 }));
        Assert.False(ListContent.SameItems(new List<int> { 1, 2 }, new List<int> { 1, 3 }));
        Assert.False(ListContent.SameItems(new List<int> { 1 }, new List<int> { 1, 2 }));
        Assert.True(ListContent.SameItems(new List<int>(), new List<int>()));
    }
}

}

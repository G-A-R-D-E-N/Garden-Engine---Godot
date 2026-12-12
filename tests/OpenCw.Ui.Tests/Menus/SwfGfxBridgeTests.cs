using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;
using OpenCommonwealth.Services.Ui.Swf;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class SwfGfxBridgeTests
{
    [Fact]
    public void RootPrefixStripsAndTextRoundTrips()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TrySet("root1.HUD.Items.textField.text", EngineValue.FromString("Caps")));
        Assert.True(bridge.TryGet("root.HUD.Items.textField.text", out var value));
        Assert.Equal("Caps", value.AsString());
        Assert.Equal("Caps", target.Text["HUD/Items/textField"]);
    }

    [Fact]
    public void VisibleAndAlphaClamp()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TrySet("HUD/Panel.visible", EngineValue.FromBool(false)));
        Assert.True(bridge.TrySet("HUD/Panel.alpha", EngineValue.FromFloat(2.5)));
        Assert.True(bridge.TryGet("HUD.Panel.visible", out var visible));
        Assert.False(visible.AsBool());
        Assert.True(bridge.TryGet("HUD.Panel.alpha", out var alpha));
        Assert.Equal(1.0, alpha.AsDouble());
        Assert.Equal(1.0, target.Alpha["HUD/Panel"]);
    }

    [Fact]
    public void GotoAndStopNumericIsOneBased()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TryInvoke("root1.HUD.Panel.gotoAndStop", new[] { EngineValue.FromInt(3) }, out _));
        Assert.True(bridge.TryGet("HUD.Panel.currentFrame", out var frame));
        Assert.Equal(3, frame.AsInt64());
        Assert.Equal(new SwfFrameDirective(2, false), bridge.Frames["HUD/Panel"]);
    }

    [Fact]
    public void GotoAndPlayLabelResolves()
    {
        var target = new FakeTarget();
        target.Labels[("HUD/Panel", "ready")] = 4;
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TryInvoke("HUD.Panel.gotoAndPlay", new[] { EngineValue.FromString("ready") }, out _));
        Assert.Equal(new SwfFrameDirective(4, true), bridge.Frames["HUD/Panel"]);
    }

    [Fact]
    public void PlayStopNextPrevAdvance()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TryInvoke("HUD.Panel.play", Array.Empty<EngineValue>(), out _));
        Assert.True(bridge.TryInvoke("HUD.Panel.nextFrame", Array.Empty<EngineValue>(), out _));
        Assert.Equal(new SwfFrameDirective(1, true), bridge.Frames["HUD/Panel"]);
        Assert.True(bridge.TryInvoke("HUD.Panel.prevFrame", Array.Empty<EngineValue>(), out _));
        Assert.Equal(new SwfFrameDirective(0, true), bridge.Frames["HUD/Panel"]);
        Assert.True(bridge.TryInvoke("HUD.Panel.stop", Array.Empty<EngineValue>(), out _));
        Assert.Equal(new SwfFrameDirective(0, false), bridge.Frames["HUD/Panel"]);
    }

    [Fact]
    public void TotalFramesReadsTarget()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);
        Assert.True(bridge.TryGet("HUD.Panel.totalFrames", out var total));
        Assert.Equal(5, total.AsInt64());
    }

    [Fact]
    public void CodeObjCallbackDispatches()
    {
        var bridge = new SwfGfxBridge(new FakeTarget());
        bridge.RegisterExternalCallback("BGSCodeObj.RefreshHud", args => EngineValue.FromString("ok" + args.Count));
        Assert.True(bridge.InvokeFromSwf("flash.external.ExternalInterface.call", new[] { EngineValue.FromString("BGSCodeObj.RefreshHud") }, out var result));
        Assert.Equal("ok0", result.AsString());
    }

    [Fact]
    public void BindingsCarryOverridesAndSignatureChanges()
    {
        var bridge = new SwfGfxBridge(new FakeTarget());
        Assert.True(bridge.TrySet("HUD.Panel.visible", EngineValue.FromBool(false)));
        Assert.True(bridge.TrySet("HUD.Panel.alpha", EngineValue.FromFloat(0.5)));
        Assert.True(bridge.TrySet("HUD.Panel.text", EngineValue.FromString("hello")));
        Assert.True(bridge.TryInvoke("HUD.Panel.gotoAndStop", new[] { EngineValue.FromInt(2) }, out _));
        var bindings = bridge.ToBindings(new SwfBindings());
        Assert.Contains("HUD/Panel", bindings.Hide);
        Assert.Equal(0.5, bindings.Alpha["HUD/Panel"]);
        Assert.Equal("hello", bindings.Text["HUD/Panel"]);
        Assert.Equal(new SwfFrameDirective(1, false), bindings.Frames["HUD/Panel"]);
        Assert.Contains("G", bindings.Signature());
    }

    [Fact]
    public void RegistryResolvesMovieAndMenuNames()
    {
        var bridge = new SwfGfxBridge(new FakeTarget());
        var registry = new SwfGfxRegistry();
        registry.Register("HUDMenu", bridge, HudArt.Movie);
        Assert.True(registry.TrySet("Interface/HUDMenu.swf", "HUD.Panel.visible", EngineValue.FromBool(false)));
        Assert.True(registry.TryGet("hudmenu", "HUD.Panel.visible", out var visible));
        Assert.False(visible.AsBool());
        Assert.True(registry.TryInvoke("HUDMenu", "HUD.Panel.gotoAndPlay", new[] { EngineValue.FromInt(2) }, out _));
        Assert.Equal(1, bridge.Frames["HUD/Panel"].Frame);
    }

    [Fact]
    public void UnknownPathDoesNotStoreCustomValue()
    {
        var bridge = new SwfGfxBridge(new FakeTarget());
        Assert.False(bridge.TrySet("Missing.Thing.visible", EngineValue.FromBool(false)));
        Assert.False(bridge.TryGet("Missing.Thing.visible", out _));
    }

    private sealed class FakeTarget : ISwfGfxTarget
    {
        public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> Visible { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> Alpha { get; } = new(StringComparer.Ordinal);
        public Dictionary<(string, string), int> Labels { get; } = new();
        private readonly HashSet<string> _paths = new(StringComparer.Ordinal) { "", "HUD", "HUD/Panel", "HUD/Items", "HUD/Items/textField" };

        public bool HasPath(string path) => _paths.Contains(path);
        public bool TryGetText(string path, out string text) => Text.TryGetValue(path, out text!);
        public bool SetText(string path, string text) { Text[path] = text; return true; }
        public bool TryGetVisible(string path, out bool visible) => Visible.TryGetValue(path, out visible);
        public bool SetVisible(string path, bool visible) { Visible[path] = visible; return true; }
        public bool TryGetAlpha(string path, out double alpha) => Alpha.TryGetValue(path, out alpha);
        public bool SetAlpha(string path, double alpha) { Alpha[path] = alpha; return true; }
        public int TotalFrames(string path) => _paths.Contains(path) ? 5 : 0;
        public bool TryInvokeMethod(string path, string method, IReadOnlyList<EngineValue> arguments, out EngineValue result) { result = EngineValue.None; return false; }
        public bool TryResolveFrameLabel(string path, string label, out int frame) => Labels.TryGetValue((path, label), out frame);
    }
}

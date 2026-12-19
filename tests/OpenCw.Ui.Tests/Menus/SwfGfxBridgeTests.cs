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

    [Fact]
    public void SwfBindingsContentFingerprintIsOrderIndependentAndMatchesQuantization()
    {
        var a = new SwfBindings();
        a.Hide.Add("HUD/A");
        a.Hide.Add("HUD/B");
        a.Alpha["HUD/X"] = 0.5;
        a.Alpha["HUD/Y"] = 0.75;
        a.Text["HUD/Label"] = "100";
        a.Sprites.Add(new SwfSprite("Tick", "HUD/Compass", 10.1, 0.0, 1.0));
        a.Sprites.Add(new SwfSprite("Fade", "HUD/Compass", 5.0, 0.0, 0.01));

        var b = new SwfBindings();
        b.Hide.Add("HUD/B");
        b.Hide.Add("HUD/A");
        b.Alpha["HUD/Y"] = 0.75;
        b.Alpha["HUD/X"] = 0.5;
        b.Text["HUD/Label"] = "100";
        b.Sprites.Add(new SwfSprite("Tick", "HUD/Compass", 10.2, 0.0, 1.0));

        Assert.Equal(a.ContentFingerprint(), b.ContentFingerprint());

        b.Sprites[0] = new SwfSprite("Tick", "HUD/Compass", 11.0, 0.0, 1.0);
        Assert.NotEqual(a.ContentFingerprint(), b.ContentFingerprint());
    }

    [Fact]
    public void SwfBindingsSectionFingerprintsIsolateOverlayChanges()
    {
        var a = new SwfBindings();
        a.Hints.Add(new SwfHint("HUD/Hint", false, "Take", 'E', true, "E"));
        a.Brackets.Add(new SwfBracket("HUD", "HUD/Header", 100, 40));
        a.Lists["HUD/List"] = [new SwfListRow("Item 1", true)];

        var b = new SwfBindings();
        b.Hints.Add(new SwfHint("HUD/Hint", false, "Take", 'E', true, "E"));
        b.Brackets.Add(new SwfBracket("HUD", "HUD/Header", 100, 40));
        b.Lists["HUD/List"] = [new SwfListRow("Item 1", true)];
        b.Sprites.Add(new SwfSprite("CompassTick", "HUD/Compass", 42.0, 0.0, 1.0));

        Assert.Equal(a.HintsFingerprint(), b.HintsFingerprint());
        Assert.Equal(a.BracketsFingerprint(), b.BracketsFingerprint());
        Assert.Equal(a.ListsFingerprint(), b.ListsFingerprint());
        Assert.NotEqual(a.ContentFingerprint(), b.ContentFingerprint());
    }

    [Fact]
    public void HudArtBuildIntoReusesBindingsAndMatchesBuildAcrossRefreshes()
    {
        var hud = new OpenCommonwealth.Services.Ui.Hud.HudState();
        hud.SetHealth(75, 100);
        hud.SetActionPoints(40, 80);
        hud.SetAmmo(12, 60);
        var reused = new SwfBindings();
        HudArt.BuildInto(reused, hud, 1280, 720, null);
        Assert.Equal(HudArt.Build(hud, 1280, 720, null).ContentFingerprint(), reused.ContentFingerprint());

        hud.SetHealth(50, 100);
        hud.ClearAmmo();
        HudArt.BuildInto(reused, hud, 1280, 720, null);
        Assert.Equal(HudArt.Build(hud, 1280, 720, null).ContentFingerprint(), reused.ContentFingerprint());
    }

    [Fact]
    public void CompassMarkerProjectionIntoMatchesAllocatingOverloads()
    {
        var quests = new List<OpenCommonwealth.Services.Ui.Hud.CompassTarget>
        {
            new("q1", 10, 20, OpenCommonwealth.Services.Ui.Hud.CompassMarkerKind.Objective, true),
            new("q2", -5, 15, OpenCommonwealth.Services.Ui.Hud.CompassMarkerKind.Objective, false),
        };
        var locations = new[]
        {
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("loc1", "Harbor", "City", 10, 10, true),
            new OpenCommonwealth.Services.Ui.PipBoy.MapMarker("loc2", "Far", "City", 500, 500, false),
        };
        var expectedQuests = OpenCommonwealth.Services.Ui.Hud.CompassMarkerProjection.ProjectQuests(0, 0, quests);
        var expectedLocations = OpenCommonwealth.Services.Ui.Hud.CompassMarkerProjection.ProjectLocations(0, 0, locations, 100);
        var actual = new List<OpenCommonwealth.Services.Ui.Hud.CompassMarker>();
        OpenCommonwealth.Services.Ui.Hud.CompassMarkerProjection.ProjectQuestsInto(0, 0, quests, actual);
        Assert.Equal(expectedQuests, actual);
        actual.Clear();
        OpenCommonwealth.Services.Ui.Hud.CompassMarkerProjection.ProjectLocationsInto(0, 0, locations, 100, actual);
        Assert.Equal(expectedLocations, actual);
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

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
    public void UnregisterRemovesAllAliasesForDiscardedBridge()
    {
        var registry = new SwfGfxRegistry();
        var bridge = new SwfGfxBridge(new FakeTarget());
        registry.Register("MessageBoxArt", bridge, MessageBoxArt.Movie);
        Assert.True(registry.TryGetBridge("MessageBoxArt", out _));
        Assert.True(registry.TryGetBridge(MessageBoxArt.Movie, out _));

        registry.Unregister(bridge);

        Assert.False(registry.TryGetBridge("MessageBoxArt", out _));
        Assert.False(registry.TryGetBridge(MessageBoxArt.Movie, out _));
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
        Assert.Equal(a.NonSpriteFingerprint(), b.NonSpriteFingerprint());
        Assert.NotEqual(a.ContentFingerprint(), b.ContentFingerprint());

        b.Text["HUD/Label"] = "Ammo";
        Assert.NotEqual(a.NonSpriteFingerprint(), b.NonSpriteFingerprint());

        b.Text.Clear();
        b.Hide.Add("HUD/Health");
        Assert.NotEqual(a.NonSpriteFingerprint(), b.NonSpriteFingerprint());

        b.Hide.Clear();
        b.Show.Add("HUD/Crosshair");
        Assert.NotEqual(a.NonSpriteFingerprint(), b.NonSpriteFingerprint());
    }

    [Fact]
    public void SwfNonSpriteCacheSkipsSpriteOnlyChangesAndInvalidatesOnNonSpriteHollowFramesOrReset()
    {
        var cache = default(SwfNonSpriteCache);
        var b = new SwfBindings();
        b.Text["HUD/Ammo"] = "12";
        b.Sprites.Add(new SwfSprite("CompassTick", "HUD/Compass", 10.0, 0.0, 1.0));

        Assert.False(cache.TrySkip(b, out ulong h1));
        cache.Record(b, h1);
        Assert.True(cache.TrySkip(b, out _));

        b.Sprites[0] = new SwfSprite("CompassTick", "HUD/Compass", 25.0, 0.0, 1.0);
        Assert.True(cache.TrySkip(b, out _));

        b.Text["HUD/Ammo"] = "11";
        Assert.False(cache.TrySkip(b, out ulong h2));
        cache.Record(b, h2);
        Assert.True(cache.TrySkip(b, out _));

        b.Hollow.Add("HUD/Compass");
        Assert.False(cache.TrySkip(b, out ulong h3));
        cache.Record(b, h3);
        b.Hollow.Clear();
        Assert.False(cache.TrySkip(b, out ulong h4));
        cache.Record(b, h4);
        Assert.True(cache.TrySkip(b, out _));

        b.Frames["HUD/Meter"] = new SwfFrameDirective(2, true);
        Assert.False(cache.TrySkip(b, out ulong h5));
        cache.Record(b, h5);
        b.Frames.Clear();
        Assert.False(cache.TrySkip(b, out ulong h6));
        cache.Record(b, h6);
        Assert.True(cache.TrySkip(b, out _));

        cache.Invalidate();
        Assert.False(cache.TrySkip(b, out _));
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

    [Fact]
    public void DisplayPropertiesAndHtmlTextForwardToTarget()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);

        Assert.True(bridge.TrySet("root1.HUD.Panel.x", EngineValue.FromFloat(12.5)));
        Assert.True(bridge.TrySet("HUD.Panel.y", EngineValue.FromFloat(-4.0)));
        Assert.True(bridge.TrySet("HUD.Panel.scaleX", EngineValue.FromFloat(1.5)));
        Assert.True(bridge.TrySet("HUD.Panel.scaleY", EngineValue.FromFloat(0.75)));
        Assert.True(bridge.TrySet("HUD.Panel.rotation", EngineValue.FromFloat(45.0)));
        Assert.True(bridge.TrySet("HUD.Panel.width", EngineValue.FromFloat(320.0)));
        Assert.True(bridge.TrySet("HUD.Panel.height", EngineValue.FromFloat(180.0)));
        Assert.True(bridge.TrySet("HUD.Items.textField.htmlText", EngineValue.FromString("<b>Caps</b> &amp; Ammo")));

        Assert.Equal(12.5, target.Display[("HUD/Panel", "x")].AsDouble());
        Assert.Equal(-4.0, target.Display[("HUD/Panel", "y")].AsDouble());
        Assert.Equal(1.5, target.Display[("HUD/Panel", "scaleX")].AsDouble());
        Assert.Equal(0.75, target.Display[("HUD/Panel", "scaleY")].AsDouble());
        Assert.Equal(45.0, target.Display[("HUD/Panel", "rotation")].AsDouble());
        Assert.Equal(320.0, target.Display[("HUD/Panel", "width")].AsDouble());
        Assert.Equal(180.0, target.Display[("HUD/Panel", "height")].AsDouble());
        Assert.Equal("<b>Caps</b> &amp; Ammo", target.Display[("HUD/Items/textField", "htmlText")].AsString());
        Assert.Equal("Caps & Ammo", target.Text["HUD/Items/textField"]);

        Assert.True(bridge.TryGet("HUD.Panel.rotation", out var rot));
        Assert.Equal(45.0, rot.AsDouble());
        Assert.True(bridge.TryGet("HUD.Items.textField.htmlText", out var html));
        Assert.Equal("<b>Caps</b> &amp; Ammo", html.AsString());
    }

    [Fact]
    public void PlainTextWriteInvalidatesCachedHtmlTextAndSubsequentHtmlRestoresIt()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);

        Assert.True(bridge.TrySet("HUD.Items.textField.htmlText", EngineValue.FromString("<b>Caps</b>")));
        Assert.True(bridge.TrySet("HUD.Items.textField.text", EngineValue.FromString("Ammo")));
        Assert.True(bridge.TryGet("HUD.Items.textField.htmlText", out var afterPlain));
        Assert.Equal("Ammo", afterPlain.AsString());
        Assert.Equal("Ammo", target.Text["HUD/Items/textField"]);

        Assert.True(bridge.TrySet("HUD.Items.textField.htmlText", EngineValue.FromString("<i>Refill</i>")));
        Assert.True(bridge.TryGet("HUD.Items.textField.htmlText", out var restored));
        Assert.Equal("<i>Refill</i>", restored.AsString());
        Assert.Equal("Refill", target.Text["HUD/Items/textField"]);
    }

    [Fact]
    public void NonFiniteNumericDisplayValuesAreRejectedWithoutCaching()
    {
        var target = new FakeTarget();
        var bridge = new SwfGfxBridge(target);

        Assert.True(bridge.TrySet("HUD.Panel.x", EngineValue.FromFloat(10.0)));
        Assert.False(bridge.TrySet("HUD.Panel.x", EngineValue.FromFloat(double.NaN)));
        Assert.False(bridge.TrySet("HUD.Panel.y", EngineValue.FromFloat(double.PositiveInfinity)));
        Assert.False(bridge.TrySet("HUD.Panel.scaleX", EngineValue.FromFloat(double.NegativeInfinity)));
        Assert.False(bridge.TrySet("HUD.Panel.width", EngineValue.FromString("NaN")));

        Assert.True(bridge.TryGet("HUD.Panel.x", out var x));
        Assert.Equal(10.0, x.AsDouble());
        Assert.False(target.Display.ContainsKey(("HUD/Panel", "y")));
        Assert.False(target.Display.ContainsKey(("HUD/Panel", "scaleX")));
        Assert.False(target.Display.ContainsKey(("HUD/Panel", "width")));
    }

    [Fact]
    public void SwfStageResolveFrameLabelsMapsRootAndSpriteLabelsToZeroBasedFrames()
    {
        var tags = new[]
        {
            new Radicle.Interop.SwfTagRecord(0, 43, "FrameLabel", 0, 0, -1, 0, false, false, 0),
            new Radicle.Interop.SwfTagRecord(1, 1, "ShowFrame", 0, 0, -1, 0, false, false, 0),
            new Radicle.Interop.SwfTagRecord(2, 43, "FrameLabel", 0, 0, -1, 0, false, false, 0),
            new Radicle.Interop.SwfTagRecord(3, 1, "ShowFrame", 0, 0, -1, 0, false, false, 0),
            new Radicle.Interop.SwfTagRecord(4, 1, "ShowFrame", 0, 0, 0, 12, true, false, 0),
            new Radicle.Interop.SwfTagRecord(5, 43, "FrameLabel", 0, 0, 0, 12, true, false, 0),
            new Radicle.Interop.SwfTagRecord(6, 1, "ShowFrame", 0, 0, 0, 12, true, false, 0),
        };
        var labels = new[]
        {
            new Radicle.Interop.SwfFrameLabelRecord("intro", 0, 0, false),
            new Radicle.Interop.SwfFrameLabelRecord("ready", 2, 0, false),
            new Radicle.Interop.SwfFrameLabelRecord("open", 5, 12, true),
        };

        var map = SwfStage.ResolveFrameLabels(tags, labels);

        Assert.Equal(0, map[0]["intro"]);
        Assert.Equal(1, map[0]["ready"]);
        Assert.Equal(1, map[12]["open"]);
    }

    private sealed class FakeTarget : ISwfGfxTarget
    {
        public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, bool> Visible { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, double> Alpha { get; } = new(StringComparer.Ordinal);
        public Dictionary<(string, string), int> Labels { get; } = new();
        public Dictionary<(string, string), EngineValue> Display { get; } = new();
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
        public bool TryGetDisplayProperty(string path, string property, out EngineValue value) => Display.TryGetValue((path, property), out value);
        public bool SetDisplayProperty(string path, string property, EngineValue value) { Display[(path, property)] = value; return true; }
    }
}

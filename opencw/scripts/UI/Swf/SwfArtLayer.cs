using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public static class SwfArtLayer
{
    private static readonly HashSet<string> Failed = new();

    public static SwfStageView? TryCreate(Control host, string movie, string name, bool tinted = true, params string[] required) =>
        TryCreate(host, movie, name, null, tinted, required);

    public static SwfStageView? TryCreate(Control host, string movie, string name, IEnumerable<SwfTemplate>? templates, bool tinted, params string[] required)
    {
        if (Failed.Contains(movie))
            return null;
        SwfStageView? view = null;
        try
        {
            var scene = SwfSceneConverter.LoadOrConvert(movie, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(movie), templates);
            if (scene is null)
                return null;
            view = new SwfStageView { Name = name };
            host.AddChild(view);
            view.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            view.LoadScene(scene);
            view.EnsureBridge();
            SwfGfxLive.Register(name, movie, view.GfxBridge!);
            if (required.FirstOrDefault(path => !view.Has(path)) is { } missing)
            {
                GD.PushWarning($"{name} art lacks {missing}, using the drawn presentation");
                Fail(movie);
                view.QueueFree();
                return null;
            }
            if (tinted)
                view.SetTint(HudPrefs.LoadLayered());
            return view;
        }
        catch (Exception e)
        {
            GD.PushWarning($"{name} art unavailable, using the drawn presentation: {e.Message}");
            Fail(movie);
            view?.QueueFree();
            return null;
        }
    }

    public static void Fail(string movie) => Failed.Add(movie);
}

public static class SwfSpecialFigures
{
    public static Dictionary<string, Node2D> Mount(SwfStageView page)
    {
        var figures = new Dictionary<string, Node2D>();
        if (!page.HasNode(PipboyArt.SpecialFigureHost))
            return figures;
        foreach (var name in PipboyArt.SpecialFigures)
        {
            if (SwfConditionFigure.LoadPacked(PipboyArt.SpecialFigure(name)) is not { } scene)
                continue;
            var figure = scene.Instantiate<Node2D>();
            figure.Visible = false;
            if (page.Mount(PipboyArt.SpecialFigureHost, figure))
                figures[name] = figure;
            else
                figure.Free();
        }
        return figures;
    }
}

public static class SwfConditionFigure
{
    public static bool Mount(SwfStageView page)
    {
        if (!page.HasNode(PipboyArt.ConditionHost) || LoadPacked(PipboyArt.ConditionBody(PipboyArt.ConditionBodyFlags)) is not { } body)
            return false;
        var figure = body.Instantiate<Node2D>();
        var scale = (float)PipboyArt.ConditionScale;
        figure.Scale = new Vector2(scale, scale);
        if (figure.GetNodeOrNull<Node2D>(PipboyArt.ConditionHeadAnchor) is { } anchor && LoadPacked(PipboyArt.ConditionHead) is { } head)
            anchor.AddChild(head.Instantiate<Node2D>());
        if (page.Mount(PipboyArt.ConditionHost, figure))
            return true;
        figure.Free();
        return false;
    }

    internal static PackedScene? LoadPacked(string entry)
    {
        try
        {
            return SwfSceneConverter.LoadOrConvert(entry, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(entry));
        }
        catch (System.Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy figure art unavailable: {error.Message}");
            return null;
        }
    }
}

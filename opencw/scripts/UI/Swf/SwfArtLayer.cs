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
                SwfGfxLive.Unregister(view.GfxBridge);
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
            SwfGfxLive.Unregister(view?.GfxBridge);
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

public readonly record struct ConditionMountResult(Node2D? Figure, bool Complete);

public static class SwfConditionFigure
{
    private static readonly HashSet<string> WarnedFallbacks = new(StringComparer.OrdinalIgnoreCase);

    public static ConditionMountResult Mount(SwfStageView page, ConditionFigureState state)
    {
        if (!page.HasNode(PipboyArt.ConditionHost))
            return default;
        var complete = true;
        var body = LoadPacked(state.BodyClip);
        if (body is null && state.BodyFlags != PipboyArt.ConditionBodyFlags)
        {
            if (WarnedFallbacks.Add(state.BodyClip))
                GD.PushWarning($"[UI] Pip-Boy condition clip {state.BodyClip} unavailable; falling back to healthy body clip.");
            complete = false;
            body = LoadPacked(PipboyArt.ConditionBody(PipboyArt.ConditionBodyFlags));
        }
        if (body is null)
            return default;
        var figure = body.Instantiate<Node2D>();
        var scale = (float)PipboyArt.ConditionScale;
        figure.Scale = new Vector2(scale, scale);
        if (figure.GetNodeOrNull<Node2D>(PipboyArt.ConditionHeadAnchor) is { } anchor)
        {
            var head = LoadPacked(PipboyArt.ConditionHead, state.HeadFrame);
            if (head is null && state.HeadFrame != PipboyConditionClips.HeadHealthyFrame)
            {
                if (WarnedFallbacks.Add($"{PipboyArt.ConditionHead}_f{state.HeadFrame}"))
                    GD.PushWarning($"[UI] Pip-Boy head condition frame {state.HeadFrame} unavailable; falling back to healthy head frame.");
                complete = false;
                head = LoadPacked(PipboyArt.ConditionHead, PipboyConditionClips.HeadHealthyFrame);
            }
            if (head is not null)
                anchor.AddChild(head.Instantiate<Node2D>());
            else
                complete = false;
        }
        else
            complete = false;
        if (page.Mount(PipboyArt.ConditionHost, figure))
            return new ConditionMountResult(figure, complete);
        figure.Free();
        return default;
    }

    public static void Unmount(Node2D? figure)
    {
        if (figure is null || !GodotObject.IsInstanceValid(figure))
            return;
        figure.GetParent()?.RemoveChild(figure);
        figure.QueueFree();
    }

    internal static PackedScene? LoadPacked(string entry, int frame = 0)
    {
        try
        {
            var stamp = SwfMovieSource.Stamp();
            var key = frame > 0 ? $"{stamp}_f{frame}" : stamp;
            return SwfSceneConverter.LoadOrConvert(entry, key, () => SwfMovieSource.OpenStage(entry, frame));
        }
        catch (System.Exception error)
        {
            GD.PushWarning($"[UI] Pip-Boy figure art unavailable: {error.Message}");
            return null;
        }
    }
}

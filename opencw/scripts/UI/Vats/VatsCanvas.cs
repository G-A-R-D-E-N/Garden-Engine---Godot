using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.Vats;

public partial class VatsCanvas : Control
{
    private static readonly Color Ink = new(0.55f, 1f, 0.7f, 1f);
    private static readonly Color DimInk = new(0.35f, 0.5f, 0.4f, 1f);
    private static readonly Color ReadyInk = new(1f, 0.85f, 0.3f, 1f);
    private static readonly Color BackShade = new(0f, 0.05f, 0.02f, 0.7f);

    private readonly Dictionary<string, (float X, float Y)> _laid = new();

    public VatsCanvas()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public VatsMenuModel? Model { get; set; }

    public bool ArtActive { get; set; }

    public Transform2D? StageToView { get; set; }

    public string? PartAt(Vector2 position) =>
        VatsCanvasFormatter.FindHitPart(_laid, (float)position.X, (float)position.Y, VatsCanvasFormatter.MarkerRadius);

    public void LayoutArt()
    {
        _laid.Clear();
        if (Model is null)
            return;
        Transform2D toView = StageToView ?? Transform2D.Identity.Scaled(new Vector2(Size.X / (float)VatsArt.StageWidth, Size.Y / (float)VatsArt.StageHeight));
        foreach (VatsPartView part in VatsArt.Parts(Model))
        {
            Vector2 pt = toView * new Vector2((float)part.X, (float)part.Y);
            _laid[part.Id] = ((float)pt.X, (float)pt.Y);
        }
    }

    public override void _Draw()
    {
        VatsMenuModel? model = Model;
        if (model is null || ArtActive)
            return;
        _laid.Clear();
        Font font = GetThemeDefaultFont();
        int size = GetThemeDefaultFontSize();
        VatsTarget? focus = model.Focus;
        if (focus is not null)
        {
            DrawBanner(font, size, focus);
            if (model.Phase == VatsPhase.Targeting)
                DrawResistances(font, size, focus);
        }
        DrawMarkers(model, font, size);
        DrawMeter(font, size, new Vector2(32f, Size.Y - 96f), "AP " + model.ActionPointPreview,
            model.ActionPointPreview / (double)Math.Max(1, model.Snapshot.MaxActionPoints), Ink);
        bool ready = model.Snapshot.CriticalReady;
        DrawMeter(font, size, new Vector2(Size.X / 2f - 120f, Size.Y - 96f), ready ? "CRITICAL READY" : "CRITICAL",
            model.Snapshot.Critical, ready ? ReadyInk : Ink);
        DrawShots(model, font, size);
        DrawHints(model, font, size);
        if (!string.IsNullOrEmpty(model.CriticalNotice))
            DrawCaption(font, size + 8, new Vector2(Size.X / 2f, Size.Y * 0.3f), model.CriticalNotice.ToUpperInvariant(), ReadyInk, true);
    }

    private void DrawBanner(Font font, int size, VatsTarget target)
    {
        float x = (float)(Size.X / 2f);
        DrawCaption(font, size + 4, new Vector2(x, 40f), $"{target.Name}  Lv {target.Level}", Ink, true);
        DrawBar(new Rect2(x - 120f, 52f, 240f, 8f), target.Health, Ink);
    }

    private void DrawResistances(Font font, int size, VatsTarget target)
    {
        if (target.Resistances.Count == 0)
            return;
        string line = VatsCanvasFormatter.FormatResistances(target.Resistances);
        DrawCaption(font, size - 2, new Vector2(Size.X / 2f, 84f), line, DimInk, true);
    }

    private void DrawMarkers(VatsMenuModel model, Font font, int size)
    {
        Transform2D toView = StageToView ?? Transform2D.Identity.Scaled(new Vector2(Size.X / (float)VatsArt.StageWidth, Size.Y / (float)VatsArt.StageHeight));
        foreach (VatsPartView part in VatsArt.Parts(model))
        {
            Vector2 center = toView * new Vector2((float)part.X, (float)part.Y);
            _laid[part.Id] = ((float)center.X, (float)center.Y);
            Color color = part.Down ? DimInk : Ink;
            float r = VatsCanvasFormatter.ComputeMarkerRadius(part.Selected);
            DrawRect(new Rect2(center.X - r, center.Y - r * 0.6f, r * 2f, r * 1.2f), BackShade);
            DrawRect(new Rect2(center.X - r, center.Y - r * 0.6f, r * 2f, r * 1.2f), color, false, part.Selected ? 3f : 2f);
            DrawCaption(font, size, center + new Vector2(0f, 6f), part.Down ? "X" : part.Chance + "%", color, true);
            DrawBar(new Rect2(center.X - r, center.Y + r * 0.6f + 3f, r * 2f, 4f), part.Health, color);
            if (part.NameShown)
                DrawCaption(font, size - 2, center + new Vector2(0f, -r * 0.6f - 6f), part.Name, color, true);
            if (part.Queued > 0)
            {
                string brackets = VatsCanvasFormatter.FormatQueuedBrackets(part.Brackets, part.Queued, VatsMenuModel.MaxBrackets);
                DrawCaption(font, size - 2, center + new Vector2(0f, r * 0.6f + 22f), brackets, ReadyInk, true);
            }
        }
    }

    private void DrawShots(VatsMenuModel model, Font font, int size)
    {
        float y = (float)(Size.Y * 0.4);
        var shots = model.Shots;
        int start = VatsCanvasFormatter.RecentShotsStartIndex(shots.Count);
        for (int i = start; i < shots.Count; i++)
        {
            var shot = shots[i];
            string text = VatsCanvasFormatter.FormatShotLine(shot, model.Snapshot.Targets);
            DrawCaption(font, size, new Vector2(Size.X / 2f, y), text, shot.Result == VatsShotResult.Hit ? ReadyInk : DimInk, true);
            y += size + 8f;
        }
    }

    private void DrawMeter(Font font, int size, Vector2 origin, string label, double fraction, Color color)
    {
        DrawCaption(font, size - 2, origin + new Vector2(0f, -6f), label, color, false);
        DrawBar(new Rect2(origin.X, origin.Y, 240f, 14f), fraction, color);
    }

    private void DrawBar(Rect2 rect, double fraction, Color color)
    {
        DrawRect(rect, DimInk, false, 1f);
        float filled = Mathf.Clamp((float)fraction, 0f, 1f);
        DrawRect(new Rect2(rect.Position, new Vector2(rect.Size.X * filled, rect.Size.Y)), color);
    }

    private void DrawHints(VatsMenuModel model, Font font, int size)
    {
        float x = 32f;
        foreach (var (label, enabled) in model.HintLabels)
        {
            DrawCaption(font, size - 2, new Vector2(x, Size.Y - 32f), label, enabled ? Ink : DimInk, false);
            x += (float)font.GetStringSize(label, HorizontalAlignment.Left, -1, size - 2).X + 28f;
        }
    }

    private void DrawCaption(Font font, int size, Vector2 at, string text, Color color, bool centered)
    {
        float width = (float)font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        DrawString(font, new Vector2(centered ? at.X - width / 2f : at.X, at.Y), text, HorizontalAlignment.Left, -1, size, color);
    }
}

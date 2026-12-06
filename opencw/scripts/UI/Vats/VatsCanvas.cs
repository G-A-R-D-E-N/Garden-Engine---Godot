using Godot;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Vats;
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Vats;

public partial class VatsCanvas : Control
{
    private const float MarkerRadius = 24f;

    private static readonly Color Ink = new(0.55f, 1f, 0.7f, 1f);
    private static readonly Color Dim = new(0.35f, 0.5f, 0.4f, 1f);
    private static readonly Color Ready = new(1f, 0.85f, 0.3f, 1f);
    private static readonly Color Back = new(0f, 0.05f, 0.02f, 0.7f);

    private readonly Dictionary<string, Vector2> _laid = new();

    public VatsCanvas()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public VatsMenuModel? Model { get; set; }

    public bool ArtActive { get; set; }

    public Transform2D? StageToView { get; set; }

    public string? PartAt(Vector2 position)
    {
        foreach (var (id, point) in _laid)
        {
            if (point.DistanceTo(position) <= MarkerRadius)
                return id;
        }
        return null;
    }

    public override void _Draw()
    {
        _laid.Clear();
        VatsMenuModel? model = Model;
        if (model is null)
            return;
        Font font = GetThemeDefaultFont();
        int size = GetThemeDefaultFontSize();
        VatsTarget? focus = model.Focus;
        if (ArtActive)
        {
            DrawMarkers(model, font, size);
            return;
        }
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
            model.Snapshot.Critical, ready ? Ready : Ink);
        DrawShots(model, font, size);
        DrawHints(model, font, size);
        if (!string.IsNullOrEmpty(model.CriticalNotice))
            Text(font, size + 8, new Vector2(Size.X / 2f, Size.Y * 0.3f), model.CriticalNotice.ToUpperInvariant(), Ready, true);
    }

    private void DrawBanner(Font font, int size, VatsTarget target)
    {
        float x = (float)(Size.X / 2f);
        Text(font, size + 4, new Vector2(x, 40f), $"{target.Name}  Lv {target.Level}", Ink, true);
        DrawBar(new Rect2(x - 120f, 52f, 240f, 8f), target.Health, Ink);
    }

    private void DrawResistances(Font font, int size, VatsTarget target)
    {
        if (target.Resistances.Count == 0)
            return;
        string line = string.Join("   ", target.Resistances.Select(r => r.Immune ? $"{r.Label} IMMUNE" : $"{r.Label} {r.Value}"));
        Text(font, size - 2, new Vector2(Size.X / 2f, 84f), line, Dim, true);
    }

    private void DrawMarkers(VatsMenuModel model, Font font, int size)
    {
        Transform2D toView = StageToView ?? Transform2D.Identity.Scaled(new Vector2(Size.X / (float)VatsArt.StageWidth, Size.Y / (float)VatsArt.StageHeight));
        foreach (VatsPartView part in VatsArt.Parts(model))
        {
            Vector2 center = toView * new Vector2((float)part.X, (float)part.Y);
            _laid[part.Id] = center;
            if (ArtActive)
                continue;
            Color color = part.Down ? Dim : Ink;
            float r = part.Selected ? MarkerRadius * 1.25f : MarkerRadius;
            DrawRect(new Rect2(center.X - r, center.Y - r * 0.6f, r * 2f, r * 1.2f), Back);
            DrawRect(new Rect2(center.X - r, center.Y - r * 0.6f, r * 2f, r * 1.2f), color, false, part.Selected ? 3f : 2f);
            Text(font, size, center + new Vector2(0f, 6f), part.Down ? "X" : part.Chance + "%", color, true);
            DrawBar(new Rect2(center.X - r, center.Y + r * 0.6f + 3f, r * 2f, 4f), part.Health, color);
            if (part.NameShown)
                Text(font, size - 2, center + new Vector2(0f, -r * 0.6f - 6f), part.Name, color, true);
            if (part.Queued > 0)
            {
                string brackets = new string('[', part.Brackets) + (part.Queued > VatsMenuModel.MaxBrackets ? $" x{part.Queued}" : string.Empty);
                Text(font, size - 2, center + new Vector2(0f, r * 0.6f + 22f), brackets, Ready, true);
            }
        }
    }

    private void DrawShots(VatsMenuModel model, Font font, int size)
    {
        float y = (float)(Size.Y * 0.4);
        foreach (var shot in model.Shots.TakeLast(6))
        {
            var name = model.Snapshot.Targets.FirstOrDefault(t => t.Id == shot.Action.TargetId)?.Parts.FirstOrDefault(p => p.Id == shot.Action.PartId)?.Name ?? shot.Action.PartId;
            string text = shot.Result switch
            {
                VatsShotResult.Hit => $"HIT  {name.ToUpperInvariant()}  {shot.Chance}%",
                VatsShotResult.Miss => $"MISS  {name.ToUpperInvariant()}  {shot.Chance}%",
                _ => $"NO SHOT  {name.ToUpperInvariant()}",
            };
            Text(font, size, new Vector2(Size.X / 2f, y), text, shot.Result == VatsShotResult.Hit ? Ready : Dim, true);
            y += size + 8f;
        }
    }

    private void DrawMeter(Font font, int size, Vector2 origin, string label, double fraction, Color color)
    {
        Text(font, size - 2, origin + new Vector2(0f, -6f), label, color, false);
        DrawBar(new Rect2(origin.X, origin.Y, 240f, 14f), fraction, color);
    }

    private void DrawBar(Rect2 rect, double fraction, Color color)
    {
        DrawRect(rect, Dim, false, 1f);
        float filled = Mathf.Clamp((float)fraction, 0f, 1f);
        DrawRect(new Rect2(rect.Position, new Vector2(rect.Size.X * filled, rect.Size.Y)), color);
    }

    private void DrawHints(VatsMenuModel model, Font font, int size)
    {
        float x = 32f;
        foreach (var (label, enabled) in model.HintLabels)
        {
            Text(font, size - 2, new Vector2(x, Size.Y - 32f), label, enabled ? Ink : Dim, false);
            x += (float)font.GetStringSize(label, HorizontalAlignment.Left, -1, size - 2).X + 28f;
        }
    }

    private void Text(Font font, int size, Vector2 at, string text, Color color, bool centered)
    {
        float width = (float)font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X;
        DrawString(font, new Vector2(centered ? at.X - width / 2f : at.X, at.Y), text, HorizontalAlignment.Left, -1, size, color);
    }
}

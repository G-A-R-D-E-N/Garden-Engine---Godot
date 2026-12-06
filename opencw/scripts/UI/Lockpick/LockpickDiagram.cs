using Godot;
using OpenCommonwealth.Services.Ui.Lockpick;

namespace OpenCommonwealth.UI.Lockpick;

public partial class LockpickDiagram : Control
{
    private static readonly Color Ink = new(0.55f, 1f, 0.7f, 1f);
    private static readonly Color Dim = new(0.25f, 0.5f, 0.35f, 1f);
    private static readonly Color Warn = new(1f, 0.6f, 0.45f, 1f);

    public LockpickDiagram()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        CustomMinimumSize = new Vector2(420f, 460f);
    }

    public LockpickMenuModel? Model { get; set; }

    public override void _Draw()
    {
        LockpickMenuModel? model = Model;
        if (model is null)
            return;
        LockpickView view = model.View;
        Vector2 center = new(Size.X / 2f, Size.Y * 0.45f);
        float radius = (float)(Mathf.Min(Size.X, Size.Y) * 0.4f);
        float turn = (float)view.TurnAngle;
        float pick = (float)view.PickAngle;
        if (view.Stressed)
        {
            turn += (GD.Randf() * 2f - 1f) * 4f;
            pick += (GD.Randf() * 2f - 1f) * 2f;
        }
        DrawArc(center, radius, 0f, Mathf.Tau, 64, Ink, 3f);
        Vector2 bar = Vector2.Right.Rotated(Mathf.DegToRad(turn)) * radius * 0.7f;
        DrawLine(center - bar, center + bar, Ink, 10f);
        Vector2 tip = Vector2.Up.Rotated(Mathf.DegToRad(pick)) * radius * 0.95f;
        DrawLine(center, center + tip, view.Stressed ? Warn : Ink, 3f);
        var barRect = new Rect2(center.X - radius, center.Y + radius + 24f, radius * 2f, 10f);
        DrawRect(barRect, Dim, false, 2f);
        float fraction = Mathf.Clamp((float)(view.Condition / 100.0), 0f, 1f);
        DrawRect(new Rect2(barRect.Position, new Vector2(barRect.Size.X * fraction, barRect.Size.Y)), Ink);
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace OpenCommonwealth.Services.Ui.Looks;

public sealed class CharGenUndoStack<T> where T : class
{
    public const int Capacity = 100;

    private readonly List<T> _undo = new();
    private readonly List<T> _redo = new();
    private string? _gesture;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public void Push(T before, string? gesture = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        bool continues = gesture is not null && string.Equals(gesture, _gesture, StringComparison.Ordinal);
        _gesture = gesture;
        _redo.Clear();
        if (continues)
            return;
        _undo.Add(before);
        if (_undo.Count > Capacity)
            _undo.RemoveAt(0);
    }

    public void EndGesture() => _gesture = null;

    public bool TryUndo(T current, [NotNullWhen(true)] out T? restored) => Move(_undo, _redo, current, out restored);

    public bool TryRedo(T current, [NotNullWhen(true)] out T? restored) => Move(_redo, _undo, current, out restored);

    private bool Move(List<T> from, List<T> to, T current, [NotNullWhen(true)] out T? restored)
    {
        ArgumentNullException.ThrowIfNull(current);
        _gesture = null;
        restored = null;
        if (from.Count == 0)
            return false;
        restored = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        return true;
    }
}

internal sealed record CharGenEditPoint(CharacterCreatorStateStore Store, CharGenAppearanceState Look, bool CustomName)
{
    internal static CharGenEditPoint Capture(CharacterCreatorStateStore store, string playerName, bool customName) =>
        new(store.Clone(), store.CaptureState(playerName), customName);

    internal static string? SliderGesture(FaceMorphRegionState before, FaceMorphRegionState after) =>
        before.TypeIndex != after.TypeIndex || before.Shape != after.Shape
            ? null
            : $"{after.Region}:{before.Position != after.Position}{before.Scale != after.Scale}{before.Angle != after.Angle}{before.Asymmetry != after.Asymmetry}";

    internal bool SameLook(CharGenEditPoint other) =>
        Look.VisualEquals(other.Look) && string.Equals(Look.PlayerName, other.Look.PlayerName, StringComparison.Ordinal);
}

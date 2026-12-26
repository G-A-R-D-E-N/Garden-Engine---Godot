using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Editor.Studio;

public interface IStudioEditCommand
{
    string Description { get; }
    string? CoalesceKey => null;
    void Apply();
    void Undo();
    bool TryCoalesce(IStudioEditCommand next) => false;
}

/// <summary>
/// Command-based transactional Undo/Redo stack with savepoint tracking and coalescing.
/// </summary>
public sealed class EditJournal
{
    private readonly List<IStudioEditCommand> _undoStack = new();
    private readonly Stack<IStudioEditCommand> _redoStack = new();
    private int _savedIndex;

    public int UndoDepth => _undoStack.Count;
    public int RedoDepth => _redoStack.Count;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool IsDirty => _savedIndex != _undoStack.Count;
    public int DirtyCount => _savedIndex < 0 ? Math.Max(1, _undoStack.Count) : Math.Abs(_undoStack.Count - _savedIndex);

    public event Action? Changed;

    /// <summary>
    /// Applies the command and records it on the undo stack. If <see cref="IStudioEditCommand.Apply"/>
    /// throws, the journal is left unchanged.
    /// </summary>
    public void Execute(IStudioEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Apply();
        PushInternal(command);
    }

    /// <summary>
    /// Records a command whose effect has already been applied.
    /// </summary>
    public void RecordApplied(IStudioEditCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        PushInternal(command);
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        var lastIndex = _undoStack.Count - 1;
        var command = _undoStack[lastIndex];
        command.Undo();
        _undoStack.RemoveAt(lastIndex);
        _redoStack.Push(command);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        var command = _redoStack.Peek();
        command.Apply();
        _redoStack.Pop();
        _undoStack.Add(command);
        Changed?.Invoke();
        return true;
    }

    public void MarkSaved()
    {
        _savedIndex = _undoStack.Count;
        Changed?.Invoke();
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        _savedIndex = 0;
        Changed?.Invoke();
    }

    public IReadOnlyList<string> PendingSummary(int maxItems = 5)
    {
        if (!IsDirty || maxItems <= 0) return Array.Empty<string>();

        var result = new List<string>(Math.Min(maxItems, DirtyCount));
        if (_savedIndex >= 0 && _undoStack.Count > _savedIndex)
        {
            for (var i = _undoStack.Count - 1; i >= _savedIndex && result.Count < maxItems; i--)
                result.Add(_undoStack[i].Description);
        }
        else if (_savedIndex >= 0 && _undoStack.Count < _savedIndex)
        {
            var limit = Math.Min(maxItems, DirtyCount);
            foreach (var command in _redoStack)
            {
                if (result.Count >= limit) break;
                result.Add($"Undone: {command.Description}");
            }
        }
        else
        {
            for (var i = _undoStack.Count - 1; i >= 0 && result.Count < maxItems; i--)
                result.Add(_undoStack[i].Description);
        }

        return result;
    }

    private void PushInternal(IStudioEditCommand command)
    {
        if (_redoStack.Count > 0)
        {
            _redoStack.Clear();
            if (_savedIndex > _undoStack.Count)
                _savedIndex = -1;
        }

        // Never coalesce into the exact command representing the last saved state.
        if (_undoStack.Count > 0 && _undoStack.Count != _savedIndex)
        {
            var top = _undoStack[^1];
            if (!string.IsNullOrEmpty(top.CoalesceKey) &&
                string.Equals(top.CoalesceKey, command.CoalesceKey, StringComparison.Ordinal) &&
                top.TryCoalesce(command))
            {
                Changed?.Invoke();
                return;
            }
        }

        _undoStack.Add(command);
        Changed?.Invoke();
    }
}

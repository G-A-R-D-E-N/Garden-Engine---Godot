using System;
using System.Collections.Generic;
using OpenCommonwealth.Editor.Studio;
using Xunit;

namespace OpenCw.Editor.Tests;

public sealed class EditJournalTests
{
    private sealed class CounterCommand : IStudioEditCommand
    {
        private readonly List<int> _target;
        private int _delta;

        public CounterCommand(List<int> target, int delta, string description, string? coalesceKey = null)
        {
            _target = target;
            _delta = delta;
            Description = description;
            CoalesceKey = coalesceKey;
        }

        public string Description { get; private set; }
        public string? CoalesceKey { get; }

        public void Apply() => _target[0] += _delta;
        public void Undo() => _target[0] -= _delta;

        public bool TryCoalesce(IStudioEditCommand next)
        {
            if (next is not CounterCommand other) return false;
            _delta += other._delta;
            Description = other.Description;
            return true;
        }
    }

    [Fact]
    public void ExecuteUndoRedo_TracksSavepointAndDirtyState()
    {
        var state = new List<int> { 0 };
        var journal = new EditJournal();
        var notifications = 0;
        journal.Changed += () => notifications++;

        Assert.False(journal.IsDirty);
        Assert.Equal(0, journal.DirtyCount);

        journal.Execute(new CounterCommand(state, 5, "Add 5"));
        Assert.Equal(5, state[0]);
        Assert.True(journal.IsDirty);
        Assert.Equal(1, journal.DirtyCount);
        Assert.Equal(1, journal.UndoDepth);
        Assert.Equal(0, journal.RedoDepth);

        journal.MarkSaved();
        Assert.False(journal.IsDirty);
        Assert.Equal(0, journal.DirtyCount);

        journal.Execute(new CounterCommand(state, 3, "Add 3"));
        Assert.Equal(8, state[0]);
        Assert.True(journal.IsDirty);
        Assert.Equal(1, journal.DirtyCount);
        Assert.Equal(new[] { "Add 3" }, journal.PendingSummary());

        // Undoing back to savepoint clears dirty flag.
        Assert.True(journal.Undo());
        Assert.Equal(5, state[0]);
        Assert.False(journal.IsDirty);
        Assert.Equal(0, journal.DirtyCount);

        // Undoing past savepoint marks dirty again.
        Assert.True(journal.Undo());
        Assert.Equal(0, state[0]);
        Assert.True(journal.IsDirty);
        Assert.Equal(1, journal.DirtyCount);
        Assert.Single(journal.PendingSummary());

        // Redoing back to savepoint clears dirty flag.
        Assert.True(journal.Redo());
        Assert.Equal(5, state[0]);
        Assert.False(journal.IsDirty);
        Assert.True(notifications >= 5);
    }

    [Fact]
    public void Coalescing_CombinesSequentialEditsButNotAcrossSavepoint()
    {
        var state = new List<int> { 0 };
        var journal = new EditJournal();

        journal.Execute(new CounterCommand(state, 1, "Move X 1", coalesceKey: "move:x"));
        journal.Execute(new CounterCommand(state, 2, "Move X 3", coalesceKey: "move:x"));
        Assert.Equal(3, state[0]);
        Assert.Equal(1, journal.UndoDepth);

        journal.MarkSaved();
        journal.Execute(new CounterCommand(state, 4, "Move X 7", coalesceKey: "move:x"));
        Assert.Equal(7, state[0]);
        Assert.Equal(2, journal.UndoDepth);
        Assert.True(journal.IsDirty);

        Assert.True(journal.Undo());
        Assert.Equal(3, state[0]);
        Assert.False(journal.IsDirty);
    }

    [Fact]
    public void BranchingAfterUndoPastSavepoint_KeepsDirtyEvenAfterUndo()
    {
        var state = new List<int> { 0 };
        var journal = new EditJournal();

        journal.Execute(new CounterCommand(state, 10, "A"));
        journal.MarkSaved();
        journal.Undo();
        Assert.True(journal.IsDirty);

        // Branching discards the saved future state.
        journal.Execute(new CounterCommand(state, 20, "B"));
        Assert.True(journal.IsDirty);
        journal.Undo();
        Assert.True(journal.IsDirty);
    }
}

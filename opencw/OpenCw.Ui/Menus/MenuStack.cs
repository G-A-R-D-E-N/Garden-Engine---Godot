namespace OpenCommonwealth.Services.Ui.Menus
{
using global::System;
using global::System.Collections.Generic;
public sealed class MenuStack
{
    private readonly List<IMenu> _menus = new();
    private abstract record StackCommand
    {
        public abstract bool Execute(MenuStack stack);
    }

    private sealed record PushCommand(IMenu Menu) : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.PushNow(Menu);
    }

    private sealed record PopCommand : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.PopNow();
    }

    private sealed record ReplaceCommand(IMenu Menu) : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.ReplaceNow(Menu);
    }

    private sealed record RemoveCommand(IMenu Menu) : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.RemoveNow(Menu);
    }

    private sealed record ClearCommand : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.ClearNow();
    }

    private sealed record DispatchCommand(MenuInputAction Action) : StackCommand
    {
        public override bool Execute(MenuStack stack) => stack.DispatchNow(Action);
    }

    private readonly Queue<StackCommand> _pending = new();
    private int _depth;

    public event Action<IMenu?, IMenu?>? TopChanged;

    public IMenu? Top => _menus.Count > 0 ? _menus[^1] : null;

    public int Count => _menus.Count;

    public IReadOnlyList<IMenu> Menus => _menus;

    public bool Contains(IMenu menu) => _menus.Contains(menu);

    public bool Push(IMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return Run(new PushCommand(menu));
    }

    public bool Pop() => Run(new PopCommand());

    public bool Replace(IMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return Run(new ReplaceCommand(menu));
    }

    public bool Remove(IMenu menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        return Run(new RemoveCommand(menu));
    }

    public bool Clear() => Run(new ClearCommand());

    public bool Dispatch(MenuInputAction action) => Run(new DispatchCommand(action));

    private bool Run(StackCommand operation)
    {
        if (_depth > 0)
        {
            _pending.Enqueue(operation);
            return true;
        }
        _depth++;
        try
        {
            var result = operation.Execute(this);
            while (_pending.Count > 0) _pending.Dequeue().Execute(this);
            return result;
        }
        catch
        {
            _pending.Clear();
            throw;
        }
        finally
        {
            _depth--;
        }
    }

    private bool PushNow(IMenu menu)
    {
        if (_menus.Contains(menu)) return false;
        var below = Top;
        if (below is { IsModal: true } && !menu.IsModal) return false;
        _menus.Add(menu);
        var covered = false;
        try
        {
            below?.OnCovered();
            covered = below is not null;
            menu.OnOpened();
        }
        catch
        {
            _menus.Remove(menu);
            if (covered) below!.OnUncovered();
            throw;
        }
        TopChanged?.Invoke(below, menu);
        return true;
    }

    private bool PopNow()
    {
        if (_menus.Count == 0) return false;
        var closed = _menus[^1];
        _menus.RemoveAt(_menus.Count - 1);
        closed.OnClosed();
        var now = Top;
        now?.OnUncovered();
        TopChanged?.Invoke(closed, now);
        return true;
    }

    private bool ReplaceNow(IMenu menu)
    {
        if (_menus.Count == 0) return PushNow(menu);
        var old = _menus[^1];
        if (_menus.Contains(menu)) return false;
        if (old.IsModal && !menu.IsModal) return false;
        _menus.RemoveAt(_menus.Count - 1);
        old.OnClosed();
        _menus.Add(menu);
        try
        {
            menu.OnOpened();
        }
        catch
        {
            _menus.Remove(menu);
            var now = Top;
            now?.OnUncovered();
            TopChanged?.Invoke(old, now);
            throw;
        }
        TopChanged?.Invoke(old, menu);
        return true;
    }

    private bool RemoveNow(IMenu menu)
    {
        var index = _menus.IndexOf(menu);
        if (index < 0) return false;
        if (index == _menus.Count - 1) return PopNow();
        _menus.RemoveAt(index);
        menu.OnClosed();
        return true;
    }

    private bool ClearNow()
    {
        if (_menus.Count == 0) return false;
        var oldTop = _menus[^1];
        while (_menus.Count > 0)
        {
            var closed = _menus[^1];
            _menus.RemoveAt(_menus.Count - 1);
            closed.OnClosed();
        }
        TopChanged?.Invoke(oldTop, Top);
        return true;
    }

    private bool DispatchNow(MenuInputAction action)
    {
        var top = Top;
        if (top is null) return false;
        if (top.HandleAction(action)) return true;
        if (action != MenuInputAction.Back || !top.CloseOnBack) return false;
        if (_pending.Count > 0 || !ReferenceEquals(Top, top)) return false;
        return PopNow();
    }
}
}

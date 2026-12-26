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

    public event Action? StackChanged;

    public event Action<bool>? CursorChanged;

    public IMenu? Top => _menus.Count > 0 ? _menus[^1] : null;

    public int Count => _menus.Count;

    public IReadOnlyList<IMenu> Menus => _menus;

    public bool PausesGame
    {
        get
        {
            for (var i = 0; i < _menus.Count; i++)
                if ((_menus[i].Flags & MenuFlags.PausesGame) != 0)
                    return true;
            return false;
        }
    }

    public bool CursorVisible { get; private set; }

    public IMenu? CursorOwner { get; private set; }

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

    public bool RefreshCursor()
    {
        IMenu? owner = null;
        for (var i = _menus.Count - 1; i >= 0; i--)
        {
            var candidate = _menus[i];
            if (candidate.DepthPriority < IMenu.CursorDepthCutoff && (candidate.Flags & MenuFlags.IgnoreForCursor) == 0)
            {
                owner = candidate;
                break;
            }
        }
        CursorOwner = owner;
        var visible = owner is not null && (owner.Flags & MenuFlags.UsesCursor) != 0;
        if (visible != CursorVisible)
        {
            CursorVisible = visible;
            CursorChanged?.Invoke(visible);
        }
        return visible;
    }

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

    private int FindInsertIndex(IMenu menu)
    {
        var priority = menu.DepthPriority;
        var lo = 0;
        var hi = _menus.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (_menus[mid].DepthPriority <= priority)
                lo = mid + 1;
            else
                hi = mid;
        }
        return lo;
    }

    private bool PushNow(IMenu menu)
    {
        if (_menus.Contains(menu)) return false;
        var below = Top;
        if (below is { IsModal: true } && !menu.IsModal) return false;
        var insertAt = FindInsertIndex(menu);
        var becomesTop = insertAt == _menus.Count;
        _menus.Insert(insertAt, menu);
        var covered = false;
        try
        {
            if (becomesTop)
            {
                below?.OnCovered();
                covered = below is not null;
                menu.OnOpened();
            }
            else
            {
                menu.OnOpened();
                menu.OnCovered();
            }
        }
        catch
        {
            _menus.Remove(menu);
            if (covered) below!.OnUncovered();
            throw;
        }
        NotifyStackChanged();
        if (becomesTop) TopChanged?.Invoke(below, menu);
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
        NotifyStackChanged();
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
        var insertAt = FindInsertIndex(menu);
        var becomesTop = insertAt == _menus.Count;
        var uncovered = false;
        _menus.Insert(insertAt, menu);
        try
        {
            menu.OnOpened();
            if (!becomesTop)
            {
                menu.OnCovered();
                uncovered = true;
                Top?.OnUncovered();
            }
        }
        catch
        {
            _menus.Remove(menu);
            if (!uncovered) Top?.OnUncovered();
            NotifyStackChanged();
            TopChanged?.Invoke(old, Top);
            throw;
        }
        NotifyStackChanged();
        TopChanged?.Invoke(old, Top);
        return true;
    }

    private bool RemoveNow(IMenu menu)
    {
        var index = _menus.IndexOf(menu);
        if (index < 0) return false;
        if (index == _menus.Count - 1) return PopNow();
        _menus.RemoveAt(index);
        menu.OnClosed();
        NotifyStackChanged();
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
        NotifyStackChanged();
        TopChanged?.Invoke(oldTop, Top);
        return true;
    }

    private void NotifyStackChanged()
    {
        IMenu? topInteractive = null;
        var topButtonBarFound = false;
        for (var i = _menus.Count - 1; i >= 0; i--)
        {
            var menu = _menus[i];
            if (topInteractive is null && (menu.Flags & (MenuFlags.Modal | MenuFlags.UsesCursor)) != 0)
                topInteractive = menu;
            if ((menu.Flags & MenuFlags.TopmostRenderedMenu) != 0 && menu.DepthPriority < IMenu.ButtonBarDepthCutoff)
            {
                if (!topButtonBarFound)
                {
                    topButtonBarFound = true;
                    menu.SetIsTopButtonBar(true);
                }
                else
                {
                    menu.SetIsTopButtonBar(false);
                }
            }
        }
        var passed = topInteractive is null;
        var topMenuId = topInteractive?.Id ?? string.Empty;
        var snapshot = _menus.ToArray();
        for (var i = 0; i < snapshot.Length; i++)
        {
            var menu = snapshot[i];
            if (ReferenceEquals(menu, topInteractive) || (!string.IsNullOrEmpty(topMenuId) && string.Equals(menu.Id, topMenuId, StringComparison.Ordinal)))
                passed = true;
            menu.OnMenuStackChanged(topMenuId, passed);
        }
        RefreshCursor();
        StackChanged?.Invoke();
    }

    private bool DispatchNow(MenuInputAction action)
    {
        if (_menus.Count == 0) return false;
        for (var i = _menus.Count - 1; i >= 0; i--)
        {
            var menu = _menus[i];
            if (menu.HandleAction(action)) return true;
            if (i == _menus.Count - 1 && action == MenuInputAction.Back && menu.CloseOnBack)
            {
                if (_pending.Count > 0 || !ReferenceEquals(Top, menu)) return false;
                return PopNow();
            }
            if ((menu.Flags & MenuFlags.BlocksFurtherInput) != 0)
                return false;
        }
        return false;
    }
}
}

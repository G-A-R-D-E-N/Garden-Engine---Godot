#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace OpenCommonwealth;

// Every Godot Popup is an OS window and hides itself on application focus-out, so OptionButton and
// button+PopupMenu dropdowns are both dead on arrival inside the editor here. These are plain
// Controls: a header button, and a hidden panel that opens underneath it.
public sealed class DropdownGroup
{
    public sealed class Entry
    {
        public Button Header = null!;
        public PanelContainer Body = null!;
        public VBoxContainer Items = null!;
        public string Key = "";
    }

    private readonly List<Entry> _entries = new();

    public Entry Make(Container headerParent, Container bodyParent, string tooltip, int maxHeight)
    {
        var entry = new Entry
        {
            Header = new Button
            {
                TooltipText = tooltip,
                Alignment = HorizontalAlignment.Left,
                Icon = EditorInterface.Singleton.GetBaseControl().GetThemeIcon("arrow", "OptionButton"),
                IconAlignment = HorizontalAlignment.Right,
            },
            Body = new PanelContainer { Visible = false },
            Items = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill },
        };

        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = maxHeight > 0 ? ScrollContainer.ScrollMode.Auto : ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, maxHeight),
        };
        scroll.AddChild(entry.Items);
        entry.Body.AddChild(scroll);

        headerParent.AddChild(entry.Header);
        bodyParent.AddChild(entry.Body);

        entry.Header.Pressed += () =>
        {
            var show = !entry.Body.Visible;
            CloseAll();
            entry.Body.Visible = show;
        };

        _entries.Add(entry);
        return entry;
    }

    public void CloseAll()
    {
        foreach (var entry in _entries) entry.Body.Visible = false;
    }

    public void SetItems(Entry entry, IEnumerable<(string Text, string Key)> items, Action<string> onPick,
        string? keep = null)
    {
        foreach (var child in entry.Items.GetChildren())
        {
            entry.Items.RemoveChild(child);
            child.QueueFree();
        }
        entry.Body.Visible = false;
        entry.Key = "";
        entry.Header.Text = "";

        var first = true;
        foreach (var (text, key) in items)
        {
            var item = new Button { Text = text, Alignment = HorizontalAlignment.Left, Flat = true };
            item.Pressed += () =>
            {
                entry.Key = key;
                entry.Header.Text = text;
                entry.Body.Visible = false;
                onPick(key);
            };
            entry.Items.AddChild(item);
            if (first || key == keep)
            {
                entry.Key = key;
                entry.Header.Text = text;
                first = false;
            }
        }
    }
}
#endif

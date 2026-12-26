using Godot;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public partial class PipBoyStrip : HBoxContainer
{
    public PipBoyStrip()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Sync(IReadOnlyList<string> labels, int selected, Action<int> choose)
    {
        if (GetChildCount() != labels.Count)
        {
            PipBoyStyle.Clear(this);
            for (var i = 0; i < labels.Count; i++)
            {
                var index = i;
                var button = new Button { Flat = true, FocusMode = FocusModeEnum.None, MouseFilter = MouseFilterEnum.Stop };
                button.Pressed += () => choose(index);
                AddChild(button);
            }
        }
        for (var i = 0; i < labels.Count; i++)
        {
            if (GetChild(i) is not Button button)
                continue;
            if (button.Text != labels[i])
                button.Text = labels[i];
            if (i == selected)
                button.AddThemeColorOverride("font_color", PipBoyStyle.Accent);
            else
                button.RemoveThemeColorOverride("font_color");
        }
    }
}

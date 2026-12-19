using Godot;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using System;
using System.Collections.Generic;

namespace OpenCommonwealth.UI.PipBoy;

public abstract partial class PipBoyTabView : Control
{
    public event Action? HintsChanged;

    public abstract PipBoyTab Tab { get; }

    public virtual IPipBoyTabSource? Source => null;

    public virtual IReadOnlyList<MenuHint> Hints => Array.Empty<MenuHint>();

    public virtual bool CapturesBack => false;

    public virtual bool Modal => false;

    public Func<PipBoyTab, string, bool>? JumpHandler { get; set; }

    public virtual bool HandleAction(MenuInputAction action) => false;

    public virtual void OnShown()
    {
    }

    public virtual void OnHidden()
    {
    }

    public virtual void Refresh()
    {
    }

    protected void RaiseHintsChanged() => HintsChanged?.Invoke();

    protected bool RequestJump(PipBoyTab tab, string key) => JumpHandler?.Invoke(tab, key) ?? false;
}

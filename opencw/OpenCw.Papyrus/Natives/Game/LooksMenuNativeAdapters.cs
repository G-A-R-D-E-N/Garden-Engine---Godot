using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class LooksMenuNativeAdapters(IScriptHost host, EvidenceGate gate, EventRegistrations registrations, ILooksMenuNativeHost looksHost)
{
    public LooksMenuNativeAdapters(IScriptHost host, EvidenceGate gate, EventRegistrations registrations, Func<int, Action, bool> open)
        : this(host, gate, registrations, new DelegateLooksMenuHost(open)) { }


    public const string SystemKey = "system.looks";
    public const string MenuName = LooksMenuConstants.MenuName;
    public const string SpecialMenuName = LooksMenuConstants.SpecialMenuName;
    public const string EventKind = LooksMenuConstants.EventKind;
    public const string HandlerName = "OnMenuOpenCloseEvent";
    public const string LooksMenuEventKind = LooksMenuConstants.LooksMenuEventKind;
    public const string LooksMenuHandlerName = "OnLooksMenuEvent";
    public static readonly GameplayNativeFamily ShowFamily = NativeBinding.Family("looks", SystemKey, "Game", "ShowRaceMenu");
    public static readonly GameplayNativeFamily RegisterFamily = NativeBinding.Family("looks", SystemKey, "ScriptObject", "RegisterForMenuOpenCloseEvent");
    public static readonly GameplayNativeFamily UnregisterFamily = NativeBinding.Family("looks", SystemKey, "ScriptObject", "UnregisterForMenuOpenCloseEvent");
    public static readonly GameplayNativeFamily RegisterLooksFamily = NativeBinding.Family("looks", SystemKey, "ScriptObject", "RegisterForLooksMenuEvent");
    public static readonly GameplayNativeFamily UnregisterLooksFamily = NativeBinding.Family("looks", SystemKey, "ScriptObject", "UnregisterForLooksMenuEvent");

    private readonly Queue<(string Menu, bool Opening)> _pending = new();
    private int _generation;

    public bool IsOpen { get; private set; }

    public int Pending => _pending.Count;

    private readonly Queue<int> _comments = new();

    public void EnqueueLooksEvent(int flavor) => _comments.Enqueue(flavor);

    public void EnqueueMenuEvent(string menuName, bool opening)
    {
        if (string.IsNullOrWhiteSpace(menuName)) return;
        _pending.Enqueue((NormalizeMenuName(menuName), opening));
    }

    public AdapterReport Bind()
    {
        var shows = NativeBinding.Bind(host, gate, SystemKey, "opens the Garden looks menu", NativeTargetKind.Static, null,
            new NativeBinding.Native(ShowFamily, Show));
        var events = NativeBinding.Bind(host, gate, SystemKey, "LooksMenu open and close events are delivered", NativeTargetKind.ScriptInstance, null,
            new NativeBinding.Native(RegisterFamily, (receiver, arguments) => Change(receiver, arguments, true)),
            new NativeBinding.Native(UnregisterFamily, (receiver, arguments) => Change(receiver, arguments, false)),
            new NativeBinding.Native(RegisterLooksFamily, (receiver, arguments) => ChangeLooks(receiver, arguments, true)),
            new NativeBinding.Native(UnregisterLooksFamily, (receiver, arguments) => ChangeLooks(receiver, arguments, false)));
        return new AdapterReport(shows.Natives.Concat(events.Natives).ToList(), shows.Bound + events.Bound, shows.Unbound + events.Unbound);
    }

    private void Closed(int generation)
    {
        if (!IsOpen || generation != _generation) return;
        IsOpen = false;
        _pending.Enqueue((MenuName, false));
    }

    public int Drain()
    {
        var sent = 0;
        for (var left = _pending.Count; left > 0; left--)
        {
            var (menu, opening) = _pending.Dequeue();
            foreach (var (receiver, _, filter) in registrations.Of(EventKind))
            {
                if (!string.Equals(filter, menu, StringComparison.OrdinalIgnoreCase)) continue;
                var result = host.RunEvent(receiver, HandlerName, PapyrusValue.FromString(menu), PapyrusValue.FromBool(opening));
                if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
            }
        }
        while (_comments.TryDequeue(out var flavor))
        {
            foreach (var (receiver, _, _) in registrations.Of(LooksMenuEventKind))
            {
                var result = host.RunEvent(receiver, LooksMenuHandlerName, PapyrusValue.FromInt(flavor));
                if (result.Completed || result.Reason == VmStopReason.Waiting) sent++;
            }
        }
        return sent;
    }

    public void Clear()
    {
        _pending.Clear();
        _comments.Clear();
        IsOpen = false;
        _generation++;
    }

    internal void OpenRaceMenu(int mode, string? femaleSpouse = null, string? maleSpouse = null, string? menuTarget = null, string? vendor = null)
    {
        if (IsOpen) return;
        looksHost.SetMenuSpouses(femaleSpouse, maleSpouse);
        looksHost.SetMenuVendor(menuTarget, vendor);
        var generation = ++_generation;
        _pending.Enqueue((MenuName, true));
        IsOpen = true;
        bool shown;
        try
        {
            shown = looksHost.Open(mode, () => Closed(generation));
        }
        catch
        {
            Closed(generation);
            throw;
        }
        if (!shown) Closed(generation);
    }

    private PapyrusValue Show(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        if (arguments.Count > 5) throw new InvalidOperationException("ShowRaceMenu takes at most five arguments");
        var mode = arguments.Count > 1 && arguments[1].Kind == PapyrusValueKind.Int ? (int)arguments[1].Integer : 0;
        OpenRaceMenu(mode, RefArg(2), RefArg(3), RefArg(0), RefArg(4));
        return PapyrusValue.None;

        string? RefArg(int index) => arguments.Count > index && arguments[index].Kind == PapyrusValueKind.Object ? NativeReferenceKeys.ObjectKey(arguments[index]) : null;
    }

    private PapyrusValue Change(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool add)
    {
        if (receiver.Reference is not ScriptInstance instance) throw new InvalidOperationException("a menu event registration needs an attached script as receiver");
        if (arguments.Count != 1 || arguments[0].Kind is not (PapyrusValueKind.String or PapyrusValueKind.None))
            throw new InvalidOperationException("RegisterForMenuOpenCloseEvent takes one menu name");
        var menu = NormalizeMenuName(arguments[0].Text ?? string.Empty);
        if (add) registrations.Add(instance, EventKind, menu);
        else registrations.Remove(instance, EventKind, menu);
        return PapyrusValue.None;
    }

    private PapyrusValue ChangeLooks(PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments, bool add)
    {
        if (arguments.Count != 0) throw new InvalidOperationException("RegisterForLooksMenuEvent takes no arguments");
        if (receiver.Reference is ScriptInstance instance)
        {
            if (add) registrations.Add(instance, LooksMenuEventKind, MenuName);
            else registrations.Remove(instance, LooksMenuEventKind, MenuName);
        }
        return PapyrusValue.None;
    }

    private static string NormalizeMenuName(string menu)
    {
        if (string.Equals(menu, MenuName, StringComparison.OrdinalIgnoreCase)) return MenuName;
        if (string.Equals(menu, SpecialMenuName, StringComparison.OrdinalIgnoreCase)) return SpecialMenuName;
        return menu;
    }
}

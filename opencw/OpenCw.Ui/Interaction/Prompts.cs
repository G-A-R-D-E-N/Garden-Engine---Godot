namespace OpenCommonwealth.Services.Ui.Prompts
{
using global::System;
using global::System.Collections.Generic;
using global::System.Linq;

public sealed record ActionHintSpec(
    string Name,
    string Key,
    string Fallback,
    string Text,
    int Pad = 0,
    bool Visible = true,
    bool Enabled = true);

public sealed record ActionHintItem(string Name, string Binding, string Text, bool Visible, bool Enabled, bool Held)
{
    public string Caption => Binding.Length > 0 ? Binding + ": " + Text : Text;
}

public interface IActionHintSource
{
    IReadOnlyList<ActionHintSpec> Hints { get; }

    bool Controller { get; }

    IReadOnlySet<int> Held { get; }

    void Invoke(string name);
}

public sealed class InMemoryActionHintSource : IActionHintSource
{
    private readonly List<ActionHintSpec> _hints = new();
    private readonly List<string> _invoked = new();

    public IReadOnlyList<ActionHintSpec> Hints => _hints;

    public bool Controller { get; set; }

    public IReadOnlySet<int> Held { get; set; } = new HashSet<int>();

    public IReadOnlyList<string> Invoked => _invoked;

    public void Set(IEnumerable<ActionHintSpec> hints)
    {
        _hints.Clear();
        _hints.AddRange(hints);
    }

    public event Action<string>? Activated;

    public void Invoke(string name)
    {
        _invoked.Add(name);
        Activated?.Invoke(name);
    }
}

public sealed class ActionHintBarModel
{
    private static readonly char[] ForbiddenNameChars = { '.', ':', '@', '/', '"', '%' };

    private readonly IActionHintSource _source;
    private IReadOnlyList<ActionHintItem> _items = Array.Empty<ActionHintItem>();

    public ActionHintBarModel(IActionHintSource source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
    }

    public IReadOnlyList<ActionHintItem> Items => _items;

    public int Rejected { get; private set; }

    public int Version { get; private set; }

    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(ForbiddenNameChars) < 0 && !name.Any(char.IsControl);

    public void Sync()
    {
        bool controller = _source.Controller;
        var held = new HashSet<int>(_source.Held ?? new HashSet<int>());
        var seen = new HashSet<string>();
        var items = new List<ActionHintItem>();
        int rejected = 0;
        foreach (var spec in _source.Hints ?? Array.Empty<ActionHintSpec>())
        {
            if (spec is null || !IsValidName(spec.Name) || spec.Text is null || !seen.Add(spec.Name))
            {
                rejected++;
                continue;
            }
            string binding = (controller ? spec.Fallback : spec.Key) ?? "";
            items.Add(new ActionHintItem(spec.Name, binding, spec.Text, spec.Visible, spec.Enabled, controller && held.Contains(spec.Pad)));
        }
        Rejected = rejected;
        if (items.SequenceEqual(_items)) return;
        _items = items;
        Version++;
    }

    public bool IsActivatable(string name) => Find(name) is { Visible: true, Enabled: true };

    public bool Activate(string name)
    {
        if (!IsActivatable(name)) return false;
        _source.Invoke(name);
        return true;
    }

    private ActionHintItem? Find(string name) => _items.FirstOrDefault(item => item.Name == name);
}
}

namespace OpenCommonwealth.Services.Ui.Prompts
{
using global::System;

public readonly record struct ContextPromptDetails(string Target, string Action, string Binding = "");

public interface IContextPromptSource
{
    ContextPromptDetails? Current { get; }
}

public sealed class InMemoryContextPromptSource : IContextPromptSource
{
    public ContextPromptDetails? Current { get; private set; }

    public void Set(string target, string action, string binding = "") =>
        Current = new ContextPromptDetails(target, action, binding);

    public void Clear() => Current = null;
}

public sealed class ContextPromptModel
{
    public bool Visible { get; private set; }

    public string TargetName { get; private set; } = "";

    public string Action { get; private set; } = "";

    public string Binding { get; private set; } = "";

    public int Version { get; private set; }

    public string ActionLine => string.IsNullOrWhiteSpace(Binding) ? Action : Binding + ": " + Action;

    public void ShowDetails(string? targetName, string? action, string? binding)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            ClearDetails();
            return;
        }
        string target = targetName ?? "";
        string bind = binding ?? "";
        if (Visible && target == TargetName && action == Action && bind == Binding) return;
        Visible = true;
        TargetName = target;
        Action = action;
        Binding = bind;
        Version++;
    }

    public void ClearDetails()
    {
        if (!Visible && TargetName.Length == 0 && Action.Length == 0 && Binding.Length == 0) return;
        Visible = false;
        TargetName = "";
        Action = "";
        Binding = "";
        Version++;
    }

    public void Sync(IContextPromptSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Current is { } details) ShowDetails(details.Target, details.Action, details.Binding);
        else ClearDetails();
    }
}
}

namespace OpenCommonwealth.Services.Ui.Prompts
{
using global::System;
using global::System.Collections.Generic;
using global::System.Globalization;
using global::System.Linq;
using global::OpenCommonwealth.Services.Ui.Character;
using global::OpenCommonwealth.Services.Ui.Menus;

public sealed record ActivationOption(string Text, bool Enabled = true, string DisabledReason = "", int? Slot = null);

public sealed record ActivateRow(int Index, int Slot, string Text, bool Enabled, string Reason);

public interface IMultiActivateListener
{
    bool IsValid();
    bool IsAimed();
    void Chosen(int index);
}

public sealed class MultiActivateController : ListDetailController<ActivateRow>
{
    public const int MaxOptions = 4;
    public const int MinOptions = 2;
    public const double LookAwaySeconds = 0.5;
    public const string DisabledText = "Not available.";

    private static readonly string[] SlotNames = { "Down", "Right", "Left", "Up" };

    private sealed class CallbackListener : IMultiActivateListener
    {
        private readonly Func<bool> _isValid;
        private readonly Func<bool> _isAimed;
        private readonly Action<int> _chosen;

        public CallbackListener(Func<bool> isValid, Func<bool> isAimed, Action<int> chosen)
        {
            _isValid = isValid;
            _isAimed = isAimed;
            _chosen = chosen;
        }

        public bool IsValid() => _isValid();
        public bool IsAimed() => _isAimed();
        public void Chosen(int index) => _chosen(index);
    }

    private static readonly IReadOnlyDictionary<MenuInputAction, int> DirectionSlots =
        new Dictionary<MenuInputAction, int>
        {
            [MenuInputAction.Down] = 0,
            [MenuInputAction.Right] = 1,
            [MenuInputAction.Left] = 2,
            [MenuInputAction.Up] = 3,
        };

    private IMultiActivateListener? _listener;
    private IReadOnlyList<ActivationOption> _options;
    private double _awayFor;

    private MultiActivateController(IReadOnlyList<ActivationOption> options, IMultiActivateListener listener)
        : base(new PlainListModel<ActivateRow>(row => row.Index.ToString(CultureInfo.InvariantCulture), TextOf))
    {
        _options = options;
        _listener = listener;
        Rebuild(null);
        Rows.Accepted += row => Choose(row.Index);
        Finished += _ => _listener = null;
    }

    public override string Title => "Activate";

    public override IReadOnlyList<MenuHint> Hints => new[]
    {
        new MenuHint(MenuInputAction.Accept, "Choose"),
        new MenuHint(MenuInputAction.Back, "Cancel"),
    };

    public override IReadOnlyList<MenuTextLine> DetailLines
    {
        get
        {
            var row = Rows.Selected;
            if (row is null || row.Enabled) return Array.Empty<MenuTextLine>();
            return new[] { new MenuTextLine(row.Reason.Length > 0 ? row.Reason : DisabledText, LineTone.Bad) };
        }
    }

    public static MultiActivateController? TryCreate(IReadOnlyList<ActivationOption>? options, Func<bool>? isValid,
                                                     Func<bool>? isAimed, Action<int>? chosen)
    {
        if (isValid is null || isAimed is null || chosen is null) return null;
        return TryCreate(options, new CallbackListener(isValid, isAimed, chosen));
    }

    public static MultiActivateController? TryCreate(IReadOnlyList<ActivationOption>? options, IMultiActivateListener? listener)
    {
        if (options is null || listener is null) return null;
        var kept = Clean(options);
        if (kept is null || !listener.IsValid()) return null;
        return new MultiActivateController(kept, listener);
    }

    public override bool Handle(MenuInputAction action)
    {
        if (IsFinished || _listener is null) return false;
        if (DirectionSlots.TryGetValue(action, out var slot)) return ChooseSlot(slot);
        if (action == MenuInputAction.Accept)
        {
            if (Rows.Selected is { } row) Choose(row.Index);
            return true;
        }
        if (action != MenuInputAction.Back) return false;
        Finish(false);
        return true;
    }

    public override void Tick(double deltaSeconds)
    {
        base.Tick(deltaSeconds);
        if (IsFinished || _listener is not { } listener) return;
        if (!listener.IsValid())
        {
            Finish(false);
            return;
        }
        if (listener.IsAimed())
        {
            _awayFor = 0;
            return;
        }
        if (double.IsFinite(deltaSeconds) && deltaSeconds > 0) _awayFor += deltaSeconds;
        if (_awayFor >= LookAwaySeconds) Finish(false);
    }

    public bool SetOptions(IReadOnlyList<ActivationOption>? options)
    {
        if (IsFinished || _listener is null) return false;
        var kept = options is null ? null : Clean(options);
        if (kept is null)
        {
            Finish(false);
            return false;
        }
        var focus = Rows.SelectedIndex;
        _options = kept;
        Rebuild(null);
        if (focus >= 0 && focus < Rows.RowCount && _options[focus].Enabled) Rows.Select(focus);
        return true;
    }

    private static IReadOnlyList<ActivationOption>? Clean(IReadOnlyList<ActivationOption> options)
    {
        var kept = options.Where(option => option is not null && !string.IsNullOrWhiteSpace(option.Text)).Take(MaxOptions).ToList();
        return kept.Count < MinOptions ? null : kept;
    }

    private static string TextOf(ActivateRow row) => SlotNames[row.Slot] + ": " + row.Text;

    private static int[] SlotsFor(IReadOnlyList<ActivationOption> options)
    {
        var wanted = options.Select(option => option.Slot).ToList();
        var valid = wanted.All(slot => slot is >= 0 and < MaxOptions) && wanted.Distinct().Count() == wanted.Count;
        return valid ? wanted.Select(slot => slot!.Value).ToArray() : Enumerable.Range(0, options.Count).ToArray();
    }

    private void Rebuild(string? selectKey)
    {
        var slots = SlotsFor(_options);
        var rows = _options.Select((option, index) => new ActivateRow(index, slots[index], option.Text, option.Enabled, option.DisabledReason))
            .ToList();
        Rows.ShowRows(rows, selectKey);
        var first = rows.FindIndex(row => row.Enabled);
        if (first >= 0) Rows.Select(first);
    }

    private bool ChooseSlot(int slot)
    {
        var row = Rows.Rows.FirstOrDefault(candidate => candidate.Slot == slot);
        if (row is not null) Choose(row.Index);
        return true;
    }

    private void Choose(int index)
    {
        if (IsFinished || _listener is null || index < 0 || index >= _options.Count) return;
        var option = _options[index];
        if (!option.Enabled)
        {
            Say(option.DisabledReason.Length > 0 ? option.DisabledReason : DisabledText);
            Sound("menu.blocked");
            return;
        }
        var listener = _listener;
        _listener = null;
        Sound("menu.confirm");
        Finish(true);
        listener?.Chosen(index);
    }
}
}

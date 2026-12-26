using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Ui;

public sealed class UiServices : IDisposable
{
    public const int Dismissed = -1;
    public const string BindingKey = "ui.native.binding";
    public const string LatentKey = "ui.latent.results";
    public const string MenuKey = "ui.menu.natives";

    public static IReadOnlyList<string> Natives { get; } = new[]
    {
        "Debug.Notification",
        "Debug.MessageBox",
        "Message.Show",
        "Message.ShowAsHelpMessage",
        "Message.UnshowAsHelpMessage",
        "Message.ClearHelpMessages",
        "UI.OpenMenu",
        "UI.IsMenuOpen",
        "UI.Get",
        "UI.Set",
        "UI.Invoke",
    };

    private readonly IScriptHost _host;
    private readonly IUiService? _service;
    private readonly EvidenceGate _gate;
    private readonly TimeSpan? _showTimeout;
    private readonly TimeProvider _clock;
    private readonly Func<string, string?>? _messageText;
    private readonly Func<string, IReadOnlyList<string>?>? _messageButtons;
    private readonly Func<string, IReadOnlyList<(string Text, int ButtonIndex)>?>? _messageChoices;
    private readonly Func<string, bool>? _messageHidden;
    private readonly Func<string, bool>? _cornerMessage;
    private readonly Dictionary<long, ParkedShow> _parked = new();
    private readonly object _parkedLock = new();
    private static readonly ConditionalWeakTable<IScriptHost, UiServices> s_attached = new();
    private static long s_lastToken;

    internal static UiServices? ForHost(IScriptHost host) => s_attached.TryGetValue(host, out var attached) ? attached : null;
    private long _showing;
    private bool _closed;

    public UiServices(IScriptHost host, IUiService? service, EvidenceGate gate, TimeSpan? showTimeout = null,
        TimeProvider? clock = null, Func<string, string?>? messageText = null,
        Func<string, IReadOnlyList<string>?>? messageButtons = null, Func<string, bool>? cornerMessage = null,
        Func<string, IReadOnlyList<(string Text, int ButtonIndex)>?>? messageChoices = null,
        Func<string, bool>? messageHidden = null)
    {
        _messageText = messageText;
        _messageButtons = messageButtons;
        _messageChoices = messageChoices;
        _messageHidden = messageHidden;
        _cornerMessage = cornerMessage;
        if (showTimeout is { } limit && limit <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(showTimeout));
        _host = host;
        _service = service;
        _gate = gate;
        _showTimeout = showTimeout;
        _clock = clock ?? TimeProvider.System;
    }

    public int Bound { get; private set; }
    public int Blocked { get; private set; }
    public int Refused { get; private set; }
    public int Parked { get { lock (_parkedLock) return _parked.Count; } }
    public int Expired { get; private set; }
    public long LastToken { get; private set; }

    public UiReport Attach()
    {
        var bindings = new List<UiBinding>();
        var bound = 0;
        var blocked = 0;
        var service = _service;
        if (service is null || !_gate.Gate(BindingKey).Allowed)
        {
            foreach (var native in Natives)
            {
                blocked++;
                Blocked++;
                bindings.Add(new UiBinding(native, false, service is null
                    ? "no UI service was supplied, so the native is not bound"
                    : "the UI native binding is not proven, so the native is not bound"));
            }
            return new UiReport(bindings, bound, blocked);
        }

        var menuAllowed = _gate.Gate(MenuKey).Allowed;
        foreach (var native in Natives)
        {
            var reason = UiNativeRegistrar.Blocker(_host, native, menuAllowed);
            if (reason is not null)
            {
                blocked++;
                Blocked++;
                bindings.Add(new UiBinding(native, false, reason));
                continue;
            }
            UiNativeRegistrar.Register(_host, native, service, Show, MessageText, receiver =>
                receiver.Reference is EngineObjectReference form && _messageHidden?.Invoke(form.Identity) == true);
            if (native == "Message.Show") s_attached.AddOrUpdate(_host, this);
            bound++;
            Bound++;
            bindings.Add(new UiBinding(native, true, "the native is bound through the Garden UI service"));
        }

        return new UiReport(bindings, bound, blocked);
    }

    public bool Complete(long token, int choice)
    {
        bool known;
        lock (_parkedLock) known = _parked.ContainsKey(token);
        if (!known)
        {
            Refused++;
            return false;
        }
        if (!TryComplete(token, choice))
        {
            Refused++;
            if (token != _showing) Forget(token, cancel: true);
            return false;
        }
        Forget(token);
        return true;
    }

    public int Expire()
    {
        if (_showTimeout is null) return 0;
        var now = _clock.GetUtcNow();
        long[] overdue;
        lock (_parkedLock)
        {
            if (_parked.Count == 0) return 0;
            overdue = _parked.Where(entry => entry.Value.Deadline <= now).Select(entry => entry.Key).ToArray();
        }
        foreach (var token in overdue)
        {
            Forget(token, cancel: true);
            if (!TryComplete(token, Dismissed)) Refused++;
            Expired++;
        }
        return overdue.Length;
    }

    public void Shutdown()
    {
        _closed = true;
        long[] tokens;
        lock (_parkedLock) tokens = _parked.Keys.ToArray();
        foreach (var token in tokens) Forget(token, cancel: true);
    }

    public void Dispose() => Shutdown();

    internal long? BeginShow(string? receiverIdentity, string? explicitText, IReadOnlyList<double> numbers)
    {
        var service = _service ?? throw new InvalidOperationException("no UI service was supplied, so Message.Show was refused");
        return BeginShow(service, receiverIdentity, explicitText, numbers);
    }

    private long? BeginShow(IUiService service, string? receiverIdentity, string? explicitText, IReadOnlyList<double> numbers)
    {
        if (!_gate.Gate(LatentKey).Allowed)
        {
            Refused++;
            throw new InvalidOperationException("the UI latent result key is not allowed, so Message.Show was refused");
        }
        var wait = _gate.Gate(NativeWait.Key, countApproximation: false);
        if (!wait.Allowed)
        {
            Refused++;
            throw new InvalidOperationException($"{wait.Key}: {wait.Reason}");
        }
        if (_closed)
        {
            Refused++;
            throw new InvalidOperationException("the UI services were shut down, so Message.Show was refused");
        }
        var text = explicitText
            ?? (receiverIdentity is not null && _messageText?.Invoke(receiverIdentity) is { } recorded ? recorded : string.Empty);
        text = FillNumbers(text, numbers);
        if (receiverIdentity is not null && _cornerMessage?.Invoke(receiverIdentity) == true)
        {
            if (text.Length > 0) service.Notify(text);
            return null;
        }
        if (receiverIdentity is not null && _messageHidden?.Invoke(receiverIdentity) == true) return null;
        var choices = receiverIdentity is null ? null : _messageChoices?.Invoke(receiverIdentity);
        if (choices is not null && choices.Count == 0) return null;
        var buttons = choices is not null
            ? choices.Select(c => c.Text).ToArray()
            : (receiverIdentity is null ? Array.Empty<string>() : (_messageButtons?.Invoke(receiverIdentity) ?? Array.Empty<string>()));
        var token = Interlocked.Increment(ref s_lastToken);
        LastToken = token;
        var source = new CancellationTokenSource();
        lock (_parkedLock)
            _parked[token] = new ParkedShow(source, _showTimeout is { } limit ? _clock.GetUtcNow() + limit : null);
        _showing = token;
        try
        {
            if (choices is not null)
                service.ShowMessage(text, choices, choice => Complete(token, choice), source.Token);
            else
                service.ShowMessage(text, buttons, choice => Complete(token, choice), source.Token);
        }
        catch
        {
            Refused++;
            Forget(token);
            throw;
        }
        finally
        {
            _showing = 0;
        }
        return token;
    }

    private string MessageText(PapyrusValue receiver) =>
        receiver.Reference is EngineObjectReference form && _messageText?.Invoke(form.Identity) is { } text ? text : string.Empty;

    private static string FillNumbers(string text, IReadOnlyList<double> numbers)
    {
        var next = 0;
        return Regex.Replace(text, @"%(%|\d*(?:\.(\d*))?f)", match =>
        {
            if (match.Groups[1].Value == "%") return "%";
            var decimals = !match.Groups[2].Success ? 6 : int.TryParse(match.Groups[2].Value, out var asked) ? asked : 0;
            var value = next < numbers.Count ? numbers[next] : 0;
            next++;
            return value.ToString("F" + Math.Min(decimals, 9), CultureInfo.InvariantCulture);
        });
    }

    private PapyrusValue Show(IUiService service, PapyrusValue receiver, IReadOnlyList<PapyrusValue> arguments)
    {
        var explicitText = arguments.Count > 0 && arguments[0].Kind == PapyrusValueKind.String ? arguments[0].Text ?? string.Empty : null;
        var receiverIdentity = receiver.Reference is EngineObjectReference form ? form.Identity : null;
        var numbers = arguments.Where(a => a.Kind is PapyrusValueKind.Int or PapyrusValueKind.Float)
            .Select(a => a.Kind == PapyrusValueKind.Int ? a.Integer : (double)a.Real).ToArray();
        return BeginShow(service, receiverIdentity, explicitText, numbers) is { } token
            ? throw new NativeWait(token)
            : PapyrusValue.FromInt(Dismissed);
    }

    private bool TryComplete(long token, int choice)
    {
        try
        {
            return _host.CompleteLatent(token, PapyrusValue.FromInt(choice));
        }
        catch (ObjectDisposedException)
        {
            Shutdown();
            return false;
        }
    }

    private void Forget(long token, bool cancel = false)
    {
        ParkedShow? entry;
        lock (_parkedLock)
            if (!_parked.Remove(token, out entry)) return;
        try
        {
            if (cancel) entry.Source.Cancel();
        }
        catch (AggregateException error)
        {
            Trace.TraceWarning($"UiServices cancel callback for token {token} threw: {error.Message}");
        }
        entry.Source.Dispose();
    }

    private sealed record ParkedShow(CancellationTokenSource Source, DateTimeOffset? Deadline);
}

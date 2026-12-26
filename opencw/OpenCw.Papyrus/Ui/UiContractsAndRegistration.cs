using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Ui;

public sealed record HelpMessage(string Message, string Text, string Event, double Duration, double Interval, int MaxTimes, string Context, int Priority)
{
    public PapyrusValue Source { get; init; }
}

public interface IUiService
{
    void Notify(string text);
    void ShowHelp(HelpMessage help) => Notify(help.Text);
    void HideHelp(string message) { }
    void ClearHelp() { }
    void MessageBox(string text);
    void ShowMessage(string text, Action<int> answer, CancellationToken cancelled);
    void ShowMessage(string text, IReadOnlyList<string> buttons, Action<int> answer, CancellationToken cancelled) =>
        ShowMessage(text, answer, cancelled);
    void ShowMessage(string text, IReadOnlyList<(string Text, int ButtonIndex)> choices, Action<int> answer, CancellationToken cancelled) =>
        ShowMessage(text, choices.Select(c => c.Text).ToArray(), answer, cancelled);
    void Terminal(string text);
    bool OpenMenu(string menu);
    bool IsMenuOpen(string menu);
    PapyrusValue Get(string menu, string path);
    void Set(string menu, string path, PapyrusValue value);
    PapyrusValue Invoke(string menu, string path, IReadOnlyList<PapyrusValue> arguments);
}

public abstract class MenulessUiService : IUiService
{
    public abstract void Notify(string text);
    public abstract void MessageBox(string text);
    public abstract void ShowMessage(string text, Action<int> answer, CancellationToken cancelled);
    public virtual void ShowMessage(string text, IReadOnlyList<string> buttons, Action<int> answer, CancellationToken cancelled) =>
        ShowMessage(text, answer, cancelled);
    public virtual void ShowMessage(string text, IReadOnlyList<(string Text, int ButtonIndex)> choices, Action<int> answer, CancellationToken cancelled) =>
        ShowMessage(text, choices.Select(c => c.Text).ToArray(), answer, cancelled);
    public abstract void Terminal(string text);
    public virtual void ShowHelp(HelpMessage help) => Notify(help.Text);
    public virtual void HideHelp(string message) { }
    public virtual void ClearHelp() { }
    public bool OpenMenu(string menu) => false;
    public virtual bool IsMenuOpen(string menu) => false;
    public PapyrusValue Get(string menu, string path) => PapyrusValue.None;
    public void Set(string menu, string path, PapyrusValue value) { }
    public PapyrusValue Invoke(string menu, string path, IReadOnlyList<PapyrusValue> arguments) => PapyrusValue.None;
}

public sealed record UiBinding(string Native, bool Bound, string Reason);

public sealed record UiReport(IReadOnlyList<UiBinding> Natives, int Bound, int Blocked)
{
    public string ToReport()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"natives={Natives.Count} bound={Bound} blocked={Blocked}\n");
        foreach (var native in Natives)
        {
            text.Append(CultureInfo.InvariantCulture,
                $"  {native.Native} {(native.Bound ? "bound" : "blocked")} {native.Reason}\n");
        }
        return text.ToString();
    }

    public string Digest() => Sha256Hex.OfText(ToReport());
}

internal static class UiNativeRegistrar
{
    public static string? Blocker(IScriptHost host, string native, bool menuAllowed)
    {
        if (native.StartsWith("UI.", StringComparison.Ordinal) && !menuAllowed)
            return "the UI menu natives have no allowed evidence key, so the native is not bound";
        var script = native[..native.IndexOf('.')];
        return host.HasScript(script) ? null : $"the library has no script named {script}, so the native is not bound";
    }

    public static void Register(
        IScriptHost host,
        string native,
        IUiService service,
        Func<IUiService, PapyrusValue, IReadOnlyList<PapyrusValue>, PapyrusValue> show,
        Func<PapyrusValue, string> messageText,
        Func<PapyrusValue, bool>? messageHidden = null)
    {
        if (native == "Message.ClearHelpMessages")
        {
            host.RegisterNative(new NativeId("Message", "ClearHelpMessages"), _ =>
            {
                service.ClearHelp();
                return PapyrusValue.None;
            });
            return;
        }
        switch (native)
        {
            case "Debug.Notification":
                host.RegisterNative(new NativeId("Debug", "Notification"), arguments =>
                {
                    service.Notify(Text(arguments, 0));
                    return PapyrusValue.None;
                });
                break;
            case "Debug.MessageBox":
                host.RegisterNative(new NativeId("Debug", "MessageBox"), arguments =>
                {
                    service.MessageBox(Text(arguments, 0));
                    return PapyrusValue.None;
                });
                break;
            case "Message.Show":
                var showId = new NativeId("Message", "Show");
                if (host.IsDeclaredGlobal(showId) == false)
                    host.RegisterNative(showId, (receiver, arguments) => show(service, receiver, arguments), NativeTargetKind.EngineObject, "Message");
                else
                    host.RegisterNative(showId, (receiver, arguments) => show(service, receiver, arguments));
                break;
            case "Message.ShowAsHelpMessage":
                host.RegisterNative(new NativeId("Message", "ShowAsHelpMessage"), (receiver, arguments) =>
                {
                    if (messageHidden?.Invoke(receiver) == true) return PapyrusValue.None;
                    service.ShowHelp(new HelpMessage(Identity(receiver), messageText(receiver), Text(arguments, 0),
                        Number(arguments, 1), Number(arguments, 2), (int)Number(arguments, 3),
                        arguments.Count > 4 ? Text(arguments, 4) : string.Empty, arguments.Count > 5 ? (int)Number(arguments, 5) : 0)
                    { Source = receiver });
                    return PapyrusValue.None;
                }, NativeTargetKind.EngineObject, "Message");
                break;
            case "Message.UnshowAsHelpMessage":
                host.RegisterNative(new NativeId("Message", "UnshowAsHelpMessage"), (receiver, _) =>
                {
                    service.HideHelp(Identity(receiver));
                    return PapyrusValue.None;
                }, NativeTargetKind.EngineObject, "Message");
                break;
            case "UI.OpenMenu":
                host.RegisterNative(new NativeId("UI", "OpenMenu"), arguments =>
                {
                    service.OpenMenu(Text(arguments, 0));
                    return PapyrusValue.None;
                });
                break;
            case "UI.IsMenuOpen":
                host.RegisterNative(new NativeId("UI", "IsMenuOpen"),
                    arguments => PapyrusValue.FromBool(service.IsMenuOpen(Text(arguments, 0))));
                break;
            case "UI.Get":
                host.RegisterNative(new NativeId("UI", "Get"),
                    arguments => service.Get(Text(arguments, 0), Text(arguments, 1)));
                break;
            case "UI.Set":
                host.RegisterNative(new NativeId("UI", "Set"), arguments =>
                {
                    service.Set(Text(arguments, 0), Text(arguments, 1), Arg(arguments, 2));
                    return PapyrusValue.None;
                });
                break;
            case "UI.Invoke":
                host.RegisterNative(new NativeId("UI", "Invoke"),
                    arguments => service.Invoke(Text(arguments, 0), Text(arguments, 1), arguments.Skip(2).ToArray()));
                break;
            default:
                throw new InvalidOperationException($"the UI native {native} has no registration");
        }
    }

    private static string Text(IReadOnlyList<PapyrusValue> arguments, int index) =>
        arguments.Count > index && (arguments[index].Kind is PapyrusValueKind.String or PapyrusValueKind.None)
            ? (arguments[index].Text ?? string.Empty)
            : throw new InvalidOperationException($"native argument {index} must be a string");

    private static string Identity(PapyrusValue receiver) =>
        receiver.Reference is EngineObjectReference form ? form.Identity : string.Empty;

    private static double Number(IReadOnlyList<PapyrusValue> arguments, int index) => Arg(arguments, index) switch
    {
        { Kind: PapyrusValueKind.Float } value => value.Real,
        { Kind: PapyrusValueKind.Int } value => value.Integer,
        _ => throw new InvalidOperationException($"native argument {index} must be a number"),
    };

    private static PapyrusValue Arg(IReadOnlyList<PapyrusValue> arguments, int index) =>
        arguments.Count > index ? arguments[index] : throw new InvalidOperationException($"native argument {index} is missing");
}

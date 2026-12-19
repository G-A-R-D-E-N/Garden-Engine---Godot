using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Terminals;

namespace OpenCommonwealth;

public partial class LimitedModeBanner : CanvasLayer
{
    private const string NodeName = "LimitedModeBanner";
    private const int BannerLayer = 11;

    private readonly Label _label = new() { Visible = false, Position = new Vector2(12, 8) };
    private readonly PlayRouteNotice _notice;
    private string? _limited, _noticeBanner;
    private bool _followScene;
    private Node? _origin;
    private Node? _scene;

    private LimitedModeBanner(bool refuseStale) => _notice = new PlayRouteNotice(refuseStale && StrictWorldRequested());

    public static LimitedModeBanner AddTo(Node host, bool refuseStale = false)
    {
        var banner = new LimitedModeBanner(refuseStale) { Name = NodeName, Layer = BannerLayer };
        host.AddChild(banner);
        return banner;
    }

    // Constraint: lives on the tree root so it survives one scene change, and frees itself at the next one.
    public static LimitedModeBanner ShowOnRoot(SceneTree tree, string text, Node? origin = null)
    {
        var banner = new LimitedModeBanner(false) { Name = NodeName, Layer = BannerLayer, _followScene = true, _origin = origin };
        banner.SetText(text);
        tree.Root.CallDeferred(Node.MethodName.AddChild, banner);
        return banner;
    }

    public static void ShowNotice(SceneTree tree, string text)
    {
        var banner = new LimitedModeBanner(false) { Name = "InterfaceArtNotice", Layer = BannerLayer };
        var box = new StyleBoxFlat { BgColor = new Color(0f, 0f, 0f, 0.85f) };
        box.SetContentMarginAll(8);
        banner._label.AddThemeStyleboxOverride("normal", box);
        banner._label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        banner._label.AnchorLeft = 0.55f;
        banner._label.AnchorRight = 1f;
        banner._label.OffsetRight = -12;
        banner.SetText(text);
        tree.Root.CallDeferred(Node.MethodName.AddChild, banner);
    }

    public override void _Ready()
    {
        _label.AddThemeColorOverride("font_color", new Color(1f, 0.45f, 0.2f));
        _label.AddThemeFontSizeOverride("font_size", 18);
        AddChild(_label);
        SetProcess(_followScene);
    }

    public override void _ExitTree()
    {
        SetProcess(false);
        _origin = null;
        _scene = null;
    }

    public void SetText(string? text)
    {
        if (!IsInstanceValid(_label)) return;
        _label.Text = text ?? "";
        _label.Visible = text != null;
    }

    public void SetPapyrusLimited() => SetLimited(PlayBannerText.PapyrusLimited());

    public void SetLimited(string? text)
    {
        _limited = text;
        SetText(PlayBannerText.Compose(_limited, _noticeBanner));
    }

    private static bool StrictWorldRequested()
    {
        using var setting = ProjectSettings.GetSetting(SanctuaryRouteGuards.StrictWorldSetting, false);
        return SanctuaryRouteGuards.StrictWorldRequested(setting.AsBool(), OS.GetCmdlineUserArgs());
    }

    public string? Update(string? recordFailure, RuntimeDataVerdict? verdict)
    {
        if (!_notice.Update(recordFailure, verdict, out var state)) return null;
        _noticeBanner = state.Banner;
        SetText(PlayBannerText.Compose(_limited, _noticeBanner));
        if (state.Banner != null) GD.PushWarning($"[Play] {state.Banner}");
        else if (state.Log != null) GD.Print($"[Play] {state.Log}");
        return state.Refusal;
    }

    public override void _Process(double delta)
    {
        if (GetTree() is not { } tree) return;
        var current = tree.CurrentScene;
        if (current is null || ReferenceEquals(current, _origin)) return;
        _scene ??= current;
        if (!ReferenceEquals(current, _scene)) QueueFree();
    }
}

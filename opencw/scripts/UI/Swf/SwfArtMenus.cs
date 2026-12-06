using Godot;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workbench;
using OpenCommonwealth.UI.Menus;
using System.Collections.Generic;
using System.Linq;

namespace OpenCommonwealth.UI.Swf;

public abstract partial class SwfArtMenu : MenuView
{
    private SwfStageView? _view;
    private string _hintSignature = "";

    protected SwfStageView? Shell => _view;

    protected virtual string? HintBar => null;

    public override bool HintsInArt => SwfHintBars.ArtDrawsBar(_view is not null, _view is not null && HintBar is { } bar && _view.HasNode(bar));

    public override void SyncArtHints()
    {
        if (_view is not null && HintSignature() != _hintSignature)
            Refresh();
    }

    protected abstract string Entry { get; }

    protected virtual bool Tinted => false;

    protected abstract SwfBindings Bindings();

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        _view = AddLayer(Entry);
        if (_view is null)
            return;
        AddLayers();
        Refresh();
    }

    protected virtual void AddLayers()
    {
    }

    protected SwfStageView? AddLayer(string entry)
    {
        var scene = SwfSceneConverter.LoadOrConvert(entry, SwfMovieSource.Stamp(), () => SwfMovieSource.Open(entry));
        if (scene is null)
        {
            SwfMovieSource.ReportArtFailure(this, entry);
            return null;
        }
        var view = new SwfStageView { Name = System.IO.Path.GetFileNameWithoutExtension(entry) };
        AddChild(view);
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        view.Load(scene);
        if (Tinted)
            view.SetTint(HudPrefs.Load());
        return view;
    }

    protected bool HasTemplate(string name) => _view?.HasTemplate(name) ?? false;

    protected virtual void Refresh()
    {
        if (_view is null)
            return;
        var bindings = Bindings();
        if (HintBar is { } bar)
            SwfHintBars.Add(bindings, bar, Hints, UsingController, KeyOverrides);
        _hintSignature = HintSignature();
        _view.Apply(bindings);
    }

    private string HintSignature() => UsingController + "|" + string.Join('\n', Hints.Select(h => h.Action + "=" + h.Label));
}

public sealed partial class SwfWorkbenchMenu : SwfArtMenu
{
    private readonly WorkbenchController _controller;
    private SwfTranslations _words = SwfTranslations.Empty;
    private SwfStageView? _confirm;
    private bool _keysConfirming;

    public SwfWorkbenchMenu(WorkbenchController controller) => _controller = controller;

    private static readonly Dictionary<string, bool> Drawable = new();

    public static bool CanDraw() => Check(ExamineArt.Movie, ExamineArt.Required) && Check(ExamineArt.ConfirmMovie, ExamineArt.ConfirmRequired);

    private static bool Check(string movie, string[] required)
    {
        if (Drawable.TryGetValue(movie, out var known))
            return known;
        var host = new Control();
        var ok = SwfArtLayer.TryCreate(host, movie, System.IO.Path.GetFileNameWithoutExtension(movie), false, required) is not null;
        host.Free();
        if (ok)
            Drawable[movie] = true;
        else
            GD.PushWarning($"Workbench art cannot draw {movie}, using the list menu");
        return ok;
    }

    private bool Confirming => _controller.View == WorkbenchView.Confirm;

    public override string Id => "workbench_menu";
    public override IReadOnlyList<KeyBinding>? KeyOverrides => ExamineArt.Keys(_controller.View);
    public override IReadOnlyList<MenuHint> Hints => Confirming ? [] : TradeMenuArt.Resolve(ExamineArt.Hints(_controller.View), _words);
    public override bool HintsInArt => base.HintsInArt || (Confirming && _confirm is not null);
    protected override string Entry => ExamineArt.Movie;
    protected override string? HintBar => ExamineArt.HintBar;
    protected override bool Tinted => true;

    public override void _EnterTree()
    {
        _words = SwfMovieSource.Translations();
        _controller.Rows.SetViewRows(ExamineArt.LeftRows);
        _controller.Changed += Refresh;
        _controller.Finished += OnFinished;
        _controller.SoundRequested += OnSound;
    }

    public override void _ExitTree()
    {
        _controller.Changed -= Refresh;
        _controller.Finished -= OnFinished;
        _controller.SoundRequested -= OnSound;
    }

    public override bool HandleAction(MenuInputAction action) => _controller.Handle(action);

    public override void _Process(double delta) => _controller.Tick(delta);

    protected override SwfBindings Bindings() => ExamineArt.Shell(_controller.ArtState(), _words);

    protected override void AddLayers() => _confirm = AddLayer(ExamineArt.ConfirmMovie);

    protected override void Refresh()
    {
        base.Refresh();
        if (_confirm is not null)
        {
            _confirm.Visible = Confirming;
            if (Confirming)
                _confirm.Apply(ExamineArt.Confirm(_controller.ArtState(), _words, UsingController));
        }
        if (_keysConfirming == Confirming)
            return;
        _keysConfirming = Confirming;
        RaiseHintsChanged();
    }

    private void OnSound(string name) => MenuSounds.Play(this, name);

    private void OnFinished(bool confirmed) => (GetParent() as MenuHost)?.Stack.Remove(this);
}

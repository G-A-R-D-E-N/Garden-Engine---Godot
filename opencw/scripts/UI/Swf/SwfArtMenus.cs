using Godot;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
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
        var scene = SwfSceneConverter.LoadOrConvert(entry, SwfMovieSource.Stamp(), () => SwfMovieSource.OpenStage(entry));
        if (scene is null)
        {
            SwfMovieSource.ReportArtFailure(this, entry);
            return null;
        }
        var view = new SwfStageView { Name = System.IO.Path.GetFileNameWithoutExtension(entry) };
        AddChild(view);
        view.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        view.LoadScene(scene);
        view.EnsureBridge();
        SwfGfxLive.RegisterView(Id, entry, view);
        if (Tinted)
            view.SetTint(HudPrefs.LoadLayered());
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

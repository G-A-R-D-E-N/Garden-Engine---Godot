using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Ui;
using OpenCommonwealth.UI.Bridge;

namespace OpenCommonwealth;

internal sealed class PapyrusSessionUiBridge
{
    private GameSession? _uiSession;
    private UiServices? _headlessUi;
    private HeadlessUiService? _headlessUiService;

    internal UiReport? HeadlessUiReport { get; private set; }

    internal IUiService? HeadlessService => _headlessUiService;

    internal void Attach(GameSession session)
    {
        _uiSession = session;
        if (UiRuntimeHost.Current is { } uiHost) uiHost.AttachPapyrus(session);
        else AttachHeadlessUi(session);
    }

    internal int Pump() => _headlessUiService?.Pump() ?? 0;

    internal void Detach()
    {
        if (_uiSession is { } uiSession) UiRuntimeHost.Current?.DetachPapyrus(uiSession);
        _uiSession = null;
        DisposeHeadless();
    }

    internal void DetachOnFailure(GameSession? failedSession)
    {
        if (failedSession is not null) UiRuntimeHost.Current?.DetachPapyrus(failedSession);
        DisposeHeadless();
    }

    private void AttachHeadlessUi(GameSession session)
    {
        _headlessUi?.Dispose();
        _headlessUiService = new HeadlessUiService();
        _headlessUi = new UiServices(session.Host, _headlessUiService, session.Gate, messageText: RadicleFormLookup.MessageText,
            messageButtons: RadicleFormLookup.MessageButtons, cornerMessage: RadicleFormLookup.IsCornerMessage,
            messageChoices: RadicleFormLookup.MessageChoices, messageHidden: RadicleFormLookup.IsMessageHidden);
        HeadlessUiReport = _headlessUi.Attach();
        GD.Print($"[Papyrus] headless UI service attached: bound={HeadlessUiReport.Bound} blocked={HeadlessUiReport.Blocked}");
    }

    private void DisposeHeadless()
    {
        _headlessUi?.Dispose();
        _headlessUi = null;
        _headlessUiService = null;
    }
}

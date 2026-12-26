using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace OpenCommonwealth.Launcher;

internal sealed class RepoSyncBadge : Border
{
    private readonly TextBlock _label = new()
    {
        Text = "Checking sync…",
        FontSize = 11.5,
        FontWeight = FontWeight.SemiBold,
        Foreground = LauncherUi.Muted,
    };

    internal RepoSyncSnapshot? LatestSnapshot { get; private set; }

    internal RepoSyncBadge()
    {
        Child = _label;
        Background = new SolidColorBrush(Color.Parse("#151D2B"));
        BorderBrush = new SolidColorBrush(Color.Parse("#2B3B52"));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(12);
        Padding = new Thickness(10, 4);
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 0, 8, 0);
    }

    internal void Refresh(string root, string heartbeatAction, bool? knownOffline = null)
    {
        if (string.IsNullOrWhiteSpace(root)) return;
        var snapshot = knownOffline == true
            ? RepoSyncGate.Inspect(root, fetchRemote: false) with { Offline = true }
            : RepoSyncGate.Inspect(root, fetchRemote: true);
        Update(snapshot);
        SyncHeartbeat.SendFireAndForget(root, snapshot, heartbeatAction);
    }

    internal void ApplyEditorSessionIfAllowed(System.Diagnostics.ProcessStartInfo psi, string root, Action<string>? log = null)
    {
        psi.Environment.Remove(LauncherSession.UngatedEnvVar);
        Refresh(root, "editor");
        var snapshot = LatestSnapshot;
        if (snapshot is null)
        {
            LauncherSession.CreateAndApply(psi, null);
            return;
        }
        var decision = RepoSyncGate.Evaluate(snapshot);
        if (!decision.CanPlay)
        {
            log?.Invoke($"[!] {decision.Headline} — Editor opened, but F5 play is blocked until synced with origin/main.");
            return;
        }
        LauncherSession.CreateAndApply(psi, snapshot);
    }

    internal void Update(RepoSyncSnapshot snapshot)
    {
        LatestSnapshot = snapshot;
        var decision = RepoSyncGate.Evaluate(snapshot);
        (string bg, string border, string fg, string text) = decision.Outcome switch
        {
            SyncGateOutcome.AllowSynced => ("#0F291E", "#22C55E", "#86EFAC", $"{snapshot.Branch} @ {snapshot.ShortHead} · Synced"),
            SyncGateOutcome.AllowOffline => ("#2B2111", "#F59E0B", "#FCD34D", $"{snapshot.Branch} @ {snapshot.ShortHead} · OFFLINE"),
            SyncGateOutcome.AllowNotARepo => ("#151D2B", "#2B3B52", "#94A3B8", "Not a git repo"),
            _ => ("#2F1519", "#EF4444", "#FCA5A5", $"{snapshot.Branch} @ {snapshot.ShortHead} · {snapshot.BehindMain} behind main"),
        };

        void Apply()
        {
            Background = new SolidColorBrush(Color.Parse(bg));
            BorderBrush = new SolidColorBrush(Color.Parse(border));
            _label.Foreground = new SolidColorBrush(Color.Parse(fg));
            _label.Text = text;
            ToolTip.SetTip(this, decision.Detail);
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
}

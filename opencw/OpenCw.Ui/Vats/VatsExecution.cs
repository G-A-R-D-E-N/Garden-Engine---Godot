namespace OpenCommonwealth.Services.Ui.Vats
{
public interface IVatsShotSink
{
    bool CriticalArmed { get; }

    int RoundsPerAction => 1;

    double ActionSeconds => 0;

    void Present(string targetId) { }

    bool CanTarget(string targetId);

    bool TryConsumeRound();

    void SpendActionPoints(int cost);

    void ApplyDamage(string targetId, string partId);

    void ApplyDamage(string targetId, string partId, int rounds)
    {
        for (var i = 0; i < rounds; i++) ApplyDamage(targetId, partId);
    }

    void OnShotResolved(string targetId, string partId, bool hit) { }
}

public static class VatsExecution
{
    public static IReadOnlyList<VatsShot> Run(IReadOnlyList<VatsQueued> queue, VatsSnapshot snapshot, IVatsShotSink sink, Func<double> roll)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(roll);
        var shots = new List<VatsShot>(queue.Count);
        foreach (var action in queue)
            shots.Add(Resolve(action, snapshot, sink, roll));
        return shots;
    }

    public static VatsShot Resolve(VatsQueued action, VatsSnapshot snapshot, IVatsShotSink sink, Func<double> roll)
    {
        var part = snapshot.Targets.FirstOrDefault(t => t.Id == action.TargetId)?.Parts.FirstOrDefault(p => p.Id == action.PartId);
        if (part is null || !sink.CanTarget(action.TargetId))
            return new VatsShot(action, 0, VatsShotResult.Skipped);
        var burst = Math.Max(1, sink.RoundsPerAction);
        var fired = 0;
        while (fired < burst && sink.TryConsumeRound()) fired++;
        if (fired == 0)
            return new VatsShot(action, 0, VatsShotResult.Skipped);
        var chance = VatsMenuModel.DisplayChance(action.Chance ?? part.HitChance, snapshot.MaxChance);
        sink.SpendActionPoints((int)Math.Round(action.Cost * (double)fired / burst, MidpointRounding.AwayFromZero));
        sink.Present(action.TargetId);
        var hit = sink.CriticalArmed || roll() * 100 < chance;
        sink.OnShotResolved(action.TargetId, action.PartId, hit);
        if (hit)
            sink.ApplyDamage(action.TargetId, action.PartId, fired);
        return new VatsShot(action, chance, hit ? VatsShotResult.Hit : VatsShotResult.Miss);
    }
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
internal sealed class VatsPlayback(IReadOnlyList<VatsQueued> queue, VatsSnapshot snapshot, IVatsShotSink sink, Func<double> roll, double interval)
{
    private readonly IReadOnlyList<VatsQueued> _queue = queue.ToArray();
    private int _next;
    private double _wait;

    public event Action<VatsShot>? ShotResolved;

    public bool Aborted { get; private set; }

    public bool Done => Aborted || (_next >= _queue.Count && _wait <= 0);

    public bool Advance(double delta)
    {
        if (Done)
            return true;
        if (!double.IsFinite(delta))
            return false;
        _wait -= Math.Max(0, delta);
        if (_wait <= 0 && _next < _queue.Count)
        {
            var shot = VatsExecution.Resolve(_queue[_next++], snapshot, sink, roll);
            _wait = shot.Result == VatsShotResult.Skipped || !double.IsFinite(interval) ? 0 : Math.Max(sink.ActionSeconds, Math.Max(0, interval));
            ShotResolved?.Invoke(shot);
        }
        return Done;
    }

    public void Abort() => Aborted = true;
}
}

namespace OpenCommonwealth.Services.Ui.Vats
{
public sealed class VatsPlaybackRun
{
    private readonly VatsMenuModel _model;
    private readonly IVatsShotSink _sink;
    private readonly Func<double> _roll;
    private readonly double _interval;
    private VatsPlayback? _playback;

    public VatsPlaybackRun(VatsMenuModel model, IVatsShotSink sink, Func<double> roll, double interval = 0.0)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(sink);
        ArgumentNullException.ThrowIfNull(roll);
        _model = model;
        _sink = sink;
        _roll = roll;
        _interval = double.IsFinite(interval) && interval > 0.0 ? interval : 0.0;
        model.Accepted += queue =>
        {
            _playback = new VatsPlayback(queue, model.Snapshot, sink, roll, _interval);
            _playback.ShotResolved += model.ReportShot;
        };
        model.PlaybackAbortRequested += () => _playback?.Abort();
        model.Closed += _ => _playback = null;
    }

    public void Tick(double delta)
    {
        if (_playback is not { } playback)
            return;
        bool done;
        try { done = playback.Advance(delta); }
        catch
        {
            _playback = null;
            _model.Finish();
            throw;
        }
        if (!done)
            return;
        _playback = null;
        if (playback.Aborted)
            _model.Abort();
        else
            _model.Finish();
    }
}
}

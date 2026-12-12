namespace OpenCommonwealth.Services.Papyrus.Natives;

public sealed class ScriptSoundHandles
{
    private readonly Dictionary<int, Action> _voices = new();
    private int _lastId;

    public int Add(Action stop)
    {
        var id = checked(++_lastId);
        _voices.Add(id, stop);
        return id;
    }

    public void Forget(int id) => _voices.Remove(id);

    public bool Stop(int id)
    {
        if (!_voices.Remove(id, out var stop)) return false;
        stop();
        return true;
    }

    public void Clear()
    {
        var stops = _voices.Values.ToArray();
        _voices.Clear();
        foreach (var stop in stops) stop();
    }
}

namespace OpenCommonwealth.Services.Papyrus.Natives;

public interface IScriptSoundLevel
{
    void SetVolume(float volume);
}

public sealed class ScriptSoundHandles
{
    private readonly Dictionary<int, (Action Stop, IScriptSoundLevel? Level)> _voices = new();
    // Random start: a script's saved id must not reach a voice made after a load.
    private int _lastId = Random.Shared.Next(1, 1 << 30);

    public static float GainDb(float volume) => 20f * MathF.Log10(Math.Clamp(volume, 0.0001f, 1f));

    public int Add(Action stop, IScriptSoundLevel? level = null)
    {
        var id = checked(++_lastId);
        _voices.Add(id, (stop, level));
        return id;
    }

    public void Forget(int id) => _voices.Remove(id);

    public bool Stop(int id)
    {
        if (!_voices.Remove(id, out var voice)) return false;
        voice.Stop();
        return true;
    }

    public bool SetVolume(int id, float volume)
    {
        if (!float.IsFinite(volume) || !_voices.TryGetValue(id, out var voice) || voice.Level is null) return false;
        voice.Level.SetVolume(volume);
        return true;
    }

    public void Clear()
    {
        var voices = _voices.Values.ToArray();
        _voices.Clear();
        foreach (var voice in voices) voice.Stop();
    }
}

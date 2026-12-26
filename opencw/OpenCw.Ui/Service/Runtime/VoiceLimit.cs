using System.Threading;

namespace OpenCommonwealth.Services;

public sealed class VoiceLimit
{
    private readonly int _capacity;
    private int _voices;

    public VoiceLimit(int capacity) => _capacity = capacity > 0 ? capacity : 0;

    public bool TryTake()
    {
        if (Interlocked.Increment(ref _voices) <= _capacity) return true;
        Interlocked.Decrement(ref _voices);
        return false;
    }

    public void Release()
    {
        while (true)
        {
            int current = Volatile.Read(ref _voices);
            if (current <= 0) return;
            if (Interlocked.CompareExchange(ref _voices, current - 1, current) == current) return;
        }
    }
}

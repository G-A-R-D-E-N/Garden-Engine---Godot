namespace OpenCommonwealth.Services.AssetLibrary;

public sealed class ThumbnailQuota
{
    private readonly int _limit;
    private int _used;

    public ThumbnailQuota(int limit) => _limit = limit;

    public int Used => _used;

    public bool TryTake()
    {
        if (_used >= _limit) return false;
        _used++;
        return true;
    }

    public void Refund()
    {
        if (_used > 0) _used--;
    }

    public void Reset() => _used = 0;
}

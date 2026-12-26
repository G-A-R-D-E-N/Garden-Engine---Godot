using System;

namespace OpenCommonwealth;

internal sealed class ExteriorLayerInitScheduler
{
    private int _stage;
    private bool _deferred;

    public bool IsDeferred => _deferred;
    public bool HasPending => _stage > 0;

    public void Reset()
    {
        _stage = 0;
        _deferred = false;
    }

    public void Begin(bool defer)
    {
        _deferred = defer;
        _stage = defer ? 0 : 1;
    }

    public void UnlockIfReady(bool ready, bool hasManifest)
    {
        if (!_deferred || !ready || !hasManifest) return;
        _deferred = false;
        _stage = 1;
    }

    public bool Step(Action rebuildTerrain, Action rebuildHlod, Action rebuildWater, Action loadFullLod)
    {
        if (_stage == 0) return false;
        int current = _stage;
        _stage = current < 4 ? current + 1 : 0;
        switch (current)
        {
            case 1: rebuildTerrain(); break;
            case 2: rebuildHlod(); break;
            case 3: rebuildWater(); break;
            default: loadFullLod(); break;
        }
        return true;
    }
}

namespace OpenCommonwealth.Services.Interaction;

public sealed class ArrivalSettleTracker
{
    public const int SettleFrames = 3;
    public const int ArrivalMaxFrames = 60 * 20;
    public const float GroundProbeUpMeters = 3f;
    public const float GroundProbeDownMeters = 10f;
    public const float GroundClearanceMeters = 0.1f;

    private int _settle;
    private int _arrivalWait;
    private int _arrivalResident;

    public bool Settling => _settle != 0;

    public void Begin()
    {
        _arrivalWait = 0;
        _arrivalResident = 0;
        _settle = SettleFrames;
    }

    public void Retry()
    {
        _settle = 1;
    }

    public bool StepSettleDue()
    {
        if (--_settle > 0)
        {
            return false;
        }
        _settle = 0;
        return true;
    }

    public bool TryResolve(bool resident, bool hasGround, out ArrivalDecision decision, out int waited)
    {
        decision = ArrivalGate.Decide(
            resident,
            hasGround,
            _arrivalWait,
            ArrivalMaxFrames,
            _arrivalResident,
            ArrivalMaxFrames);
        if (decision == ArrivalDecision.Wait)
        {
            _arrivalWait++;
            if (resident)
            {
                _arrivalResident++;
            }
            _settle = 1;
            waited = _arrivalWait;
            return false;
        }
        waited = _arrivalWait;
        _arrivalWait = 0;
        _arrivalResident = 0;
        return true;
    }
}

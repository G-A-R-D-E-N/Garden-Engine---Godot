namespace OpenCommonwealth;

public enum DoorVerdict { Passable, NeedsOpening, Blocked, Unknown }

public interface IDoorVerdictSource
{
    DoorVerdict Verdict(string doorFormKey, string? npcKey);
}

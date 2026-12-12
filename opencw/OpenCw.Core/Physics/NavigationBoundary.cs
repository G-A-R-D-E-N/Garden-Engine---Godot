namespace OpenCommonwealth;

public enum DoorVerdict { Passable, NeedsOpening, Blocked, Unknown }

public interface IDoorVerdictSource
{
    DoorVerdict DoorVerdictFor(string doorFormKey, string? npcKey);
}

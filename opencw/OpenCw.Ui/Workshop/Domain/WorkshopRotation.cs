namespace OpenCommonwealth.Services.Ui.Workshop
{
using System;

public static class WorkshopRotation
{
    // Engine setting name; its unit is assumed to be radians per second (unverified).
    public const string SpeedSetting = "fWorkshopRotateSpeed:Interface";

    public static double Turn(double yaw, int direction, double speed, double seconds) =>
        Math.IEEERemainder(yaw + direction * speed * seconds, Math.Tau);
}
}

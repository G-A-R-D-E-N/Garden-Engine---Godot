namespace OpenCommonwealth.Services.Ui.Hud
{
using global::System;
using global::OpenCommonwealth.Core;
using global::OpenCommonwealth.Services.Ui.Records;

public sealed record FloatingMarkerSettings(double Height, double DoorHeight, double MinDistance, double MaxDistance)
{
    public const string HeightSetting = "fFloatQuestMarkerFloatHeight";
    public const string DoorHeightSetting = "fDoorMarkerDisplayHeight";
    public const string MinDistanceSetting = "fFloatQuestMarkerMinDistance";
    public const string MaxDistanceSetting = "fFloatQuestMarkerMaxDistance";
    private const string Section = "Interface";

    public static FloatingMarkerSettings? Read(IRecordReader reader, Fo4IniDocument ini, Func<string, double?> engineDefault)
    {
        double? Value(string name) => ini.TryGetDouble(Section, name, out var user)
            ? user
            : GmstSettings.FloatOrNull(reader, name) ?? engineDefault(name) ?? engineDefault(name + ":" + Section);
        return Value(HeightSetting) is { } height && Value(DoorHeightSetting) is { } door
            && Value(MinDistanceSetting) is { } min && Value(MaxDistanceSetting) is { } max
            ? new FloatingMarkerSettings(height, door, min, max)
            : null;
    }

    public double Opacity(double distance) =>
        distance > MaxDistance ? 0
        : distance <= MinDistance ? 1
        : Math.Clamp((distance - MaxDistance) / (MinDistance - MaxDistance), 0, 1);
}
}

using System.Collections.Generic;

namespace OpenCommonwealth;

public static class CharGenMirrorClips
{
    private const string MaleFolder = "meshes/actors/character/animations/furniture/sinkfacegen/";
    private const string FemaleFolder = MaleFolder + "female/";

    public static string Front(bool female) => Folder(female) + (female ? "posef_idle1.hkx" : "posee_idle1.hkx");

    public static string Standby(bool female) => Folder(female) + (female ? "posee_idle1.hkx" : "posef_idle1.hkx");

    public static string Swap(bool actorFemale, bool toFemale) =>
        Folder(actorFemale) + (toFemale ? "posee_to_posef.hkx" : "posef_to_posee.hkx");

    public static (string Player, string Standby) ExitSwap(bool playerFemale) =>
        (Swap(playerFemale, toFemale: !playerFemale), Swap(!playerFemale, toFemale: !playerFemale));

    public static string Wipe(bool female) => Folder(female) + (female ? "sinkfacegen_f1.hkx" : "sinkfacegen_m1.hkx");

    public static string Exit(bool female) => Folder(female) + (female ? "exittostand_posef.hkx" : "exittostand.hkx");

    // Constraint: the player's graph uses the root folder for a female choice; this clip carries ChargenSkeletonReset, the female/ one does not.
    public const string FemaleChoiceExit = MaleFolder + "exittostand_posef.hkx";

    public static IReadOnlyList<(string Entry, bool Loop)> All { get; } = Build();

    private static string Folder(bool female) => female ? FemaleFolder : MaleFolder;

    private static List<(string Entry, bool Loop)> Build()
    {
        var all = new List<(string, bool)>();
        foreach (bool female in new[] { false, true })
        {
            all.Add((Front(female), true));
            all.Add((Standby(female), true));
            all.Add((Wipe(female), false));
            all.Add((Swap(female, true), false));
            all.Add((Swap(female, false), false));
            all.Add((Exit(female), false));
        }
        all.Add((FemaleChoiceExit, false));
        return all;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth.Services.Papyrus.Quest;

public sealed class StoryEventData
{
    public static readonly uint Script = FourCc("SCPT");
    public static readonly uint KillActor = FourCc("KILL");
    public static readonly uint ChangeLocation = FourCc("CLOC");
    public static readonly uint CraftItem = FourCc("CRFT");
    public static readonly uint PickLock = FourCc("LOCK");
    public static readonly uint HackTerminal = FourCc("HACK");
    public static readonly uint AddToPlayer = FourCc("AIPL");
    public static readonly uint IncreaseLevel = FourCc("LEVL");
    public static readonly uint CrimeGold = FourCc("ADCR");
    public static readonly uint AssaultActor = FourCc("ASSU");
    public static readonly uint Trespass = FourCc("TRES");

    private static readonly Dictionary<uint, string[]> Members = new()
    {
        [Script] = ["K1", "L1", "R1", "R2", "V1", "V2"],
        [KillActor] = ["R1", "R2", "L1", "V1", "V2"],
        [ChangeLocation] = ["R1", "L1", "L2"],
        [CraftItem] = ["R1", "L1"],
        [PickLock] = ["R1", "R2", "V1"],
        [HackTerminal] = ["R1", "V1"],
        [AddToPlayer] = ["R1", "R2", "L1", "F1", "V1"],
    };

    private readonly PapyrusValue[] _arguments;

    private StoryEventData(uint eventType, PapyrusValue[] arguments)
    {
        EventType = eventType;
        _arguments = arguments;
    }

    public uint EventType { get; }

    public static StoryEventData From(uint eventType, IReadOnlyList<PapyrusValue> arguments) => new(eventType, arguments.ToArray());

    public bool TryGet(uint member, out PapyrusValue value)
    {
        value = PapyrusValue.None;
        if (!Members.TryGetValue(EventType, out var names)) return false;
        for (var i = 0; i < names.Length && i < _arguments.Length; i++)
        {
            if (MemberCode(names[i]) != member) continue;
            value = _arguments[i];
            return true;
        }
        return false;
    }

    public static uint MemberCode(string name) => (uint)name[0] | ((uint)name[1] << 8);

    public static uint TypeOf(string eventName) => eventName switch
    {
        "OnStoryScript" => Script,
        "OnKillActor" => KillActor,
        "OnLocationChange" => ChangeLocation,
        "OnCraftItem" => CraftItem,
        "OnStoryPickLock" => PickLock,
        "OnStoryHackTerminal" => HackTerminal,
        "OnStoryAddToPlayer" => AddToPlayer,
        "OnStoryIncreaseLevel" => IncreaseLevel,
        "OnStoryCrimeGold" => CrimeGold,
        "OnStoryAssaultActor" => AssaultActor,
        "OnStoryTrespass" => Trespass,
        _ => 0,
    };

    private static uint FourCc(string code) =>
        (uint)code[0] | ((uint)code[1] << 8) | ((uint)code[2] << 16) | ((uint)code[3] << 24);
}

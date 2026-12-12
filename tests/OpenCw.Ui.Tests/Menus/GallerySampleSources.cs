using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Character;
using OpenCommonwealth.Services.Ui.Hud;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Prompts;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Gallery
{
public sealed class SampleContainer : IContainerRules
{
    public const string HeavyId = "item_d";
    public const string WatchedId = "item_b";

    private readonly List<ContainerStack> _container = new()
    {
        new ContainerStack("item_a", "Item A", 8, 0.5, 12),
        new ContainerStack(WatchedId, "Item B", 3, 2, 40),
        new ContainerStack("item_c", "Item C", 20, 0.1, 1, true),
        new ContainerStack(HeavyId, "Item D", 1, 30, 90),
    };

    private readonly List<ContainerStack> _player = new()
    {
        new ContainerStack("item_e", "Item E", 2, 1.5, 15),
        new ContainerStack("item_f", "Item F", 12, 0.2, 3),
    };

    private int _revision;

    public SampleContainer(ContainerMode mode = ContainerMode.Loot)
    {
        Mode = mode;
    }

    public ContainerMode Mode { get; }

    public string Title => Mode == ContainerMode.Pickpocket ? "Sample person" : "Sample container";

    public string PlayerListHeader => "YOUR ITEMS";

    public double CarryLimit => 40;

    public int Revision => _revision;

    public IReadOnlyList<ContainerStack> ContainerStacks => _container;

    public IReadOnlyList<ContainerStack> PlayerStacks => _player;

    public string Refusal(ContainerSide from, string itemId, int count) =>
        from == ContainerSide.Container && itemId == HeavyId ? "That is too heavy to lift." : string.Empty;

    public int Chance(ContainerSide from, string itemId) => itemId == WatchedId ? 35 : 80;

    public ContainerTransferResult Transfer(ContainerSide from, string itemId, int count)
    {
        if (Mode == ContainerMode.Pickpocket && itemId == WatchedId)
            return new ContainerTransferResult(TransferStatus.Caught);
        var source = from == ContainerSide.Container ? _container : _player;
        var target = from == ContainerSide.Container ? _player : _container;
        var index = source.FindIndex(stack => stack.Id == itemId);
        if (index < 0 || source[index].Count < count) return new ContainerTransferResult(TransferStatus.Refused, "That is gone.");
        var stack = source[index];
        if (stack.Count == count) source.RemoveAt(index);
        else source[index] = stack with { Count = stack.Count - count };
        var existing = target.FindIndex(candidate => candidate.Id == itemId);
        if (existing < 0) target.Add(stack with { Count = count });
        else target[existing] = target[existing] with { Count = target[existing].Count + count };
        _revision++;
        return new ContainerTransferResult(TransferStatus.Done);
    }
}

public readonly record struct SampleStep<T>(double At, T Value);

public readonly record struct SampleHintMode(bool Controller, IReadOnlySet<int> Held);

public static class HudExtraSamples
{
    public const string ExitBinding = "E";
    public const string ExitWarning = "Fusion core low. Press {action:exit} to exit the frame.";

    public static IReadOnlyList<SampleStep<PowerArmorState?>> PowerArmorSteps { get; } = new SampleStep<PowerArmorState?>[]
    {
        new(0, Suit(0.9, 90, 1, 1, 1, 1, 1, 1)),
        new(2.5, Suit(0.6, 60, 0.6, 0.45, 1, 0.8, 1, 1)),
        new(5, Suit(0.15, 12, 0.6, 0.45, 0.2, 0, 1, 1, brokenRightArm: true)),
        new(8, Suit(0, 0, 0.6, 0.45, 0.2, 0, 1, 1, brokenRightArm: true, hasCore: false)),
        new(11, null),
    };

    public static IReadOnlyList<SampleStep<ScopeState?>> ScopeSteps { get; } = new SampleStep<ScopeState?>[]
    {
        new(0, new ScopeState(0)),
        new(3, new ScopeState(2)),
        new(6, new ScopeState(4)),
        new(9, new ScopeState(6)),
        new(12, null),
    };

    public static IReadOnlyList<ActionHintSpec> ActionHintSpecs { get; } = new[]
    {
        new ActionHintSpec("accept", "Enter", "A", "Choose", 0),
        new ActionHintSpec("back", "Esc", "B", "Back", 1),
        new ActionHintSpec("filter", "F", "Y", "Filter", 3),
        new ActionHintSpec("locked", "L", "X", "Locked option", 2, Enabled: false),
    };

    public static IReadOnlyList<SampleStep<SampleHintMode>> ActionHintSteps { get; } = new SampleStep<SampleHintMode>[]
    {
        new(0, new SampleHintMode(false, new HashSet<int>())),
        new(3, new SampleHintMode(true, new HashSet<int>())),
        new(5, new SampleHintMode(true, new HashSet<int> { 0 })),
        new(8, new SampleHintMode(false, new HashSet<int>())),
        new(11, new SampleHintMode(false, new HashSet<int>())),
    };

    public static IReadOnlyList<SampleStep<ContextPromptDetails?>> ContextPromptSteps { get; } = new SampleStep<ContextPromptDetails?>[]
    {
        new(0, new ContextPromptDetails("Sample door", "Open", "E")),
        new(3, new ContextPromptDetails("Sample terminal with a long name that wraps over more than one line in a narrow area", "Use", "E")),
        new(6, new ContextPromptDetails("Sample crate", "Search", "")),
        new(9, null),
    };

    private static PowerArmorState Suit(double core, int minutes, double head, double torso, double leftArm, double rightArm,
        double leftLeg, double rightLeg, bool brokenRightArm = false, bool hasCore = true) =>
        new(new[]
        {
            new PowerArmorPart(PowerArmorPartId.Head, head),
            new PowerArmorPart(PowerArmorPartId.Torso, torso),
            new PowerArmorPart(PowerArmorPartId.LeftArm, leftArm),
            new PowerArmorPart(PowerArmorPartId.RightArm, rightArm, brokenRightArm),
            new PowerArmorPart(PowerArmorPartId.LeftLeg, leftLeg),
            new PowerArmorPart(PowerArmorPartId.RightLeg, rightLeg),
        }, core, minutes, 0.2, hasCore, "Sample frame", true, ExitWarning);
}

public sealed class SampleProgression : IProgressionService
{
    private sealed record Rank(int Level, int Attribute, int Cost = 1);

    private sealed record PerkDef(string Id, string Name, int? Column, Rank[] Ranks, string? NeedsId = null, string? NeedsName = null);

    private static readonly string[] AttributeNames = { "Stat A", "Stat B", "Stat C", "Stat D", "Stat E", "Stat F", "Stat G" };

    private static readonly PerkDef[] Perks =
    {
        new("perk_a", "Perk A", 0, new[] { new Rank(1, 1), new Rank(5, 3), new Rank(9, 5) }),
        new("perk_b", "Perk B", 0, new[] { new Rank(3, 4, 2) }),
        new("perk_c", "Perk C", 1, new[] { new Rank(1, 2), new Rank(6, 4) }),
        new("perk_d", "Perk D", 2, new[] { new Rank(2, 3) }),
        new("perk_e", "Perk E", 3, new[] { new Rank(1, 1), new Rank(4, 3), new Rank(8, 5) }),
        new("perk_f", "Perk F", 4, new[] { new Rank(5, 5) }, "perk_c", "Perk C"),
        new("perk_g", "Perk G", 5, new[] { new Rank(1, 2) }),
        new("perk_h", "Perk H", 6, new[] { new Rank(2, 2), new Rank(7, 4) }),
        new("perk_x", "Perk X", null, new[] { new Rank(1, 0) }),
    };

    private readonly int[] _attributes = { 5, 5, 4, 5, 6, 4, 3 };
    private readonly Dictionary<string, int> _ranks = new();
    private int _level;
    private int _points;
    private int _revision = 1;

    public SampleProgression(int level = 6, int points = 2)
    {
        _level = Math.Max(1, level);
        _points = Math.Max(0, points);
    }

    public event Action? Changed;

    public ProgressionSnapshot Snapshot => new(new PerkChartSnapshot(_revision, _level, _points, _attributes.ToArray(), BuildEntries()), 120, 300);

    public void GainLevel()
    {
        _level++;
        _points++;
        _revision++;
        Changed?.Invoke();
    }

    public ChooseResult TryChoose(string entryId, int rank)
    {
        var attribute = Enumerable.Range(0, AttributeNames.Length).FirstOrDefault(i => AttributeId(i) == entryId, -1);
        if (attribute >= 0)
        {
            if (_attributes[attribute] >= 10) return ChooseResult.AlreadyMax;
            if (rank != _attributes[attribute] + 1) return ChooseResult.Unknown;
            if (_points < 1) return ChooseResult.NoPoints;
            _attributes[attribute] = rank;
            return Spend(1);
        }
        var perk = Array.Find(Perks, p => p.Id == entryId);
        if (perk is null) return ChooseResult.Unknown;
        var current = _ranks.GetValueOrDefault(perk.Id);
        if (current >= perk.Ranks.Length) return ChooseResult.AlreadyMax;
        if (rank != current + 1) return ChooseResult.Unknown;
        var info = perk.Ranks[current];
        if (_points < info.Cost) return ChooseResult.NoPoints;
        if (Unmet(perk, current).Count > 0) return ChooseResult.Locked;
        _ranks[perk.Id] = rank;
        return Spend(info.Cost);
    }

    private ChooseResult Spend(int cost)
    {
        _points -= cost;
        _revision++;
        Changed?.Invoke();
        return ChooseResult.Ok;
    }

    private static string AttributeId(int column) => "attr" + column;

    private List<PerkChartEntry> BuildEntries()
    {
        var entries = new List<PerkChartEntry>();
        for (var c = 0; c < AttributeNames.Length; c++)
        {
            var name = AttributeNames[c];
            var ranks = Enumerable.Range(1, 10).Select(i => new PerkRankInfo($"{name} at {i}.")).ToArray();
            entries.Add(new PerkChartEntry(AttributeId(c), name, PerkChartKind.Attribute, c, _attributes[c], 10, ranks, _attributes[c] < 10));
        }
        foreach (var perk in Perks)
        {
            var current = _ranks.GetValueOrDefault(perk.Id);
            var ranks = perk.Ranks.Select((r, i) => new PerkRankInfo($"{perk.Name} rank {i + 1}.", r.Level,
                perk.Column is { } col && r.Attribute > 0 ? (col, r.Attribute) : null, Unmet(perk, i), r.Cost)).ToArray();
            var available = current < perk.Ranks.Length && ranks[current].UnmetOrEmpty.Count == 0;
            entries.Add(new PerkChartEntry(perk.Id, perk.Name, PerkChartKind.Perk, perk.Column, current, perk.Ranks.Length, ranks, available));
        }
        return entries;
    }

    private List<UnmetRequirement> Unmet(PerkDef perk, int rankIndex)
    {
        var rank = perk.Ranks[rankIndex];
        var unmet = new List<UnmetRequirement>();
        if (rank.Level > _level) unmet.Add(new UnmetRequirement(UnmetKind.Level, rank.Level, _level, string.Empty));
        if (perk.Column is { } column && rank.Attribute > _attributes[column])
            unmet.Add(new UnmetRequirement(UnmetKind.Attribute, rank.Attribute, _attributes[column], AttributeNames[column]));
        if (perk.NeedsId is { } needs && _ranks.GetValueOrDefault(needs) < 1)
            unmet.Add(new UnmetRequirement(UnmetKind.Perk, 1, 0, perk.NeedsName ?? needs));
        return unmet;
    }
}

public sealed class SampleBarter : IBarterRules
{
    private readonly List<BarterStack> _player = Enumerable.Range(0, 12)
        .Select(i => new BarterStack("item_" + (char)('a' + i), "Item " + (char)('A' + i), i % 3 + 1)).ToList();
    private readonly List<BarterStack> _vendor = Enumerable.Range(12, 5)
        .Select(i => new BarterStack("item_" + (char)('a' + i), "Item " + (char)('A' + i), i % 3 + 1)).ToList();
    private int _revision;

    public string VendorName => "Sample vendor";

    public string PlayerListHeader => "YOUR ITEMS";

    public string VendorListHeader => "VENDOR ITEMS";

    public int Revision => _revision;

    public int PlayerCaps { get; private set; } = 100;

    public int VendorCaps { get; private set; } = 100;

    public IReadOnlyList<BarterStack> PlayerStacks => _player;

    public IReadOnlyList<BarterStack> VendorStacks => _vendor;

    public bool CanInvest => true;

    public int InvestAmount => 20;

    public int UnitPrice(BarterSide side, string itemId) => side == BarterSide.Player ? 10 : 25;

    public string Refusal(BarterSide side, string itemId) => string.Empty;

    public BarterQuote Quote(IReadOnlyList<BarterLine> basket)
    {
        var net = basket.Sum(line => UnitPrice(line.Side, line.ItemId) * line.Count * (line.Side == BarterSide.Player ? 1 : -1));
        if (net < 0 && PlayerCaps < -net) return new BarterQuote(net, false, "Not enough caps.");
        if (net > 0 && VendorCaps < net) return new BarterQuote(net, false, "The vendor is short of caps.");
        return new BarterQuote(net, true);
    }

    public ActionResult Commit(IReadOnlyList<BarterLine> basket)
    {
        var quote = Quote(basket);
        if (!quote.CanCommit) return new ActionResult(false, quote.Refusal);
        foreach (var line in basket)
        {
            Move(line.Side == BarterSide.Player ? _player : _vendor, line.Side == BarterSide.Player ? _vendor : _player, line);
        }
        PlayerCaps += quote.PlayerNet;
        VendorCaps -= quote.PlayerNet;
        _revision++;
        return new ActionResult(true);
    }

    public ActionResult Invest()
    {
        if (PlayerCaps < InvestAmount) return new ActionResult(false, "Not enough caps.");
        PlayerCaps -= InvestAmount;
        VendorCaps += InvestAmount;
        _revision++;
        return new ActionResult(true);
    }

    private static void Move(List<BarterStack> from, List<BarterStack> to, BarterLine line)
    {
        var index = from.FindIndex(stack => stack.Id == line.ItemId);
        if (index < 0) return;
        var stack = from[index];
        if (stack.Count <= line.Count) from.RemoveAt(index);
        else from[index] = stack with { Count = stack.Count - line.Count };
        var target = to.FindIndex(candidate => candidate.Id == line.ItemId);
        if (target < 0) to.Add(new BarterStack(stack.Id, stack.Name, line.Count));
        else to[target] = to[target] with { Count = to[target].Count + line.Count };
    }
}
}

namespace OpenCommonwealth.Services.Ui.Service
{
public static class InMemoryServiceBackends
{
    public static ServiceBackends Create()
    {
        var mods = new InMemoryModLibrary(
        [
            new ModEntry("Base.esm", ModKind.Master, true, "Data/Base.esm", [], 12000, Mandatory: true),
            new ModEntry("Addon.esm", ModKind.Master, true, "Data/Addon.esm", ["Base.esm"], 3400),
            new ModEntry("Weapons.esp", ModKind.Plugin, true, "Data/Weapons.esp", ["Base.esm"], 220),
            new ModEntry("Armor.esp", ModKind.Plugin, false, "Data/Armor.esp", ["Base.esm"], 180),
            new ModEntry("Small.esl", ModKind.Light, true, "Data/Small.esl", ["Base.esm"], 30),
            new ModEntry("Gone.esp", ModKind.Plugin, false, "Data/Gone.esp", [], -1, Missing: true),
        ]);
        var content = new InMemoryContentLibrary(
        [
            new ContentItem("Base.esm", ContentType.Installed, true, "", "", [new ContentFile("Data/Base.esm", 90_000_000)]),
            new ContentItem("Addon.esm", ContentType.CreationClub, true, "Sample Studio", "Adds sample content.",
                [new ContentFile("Data/Addon.esm", 4_200_000), new ContentFile("Data/Addon - Main.ba2", 310_000_000)]),
            new ContentItem("Weapons.esp", ContentType.Installed, true, "Sample Author", "Sample weapons.",
                [new ContentFile("Data/Weapons.esp", 52_000)]),
            new ContentItem("Armor.esp", ContentType.Installed, false, "Sample Author", "",
                [new ContentFile("Data/Armor.esp", 41_000)]),
        ], mods.IsEnabled);
        var setup = new InMemorySetupSteps(["Menus", "Fonts", "Sounds", "Icons"]);
        return new ServiceBackends(mods, content, new InMemoryProfileStore(), setup);
    }
}
}

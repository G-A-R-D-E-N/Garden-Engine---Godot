namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;
using CtdaVerdict = global::OpenCommonwealth.Services.Conditions.CtdaVerdict;

public static class BarterPerks
{
    public const byte ModBuyPrices = 0x08;
    public const byte ModSellPrices = 0x3C;
    public const byte MultiplyValue = 3;
    public const sbyte RunOnTarget = 1;
    public const byte InvestInVendor = 0x81;

    public static float Modifier(IBarterPerkSource? source, bool selling)
    {
        if (source is null) return 1f;
        var entry = selling ? ModSellPrices : ModBuyPrices;
        var evaluator = new OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator(
            owner => source.Held(Enum.Parse<BarterActor>(owner)).Select(held => new HeldPerk(held.Perk, Math.Max(held.Rank, 1))).ToArray(),
            perk => source.EntryPoints(perk) is { } record
                ? record with
                {
                    Effects = record.Effects
                        .Select(effect => effect with
                        {
                            Tabs = effect.Tabs.Select(tab => tab with
                                { RunOn = tab.RunOn == RunOnTarget ? RunOnTarget : (sbyte)0 }).ToArray()
                        })
                        .ToArray()
                }
                : null,
            (subject, conditions) => RecipeConditionGate.Verdict(conditions.Select(RecordCondition.From).ToArray(),
                Enum.TryParse<BarterActor>(subject, out var actor) ? source.Facts(actor) : null, RecipeConditionGate.RunOnSubject) switch
            {
                CtdaVerdict.True => true,
                CtdaVerdict.False => false,
                _ => true,
            });
        var value = evaluator.Apply(entry, BarterActor.Player.ToString(), 1.0, BarterActor.Vendor.ToString()).Value;
        return double.IsFinite(value) && value > 0 && value <= float.MaxValue ? (float)value : 1f;
    }

    public static double InvestTotal(IBarterPerkSource source, IRecordReader records) =>
        OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ForPlayer(source, held: ChainHeld(source, records))
            .Apply(InvestInVendor, "Player", 0).Value;

    public static HeldPerk[] ChainHeld(IBarterPerkSource source, IRecordReader records)
    {
        var held = new HashSet<HeldPerk>();
        foreach (var perk in source.Held(BarterActor.Player))
        {
            var step = perk.Perk;
            var ranks = Math.Min(perk.Rank, OpenCommonwealth.Services.Ui.PipBoy.RecordPlayerStatusSource.MaxPerkRanks);
            for (var rank = 1; rank < ranks; rank++)
            {
                var next = records.Scalar(RecordKey.Format(step), OpenCommonwealth.Services.Ui.PipBoy.RecordPlayerStatusSource.NextPerkPath);
                if (!RecordKey.TryParse(next, out var plugin, out var local) || local == 0) break;
                step = new Radicle.Interop.FormKey(plugin, local);
                held.Add(new HeldPerk(step, 1));
            }
            held.Add(step.Equals(perk.Perk) ? perk : perk with { Rank = 1 });
        }
        return held.ToArray();
    }

    internal static bool TabsAllow(IBarterPerkSource source, BarterActor holder, Radicle.Interop.PerkEntryPointEffect effect) =>
        effect.Tabs.All(tab =>
        {
            var subject = tab.RunOn == RunOnTarget ? Other(holder) : holder;
            return source.Facts(subject) is not { } facts
                || RecipeConditionGate.Verdict(tab.Conditions.Select(RecordCondition.From).ToArray(), facts, RecipeConditionGate.RunOnSubject)
                    != CtdaVerdict.False;
        });

    private static BarterActor Other(BarterActor actor) => actor == BarterActor.Player ? BarterActor.Vendor : BarterActor.Player;
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Workbench;

public static class PlayerPerkValues
{
    // Constraint: perk entry point index constants for player lockpick and hacking gates and related gameplay modifiers.
    public const byte PlayerGateLockpick = 62;
    public const byte PlayerGateHacking = 98;
    public const byte LockpickSweetSpot = 59;
    public const byte LockpickUnbreakable = 65;
    public const byte TerminalLockoutTime = 127;
    public const byte HackingGuesses = 126;
    public const byte RunWhileOverEncumbered = 131;

    public static double Apply(IBarterPerkSource? source, byte entry, double value) => Evaluate(source, entry, value).Value;

    public static OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluation Evaluate(IBarterPerkSource? source, byte entry, double value) =>
        source is null
            ? new OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluation(value, 0, 0, 0)
            : OpenCommonwealth.Services.Ui.Character.PerkEntryPointEvaluator.ForPlayer(source).Apply(entry, "Player", value, "target");
}

public static class BarterPricing
{
    public const string CapsEditorId = "Caps001";

    public static readonly string CapsItemId = RecordKey.Format("Fallout4.esm", 0x0F);

    public static string ResolveCapsItemId(Func<string, string, string?> keyOf) =>
        keyOf(CapsEditorId, "MISC") is { Length: > 0 } key ? key : CapsItemId;

    public const double ValueFactor = 1.0;

    public static double Factor(BarterSide side) => ValueFactor;

    public static Func<BarterSide, double> For(BarterSettings settings, float? charisma, IBarterPerkSource? perks = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (charisma is not { } value || !float.IsFinite(value)) return Factor;
        double sell = BarterFormula.Multiplier(settings, value, true, BarterPerks.Modifier(perks, true));
        double buy = BarterFormula.Multiplier(settings, value, false, BarterPerks.Modifier(perks, false));
        return side => side == BarterSide.Player ? sell : buy;
    }
}
}

namespace OpenCommonwealth.Services.Ui.Trade
{
using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Records;

public enum TradeHeading
{
    ContainerPlayer,
    BarterPlayer,
    BarterVendor,
}

public sealed class TradeHeadings
{
    public const string StringPath = GmstSettings.StringPath;
    public const string YourItems = "Your items";
    public const string VendorItems = "Vendor items";

    public static readonly IReadOnlyDictionary<TradeHeading, string> VerifiedEditorIds = new Dictionary<TradeHeading, string>();

    private readonly IRecordReader? _reader;
    private readonly IReadOnlyDictionary<TradeHeading, string> _editorIds;

    public TradeHeadings(IRecordReader? reader, IReadOnlyDictionary<TradeHeading, string>? editorIds = null)
    {
        _reader = reader;
        _editorIds = editorIds ?? VerifiedEditorIds;
    }

    public static string Fallback(TradeHeading heading) => heading switch
    {
        TradeHeading.BarterVendor => VendorItems,
        _ => YourItems,
    };

    public string Text(TradeHeading heading)
    {
        if (_reader is not null && _editorIds.TryGetValue(heading, out var editorId) && GmstSettings.Text(_reader, editorId) is { Length: > 0 } text)
            return text;
        return Fallback(heading);
    }

    public Func<string?> Source(TradeHeading heading) => () => Text(heading);
}
}

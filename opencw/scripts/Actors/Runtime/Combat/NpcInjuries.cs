using System.Collections.Generic;
using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Papyrus.Actors;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public partial class NpcInjuries : Node
{
    public const string NodeName = "NpcInjuries";

    private static readonly (ActorBodyPart Part, string DefaultObject)[] Limbs =
    [
        (ActorBodyPart.LeftLeg, "MobilityInjuredLeft"),
        (ActorBodyPart.RightLeg, "MobilityInjuredRight"),
        (ActorBodyPart.LeftArm, "AttackInjuredLeft"),
        (ActorBodyPart.RightArm, "AttackInjuredRight"),
    ];

    private ActorDetection _detection = null!;
    private double _elapsed;

    internal static void Attach(Node3D puppet, ActorDetection detection)
    {
        if (!puppet.HasNode(NodeName)) puppet.AddChild(new NpcInjuries { Name = NodeName, _detection = detection });
    }

    /* Constraint: polled, so a limb that heals or is restored from a save is seen as well as one a hit cripples. */
    public override void _PhysicsProcess(double delta)
    {
        _elapsed += delta;
        var puppet = _detection.Observer.Node;
        if (!GodotObject.IsInstanceValid(puppet) || _elapsed < NpcCrowdBudget.ScaledInterval(puppet, _detection.Interval)) return;
        _elapsed = 0;
        int crippled = Crippled(puppet);
        if (crippled == NpcMovementStyle.StyledInjuries(puppet) || !NpcCrowdBudget.IsActive(puppet)) return;
        NpcMovementStyle.Restyle(puppet);
    }

    internal static IReadOnlyList<RadicleKey> KeywordsOf(Node3D puppet) => TryKeywordsOf(puppet, out var keywords, out _) ? keywords : [];

    internal static bool TryKeywordsOf(Node3D puppet, out IReadOnlyList<RadicleKey> keywords, out int mask)
    {
        keywords = [];
        int crippled = mask = Crippled(puppet);
        if (crippled == 0) return true;
        if (!PlayRecordAccess.TryReadRecords(records => Limbs
                .Where((_, i) => (crippled & (1 << i)) != 0)
                .Select(limb => NpcPowerArmor.DefaultObject(records, limb.DefaultObject))
                .OfType<RadicleKey>()
                .ToArray(), out var read, ex => GD.PushWarning($"NpcInjuries keyword read failed: {ex.Message}")))
            return false;
        keywords = read;
        return true;
    }

    internal static int LimbMaskOf(Node3D puppet) => Crippled(puppet);

    internal static OpenCommonwealth.Services.Combat.LimbCrippleEffects EffectsOf(Node3D puppet)
    {
        int mask = Crippled(puppet);
        bool headCrippled = ActorRegistry.TryOwner(puppet, out var owner)
            && ScriptRuntimeAccess.CurrentActorLimbs?.Invoke() is { } limbs
            && limbs.Condition(owner, ActorBodyPart.Head).Crippled;
        return OpenCommonwealth.Services.Combat.LimbCrippleEffects.FromMask(mask, headCrippled, isRobot: IsRobot(puppet));
    }

    private static readonly SessionKeyedCache<bool> RobotCache = new();

    internal static bool IsRobot(Node3D puppet)
    {
        if (!GodotObject.IsInstanceValid(puppet)) return false;
        var npcKey = NpcPuppetMeta.BaseKeyOf(puppet);
        if (string.IsNullOrWhiteSpace(npcKey)) return false;
        if (RobotCache.TryGetOrLoad(
                PlayRecordAccess.RecordSessionId,
                npcKey,
                () => PlayRecordAccess.TryReadActiveRecords(records =>
                {
                    var reader = new OpenCommonwealth.Services.Ui.Records.RadicleRecordReader(records);
                    var robotKeyword = reader.FindEditorId("ActorTypeRobot", "KYWD");
                    if (string.IsNullOrEmpty(robotKeyword)) return false;
                    var keywords = reader.KeywordsOf(npcKey);
                    if (keywords is not null && keywords.Contains(robotKeyword, System.StringComparer.OrdinalIgnoreCase))
                        return true;
                    if (GameLoader.TryParseKey(npcKey, out var npcForm) && records.Winner(npcForm) is { } npcRec)
                    {
                        var raceKey = records.Environment.NpcVisual(npcRec, 1, 0).Race;
                        if (raceKey is { LocalId: not 0 } rk && reader.KeywordsOf(rk.ToString())?.Contains(robotKeyword, System.StringComparer.OrdinalIgnoreCase) == true)
                            return true;
                    }
                    return false;
                }, out var found) ? (true, found) : default,
                out var isRobot))
            return isRobot;
        return false;
    }

    private static int Crippled(Node3D puppet)
    {
        if (!ActorRegistry.TryOwner(puppet, out var owner) || ScriptRuntimeAccess.CurrentActorLimbs?.Invoke() is not { } limbs) return 0;
        int mask = 0;
        for (int i = 0; i < Limbs.Length; i++)
            if (limbs.Condition(owner, Limbs[i].Part).Crippled) mask |= 1 << i;
        return mask;
    }
}

using System.Linq;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.Records;
using RadicleKey = Radicle.Interop.FormKey;

namespace OpenCommonwealth;

public partial class NpcBodyScaler : Node
{
    public const string NodeName = "BodyScaler";

    private Skeleton3D? _skeleton;
    private (int Bone, Vector3 Scale)[] _scales = [];

    internal static void Attach(Node3D puppet, RadicleKey key)
    {
        if (!GameLoader.HasLoadOrder || puppet.GetChildren().OfType<Skeleton3D>().FirstOrDefault() is not { } skeleton) return;
        var scales = PlayRecordAccess.TryReadRecords(records =>
        {
            var env = records.Environment;
            if (env.Winner(key) is not { } npc || RadicleBodyWeights.Read(env, npc) is not { } raw) return null;
            var weights = BodyTriangleMath.Normalize(raw.Thin, raw.Muscular, raw.Large);
            if (BodyScaleCalculator.IsBalanced(weights)) return null;
            return BodyScaleCalculator.ComputeBoneScales(weights)
                .Select(s => (Bone: skeleton.FindBone(s.BoneName), Scale: new Vector3(s.X, s.Y, s.Z)))
                .Where(s => s.Bone >= 0)
                .ToArray();
        }, out var found) ? found : null;
        if (scales is null || scales.Length == 0) return;
        // Constraint: must run after the animation players, which can write bone scale.
        puppet.AddChild(new NpcBodyScaler { Name = NodeName, ProcessPriority = 1000, _skeleton = skeleton, _scales = scales });
    }

    public override void _Process(double delta)
    {
        if (_skeleton is null || !IsInstanceValid(_skeleton)) return;
        foreach (var (bone, scale) in _scales)
            if (_skeleton.GetBonePoseScale(bone) != scale)
                _skeleton.SetBonePoseScale(bone, scale);
    }
}

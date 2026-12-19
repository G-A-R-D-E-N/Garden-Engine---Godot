using System;
using System.Collections.Generic;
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

    private const int WeightCacheCapacity = 2048;
    private static readonly Dictionary<string, (string BoneName, Vector3 Scale)[]?> ScaleSpecCache = new(StringComparer.OrdinalIgnoreCase);
    private static int _cacheSession = -1;

    private Node3D? _puppet;
    private Skeleton3D? _skeleton;
    private (int Bone, Vector3 Scale)[] _scales = [];

    internal static void Attach(Node3D puppet, RadicleKey key)
    {
        if (!GameLoader.HasLoadOrder) return;
        Skeleton3D? skeleton = FindDirectSkeleton(puppet);
        if (skeleton is null) return;
        var specs = ReadOrCacheSpecs(key);
        if (specs is null || specs.Length == 0) return;
        var resolved = new List<(int Bone, Vector3 Scale)>(specs.Length);
        for (int i = 0; i < specs.Length; i++)
        {
            int bone = skeleton.FindBone(specs[i].BoneName);
            if (bone >= 0) resolved.Add((bone, specs[i].Scale));
        }
        if (resolved.Count == 0) return;
        puppet.AddChild(new NpcBodyScaler { Name = NodeName, ProcessPriority = 1000, _puppet = puppet, _skeleton = skeleton, _scales = resolved.ToArray() });
    }

    private static Skeleton3D? FindDirectSkeleton(Node3D puppet)
    {
        for (int i = 0, count = puppet.GetChildCount(); i < count; i++)
            if (puppet.GetChild(i) is Skeleton3D skeleton) return skeleton;
        return null;
    }

    private static (string BoneName, Vector3 Scale)[]? ReadOrCacheSpecs(RadicleKey key)
    {
        int session = GameLoader.SessionId;
        if (_cacheSession != session)
        {
            ScaleSpecCache.Clear();
            _cacheSession = session;
        }
        string npcKey = RecordKey.Format(key);
        if (ScaleSpecCache.TryGetValue(npcKey, out var cached)) return cached;
        var computed = PlayRecordAccess.TryReadRecords(records =>
        {
            var reader = new RadicleRecordReader(records);
            if (reader.Signature(npcKey) is not "NPC_" || NpcBodyWeights.Read(reader, npcKey) is not { } weights) return null;
            if (BodyScaleCalculator.IsBalanced(weights)) return null;
            return BodyScaleCalculator.ComputeBoneScales(weights)
                .Select(s => (s.BoneName, new Vector3(s.X, s.Y, s.Z)))
                .ToArray();
        }, out var found) ? found : null;
        if (ScaleSpecCache.Count >= WeightCacheCapacity) ScaleSpecCache.Clear();
        ScaleSpecCache[npcKey] = computed;
        return computed;
    }

    public override void _Process(double delta)
    {
        if (_skeleton is null || !IsInstanceValid(_skeleton) || !_skeleton.IsVisibleInTree()) return;
        if (_puppet is not null && IsInstanceValid(_puppet)
            && (!_puppet.Visible || NpcCrowdBudget.TierOf(_puppet) == CrowdTier.Hidden))
            return;
        for (int i = 0; i < _scales.Length; i++)
        {
            var (bone, scale) = _scales[i];
            if (_skeleton.GetBonePoseScale(bone) != scale)
                _skeleton.SetBonePoseScale(bone, scale);
        }
    }
}

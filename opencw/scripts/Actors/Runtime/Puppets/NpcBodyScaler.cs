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

    private const double FallbackScaleInterval = 1.0 / 30.0;
    private Node3D? _puppet;
    private ulong _puppetId;
    private Skeleton3D? _skeleton;
    private NpcLocomotion? _locomotion;
    private (int Bone, Vector3 Scale)[] _scales = [];
    private bool _appliedOnce;
    private ulong _lastIdleAdvance;
    private ulong _lastLocoAdvance;
    private double _fallbackAccum;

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
        puppet.AddChild(new NpcBodyScaler { Name = NodeName, ProcessPriority = 1000, _puppet = puppet, _puppetId = puppet.GetInstanceId(), _skeleton = skeleton, _scales = resolved.ToArray() });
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

    public override void _EnterTree()
    {
        base._EnterTree();
        SetProcess(false);
        NpcTickDispatcher.Register(this);
    }

    public override void _ExitTree()
    {
        NpcTickDispatcher.Unregister(this);
        base._ExitTree();
    }

    internal void ApplyScales(double delta = 0.0)
    {
        if (_skeleton is null || !IsInstanceValid(_skeleton) || !_skeleton.IsVisibleInTree()) return;
        bool hasPuppet = _puppet is not null && IsInstanceValid(_puppet);
        if (hasPuppet && (!_puppet!.Visible || NpcCrowdBudget.TierOf(_puppet) == CrowdTier.Hidden))
            return;
        if (!ShouldRefreshScales(hasPuppet, delta)) return;
        for (int i = 0; i < _scales.Length; i++)
        {
            var (bone, scale) = _scales[i];
            if (!_skeleton.GetBonePoseScale(bone).IsEqualApprox(scale))
                _skeleton.SetBonePoseScale(bone, scale);
        }
    }

    private bool ShouldRefreshScales(bool hasPuppet, double delta)
    {
        bool changed = !_appliedOnce;
        bool fallbackDue = false;
        if (delta > 0.0 && double.IsFinite(delta))
            _fallbackAccum += delta;
        if (_fallbackAccum >= FallbackScaleInterval)
            fallbackDue = true;
        if (hasPuppet)
        {
            if (NpcTickDispatcher.TryGetIdleAdvanceCount(_puppetId, out ulong idleAdv) && idleAdv != _lastIdleAdvance)
            {
                _lastIdleAdvance = idleAdv;
                changed = true;
            }
            if ((_locomotion is null && (changed || fallbackDue))
                || (_locomotion is not null && !IsInstanceValid(_locomotion)))
                _locomotion = _puppet!.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName);
            if (_locomotion is not null && _locomotion.AdvanceCount != _lastLocoAdvance)
            {
                _lastLocoAdvance = _locomotion.AdvanceCount;
                changed = true;
            }
        }
        if (!changed && !fallbackDue) return false;
        _appliedOnce = true;
        _fallbackAccum = 0.0;
        return true;
    }
}

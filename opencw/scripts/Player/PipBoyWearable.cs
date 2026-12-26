using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Hkx;
using OpenCommonwealth.Services.Ui.Looks;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth;

public sealed partial class PipBoyWearable : Node
{
    public const string NodeName = "PipBoyWearable";
    public const string AttachmentNodeName = "PipBoyWearableAttachment";
    public const string ModelRootNodeName = "PipBoyModel";
    private const string WearableMeta = "pipboy_wearable_part";
    private const double PollIntervalSeconds = 0.25;
    private const ulong FailedLoadRetryMsec = 10_000;

    private sealed class WearableMount
    {
        public List<Node> Nodes { get; } = new();
        public ulong SkeletonId;
        public string? ModelPath;
        public ulong FailedSkeletonId;
        public string? FailedModelPath;
        private ulong _retryAtMsec;

        public bool IsValidFor(ulong skeletonId, string modelPath)
        {
            if (Nodes.Count == 0 || SkeletonId != skeletonId || !string.Equals(ModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                return false;
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (!GodotObject.IsInstanceValid(Nodes[i]) || !Nodes[i].IsInsideTree())
                    return false;
            }
            return true;
        }

        public bool IsFailedFor(ulong skeletonId, string modelPath) =>
            FailedSkeletonId == skeletonId && string.Equals(FailedModelPath, modelPath, StringComparison.OrdinalIgnoreCase)
            && Time.GetTicksMsec() < _retryAtMsec;

        public void MarkFailed(ulong skeletonId, string modelPath)
        {
            FailedSkeletonId = skeletonId;
            FailedModelPath = modelPath;
            _retryAtMsec = Time.GetTicksMsec() + FailedLoadRetryMsec;
        }

        public void Clear()
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                if (GodotObject.IsInstanceValid(Nodes[i]))
                {
                    Nodes[i].GetParent()?.RemoveChild(Nodes[i]);
                    Nodes[i].QueueFree();
                }
            }
            Nodes.Clear();
            SkeletonId = 0;
            ModelPath = null;
            FailedSkeletonId = 0;
            FailedModelPath = null;
        }
    }

    private readonly PlayerController _player;
    private readonly bool _pipBoyOverride = PipBoyAccess.Overridden(OS.GetCmdlineUserArgs());
    private readonly Dictionary<(int Session, bool Female, bool FirstPerson), string?> _modelCache = new();
    private readonly WearableMount _firstPersonMount = new();
    private readonly WearableMount _thirdPersonMount = new();
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private int _armorIdSession = -1;
    private string? _cachedPipBoyArmorId;
    private bool? _lastShouldWearPipBoy;
    private double _pollAccum;

    public PipBoyWearable(PlayerController player)
    {
        _player = player ?? throw new ArgumentNullException(nameof(player));
        Name = NodeName;
        ProcessMode = ProcessModeEnum.Always;
    }

    public static PipBoyWearable Ensure(PlayerController player)
    {
        if (player.GetNodeOrNull<PipBoyWearable>(NodeName) is { } existing && IsInstanceValid(existing))
            return existing;
        var wearable = new PipBoyWearable(player);
        player.AddChild(wearable);
        return wearable;
    }

    public override void _Process(double delta)
    {
        _pollAccum += delta;
        if (_pollAccum < PollIntervalSeconds)
            return;
        _pollAccum = 0.0;
        Sync();
    }

    public override void _ExitTree()
    {
        _firstPersonMount.Clear();
        _thirdPersonMount.Clear();
        base._ExitTree();
    }

    public void Sync()
    {
        if (!IsInstanceValid(_player) || !_player.IsInsideTree())
            return;
        if (PrewarSanctuary.IsLoadingOverlayVisible || PlayerController.IsAnyCharGenCameraActive)
            return;
        bool shouldWear = ShouldWearPipBoy();
        bool changed = _lastShouldWearPipBoy != shouldWear;
        _lastShouldWearPipBoy = shouldWear;
        if (!shouldWear)
        {
            _firstPersonMount.Clear();
            _thirdPersonMount.Clear();
            if (changed)
                _player.ApplyEquipmentCulling();
            return;
        }
        bool female = string.Equals(_player.BodySex, PlayerBodyLooks.Female, StringComparison.OrdinalIgnoreCase);
        SyncFirstPerson(female);
        SyncThirdPerson(female);
        if (changed)
            _player.ApplyEquipmentCulling();
    }

    public static bool IsWearablePart(Node? node) => node is not null && GodotObject.IsInstanceValid(node) && node.HasMeta(WearableMeta);

    public static void StripCollisionNodes(Node root)
    {
        if (!GodotObject.IsInstanceValid(root))
            return;
        var children = root.GetChildren();
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (!GodotObject.IsInstanceValid(child))
                continue;
            if (child is CollisionObject3D or CollisionShape3D or CollisionPolygon3D)
            {
                root.RemoveChild(child);
                child.QueueFree();
                continue;
            }
            StripCollisionNodes(child);
        }
    }

    internal bool ShouldWearPipBoy()
    {
        if (_player.InPowerArmor)
            return false;
        if (_pipBoyOverride)
            return true;
        var pipBoyId = ResolvePipBoyArmorId();
        if (string.IsNullOrEmpty(pipBoyId))
            return false;
        return _player.Equipment.IsEquipped(pipBoyId) || PlayerItems.Current.CountOf(pipBoyId) > 0;
    }

    private string? ResolvePipBoyArmorId()
    {
        if (!PlayRecordAccess.HasRecords)
            return null;
        int session = PlayRecordAccess.RecordSessionId;
        if (_armorIdSession == session)
            return _cachedPipBoyArmorId;
        bool ok = PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                return (Id: PipBoyWearableRules.ResolvePipBoyArmorId(reader), Failed: reader.FailureCount > 0);
            },
            out var result,
            ex => WarnOnce($"Pip-Boy ARMO lookup failed: {ex.Message}"));
        if (result.Failed)
            WarnOnce("Pip-Boy ARMO lookup hit record read failures");
        if (!ok || result.Failed)
            return null;
        _armorIdSession = session;
        _cachedPipBoyArmorId = result.Id;
        return _cachedPipBoyArmorId;
    }

    private string? ResolveModelPath(bool female, bool firstPerson)
    {
        if (!PlayRecordAccess.HasRecords)
            return null;
        int session = PlayRecordAccess.RecordSessionId;
        var key = (session, female, firstPerson);
        if (_modelCache.TryGetValue(key, out var cached))
            return cached;
        bool ok = PlayRecordAccess.TryReadRecords(
            records =>
            {
                var reader = new RadicleRecordReader(records);
                return (Path: PipBoyWearableRules.ResolveModelPath(reader, female, firstPerson), Failed: reader.FailureCount > 0);
            },
            out var result,
            ex => WarnOnce($"Pip-Boy model lookup failed: {ex.Message}"));
        if (result.Failed)
            WarnOnce("Pip-Boy model lookup hit record read failures");
        if (!ok || result.Failed)
            return null;
        if (_modelCache.Count > 16)
            _modelCache.Clear();
        _modelCache[key] = result.Path;
        return result.Path;
    }

    private void SyncFirstPerson(bool female)
    {
        var arms = _player._rig?.Camera?.GetNodeOrNull<Node3D>("Arms");
        var skeleton = arms?.GetNodeOrNull<Skeleton3D>("Skeleton3D");
        if (skeleton is null || !IsInstanceValid(skeleton))
        {
            _firstPersonMount.Clear();
            return;
        }
        SyncSkeletonMount(skeleton, ResolveModelPath(female, firstPerson: true), _firstPersonMount);
    }

    private void SyncThirdPerson(bool female)
    {
        var bodyModel = _player.GetNodeOrNull<Node3D>("Body/Model");
        var skeleton = bodyModel?.GetNodeOrNull<Skeleton3D>("Skeleton3D");
        if (bodyModel is null || skeleton is null || !IsInstanceValid(skeleton) || HasBakedScreenMesh(bodyModel))
        {
            _thirdPersonMount.Clear();
            return;
        }
        SyncSkeletonMount(skeleton, ResolveModelPath(female, firstPerson: false), _thirdPersonMount);
    }

    private void WarnOnce(string message)
    {
        if (_warned.Add(message))
            GD.PushWarning($"[PipBoyWearable] {message}");
    }

    private void SyncSkeletonMount(Skeleton3D skeleton, string? modelPath, WearableMount mount)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            mount.Clear();
            return;
        }
        ulong currentId = skeleton.GetInstanceId();
        if (mount.IsValidFor(currentId, modelPath) || mount.IsFailedFor(currentId, modelPath))
            return;

        mount.Clear();
        var meshes = LoadPipBoyMeshes(modelPath);
        if (meshes.Count == 0)
        {
            WarnOnce($"no meshes loaded from {modelPath}");
            mount.MarkFailed(currentId, modelPath);
            return;
        }

        var unskinned = new List<MeshInstance3D>();
        var meshNames = new string[meshes.Count];
        int skinnedCount = 0;
        for (int i = 0; i < meshes.Count; i++)
        {
            var mesh = meshes[i];
            meshNames[i] = mesh.Name;
            StripCollisionNodes(mesh);
            mesh.SetMeta(WearableMeta, true);
            if (mesh.Skin is not null)
            {
                skeleton.AddChild(mesh);
                mesh.Skeleton = new NodePath("..");
                mount.Nodes.Add(mesh);
                skinnedCount++;
            }
            else
            {
                unskinned.Add(mesh);
            }
        }
        if (skinnedCount > 0)
            ActorRigAssembly.AddMissingSkinBones(skeleton);

        string? boneName = null;
        if (unskinned.Count > 0)
        {
            boneName = ResolveBoneName(skeleton);
            if (boneName is not null)
            {
                var host = new BoneAttachment3D
                {
                    Name = AttachmentNodeName,
                    BoneName = boneName,
                    ProcessMode = ProcessModeEnum.Always,
                };
                host.SetMeta(WearableMeta, true);
                var visualRoot = new Node3D { Name = ModelRootNodeName };
                for (int i = 0; i < unskinned.Count; i++)
                    visualRoot.AddChild(unskinned[i]);
                host.AddChild(visualRoot);
                skeleton.AddChild(host);
                mount.Nodes.Add(host);
            }
            else
            {
                WarnOnce($"no forearm bone for the rigid meshes of {modelPath} ({currentId}) on {skeleton.GetPath()}");
                for (int i = 0; i < unskinned.Count; i++)
                    unskinned[i].QueueFree();
            }
        }
        if (mount.Nodes.Count == 0)
        {
            mount.MarkFailed(currentId, modelPath);
            return;
        }

        mount.SkeletonId = currentId;
        mount.ModelPath = modelPath;
        GD.Print($"[PipBoyWearable] attached={modelPath} skinned={skinnedCount} rigid={unskinned.Count} bone={boneName ?? "none"} meshes=[{string.Join(", ", meshNames)}]");
    }

    private static string? ResolveBoneName(Skeleton3D skeleton)
    {
        int count = skeleton.GetBoneCount();
        if (count <= 0)
            return null;
        var names = new string[count];
        for (int i = 0; i < count; i++)
            names[i] = skeleton.GetBoneName(i);
        return PipBoyWearableRules.ResolveForearmBone(names)?.Name;
    }

    private static List<MeshInstance3D> LoadPipBoyMeshes(string modelPath)
    {
        var dataRoot = ToolPaths.Fallout4Root() is { } fo4 ? Path.Combine(fo4, "Data") : string.Empty;
        if (!string.IsNullOrEmpty(dataRoot))
            GameLoader.EnsureAssetRoots(dataRoot);
        if (TextureService.FindNifData(modelPath) is null && TextureService.ResolveNif(modelPath) is null)
            return new List<MeshInstance3D>();
        var outRes = AssetCachePaths.Resolve("meshes/animobjects/pipboy");
        var outAbs = ProjectSettings.GlobalizePath(outRes);
        return NifSkinConverter.ConvertNif(modelPath, outRes, outAbs, withSkin: true, dataRoot: dataRoot, meshEntry: modelPath);
    }

    private static bool HasBakedScreenMesh(Node root)
    {
        if (root.HasMeta(WearableMeta) || string.Equals(root.Name, AttachmentNodeName, StringComparison.Ordinal))
            return false;
        if (root is MeshInstance3D mesh && PipBoyWearableRules.IsScreenSurfaceName(mesh.Name))
            return true;
        int count = root.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            if (HasBakedScreenMesh(root.GetChild(i)))
                return true;
        }
        return false;
    }
}

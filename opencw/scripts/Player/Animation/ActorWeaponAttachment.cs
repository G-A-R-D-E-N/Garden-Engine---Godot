using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Core.Mods;
using OpenCommonwealth.Services.Hkx;

namespace OpenCommonwealth;

public sealed class ActorWeaponAttachment : IDisposable
{
    public const string AttachmentName = "WeaponAttachment";
    public const string HolsteredAttachmentName = "HolsteredWeaponAttachment";
    private const string CacheFolder = "weapon_models";
    private const double RetryCooldownSeconds = 1.0;
    private const int MaxFailedAttempts = 3;

    private readonly WeaponAttachmentState _state = new();
    private Skeleton3D? _skeleton;
    private BoneAttachment3D? _attachment;
    private BoneAttachment3D? _holsterAttachment;
    private Node3D? _weapon;
    private Node3D? _holsteredWeapon;
    private string? _holsteredKey;
    private HolsteredWeaponSlot _holsteredSlot;
    private bool _boneMissing;
    private int _failedAttempts;
    private double _retryAtSeconds;
    private int _failedSession = int.MinValue;
    private string? _failedKey;

    public void Sync(
        Skeleton3D? skeleton,
        string? weaponKey,
        bool isDrawn,
        IReadOnlyList<string>? modKeys = null,
        string? weaponCategory = null,
        bool inPowerArmor = false,
        HolsteredWeaponConfig? holsterConfig = null)
    {
        if (!ReferenceEquals(skeleton, _skeleton) || skeleton is not null && !GodotObject.IsInstanceValid(skeleton))
        {
            Clear();
            if (skeleton is null || !GodotObject.IsInstanceValid(skeleton)) return;
            _skeleton = skeleton;
        }
        if (_skeleton is null) return;
        var step = _state.Sync(weaponKey, isDrawn, modKeys);
        if (step.Changed)
        {
            if (step.Reload)
            {
                if (step.Visible) TryLoad(weaponKey, modKeys);
                else
                {
                    ResetFailure();
                    FreeWeapon();
                }
            }
            else if (!step.Visible)
            {
                ResetFailure();
            }
            if (_attachment is not null) _attachment.Visible = step.Visible;
        }

        SyncHolsteredWeapon(weaponKey, modKeys, isDrawn, weaponCategory, inPowerArmor, holsterConfig);
    }

    public void Dispose() => Clear();

    private void Clear()
    {
        FreeWeapon();
        FreeHolsteredWeapon();
        if (_attachment is not null && GodotObject.IsInstanceValid(_attachment))
        {
            _attachment.GetParent()?.RemoveChild(_attachment);
            _attachment.QueueFree();
        }
        if (_holsterAttachment is not null && GodotObject.IsInstanceValid(_holsterAttachment))
        {
            _holsterAttachment.GetParent()?.RemoveChild(_holsterAttachment);
            _holsterAttachment.QueueFree();
        }
        _attachment = null;
        _holsterAttachment = null;
        _skeleton = null;
        _boneMissing = false;
        ResetFailure();
        _state.Reset();
    }

    private void ResetFailure()
    {
        _failedAttempts = 0;
        _retryAtSeconds = 0;
        _failedSession = int.MinValue;
        _failedKey = null;
    }

    private void FreeWeapon()
    {
        if (_weapon is not null && GodotObject.IsInstanceValid(_weapon))
        {
            _weapon.GetParent()?.RemoveChild(_weapon);
            _weapon.QueueFree();
        }
        _weapon = null;
    }

    private void TryLoad(string? weaponKey, IReadOnlyList<string>? modKeys)
    {
        int session = PlayRecordAccess.RecordSessionId;
        string failedIdentity = FailedIdentity(weaponKey, modKeys);
        if (!string.Equals(_failedKey, failedIdentity, StringComparison.Ordinal) || _failedSession != session)
            ResetFailure();
        double now = Time.GetTicksMsec() / 1000.0;
        if (_failedAttempts > 0 && (_failedAttempts >= MaxFailedAttempts || now < _retryAtSeconds))
        {
            _state.InvalidateLoad();
            return;
        }
        if (Load(weaponKey, modKeys))
        {
            ResetFailure();
            return;
        }
        _failedAttempts++;
        _failedSession = session;
        _failedKey = failedIdentity;
        _retryAtSeconds = now + RetryCooldownSeconds;
        _state.InvalidateLoad();
    }

    private static string FailedIdentity(string? weaponKey, IReadOnlyList<string>? modKeys) =>
        modKeys is { Count: > 0 } ? $"{weaponKey}|{string.Join(",", modKeys)}" : weaponKey ?? string.Empty;

    private bool Load(string? weaponKey, IReadOnlyList<string>? modKeys)
    {
        FreeWeapon();
        if (string.IsNullOrEmpty(weaponKey) || EnsureAttachment() is not { } attachment) return false;
        var container = BuildWeaponNode(weaponKey, modKeys);
        if (container is null) return false;
        DisableCollision(container);
        attachment.AddChild(container);
        _weapon = container;
        return true;
    }

    private static Node3D? BuildWeaponNode(string weaponKey, IReadOnlyList<string>? modKeys)
    {
        var paths = PlayRecordAccess.ReadWeaponModelPaths(weaponKey, modKeys);
        if (paths.Count == 0)
        {
            GD.PushWarning($"[ActorWeaponAttachment] No model paths resolved for weapon {weaponKey}.");
            return null;
        }
        if (CompositeWeaponBuilder.Build(paths, CacheFolder, "WeaponModel") is { } root) return root;
        GD.PushWarning($"[ActorWeaponAttachment] No meshes loaded for weapon {weaponKey} ({paths.Count} paths).");
        return null;
    }

    private BoneAttachment3D? EnsureAttachment()
    {
        if (_attachment is not null && GodotObject.IsInstanceValid(_attachment)) return _attachment;
        if (_boneMissing) return null;
        var skeleton = _skeleton!;
        if (WeaponBoneResolver.Resolve(skeleton.FindBone, skeleton.GetBoneCount(), skeleton.GetBoneName) is not { } bone)
        {
            _boneMissing = true;
            GD.PushWarning($"[ActorWeaponAttachment] No weapon bone on skeleton {skeleton.GetPath()}; held weapon is not shown.");
            return null;
        }
        _attachment = new BoneAttachment3D { Name = AttachmentName, BoneName = bone, Visible = false };
        skeleton.AddChild(_attachment);
        return _attachment;
    }

    private void FreeHolsteredWeapon()
    {
        if (_holsteredWeapon is not null && GodotObject.IsInstanceValid(_holsteredWeapon))
        {
            _holsteredWeapon.GetParent()?.RemoveChild(_holsteredWeapon);
            _holsteredWeapon.QueueFree();
        }
        _holsteredWeapon = null;
        _holsteredKey = null;
        _holsteredSlot = HolsteredWeaponSlot.Hidden;
    }

    private void SyncHolsteredWeapon(
        string? weaponKey,
        IReadOnlyList<string>? modKeys,
        bool isDrawn,
        string? weaponCategory,
        bool inPowerArmor,
        HolsteredWeaponConfig? holsterConfig)
    {
        var cfg = holsterConfig ?? HolsteredWeaponConfig.Default;
        var slot = string.IsNullOrEmpty(weaponKey)
            ? HolsteredWeaponSlot.Hidden
            : cfg.ResolveSlot(weaponCategory, isDrawn, inPowerArmor);

        if (slot == HolsteredWeaponSlot.Hidden)
        {
            if (_holsterAttachment is not null && GodotObject.IsInstanceValid(_holsterAttachment))
                _holsterAttachment.Visible = false;
            return;
        }

        var identity = FailedIdentity(weaponKey, modKeys);
        if (_holsteredWeapon is null || !GodotObject.IsInstanceValid(_holsteredWeapon)
            || !string.Equals(_holsteredKey, identity, StringComparison.Ordinal)
            || _holsteredSlot != slot)
        {
            FreeHolsteredWeapon();
            var attach = EnsureHolsterAttachment(slot);
            if (attach is null) return;
            var node = BuildWeaponNode(weaponKey!, modKeys);
            if (node is null) return;
            DisableCollision(node);
            ApplyHolsterTransform(node, slot, cfg);
            attach.AddChild(node);
            _holsteredWeapon = node;
            _holsteredKey = identity;
            _holsteredSlot = slot;
        }

        if (_holsterAttachment is not null && GodotObject.IsInstanceValid(_holsterAttachment))
            _holsterAttachment.Visible = true;
    }

    private BoneAttachment3D? EnsureHolsterAttachment(HolsteredWeaponSlot slot)
    {
        var skeleton = _skeleton!;
        int boneIdx = slot switch
        {
            HolsteredWeaponSlot.HipRight or HolsteredWeaponSlot.HipLeft =>
                SkeletonBoneLookup.FindBoneIgnoreCase(skeleton, "Pelvis", "COM", "Spine1"),
            _ => SkeletonBoneLookup.FindBoneIgnoreCase(skeleton, "SPINE2", "Spine2", "Chest", "Spine1"),
        };
        if (boneIdx < 0) return null;
        var bone = skeleton.GetBoneName(boneIdx);

        if (_holsterAttachment is not null && GodotObject.IsInstanceValid(_holsterAttachment))
        {
            _holsterAttachment.BoneName = bone;
            return _holsterAttachment;
        }

        _holsterAttachment = new BoneAttachment3D { Name = HolsteredAttachmentName, BoneName = bone, Visible = false };
        skeleton.AddChild(_holsterAttachment);
        return _holsterAttachment;
    }

    private static void ApplyHolsterTransform(Node3D node, HolsteredWeaponSlot slot, HolsteredWeaponConfig cfg)
    {
        var baseOffset = slot switch
        {
            HolsteredWeaponSlot.HipRight => new Vector3(0.16f, -0.04f, 0.02f),
            HolsteredWeaponSlot.HipLeft => new Vector3(-0.16f, -0.04f, 0.02f),
            HolsteredWeaponSlot.BackHeavy => new Vector3(0.0f, 0.14f, -0.18f),
            HolsteredWeaponSlot.BackMelee => new Vector3(0.04f, 0.12f, -0.14f),
            _ => new Vector3(0.06f, 0.10f, -0.14f),
        };
        var baseRotDeg = slot switch
        {
            HolsteredWeaponSlot.HipRight or HolsteredWeaponSlot.HipLeft => new Vector3(-75f, 0f, 0f),
            _ => new Vector3(0f, 90f, -35f),
        };
        node.Position = baseOffset + new Vector3((float)cfg.OffsetX, (float)cfg.OffsetY, (float)cfg.OffsetZ);
        node.RotationDegrees = baseRotDeg;
        var s = (float)Math.Clamp(cfg.Scale, 0.25, 3.0);
        node.Scale = new Vector3(s, s, s);
    }

    private static void DisableCollision(Node node)
    {
        switch (node)
        {
            case CollisionObject3D body:
                body.CollisionLayer = 0;
                body.CollisionMask = 0;
                body.ProcessMode = Node.ProcessModeEnum.Disabled;
                if (body is RigidBody3D rigid) rigid.Freeze = true;
                break;
            case CollisionShape3D shape:
                shape.SetDeferred(CollisionShape3D.PropertyName.Disabled, true);
                break;
        }
        foreach (var child in node.GetChildren()) DisableCollision(child);
    }
}

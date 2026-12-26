using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Lockpick;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenCommonwealth.UI.PipBoy;

internal sealed partial class PipBoyItemPreview3D : SubViewportContainer
{
    private const ulong RetryCooldownMsec = 2000UL;

    private sealed record FallbackResult(int RequestId, string ItemId, int Session, LockpickModelRig? Rig);

    private readonly SubViewport _viewport;
    private readonly Camera3D _camera;
    private readonly Node3D _pivot;
    private readonly StandardMaterial3D _material;
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private Node3D? _currentModel;
    private LockpickModelRig? _currentRig;
    private string? _loadedItemId;
    private int _loadedSession = int.MinValue;
    private string? _failedItemId;
    private int _failedSession = int.MinValue;
    private ulong _failedRetryAfterMsec;
    private double _yaw;
    private bool _wantVisible;
    private int _pendingRequestId;
    private CancellationTokenSource? _pendingCts;
    private Task<FallbackResult?>? _pendingTask;

    public PipBoyItemPreview3D()
    {
        Name = "ItemPreview3D";
        Stretch = true;
        MouseFilter = MouseFilterEnum.Ignore;
        Visible = false;

        var (tr, tg, tb) = PipBoyItemPreviewLogic.TintColor(PipboyPrefs.Load());
        var tint = new Color((float)tr, (float)tg, (float)tb);
        _material = new StandardMaterial3D
        {
            AlbedoColor = tint,
            EmissionEnabled = true,
            Emission = tint.Darkened(0.65f),
            Roughness = 0.65f,
            Metallic = 0.15f,
        };

        _viewport = new SubViewport
        {
            Name = "Viewport",
            TransparentBg = true,
            OwnWorld3D = true,
            HandleInputLocally = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        GameSettings.BindSubViewportAntiAliasing(_viewport);
        AddChild(_viewport);

        var world = new Node3D { Name = "World" };
        _viewport.AddChild(world);

        var env = new Godot.Environment
        {
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = tint,
            AmbientLightEnergy = 0.45f,
        };
        world.AddChild(new WorldEnvironment { Name = "Env", Environment = env });

        _camera = new Camera3D
        {
            Name = "Camera",
            Fov = (float)PipBoyItemPreviewLogic.FovDegrees,
            Current = true,
        };
        world.AddChild(_camera);

        world.AddChild(new DirectionalLight3D
        {
            Name = "KeyLight",
            LightColor = tint,
            LightEnergy = 1.4f,
            RotationDegrees = new Vector3(-28f, 35f, 0f),
        });
        world.AddChild(new DirectionalLight3D
        {
            Name = "RimLight",
            LightColor = tint,
            LightEnergy = 0.65f,
            RotationDegrees = new Vector3(18f, -145f, 0f),
        });

        _pivot = new Node3D { Name = "Pivot" };
        world.AddChild(_pivot);
        SetProcess(false);
    }

    public void Sync(bool show, string? itemId, Rect2 rect)
    {
        try
        {
            SyncCore(show, itemId, rect);
        }
        catch (Exception ex)
        {
            HandlePreviewError(itemId, ex);
        }
    }

    public void Reset()
    {
        _wantVisible = false;
        AbandonPending();
        PausePreview();
        ClearModel();
        _loadedItemId = null;
        _loadedSession = int.MinValue;
        _failedItemId = null;
        _failedSession = int.MinValue;
        _failedRetryAfterMsec = 0;
    }

    private void SyncCore(bool show, string? itemId, Rect2 rect)
    {
        if (rect.Size.X > 0f && rect.Size.Y > 0f)
        {
            Position = rect.Position;
            Size = rect.Size;
        }
        PollPending();
        if (!show || string.IsNullOrWhiteSpace(itemId))
        {
            _wantVisible = false;
            AbandonPending();
            PausePreview();
            return;
        }
        _wantVisible = true;
        var session = PlayRecordAccess.RecordSessionId;
        var sameLoaded = string.Equals(_loadedItemId, itemId, StringComparison.Ordinal) && _loadedSession == session;
        var coolingDown = string.Equals(_failedItemId, itemId, StringComparison.Ordinal)
            && _failedSession == session
            && Time.GetTicksMsec() < _failedRetryAfterMsec;
        if (!sameLoaded && !coolingDown)
            LoadItem(itemId, session);
        ApplyVisibility();
    }

    public override void _Process(double delta)
    {
        if (_pendingTask is not null)
        {
            PollPending();
            ApplyVisibility();
        }
        if (!Visible || _currentModel is null)
            return;
        _yaw = PipBoyItemPreviewLogic.AdvanceYaw(_yaw, delta, true);
        _pivot.Rotation = new Vector3(Mathf.DegToRad((float)PipBoyItemPreviewLogic.TiltDegrees), (float)_yaw, 0f);
    }

    public override void _ExitTree()
    {
        Reset();
        base._ExitTree();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPredelete)
        {
            AbandonPending();
            _currentRig?.Dispose();
            _currentRig = null;
        }
        base._Notification(what);
    }

    private void ApplyVisibility()
    {
        if (_wantVisible && _currentModel is not null)
        {
            Visible = true;
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
            SetProcess(true);
            return;
        }
        Visible = false;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        SetProcess(_wantVisible && _pendingTask is not null);
    }

    private void PausePreview()
    {
        Visible = false;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        SetProcess(false);
    }

    private void HandlePreviewError(string? itemId, Exception ex)
    {
        _wantVisible = false;
        AbandonPending();
        ClearModel();
        PausePreview();
        if (!string.IsNullOrWhiteSpace(itemId))
            RecordFailure(itemId, PlayRecordAccess.RecordSessionId, $"preview failed: {ex.Message}");
        else
            WarnOnce("(none)", $"preview failed: {ex.Message}");
    }

    private void LoadItem(string itemId, int session)
    {
        AbandonPending();
        ClearModel();
        _yaw = 0;

        if (!PlayRecordAccess.HasRecords)
        {
            _loadedItemId = null;
            _loadedSession = int.MinValue;
            return;
        }

        var modelPath = PlayRecordAccess.ReadPrimaryModelPath(
            itemId,
            ex => WarnOnce(itemId, $"record read failed: {ex.Message}"));
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            RecordFailure(itemId, session, "preview model unavailable");
            return;
        }

        using var baked = BuiltObjectSpawner.SceneForModel(modelPath);
        if (baked is not null && BuiltObjectSpawner.InstantiateBuilt(baked) is { } built)
        {
            MountModel(itemId, session, built, rig: null);
            return;
        }

        var nifPath = PipBoyItemPreviewLogic.NormalizeModelPath(modelPath);
        if (nifPath is null)
        {
            RecordFailure(itemId, session, "preview model unavailable");
            return;
        }

        _loadedItemId = itemId;
        _loadedSession = session;
        StartPendingFallback(itemId, session, nifPath);
    }

    private void StartPendingFallback(string itemId, int session, string nifPath)
    {
        var requestId = ++_pendingRequestId;
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var token = cts.Token;
        _pendingTask = Task.Run(() => PrepareFallbackOffThread(requestId, itemId, session, nifPath, token));
    }

    private static FallbackResult? PrepareFallbackOffThread(int requestId, string itemId, int session, string nifPath, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested || PlayRecordAccess.RecordSessionId != session)
                return null;
            var rig = LockpickModelRig.LoadRig(nifPath, "PreviewItem");
            if (rig is null)
                return new FallbackResult(requestId, itemId, session, null);
            if (ct.IsCancellationRequested || PlayRecordAccess.RecordSessionId != session)
            {
                rig.Discard();
                return null;
            }
            return new FallbackResult(requestId, itemId, session, rig);
        }
        catch (Exception ex)
        {
            GD.PushWarning($"[PipBoyPreview] {itemId}: background model conversion failed: {ex.Message}");
            return new FallbackResult(requestId, itemId, session, null);
        }
    }

    private void PollPending()
    {
        if (_pendingTask is not { IsCompleted: true } task)
            return;
        _pendingTask = null;
        _pendingCts?.Dispose();
        _pendingCts = null;
        if (task.IsFaulted)
            _ = task.Exception;
        if (!task.IsCompletedSuccessfully || task.Result is not { } result)
        {
            if (_currentModel is null)
            {
                _loadedItemId = null;
                _loadedSession = int.MinValue;
            }
            return;
        }
        if (result.RequestId != _pendingRequestId || result.Session != PlayRecordAccess.RecordSessionId || !IsInsideTree())
        {
            result.Rig?.Discard();
            return;
        }
        if (result.Rig is null)
        {
            RecordFailure(result.ItemId, result.Session, "preview model unavailable");
            return;
        }
        MountModel(result.ItemId, result.Session, result.Rig.Root, result.Rig);
    }

    private void AbandonPending()
    {
        _pendingRequestId++;
        var cts = _pendingCts;
        _pendingCts = null;
        var pending = _pendingTask;
        _pendingTask = null;
        if (pending is not null && _currentModel is null)
        {
            _loadedItemId = null;
            _loadedSession = int.MinValue;
        }
        cts?.Cancel();
        if (pending is null)
        {
            cts?.Dispose();
            return;
        }
        _ = pending.ContinueWith(completed =>
        {
            cts?.Dispose();
            if (completed.IsFaulted)
                _ = completed.Exception;
            else if (completed.IsCompletedSuccessfully && completed.Result?.Rig is { } rig)
                Callable.From(rig.Discard).CallDeferred();
        }, TaskScheduler.Default);
    }

    private void MountModel(string itemId, int session, Node3D node, LockpickModelRig? rig)
    {
        ClearModel();
        _currentModel = node;
        _currentRig = rig;
        _pivot.AddChild(node);
        ApplyMaterial(node);

        if (!TryComputeBounds(node, out var bounds))
        {
            ClearModel();
            RecordFailure(itemId, session, "preview model has unusable bounds");
            return;
        }
        var box = new PreviewBox(
            new PreviewPoint(bounds.Position.X, bounds.Position.Y, bounds.Position.Z),
            new PreviewPoint(bounds.End.X, bounds.End.Y, bounds.End.Z));
        if (PipBoyItemPreviewLogic.FrameBounds(box) is not { } f)
        {
            ClearModel();
            RecordFailure(itemId, session, "preview model has unusable bounds");
            return;
        }

        _loadedItemId = itemId;
        _loadedSession = session;
        _failedItemId = null;
        _failedSession = int.MinValue;
        _failedRetryAfterMsec = 0;
        node.Position = new Vector3(-(float)f.CenterX, -(float)f.CenterY, -(float)f.CenterZ);
        _pivot.Rotation = new Vector3(Mathf.DegToRad((float)PipBoyItemPreviewLogic.TiltDegrees), 0f, 0f);
        _camera.Near = (float)f.Near;
        _camera.Far = (float)f.Far;
        _camera.Transform = new Transform3D(Basis.Identity, new Vector3(0f, 0f, (float)f.Distance));
    }

    private void RecordFailure(string itemId, int session, string message)
    {
        _loadedItemId = null;
        _loadedSession = int.MinValue;
        _failedItemId = itemId;
        _failedSession = session;
        _failedRetryAfterMsec = Time.GetTicksMsec() + RetryCooldownMsec;
        WarnOnce(itemId, message);
    }

    private void WarnOnce(string itemId, string message)
    {
        if (_warned.Add(itemId))
            GD.PushWarning($"[PipBoyPreview] {itemId}: {message}");
    }

    private void ApplyMaterial(Node node)
    {
        if (node is MeshInstance3D mesh)
            mesh.MaterialOverride = _material;
        foreach (var child in node.GetChildren())
            ApplyMaterial(child);
    }

    private static bool TryComputeBounds(Node3D root, out Aabb bounds)
    {
        bounds = default;
        var found = false;
        AccumulateBounds(root, Transform3D.Identity, ref bounds, ref found);
        return found;
    }

    private static void AccumulateBounds(Node node, Transform3D toRoot, ref Aabb bounds, ref bool found)
    {
        var current = node is Node3D spatial ? toRoot * spatial.Transform : toRoot;
        if (node is MeshInstance3D { Mesh: not null } mesh)
        {
            var local = current * mesh.GetAabb();
            bounds = found ? bounds.Merge(local) : local;
            found = true;
        }
        foreach (var child in node.GetChildren())
            AccumulateBounds(child, current, ref bounds, ref found);
    }

    private void ClearModel()
    {
        if (_currentModel is not null)
        {
            if (GodotObject.IsInstanceValid(_currentModel))
            {
                _currentModel.GetParent()?.RemoveChild(_currentModel);
                _currentModel.QueueFree();
            }
            _currentModel = null;
        }
        _currentRig?.Dispose();
        _currentRig = null;
    }
}

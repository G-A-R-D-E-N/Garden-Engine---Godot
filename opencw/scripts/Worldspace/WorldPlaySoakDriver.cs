using System;
using System.IO;
using Godot;
using OpenCommonwealth.Services.Physics;
using OpenCommonwealth.Services.Worldspace;

namespace OpenCommonwealth;

public sealed partial class WorldPlaySoakDriver : Node
{
    internal const string DriverNodeName = "WorldPlaySoakDriver";
    private const float GroundProbeRise = 80.0f;
    private const float GroundProbeDrop = 160.0f;
    private const float FallThresholdDrop = 2000.0f;
    public const double DefaultMaxSettleSeconds = 120.0;
    public const double SettleHeartbeatIntervalSeconds = 15.0;

    private readonly SoakConfig _config;
    private readonly Node3D _player;
    private readonly WorldspaceStreamer _streamer;
    private readonly float _spawnY;
    private readonly SoakRoute _route;
    private readonly SoakCollector _collector;
    private bool _settled;
    private double _settleElapsedSeconds;
    private double _nextSettleHeartbeatSeconds = SettleHeartbeatIntervalSeconds;
    private bool _placedInitial;
    private bool _finished;

    internal WorldPlaySoakDriver(SoakConfig config, Node3D player, WorldspaceStreamer streamer, Vector3 placedOrigin)
    {
        Name = DriverNodeName;
        _config = config;
        _player = player;
        _streamer = streamer;
        _spawnY = (float)placedOrigin.Y;
        _route = new SoakRoute((float)placedOrigin.X, (float)placedOrigin.Z, config.RouteRadiusMeters);
        _collector = new SoakCollector(config.Budget);
    }

    public override void _EnterTree()
    {
        base._EnterTree();
        NpcBakeQueue.DeferUnbakedDuringSoak = true;
        SetProcess(!_finished);
    }

    public override void _ExitTree()
    {
        NpcBakeQueue.DeferUnbakedDuringSoak = false;
        SetProcess(false);
        base._ExitTree();
    }

    public static bool IsReadyToMeasure(bool streamingSettled, double settleElapsedSeconds, double maxSettleSeconds = DefaultMaxSettleSeconds) =>
        streamingSettled || settleElapsedSeconds >= maxSettleSeconds;

    public static bool ShouldEmitSettleHeartbeat(double settleElapsedSeconds, double nextHeartbeatSeconds) =>
        settleElapsedSeconds >= nextHeartbeatSeconds;

    public override void _Process(double delta)
    {
        if (_finished) return;
        if (!GodotObject.IsInstanceValid(_player) || !_player.IsInsideTree() || !GodotObject.IsInstanceValid(_streamer))
        {
            Finish("player_left_tree");
            return;
        }
        double stepSec = double.IsFinite(delta) && delta > 0.0 ? delta : 0.0;
        if (!_settled)
        {
            _settleElapsedSeconds += stepSec;
            if (!IsReadyToMeasure(_streamer.IsStreamingSettled, _settleElapsedSeconds))
            {
                if (ShouldEmitSettleHeartbeat(_settleElapsedSeconds, _nextSettleHeartbeatSeconds))
                {
                    _nextSettleHeartbeatSeconds = _settleElapsedSeconds + SettleHeartbeatIntervalSeconds;
                    GD.Print($"[WorldPlay] SOAK settling (resident={_streamer.ResidentCount}, elapsed={_settleElapsedSeconds:F1}s)...");
                }
                return;
            }
            _settled = true;
            _streamer.LoadingMode = false;
            GD.Print($"[WorldPlay] SOAK streaming settled (resident={_streamer.ResidentCount}, waited={_settleElapsedSeconds:F1}s); starting warmup.");
        }
        double frameMs = stepSec * 1000.0;

        var pose = _route.Advance((float)(stepSec * _config.WalkSpeedMetersPerSecond));
        var nextPos = ResolveGroundedPosition(pose.X, pose.Z, (float)_player.GlobalPosition.Y);
        if (!_placedInitial)
        {
            PlayHost.TeleportPlayer(_player, nextPos, pose.YawRadians);
            _placedInitial = true;
        }
        else
        {
            _player.GlobalPosition = nextPos;
            _player.Rotation = new Vector3(0f, pose.YawRadians, 0f);
        }

        bool fell = (float)_player.GlobalPosition.Y < _spawnY - FallThresholdDrop;
        var grid = WorldGrid.ToGrid(_player.GlobalPosition);
        _collector.Record(new SoakSample(
            frameMs,
            GC.GetTotalMemory(forceFullCollection: false),
            _streamer.ResidentCount,
            _streamer.FailedCellLoads.Count,
            grid.X,
            grid.Y,
            fell));

        if (_collector.MeasuredElapsedSeconds >= _config.DurationSeconds)
            Finish();
    }

    private Vector3 ResolveGroundedPosition(float x, float z, float fallbackY)
    {
        if (_player.GetWorld3D()?.DirectSpaceState is not { } space)
            return new Vector3(x, fallbackY, z);

        var from = new Vector3(x, fallbackY + GroundProbeRise, z);
        var to = new Vector3(x, fallbackY - GroundProbeDrop, z);
        using var query = PhysicsRayQueryParameters3D.Create(from, to, PhysicsLayers.PlayerMask);
        if (_player is CollisionObject3D body && GodotObject.IsInstanceValid(body))
            query.Exclude = [body.GetRid()];
        using var hit = space.IntersectRay(query);
        if (hit.Count > 0)
        {
            using var pos = hit["position"];
            return pos.AsVector3() + Vector3.Up * 0.1f;
        }
        return new Vector3(x, fallbackY, z);
    }

    private void Finish(string? abortReason = null)
    {
        _finished = true;
        NpcBakeQueue.DeferUnbakedDuringSoak = false;
        SetProcess(false);
        var verdict = _collector.Evaluate(abortReason);
        GD.Print(verdict.FormatSummaryLine());
        if (!string.IsNullOrWhiteSpace(_config.ReportPath))
            WriteReport(_config.ReportPath, verdict);
        GetTree()?.Quit(verdict.Passed ? 0 : 1);
    }

    private static void WriteReport(string path, SoakVerdict verdict)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, verdict.Report.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning($"[WorldPlay] SOAK could not write report '{path}': {ex.Message}");
        }
    }
}

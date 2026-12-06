using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System;
using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Audio;
using OpenCommonwealth.Services.Ba2;
using OpenCommonwealth.Services.Combat;
using OpenCommonwealth.Services.Dialogue;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Navigation;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using OpenCommonwealth.Services.Ui.Dialogs;
using OpenCommonwealth.Services.Ui.Records;
using OpenCommonwealth.Services.Ui.Trade;
using OpenCommonwealth.Services.Ui.Workshop;
using OpenCommonwealth.Services;
using Radicle.Interop;
using EffectOutcome = OpenCommonwealth.Services.Dialogue.EffectOutcome;
using RadicleKey = Radicle.Interop.FormKey;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth;

public partial class PerceptionFootsteps : Node
{
    public const string NodeName = "PerceptionFootsteps";
    public const float StrideMetres = 1.6f;
    public const float SneakSpeed = 1.5f;
    public const float RunSpeed = 5f;
    public const float MaxFrameDistance = 4f;

    private Vector3? _last;
    private float _stride;

    public string? SourceRefKey { get; set; }

    public static PerceptionFootsteps Attach(Node3D mover, string? sourceRefKey)
    {
        if (mover.GetNodeOrNull<PerceptionFootsteps>(NodeName) is { } existing) return existing;
        var steps = new PerceptionFootsteps { Name = NodeName, SourceRefKey = sourceRefKey };
        mover.AddChild(steps);
        return steps;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (GetParent() is Node3D mover) Step(mover.GlobalPosition, delta);
    }

    public bool Step(Vector3 position, double delta)
    {
        var previous = _last;
        _last = position;
        if (previous is not { } from || delta <= 0) return false;
        float moved = (float)new Vector2(position.X - from.X, position.Z - from.Z).Length();
        if (moved > MaxFrameDistance)
        {
            _stride = 0;
            return false;
        }
        _stride += moved;
        if (_stride < StrideMetres) return false;
        _stride = 0;
        float speed = moved / (float)delta;
        float loudness = speed <= SneakSpeed ? PerceptionBus.SneakFootstepLoudness : speed >= RunSpeed ? PerceptionBus.RunFootstepLoudness : PerceptionBus.FootstepLoudness;
        PerceptionBus.EmitNoise(new NoiseEvent(position, loudness, NoiseKind.Footstep, SourceRefKey));
        return true;
    }
}

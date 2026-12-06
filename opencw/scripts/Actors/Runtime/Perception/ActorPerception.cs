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

public partial class ActorPerception : Node
{
    public const string NodeName = "ActorPerception";

    public PerceptionProfile Profile = PerceptionProfile.Humanoid;

    private double _sightElapsed;
    private bool _remembered;
    private double _rememberedAt;
    private Vector3 _rememberedPosition;
    private string? _rememberedSubject;

    public ActorIdentity Observer { get; private set; } = null!;
    public ActorCombat Combat { get; private set; } = null!;
    public double Clock { get; private set; }
    public float Awareness { get; private set; }
    public bool Seeing { get; private set; }
    public PerceptionSense? LastSense { get; private set; }
    public bool IsAlert => Awareness >= PerceptionMath.AlertThreshold;
    public bool HasMemory => _remembered && Clock - _rememberedAt <= Profile.MemorySeconds;
    public Vector3? LastKnownPosition => HasMemory ? _rememberedPosition : null;
    public string? LastKnownSubject => HasMemory ? _rememberedSubject : null;

    public static ActorPerception Attach(Node3D puppet, ActorIdentity observer, ActorCombat combat)
    {
        if (puppet.GetNodeOrNull<ActorPerception>(NodeName) is { } existing) return existing;
        var perception = new ActorPerception { Name = NodeName, Observer = observer, Combat = combat };
        perception._sightElapsed = PerceptionMath.SightInterval * (NpcPuppetMeta.SeedFor(observer.RefKey) % 1000) / 1000.0;
        puppet.AddChild(perception);
        return perception;
    }

    public override void _EnterTree() => PerceptionBus.Noise += OnNoise;

    public override void _ExitTree() => PerceptionBus.Noise -= OnNoise;

    public override void _PhysicsProcess(double delta) => Step(delta);

    public void Forget()
    {
        _remembered = false;
        Awareness = 0f;
        Seeing = false;
        LastSense = null;
    }

    public void Step(double delta)
    {
        Clock += delta;
        Awareness = Mathf.Max(0f, Awareness - PerceptionMath.AwarenessDecayPerSecond * (float)delta);
        if (!ActorDetection.IsActive(Combat, Observer.Node))
        {
            Forget();
            return;
        }
        _sightElapsed += delta;
        if (_sightElapsed < PerceptionMath.SightInterval * PerceptionMath.IntervalScale(NpcCrowdBudget.TierOf(Observer.Node))) return;
        _sightElapsed = 0;
        SenseSight();
    }

    private void SenseSight()
    {
        var self = Observer.Node;
        var player = ActorRegistry.Player;
        bool seen = false;
        if (player is not null && player != Observer && GodotObject.IsInstanceValid(player.Node) && player.Node.IsInsideTree() && !ActorDetection.IsDead(player))
        {
            Vector3 eye = self.GlobalPosition + Vector3.Up * PerceptionMath.EyeHeight;
            Vector3 aim = player.Node.GlobalPosition + Vector3.Up * PerceptionMath.TargetHeight;
            seen = PerceptionMath.InSight(eye, -self.GlobalBasis.Z, aim, Profile) && ActorDetection.CanSee(self, eye, aim, player.Node);
            if (seen)
            {
                Awareness = 1f;
                Remember(player.Node.GlobalPosition, player.RefKey, PerceptionSense.Sight);
                if (!Seeing) PerceptionBus.Report(new PerceptionEvent(Observer.RefKey, PerceptionSense.Sight, player.Node.GlobalPosition, player.RefKey, null));
            }
        }
        Seeing = seen;
    }

    private void OnNoise(NoiseEvent noise)
    {
        if (noise.SourceRefKey == Observer.RefKey || !ActorDetection.IsActive(Combat, Observer.Node)) return;
        if (NpcCrowdBudget.TierOf(Observer.Node) == CrowdTier.Hidden) return;
        float level = PerceptionMath.HeardLevel((float)Observer.Node.GlobalPosition.DistanceTo(noise.Position), noise.Loudness * Profile.HearingScale);
        if (level <= 0f) return;
        Awareness = Mathf.Min(1f, Awareness + level * PerceptionMath.HearingAwarenessGain);
        if (!Seeing) Remember(noise.Position, noise.SourceRefKey, PerceptionSense.Hearing);
        PerceptionBus.Report(new PerceptionEvent(Observer.RefKey, PerceptionSense.Hearing, noise.Position, noise.SourceRefKey, noise.Kind));
    }

    private void Remember(Vector3 position, string? subject, PerceptionSense sense)
    {
        _remembered = true;
        _rememberedAt = Clock;
        _rememberedPosition = position;
        _rememberedSubject = subject;
        LastSense = sense;
    }
}

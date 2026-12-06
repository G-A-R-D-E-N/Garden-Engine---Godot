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

public partial class FurniturePlayback : Node
{
    public const string NodeName = "FurniturePlayback";
    public const string PlayerName = "FurniturePlayer";
    private const string IdlePlayerName = "IdlePlayer";

    private readonly FurnitureSequence _sequence = new();
    private AnimationPlayer _player = null!;
    private AnimationLibrary _library = null!;
    private bool _active;

    public FurnitureState State => _sequence.State;

    // Invariant: the player is a direct child of the puppet, because clip track paths resolve from the player's parent.
    public static FurniturePlayback Ensure(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<FurniturePlayback>(NodeName) is { } existing) return existing;
        var node = new FurniturePlayback { Name = NodeName };
        node._library = new AnimationLibrary();
        node._player = new AnimationPlayer { Name = PlayerName };
        node._player.AddAnimationLibrary("", node._library);
        node._player.AnimationFinished += node.OnFinished;
        puppet.AddChild(node);
        puppet.AddChild(node._player);
        return node;
    }

    public bool Begin(FurnitureClips clips)
    {
        if (_sequence.State != FurnitureState.None || !clips.Entries().All(e => NpcIdle.LoadClip(e.Entry) is not null)) return false;
        ActorIdlePlayback.Stop(GetParent<Node3D>());
        _sequence.Begin(clips);
        Show();
        return _sequence.State != FurnitureState.None;
    }

    public void RequestExit(bool quick)
    {
        _sequence.RequestExit(quick);
        Show();
    }

    public void Reset()
    {
        if (_sequence.State == FurnitureState.None) return;
        _sequence.RequestExit(true);
        _sequence.Finished();
        if (IsInsideTree()) Show();
    }

    private void OnFinished(StringName name)
    {
        if (_sequence.Current is not { } entry || name != ClipName(entry)) return;
        _sequence.Finished();
        Show();
    }

    private void Show()
    {
        Sync();
        if (_sequence.Current is not { } entry || NpcIdle.LoadClip(entry) is not { } clip)
        {
            _player.Stop();
            if (_sequence.State is FurnitureState.Entering or FurnitureState.Exiting)
            {
                _sequence.Finished();
                Show();
            }
            return;
        }
        string name = ClipName(entry);
        if (!_library.HasAnimation(name))
        {
            clip = NpcAnimationEvents.Wire(clip);
            clip.LoopMode = _sequence.Loop ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            _library.AddAnimation(name, clip);
        }
        _player.Play(name);
    }

    // Requires: the animation name has no '/', since AnimationPlayer reads it as library/animation.
    private static string ClipName(string entry) => "furniture_" + entry.Replace('/', '_');

    // Invariant: the locomotion tree and the idle player are switched only on a state transition, so a repeated call does not restart the idle clip.
    private void Sync()
    {
        bool active = _sequence.State != FurnitureState.None;
        if (active == _active) return;
        var puppet = GetParent<Node3D>();
        if (!NpcPuppetMeta.IsAlive(puppet)) return;
        _active = active;
        if (puppet.GetNodeOrNull<NpcLocomotion>(NpcLocomotion.NodeName) is { } locomotion) locomotion.Tree.Active = !active;
        if (puppet.GetNodeOrNull<AnimationPlayer>(IdlePlayerName) is { } idle)
        {
            if (active) idle.Pause();
            else idle.Play(NpcIdle.ClipName);
        }
    }
}

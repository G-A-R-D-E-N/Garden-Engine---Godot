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

public partial class NpcAnimationEvents : Node
{
    public const string NodeName = "AnimationEvents";
    public const string EventsMeta = "behavior_events";

    [Signal] public delegate void AnimationEventEventHandler(string eventName);

    public static NpcAnimationEvents Ensure(Node3D puppet)
    {
        if (puppet.GetNodeOrNull<NpcAnimationEvents>(NodeName) is { } existing) return existing;
        var node = new NpcAnimationEvents { Name = NodeName };
        puppet.AddChild(node);
        return node;
    }

    // Constraint: the track path is relative to the mixer root, so mixers must be direct children of the puppet.
    public static Animation Wire(Animation clip)
    {
        if (!clip.HasMeta(EventsMeta)) return clip;
        var wired = (Animation)clip.Duplicate();
        int track = wired.AddTrack(Animation.TrackType.Method);
        wired.TrackSetPath(track, NodeName);
        foreach (var item in clip.GetMeta(EventsMeta).AsGodotArray())
        {
            var annotation = item.AsGodotDictionary();
            wired.TrackInsertKey(track, annotation["time"].AsDouble(), new Godot.Collections.Dictionary
            {
                ["method"] = nameof(Raise),
                ["args"] = new Godot.Collections.Array { annotation["name"] },
            });
        }
        return wired;
    }

    public void Raise(string eventName)
    {
        EmitSignal(SignalName.AnimationEvent, eventName);
        if (GetParent() is not { } puppet || !PapyrusRuntime.TryOwner(puppet, out var owner) || PapyrusRuntime.Find(this) is not { } runtime) return;
        runtime.AnimationEvents.Dispatch(owner.Discriminator, eventName);
    }
}

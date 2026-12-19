using System;
using Godot;
using OpenCommonwealth.Services;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Ui.Looks;

namespace OpenCommonwealth;

public partial class NpcAnimationEvents : Node
{
    public const string NodeName = "AnimationEvents";
    public const string EventsMeta = "behavior_events";

    [Signal] public delegate void AnimationEventEventHandler(string eventName);

    public event Action<string>? ClipEvent;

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
        if (!GodotObject.IsInstanceValid(clip) || !clip.HasMeta(EventsMeta)) return clip;
        var wired = (Animation)clip.Duplicate();
        int track = wired.AddTrack(Animation.TrackType.Method);
        wired.TrackSetPath(track, NodeName);
        using var eventsMeta = clip.GetMeta(EventsMeta);
        using var events = eventsMeta.AsGodotArray();
        for (int i = 0; i < events.Count; i++)
        {
            using var item = events[i];
            using var annotation = item.AsGodotDictionary();
            using var timeVar = annotation["time"];
            using var nameVar = annotation["name"];
            string eventName = nameVar.AsString();
            wired.TrackInsertKey(track, timeVar.AsDouble(), new Godot.Collections.Dictionary
            {
                ["method"] = nameof(RaiseFromClip),
                ["args"] = new Godot.Collections.Array { eventName },
            });
        }
        return wired;
    }

    public bool RaiseAll(Animation clip)
    {
        if (!GodotObject.IsInstanceValid(clip) || !clip.HasMeta(EventsMeta)) return false;
        using var eventsMeta = clip.GetMeta(EventsMeta);
        using var events = eventsMeta.AsGodotArray();
        for (int i = 0; i < events.Count; i++)
        {
            using var item = events[i];
            using var annotation = item.AsGodotDictionary();
            using var nameVar = annotation["name"];
            Raise(nameVar.AsString());
        }
        return true;
    }

    public void RaiseFromClip(string eventName)
    {
        ClipEvent?.Invoke(eventName);
        Raise(eventName);
    }

    public void Raise(string eventName)
    {
        EmitSignal(SignalName.AnimationEvent, eventName);
        if (GetParent() is not { } puppet || ScriptRuntimeAccess.Of(this) is not { } runtime) return;
        if (ScriptRuntimeAccess.OwnerOf is { } readOwner && readOwner(puppet, out var owner))
        {
            runtime.AnimationEvents.Dispatch(owner.Discriminator, eventName);
            return;
        }
        if (puppet.GetParent()?.GetParent() is IPlayerBody)
            runtime.AnimationEvents.Dispatch(PlayerIdentity.PlayerRefKey, eventName);
    }
}

using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public partial class SpatialAudioHost : Node
{
    public const string NodeName = VoiceOcclusion.NodeName;

    public static VoiceOcclusion? Attach(AudioStreamPlayer3D voice, float lift = 0f) =>
        Attach(voice, lift, OcclusionProfile.Default, AudioRayPriority.Tier2Standard);

    public static VoiceOcclusion? Attach(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile) =>
        Attach(voice, lift, profile, AudioRayPriority.Tier2Standard);

    public static VoiceOcclusion? Attach(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile, AudioRayPriority priority)
    {
        if (!GodotObject.IsInstanceValid(voice)) return null;
        if (voice.GetNodeOrNull<VoiceOcclusion>(NodeName) is not null)
        {
            VoiceOcclusion.RetireDirect(voice);
        }
        if (RayTracedAudioEngine.Shared.Register(voice, lift, profile, priority))
            return null;
        return VoiceOcclusion.AttachDirect(voice, lift, profile);
    }
}

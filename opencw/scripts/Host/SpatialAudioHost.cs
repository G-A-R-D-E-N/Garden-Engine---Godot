using Godot;
using OpenCommonwealth.Services.Audio;

namespace OpenCommonwealth;

public partial class SpatialAudioHost : Node
{
    public const string NodeName = VoiceOcclusion.NodeName;

    public static VoiceOcclusion? Attach(AudioStreamPlayer3D voice, float lift = 0f) => Attach(voice, lift, OcclusionProfile.Default);

    public static VoiceOcclusion? Attach(AudioStreamPlayer3D voice, float lift, OcclusionProfile profile)
    {
        if (!GodotObject.IsInstanceValid(voice)) return null;
        VoiceOcclusion.AttachDirect(voice, lift, profile);
        return voice.GetNodeOrNull<VoiceOcclusion>(NodeName);
    }
}

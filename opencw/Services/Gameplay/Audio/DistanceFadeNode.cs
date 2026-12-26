using Godot;

namespace OpenCommonwealth.Services.Audio;

public partial class DistanceFadeNode : Node
{
    private const float SilentDb = -80f;

    private DistanceFade _fade;
    private float _maxDb;

    public static void Apply(AudioStreamPlayer3D voice, OutputModel? model)
    {
        if (model is null) return;
        voice.AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.Disabled;
        voice.MaxDistance = 0f;
        if (!model.Positional) voice.PanningStrength = 0f;
        if (model.ReverbSend <= 0f && voice.Bus.ToString() == MixBuses.Effects) voice.Bus = MixBuses.Of(MixBuses.EffectsDry);
        if (model.Fade.IsNone) return;
        voice.AddChild(new DistanceFadeNode { Name = "DistanceFade", ProcessPhysicsPriority = -1, _fade = model.Fade, _maxDb = voice.MaxDb });
    }

    public override void _Ready() => Follow();

    public override void _PhysicsProcess(double delta) => Follow();

    private void Follow()
    {
        if (GetParent() is not AudioStreamPlayer3D voice || voice.GetViewport()?.GetCamera3D() is not { } listener) return;
        float meters = (float)voice.GlobalPosition.DistanceTo(listener.GlobalPosition);
        voice.MaxDistance = _fade.MaxDistanceFor(meters);
        voice.MaxDb = _fade.GainAt(meters) > 0f ? _maxDb : SilentDb;
    }
}

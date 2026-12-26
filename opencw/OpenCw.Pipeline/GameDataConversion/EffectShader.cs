namespace OpenCommonwealth.Services.Materials;

public static class EffectShader
{
    public const float VertexAlphaGamma = 2.2f;

    public static float VertexAlpha(float a) => MathF.Pow(Math.Clamp(a, 0f, 1f), VertexAlphaGamma);

    public static bool UsesVertexAlpha(Fo4MaterialDef def) => def.UseVertexAlpha || def.UseVertexColor;

    public static string Path(Fo4MaterialDef def)
        => "res://shaders/fo4_effect" + (def.EffectLightInfluence > 0f ? "_lit" : "") + Draw(def)
           + (def.TwoSided ? "" : "_cull") + ".gdshader";

    public static bool WritesDepth(Fo4MaterialDef def) => def.AlphaMode != Fo4AlphaMode.Blend && def.ZWrite && !def.Decal;

    public static bool Scissor(Fo4MaterialDef def) => WritesDepth(def) && def.AlphaMode == Fo4AlphaMode.Test;

    private static string Draw(Fo4MaterialDef def)
        => def.AlphaMode == Fo4AlphaMode.Blend ? (def.BlendOp == Fo4BlendOp.Add ? "_add" : "")
            : !WritesDepth(def) ? ""
            : Scissor(def) ? "_scissor" : "_opaque";
}

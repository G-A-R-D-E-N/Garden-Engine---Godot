using Godot;
using OpenCommonwealth.Lighting;
using OpenCommonwealth.Services.Hair.Strands.Groom;
using OpenCommonwealth.Services.Hair.Strands.Render;
using OpenCommonwealth.Services.Hair.Strands.Runtime;
using OpenCommonwealth.Services.Lighting;

namespace OpenCommonwealth;

internal enum HairBuildStage { Idle, Reading, Prepare, Fitting, Building, Uploading, Ready, Done }

internal sealed class HairPrefetch
{
    public int Users;
    public bool Settled;
    public Resource? Resource;
}

internal sealed record MeshSkin(MeshInstance3D Mesh, Transform3D[]? Mats, Transform3D MeshXf, Transform3D SkelXf);

internal sealed record SurfacePlan(int Surface, StrandBakeRow Row, ShaderMaterial Material)
{
    public Mesh? BaseMesh;
    public HairBake? Bake;
    public HairBakeSurface? BakeSurface;
    public bool Cap;
    public StrandFitOutput? Fit;
    public StrandPack? Pack;
    public StrandRibbonRenderer? Renderer;
    public string? Shell;

    public void FreeRenderer()
    {
        Renderer?.Free();
        Renderer = null;
    }

    public void Release()
    {
        FreeRenderer();
        Pack?.Release();
        Pack = null;
    }
}

internal sealed record MeshPlan(MeshInstance3D Mesh, List<SurfacePlan> Surfaces)
{
    public string MeshLabel = Mesh.Name.ToString();
    public bool CardVisible = Mesh.Visible;
    public bool Dead;
    public bool Hidden;
}

internal sealed class HairReadyTimings
{
    public required string Npc { get; init; }
    public required double ReadMs { get; init; }
    public required double FitMs { get; init; }
    public required double UploadMs { get; init; }
    public required double BuildMs { get; init; }
    public required double ShellMs { get; init; }
    public required double TexReadMs { get; init; }
}

internal static class NpcStrandHairSupport
{
    public static bool UpdatePlanSurfaces(MeshPlan plan, LightingQualitySettings s, Transform3D frame, (float ThinFraction, float WidthScale) lod, bool shown, bool shadows)
    {
        bool ready = true;
        uint layers = plan.Mesh.Layers;
        foreach (var sp in plan.Surfaces)
        {
            var r = sp.Renderer;
            if (r == null) continue;
            r.UpdateTransform(frame * sp.Bake!.Header.HeadFrame);
            r.SetVisible(shown);
            r.SetShadows(shadows);
            r.SetLayerMask(layers);
            r.SetBand(lod.ThinFraction, lod.WidthScale);
            r.SetFibre(s);
            ready &= r.GpuReady;
        }
        return ready;
    }

    public static void LogReadyTelemetry(IReadOnlyList<MeshPlan> plans, LightingQualitySettings s, HairReadyTimings t)
    {
        var live = plans.Where(p => !p.Dead).SelectMany(p => p.Surfaces).Where(sp => sp.Fit != null).ToList();
        long strands = live.Sum(sp => (long)sp.Fit!.Groom.StrandCount);
        double bytes = live.Sum(sp => (double)sp.Fit!.Groom.StrandCount * (sp.Fit.Groom.StrandPointCount * (2 * 16 + 32) + 16));
        string styles = string.Join(",", live.Select(sp => sp.Row.Style).Distinct(StringComparer.Ordinal));
        GD.Print(FormattableString.Invariant($"HAIR_STRAND_READY npc={t.Npc} style={styles} surfaces={live.Count} strands={strands} read_ms={t.ReadMs:F1} fit_ms={t.FitMs:F1} upload_ms={t.UploadMs:F1} build_ms={t.BuildMs:F1} shell_ms={t.ShellMs:F1} tex_read_ms={t.TexReadMs:F1} mb={bytes / (1024.0 * 1024.0):F1}"));
        float reach = (float)StrandRibbonRenderer.ShellReach(s);
        int nearSkin = live.Sum(sp => sp.Fit!.ShellGap?.Count(g => g < reach) ?? 0);
        string skipped = string.Join(",", live.Where(sp => sp.Shell is { } why && why != "ok").Select(sp => $"{sp.Row.Mesh}:{sp.Surface}:{sp.Shell}").DefaultIfEmpty("none"));
        GD.Print(FormattableString.Invariant($"HAIR_STRAND_SHELL npc={t.Npc} setting={(s.HairShell ? "on" : "off")} shells={live.Count(sp => sp.Shell == "ok")} surfaces={live.Count} tris={live.Sum(sp => sp.Renderer?.ShellTriangles ?? 0)} alpha_cut={s.HairShellAlphaCut:F2} depth_mm={s.HairShellDepthMm:F2} skin_gap={s.HairShellSkinGap:F2} darken={s.HairShellDarken:F2} near_skin={nearSkin} skipped={skipped} transmit={s.HairShellTransmit:F2} fibre={s.HairShellFibre:F2} snap={s.HairShellSnap:F2} snap_mm={live.Select(sp => sp.Fit!.ShellSnapMm).DefaultIfEmpty(0.0).Max():F1} snap_moved={live.Sum(sp => sp.Fit!.ShellSnapMoved)} strand_mm={s.HairShellStrandMm:F1} far={live.Sum(sp => sp.Renderer?.ShellFar ?? 0)} follow={(s.HairShellFollow ? "on" : "off")} following={live.Count(sp => sp.Shell == "ok" && sp.Renderer?.ShellFollows == true)}"));
    }

    public static string? UvReject(MeshPlan plan, SurfacePlan sp, Mesh baseMesh)
    {
        if (plan.Mesh.Mesh is not { } card) return null;
        var run = StrandBakeCache.CardUv(card, sp.Surface);
        string? fault = StrandBakeMatch.UvFault(run, StrandBakeCache.CardUv(baseMesh, sp.Row.Surface));
        if (fault == null || run == null) return fault;
        return StrandStyleGroups.UvSibling(sp.Row, run) is { } other ? fault + "_to_" + StrandFallback.Token(other) : fault;
    }

    public static void ShowCards(IEnumerable<MeshPlan> plans)
    {
        foreach (var plan in plans.Where(p => p.Hidden))
        {
            plan.Hidden = false;
            if (GodotObject.IsInstanceValid(plan.Mesh)) plan.Mesh.Visible = plan.CardVisible;
        }
    }
}

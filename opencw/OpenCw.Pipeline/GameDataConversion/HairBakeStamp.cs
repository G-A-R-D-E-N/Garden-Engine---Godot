using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OpenCommonwealth.Services.GameDataConversion;

public static class HairBakeStamp
{
    public const ushort Driver = 2;
    public const ushort ConverterVersion = 1;
    public const ushort StrandFormatVersion = 1;
    public const ushort ContainerVersion = 1;
    public const ushort CapVersion = 1;
    public const int SelectionRules = 1;
    public const int Budget = 49152;
    public const float Coverage = 1.5f;
    public const float GuideSpacing = 0.01f;
    public const float AlphaCut = 0.25f;
    public const float MinLength = 0.01f;
    public const float Lift = 0.0015f;
    public const float RootWidth = 0.0001f;
    public const float TipWidth = 0.000065f;
    public const float SnapMax = 0.015f;
    public const float SnapFade = 0.3f;
    public const float SnapLift = 0.0005f;
    public const int GuidePoints = 24;
    public const int StrandPoints = 24;
    public const int MaxGuides = 6;
    public const int Seed = 2287;
    public const int CapMaxStrands = 12000;
    public const double HeadLift = 0.06;
    public const double BindCell = 0.004;
    public const double BindReach = 0.03;
    public const double CapReachMm = 10;
    public const double CapRootReachMm = 30;
    public const double CapRadiusMm = 4;
    public const double CapLiftMm = 0.6;
    public const double CapUp = 0.5;
    public const double CapBindReachMm = 3;
    public const double MaxUnboundStrands = 0.001;
    public const double MinOnSkin = 0.6;
    public const double OnSkinMm = 3;
    public const double FrameP10Mm = 8;
    public const double MinFreeGb = 10;
    public const long MinStrands = 1;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static byte[]? _optsHash;

    public static byte[] OptsHash => _optsHash ??= SHA256.HashData(Encoding.UTF8.GetBytes(Canonical()));

    public static string Canonical()
    {
        var fields = new (string Name, object Value)[]
        {
            ("driver", Driver), ("converter", ConverterVersion), ("strand_format", StrandFormatVersion),
            ("container", ContainerVersion), ("coverage", Coverage), ("budget", Budget), ("guide_points", GuidePoints),
            ("strand_points", StrandPoints), ("guide_spacing", GuideSpacing), ("max_guides", MaxGuides), ("alpha_cut", AlphaCut),
            ("min_length", MinLength), ("lift", Lift), ("root_width", RootWidth), ("tip_width", TipWidth), ("snap_max", SnapMax),
            ("snap_fade", SnapFade), ("snap_lift", SnapLift), ("seed", Seed), ("head_lift", HeadLift),
            ("bind_reach", BindReach), ("bind_cell", BindCell),
            ("cap_version", CapVersion), ("cap_max_strands", CapMaxStrands), ("cap_reach_mm", CapReachMm),
            ("cap_root_reach_mm", CapRootReachMm), ("cap_radius_mm", CapRadiusMm), ("cap_lift_mm", CapLiftMm), ("cap_up", CapUp),
            ("cap_bind_reach_mm", CapBindReachMm),
            ("min_strands", MinStrands), ("max_unbound_strands", MaxUnboundStrands), ("frame_p10_mm", FrameP10Mm),
        };
        return string.Join("|", fields.Select(f => f.Name + "=" + Text(f.Value)));
    }

    public static string Stamp(string meshStamp, string meshFormat) =>
        meshStamp + $"hair bake {Hex(OptsHash, 8)}\nhair driver {Driver}\nhair selection {SelectionRules}\nmesh format {meshFormat}\n";

    public static string Hex(byte[] b, int n) => Convert.ToHexString(b, 0, Math.Min(n, b.Length)).ToLowerInvariant();

    private static string Text(object v) => v switch
    {
        float f => f.ToString("R", Inv),
        double d => d.ToString("R", Inv),
        bool b => b ? "on" : "off",
        IFormattable x => x.ToString(null, Inv),
        _ => v.ToString() ?? "",
    };
}

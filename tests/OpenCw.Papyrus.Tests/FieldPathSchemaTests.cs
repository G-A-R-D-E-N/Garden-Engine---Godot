namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Radicle.Interop;
using Xunit;

public class FieldPathSchemaTests
{
    private static readonly string[] PendingCombat =
    [
        "ARMO\\BallisticDamageResist", "ARMO\\DamageResist", "ARMO\\EnergyDamageResist", "ARMO\\EnergyResist", "ARMO\\PoisonDamageResist",
        "ARMO\\PoisonResist", "ARMO\\RadResist", "ARMO\\RadiationDamageResist", "EXPL\\PlacedObject", "IDLE\\Paired",
        "IDLE\\RelatedIdle", "MGEF\\ResistActorValue", "PROJ\\ArmDelay", "PROJ\\Explosion", "PROJ\\ProximityRadius", "PROJ\\Timer",
    ];

    private static readonly string[] PendingDecalsAndDoors =
    [
        "DOOR\\CloseText", "DOOR\\OpenText", "DOOR\\RandomDestinations", "EXPL\\Impact", "IPCT\\DecalMaxColor", "IPCT\\DecalMaxDepth",
        "IPCT\\DecalMaxHeight", "IPCT\\DecalMaxWidth", "IPCT\\DecalMinColor", "IPCT\\DecalMinDepth", "IPCT\\DecalMinHeight",
        "IPCT\\DecalMinWidth", "IPCT\\DecalPlacementFlags", "IPCT\\DecalTextureSet", "IPCT\\PlacementFlags", "TXST\\DecalColor",
        "TXST\\DecalHeight", "TXST\\DecalWidth", "TXST\\DiffuseTexture", "TXST\\NormalTexture", "TXST\\TextureSet",
    ];

    private static readonly string[] PendingWaterHazard = ["WATR\\Damage", "WATR\\Radiation"];

    private static readonly string[] PendingSettlements =
    [
        "WEAP\\Weapon", "WORK\\CounterTarget", "WORK\\PowerGenerated", "WORK\\PowerKind", "WORK\\PowerRequired", "WORK\\Weapon",
        "WORK\\WirelessRadius",
    ];

    private static readonly string[] PendingWorldspaceSwitch = ["WRLD\\Parent", "WRLD\\TopCell"];

    private static readonly string[] PendingPullRequest4014 = ["CELL\\Worldspace", "LAYR\\Parent", "REFR\\RadioAttenuation"];

    private static readonly string[] FrozenLod =
    [
        "TREE\\DistantModel0", "TREE\\DistantModel1", "TREE\\DistantModel2", "TREE\\DistantModel3", "TREE\\LodModel0", "TREE\\LodModel1",
        "TREE\\LodModel2", "TREE\\LodModel3", "TREE\\ModelDistant", "TREE\\ModelLOD", "WRLD\\LODFadeOutMult", "WRLD\\LODFadeOutWidth",
        "WRLD\\LodObjectDistance0", "WRLD\\LodObjectDistance1", "WRLD\\LodObjectDistance2", "WRLD\\LodObjectDistance3",
        "WRLD\\LodTreeDistance0", "WRLD\\LodTreeDistance1", "WRLD\\LodTreeDistance2", "WRLD\\LodTreeDistance3",
        "WRLD\\ObjectLOD0", "WRLD\\ObjectLOD1", "WRLD\\ObjectLOD2", "WRLD\\ObjectLOD3",
        "WRLD\\ObjectLod0", "WRLD\\ObjectLod1", "WRLD\\ObjectLod2", "WRLD\\ObjectLod3",
        "WRLD\\TreeLOD0", "WRLD\\TreeLOD1", "WRLD\\TreeLOD2", "WRLD\\TreeLOD3",
        "WRLD\\TreeLod0", "WRLD\\TreeLod1", "WRLD\\TreeLod2", "WRLD\\TreeLod3",
    ];

    private static readonly string[] FrozenWeather =
    [
        "VOLI\\AttenuationHorizonContribution", "VOLI\\AttenuationSkyContribution", "VOLI\\AttenuationSunlightContribution",
        "VOLI\\ColorBlue", "VOLI\\ColorGreen", "VOLI\\ColorRed", "VOLI\\CustomColorContribution", "VOLI\\Density",
        "VOLI\\DensityContribution", "VOLI\\Intensity", "VOLI\\PhaseFunction", "VOLI\\PhaseFunctionContribution",
        "VOLI\\SamplingRepartitionRangeFactor", "WTHR\\VolumetricLighting",
    ];

    private static readonly Regex PathLiteral = new(@"(@?)""([A-Z][A-Z0-9_]{3}\\{1,2}[A-Za-z0-9_\[\]\\ ]+)""");
    private static readonly Regex PathAsSubrecord = new(@"FormLinks\([^;]*""([A-Z][A-Z0-9_]{3}\\\\[A-Za-z0-9_\[\]\\ ]+)""");

    [Fact]
    public void Every_literal_field_path_in_the_engine_is_in_the_Radicle_schema()
    {
        var pending = PendingCombat.Concat(PendingDecalsAndDoors).Concat(PendingWaterHazard).Concat(PendingSettlements)
            .Concat(PendingWorldspaceSwitch).Concat(PendingPullRequest4014).Concat(FrozenLod).Concat(FrozenWeather)
            .ToHashSet(StringComparer.Ordinal);
        var known = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var problems = new List<string>();
        int scanned = 0;
        var root = Path.Combine(TestRepository.FindRoot() ?? throw new DirectoryNotFoundException("repository root"), "opencw");
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("native/", StringComparison.Ordinal) || relative.Split('/').Any(part => part is "obj" or "bin" or ".godot")) continue;
            int number = 0;
            foreach (var line in File.ReadLines(file))
            {
                number++;
                foreach (Match match in PathLiteral.Matches(line))
                {
                    var text = match.Groups[2].Value;
                    if (match.Groups[1].Length == 0)
                    {
                        if (!text.Contains(@"\\")) continue;
                        text = text.Replace(@"\\", @"\");
                    }
                    if (text.EndsWith('\\')) continue;
                    scanned++;
                    if (!pending.Contains(text) && !Resolves(text, known)) problems.Add($"{relative}:{number} {text} is not in the schema");
                }
                foreach (Match match in PathAsSubrecord.Matches(line))
                {
                    var text = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (!pending.Contains(text)) problems.Add($"{relative}:{number} {text} is passed to FormLinks, which takes a 4-letter subrecord");
                }
            }
        }
        Assert.True(scanned > 0, "no field path literals found under " + root);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static bool Resolves(string path, Dictionary<string, HashSet<string>> known)
    {
        var signature = path[..4];
        if (!known.TryGetValue(signature, out var paths))
        {
            paths = RecordFieldSchemaEx.For(signature).Select(entry => entry.Path)
                .Concat(RecordFlagTable.For(signature).Select(flag => signature + "\\" + flag.Name.Replace(" ", "")))
                .ToHashSet(StringComparer.Ordinal);
            known[signature] = paths;
        }
        return paths.Contains(Regex.Replace(path, @"\[[^\]]*\]", ""));
    }
}
}

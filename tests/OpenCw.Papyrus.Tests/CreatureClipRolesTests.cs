using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public class CreatureClipRolesTests
{
    private static RaceSubgraphRow Row(string graph, ushort role, params string[] prefixes) =>
        new(Array.Empty<FormKey?>(), Array.Empty<FormKey?>(), graph, prefixes, role, 0);

    [Fact]
    public void Names_come_from_the_graph_and_files_from_the_first_race_folder_that_has_them()
    {
        var files = new HashSet<string>
        {
            "meshes/actors/beast/animations/mt/walkforward.hkx",
            "meshes/actors/beast/animations/shared/walkforward.hkx",
            "meshes/actors/beast/animations/shared/beast_idle.hkx",
        };
        var rows = new[] { Row(@"Actors\Shared\Behaviors\Core.hkx", 1, @"Actors\Beast\Animations\MT", @"Actors\Beast\Animations\Shared") };

        var roles = CreatureClipRoles.Resolve(
            rows, _ => new[] { @"..\Other\Animations\WalkForward.hkt", "Beast_Idle.hkt", "RunForward.hkt" }, files.Contains);

        Assert.Equal(
            new[] { ("idle", "meshes/actors/beast/animations/shared/beast_idle.hkx"), ("walk", "meshes/actors/beast/animations/mt/walkforward.hkx") },
            roles.OrderBy(r => r.Role).ToArray());
    }

    [Fact]
    public void A_creature_gets_its_small_stagger_under_the_stagger_role()
    {
        var rows = new[] { Row(@"Actors\Beast\Behaviors\Core.hkx", 1, @"Actors\Beast\Animations") };

        var roles = CreatureClipRoles.Resolve(rows, _ => new[] { "StaggerLarge.hkt", "Beast_StaggerSmall.hkt" }, _ => true);

        Assert.Equal(new[] { ("stagger", "meshes/actors/beast/animations/beast_staggersmall.hkx") }, roles.ToArray());
    }

    [Fact]
    public void Rows_gated_by_keywords_are_not_the_base_gait()
    {
        var gated = new RaceSubgraphRow(new FormKey?[] { new FormKey("Example.esm", 1) }, Array.Empty<FormKey?>(),
            @"Actors\Beast\Behaviors\Injured.hkx", new[] { @"Actors\Beast\Animations" }, 1, 0);

        Assert.Empty(CreatureClipRoles.Resolve(new[] { gated }, _ => new[] { "Idle.hkt" }, _ => true));
    }
}

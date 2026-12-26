using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenCommonwealth.Services.Papyrus;
using Radicle.Interop;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class NewGameStartReaderTests
{
    private const uint QuestId = 0x800, MarkerId = 0x801, WorldId = 0x802, CellId = 0x803;

    [Fact]
    public void TheStartPositionAndFacingAreTheMarkerRecordsPlacement()
    {
        WithOrder(new[] { ("Fallout4.esm", Opening(Exterior(100f, -200f, 30f, 1.25f))) }, env =>
        {
            var start = NewGameStartReader.Read(env, "00000800");

            Assert.Null(start.Failure);
            Assert.Equal("000800:Fallout4.esm", start.Quest, ignoreCase: true);
            Assert.Equal("000801:Fallout4.esm", start.Marker, ignoreCase: true);
            Assert.Equal(new NewGamePlacement(100f, -200f, 30f, 1.25f, "TestWorld", null), start.Placement);
        });
    }

    [Fact]
    public void AnOverrideResolvesToTheThirdPluginWhenTheSecondHasNoQuests()
    {
        WithOrder(new[]
        {
            ("Fallout4.esm", Opening(Exterior(1f, 2f, 3f, 0f))),
            ("NoQuests.esm", Plugin(false, Top("GLOB", Record("GLOB", 0x800, ("EDID", Text("Filler")), ("FLTV", BitConverter.GetBytes(1f)))))),
            ("Mod.esm", Opening(Exterior(4f, 5f, 6f, 0.5f))),
        }, env =>
        {
            var start = NewGameStartReader.Read(env, "02000800");

            Assert.Null(start.Failure);
            Assert.Equal("000800:Mod.esm", start.Quest, ignoreCase: true);
            Assert.Equal(4f, start.Placement!.X);
        });
    }

    [Fact]
    public void AnOverrideResolvesToALightPlugin()
    {
        WithOrder(new[]
        {
            ("Fallout4.esm", Opening(Exterior(1f, 2f, 3f, 0f))),
            ("NoQuests.esm", Plugin(false, Top("GLOB", Record("GLOB", 0x800, ("EDID", Text("Filler")), ("FLTV", BitConverter.GetBytes(1f)))))),
            ("Light.esl", Opening(Exterior(7f, 8f, 9f, 0.25f), light: true)),
        }, env =>
        {
            var start = NewGameStartReader.Read(env, "FE000800");

            Assert.Null(start.Failure);
            Assert.Equal("000800:Light.esl", start.Quest, ignoreCase: true);
            Assert.Equal(7f, start.Placement!.X);
        });
    }

    [Fact]
    public void AQuestWithNoMarkerReportsTheReasonAndGivesNoPosition()
    {
        var plugin = Plugin(false, Top("QUST", Quest(null)));
        WithOrder(new[] { ("Fallout4.esm", plugin) }, env =>
        {
            var start = NewGameStartReader.Read(env, "800");

            Assert.Equal("000800:Fallout4.esm", start.Quest, ignoreCase: true);
            Assert.Null(start.Placement);
            Assert.Contains("names no player start marker", start.Failure);
        });
    }

    [Fact]
    public void AMarkerThatIsNotInTheLoadOrderGivesNoPosition()
    {
        var plugin = Plugin(false, Top("QUST", Quest(0x900)));
        WithOrder(new[] { ("Fallout4.esm", plugin) }, env =>
        {
            var start = NewGameStartReader.Read(env, "800");

            Assert.Null(start.Placement);
            Assert.NotNull(start.Failure);
        });
    }

    [Theory]
    [InlineData(null, "has no value")]
    [InlineData("MQ", "is not a form id")]
    [InlineData("0", "is not a form id")]
    [InlineData("999", "is not a quest in this load order")]
    [InlineData("801", "is not a quest in this load order")]
    public void ASettingThatNamesNoQuestSaysWhy(string? setting, string reason)
    {
        WithOrder(new[] { ("Fallout4.esm", Opening(Exterior(1f, 2f, 3f, 0f))) }, env =>
        {
            var start = NewGameStartReader.Read(env, setting);

            Assert.Null(start.Quest);
            Assert.Null(start.Placement);
            Assert.Contains(reason, start.Failure);
        });
    }

    [Fact]
    public void AMarkerInAnInteriorNamesItsCellAndNoWorldspace()
    {
        var cell = Record("CELL", CellId, ("DATA", BitConverter.GetBytes((ushort)1)));
        var refs = Group(Label(CellId), 6, Group(Label(CellId), 8, Marker(10f, 20f, 30f, 2f)));
        var interiors = Top("CELL", Group(Label(0), 2, Group(Label(0), 3, Concat(cell, refs))));
        WithOrder(new[] { ("Fallout4.esm", Plugin(false, Top("QUST", Quest(MarkerId)), interiors)) }, env =>
        {
            var start = NewGameStartReader.Read(env, "800");

            Assert.Null(start.Failure);
            Assert.Null(start.Placement!.Worldspace);
            Assert.NotNull(start.Placement.InteriorCell);
        });
    }

    private static byte[] Opening(byte[] world, bool light = false) => Plugin(light, Top("QUST", Quest(MarkerId)), world);

    private static byte[] Exterior(float x, float y, float z, float heading)
    {
        var world = Record("WRLD", WorldId, ("EDID", Text("TestWorld")));
        var cell = Record("CELL", CellId, ("DATA", BitConverter.GetBytes((ushort)0)));
        var refs = Group(Label(CellId), 6, Group(Label(CellId), 8, Marker(x, y, z, heading)));
        return Top("WRLD", Concat(world, Group(Label(WorldId), 1, Concat(cell, refs))));
    }

    private static byte[] Marker(float x, float y, float z, float heading) =>
        Record("REFR", MarkerId, ("NAME", BitConverter.GetBytes(0x3Bu)),
            ("DATA", new[] { x, y, z, 0f, 0f, heading }.SelectMany(BitConverter.GetBytes).ToArray()));

    private static byte[] Quest(uint? marker)
    {
        var subs = new List<(string, byte[])>
        {
            ("EDID", Text("Opening")),
            ("DNAM", Concat(BitConverter.GetBytes((ushort)0), new byte[10])),
        };
        if (marker is { } id)
        {
            var script = Concat(
                BitConverter.GetBytes((ushort)5), BitConverter.GetBytes((ushort)2), BitConverter.GetBytes((ushort)1),
                Counted("OpeningScript"), new byte[] { 0 }, BitConverter.GetBytes((ushort)1),
                Counted("PlayerStartMarker"), new byte[] { 1, 1 },
                BitConverter.GetBytes((ushort)0), BitConverter.GetBytes((short)-1), BitConverter.GetBytes(id));
            subs.Add(("VMAD", script));
        }
        return Record("QUST", QuestId, subs.ToArray());
    }

    private static byte[] Plugin(bool light, params byte[][] groups)
    {
        var header = Record("TES4", 0, light ? 0x201u : 0x1u,
            ("HEDR", Concat(BitConverter.GetBytes(1.0f), BitConverter.GetBytes(0u), BitConverter.GetBytes(0x900u))));
        return Concat(new[] { header }.Concat(groups).ToArray());
    }

    private static byte[] Record(string signature, uint formId, params (string Sub, byte[] Data)[] subs) =>
        Record(signature, formId, 0u, subs);

    private static byte[] Record(string signature, uint formId, uint flags, params (string Sub, byte[] Data)[] subs)
    {
        var payload = Concat(subs.Select(sub => Concat(Encoding.ASCII.GetBytes(sub.Sub),
            BitConverter.GetBytes((ushort)sub.Data.Length), sub.Data)).ToArray());
        return Concat(Encoding.ASCII.GetBytes(signature), BitConverter.GetBytes((uint)payload.Length),
            BitConverter.GetBytes(flags), BitConverter.GetBytes(formId), BitConverter.GetBytes(0u),
            BitConverter.GetBytes((ushort)131), BitConverter.GetBytes((ushort)0), payload);
    }

    private static byte[] Top(string signature, byte[] body) => Group(Encoding.ASCII.GetBytes(signature), 0, body);

    private static byte[] Group(byte[] label, int type, byte[] body) =>
        Concat(Encoding.ASCII.GetBytes("GRUP"), BitConverter.GetBytes((uint)(24 + body.Length)), label,
            BitConverter.GetBytes(type), BitConverter.GetBytes(0u), BitConverter.GetBytes(0u), body);

    private static byte[] Label(uint value) => BitConverter.GetBytes(value);

    private static byte[] Text(string value) => Encoding.ASCII.GetBytes(value + "\0");

    private static byte[] Counted(string value) =>
        Concat(BitConverter.GetBytes((ushort)value.Length), Encoding.ASCII.GetBytes(value));

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    private static void WithOrder((string Name, byte[] Bytes)[] plugins, Action<RadicleEnvironment> check)
    {
        var folder = Directory.CreateTempSubdirectory("new-game-start-").FullName;
        try
        {
            var paths = plugins.Select(plugin =>
            {
                var path = Path.Combine(folder, plugin.Name);
                File.WriteAllBytes(path, plugin.Bytes);
                return path;
            }).ToArray();
            using var env = RadicleEnvironment.Load(paths);
            check(env);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}

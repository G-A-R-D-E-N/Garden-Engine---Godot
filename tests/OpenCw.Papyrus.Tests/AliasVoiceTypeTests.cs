namespace OpenCw.Papyrus.Tests
{
using System;
using System.Collections.Generic;
using System.IO;
using OpenCommonwealth.Services.Papyrus.Records;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

public sealed class AliasVoiceTypeTests
{
    [Fact]
    public void EachReferenceAliasKeepsItsOwnVoiceTypeAndOtherLinkTargetsAreLeftOut()
    {
        using var plugin = new QuestAliasFillEdgeTests.QuestPlugin();
        var quest = plugin.Quest(5);
        var voice = plugin.Record("VTYP");
        var list = plugin.Record("FLST");
        var aliases = plugin.Aliases(quest);
        void Link(uint id, FormKey target)
        {
            aliases.Reference(id);
            aliases.Put("VTCK", BitConverter.GetBytes(target.LocalId));
            aliases.Put("ALED", Array.Empty<byte>());
        }
        Link(1, voice);
        Link(2, list);
        aliases.Reference(3).NoFill();
        aliases.Location(4);
        aliases.Put("VTCK", BitConverter.GetBytes(voice.LocalId));
        aliases.Put("ALED", Array.Empty<byte>());
        Link(5, new FormKey("Fallout4.esm", 0x123456));

        var directory = Path.Combine(Path.GetTempPath(), "opencw-voice-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, QuestAliasFillEdgeTests.Plugin);
            File.WriteAllBytes(path, plugin.ToBytes());
            using var env = RadicleEnvironment.Load(new[] { path });
            var key = env.Info(env.Winner(quest)!.Value).FormKey;

            var map = RadicleSceneAliasReader.ReadAliasVoiceTypes(RecordEnvironmentAdapter.Of(env), key.ToString());

            var entry = Assert.Single(map);
            Assert.Equal(1, entry.Key);
            Assert.Equal(voice, entry.Value);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
}

namespace OpenCw.Papyrus.Tests
{
using System;
using OpenCommonwealth.Services.Papyrus.Scenes;
using Radicle.Interop;
using Xunit;

public sealed class AliasVoiceTypeTests
{
    private static Subrecord Sub(string signature, uint value) => new(signature, BitConverter.GetBytes(value), false);

    private static Subrecord Text(string signature, string value) => new(signature, System.Text.Encoding.ASCII.GetBytes(value + "\0"), false);

    [Fact]
    public void EachReferenceAliasKeepsItsOwnVoiceType()
    {
        var baby = new FormKey("Fallout4.esm", 0x0AB577);
        var other = new FormKey("Fallout4.esm", 0x0AB578);
        var subrecords = new[]
        {
            Sub("ALST", 56), Text("ALID", "Nobody"), Sub("VTCK", 0), Sub("ALED", 0),
            Sub("ALST", 57), Text("ALID", "BabyActivator"), Sub("FNAM", 0), Sub("ALFA", 6), Sub("ALRT", 0x0FFE84), Sub("VTCK", 0x0AB577), Sub("ALED", 0),
            Sub("ALLS", 58), Sub("VTCK", 0x0AB578), Sub("ALED", 0),
            Sub("ALST", 59), Sub("VTCK", 0x123456), Sub("ALED", 0),
            Sub("VTCK", 0x0AB578),
        };

        var map = RadicleSceneAliasReader.AliasVoiceTypes(subrecords, raw => raw switch
        {
            0x0AB577 => baby,
            0x0AB578 => other,
            _ => null,
        });

        Assert.Equal(System.Collections.Generic.KeyValuePair.Create(57, baby), Assert.Single(map));
    }
}
}

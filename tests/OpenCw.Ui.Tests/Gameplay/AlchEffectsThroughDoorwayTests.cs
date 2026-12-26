using OpenCommonwealth.Services.Ui.PipBoy;
using OpenCommonwealth.Services.Ui.Records;
using Xunit;

namespace OpenCw.Ui.Tests
{

public class AlchEffectsThroughDoorwayTests
{
    const string Stim = "000001:fallout4.esm", Spell = "000002:fallout4.esm", Ench = "000003:fallout4.esm", Junk = "000004:fallout4.esm", Missing = "000099:fallout4.esm";
    const string Heal = "000100:fallout4.esm", Rad = "000200:fallout4.esm";

    static FakeRecordReader Reader()
    {
        var reader = new FakeRecordReader();
        reader.Add(Stim, "ALCH", "Stimpak").Effects = [new MagicEffectRow(Heal, 50, 0, false)];
        reader.Add(Spell, "SPEL", "HealSpell").Effects = [new MagicEffectRow(Rad, 2.5f, 60, true)];
        reader.Add(Ench, "ENCH", "FireEnch").Effects = [new MagicEffectRow(Heal, 10, 5, false)];
        reader.Add(Junk, "MISC", "Junk").Effects = [new MagicEffectRow(Heal, 1, 0, false)];
        return reader;
    }

    [Fact]
    public void AlchEffectsAreReadThroughTheRecordReaderDoorway()
    {
        var effects = new RecordAlchEffects(Reader()).Read(Stim);
        Assert.Equal([new ConsumableEffect(Heal, 50, 0)], effects);
    }

    [Fact]
    public void SpellAndEnchantmentEffectsAreReadThroughTheRecordReaderDoorway()
    {
        var alch = new RecordAlchEffects(Reader());
        Assert.Equal([new ConsumableEffect(Rad, 2.5, 60, true)], alch.ReadSpell(Spell));
        Assert.Equal([new ConsumableEffect(Heal, 10, 5)], alch.ReadSpell(Ench));
    }

    [Fact]
    public void WrongSignatureMissingRecordAndFailingReadAreUnreadable()
    {
        var reader = Reader();
        var alch = new RecordAlchEffects(reader);
        Assert.Null(alch.Read(Junk));
        Assert.Null(alch.Read(Missing));
        Assert.Null(alch.Read(Spell));
        reader.Failing.Add(Stim);
        Assert.Null(alch.Read(Stim));
    }

    [Fact]
    public void AnUnreadableEffectRowMakesTheWholeListUnreadable()
    {
        var reader = Reader();
        reader.Records[Stim].Effects = [new MagicEffectRow(Heal, 50, 0, false), new MagicEffectRow(Rad, float.NaN, 0, false)];
        Assert.Null(new RecordAlchEffects(reader).Read(Stim));
        reader.Records[Stim].Effects = null;
        Assert.Null(new RecordAlchEffects(reader).Read(Stim));
    }

    [Fact]
    public void AFailingSignatureReadIsUnreadableEvenWhenWrongSignatureWouldAlsoBeNull()
    {
        var reader = Reader();
        reader.Failing.Add(Junk);
        Assert.Null(new RecordAlchEffects(reader).Read(Junk));
        Assert.Equal(1, reader.FailureCount);
    }

    [Fact]
    public void ARecordWithNoEffectsIsAReadableEmptyListThroughTheDoorway()
    {
        var reader = Reader();
        reader.Records[Stim].Effects = [];
        Assert.Empty(new RecordAlchEffects(reader).Read(Stim)!);
    }
}
}

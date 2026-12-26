using System.Text;
using OpenCommonwealth.Services;
using Xunit;

namespace OpenCw.Ui.Tests;

public sealed class GameTextTests
{
    [Fact]
    public void Utf8_table_text_and_legacy_english_bytes_both_decode()
    {
        Assert.Equal("\u041F\u0438\u043F-\u0431\u043E\u0439", GameText.Decode(Encoding.UTF8.GetBytes("\u041F\u0438\u043F-\u0431\u043E\u0439")));
        Assert.Equal("Caf\u00E9 \u2019", GameText.Decode(new byte[] { 0x43, 0x61, 0x66, 0xE9, 0x20, 0x92 }));
    }
}

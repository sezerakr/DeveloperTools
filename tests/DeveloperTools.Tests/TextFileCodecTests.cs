using System.Text;
using DeveloperTools.Tools;
using Xunit;

namespace DeveloperTools.Tests;

public class TextFileCodecTests
{
    static void AssertRoundTrip(byte[] bytes, DecodedText d) =>
        Assert.Equal(bytes, TextFileCodec.Encode(d.Text, d.Format));

    [Fact]
    public void Utf8_without_bom_round_trips_mixed_line_endings()
    {
        var bytes = Encoding.UTF8.GetBytes("a\r\nb\nc");
        var d = TextFileCodec.Decode(bytes);
        Assert.False(d.Format.HasBom);
        Assert.Equal("\n", d.Format.LineEnding);
        Assert.Equal("a\r\nb\nc", d.Text);
        AssertRoundTrip(bytes, d);
    }

    [Fact]
    public void Utf8_bom_round_trips()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, (byte)'x'];
        var d = TextFileCodec.Decode(bytes);
        Assert.True(d.Format.HasBom);
        Assert.Equal("x", d.Text);
        Assert.Equal("UTF-8 BOM", TextFileCodec.Describe(d.Format));
        AssertRoundTrip(bytes, d);
    }

    [Fact]
    public void Utf16le_bom_round_trips_and_is_not_binary()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hé")).ToArray();
        Assert.False(TextFileCodec.LooksBinary(bytes));
        var d = TextFileCodec.Decode(bytes);
        Assert.Equal("hé", d.Text);
        Assert.Equal("UTF-16 LE", TextFileCodec.Describe(d.Format));
        AssertRoundTrip(bytes, d);
    }

    [Fact]
    public void Utf16be_bom_round_trips()
    {
        var bytes = Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("hé")).ToArray();
        var d = TextFileCodec.Decode(bytes);
        Assert.Equal("hé", d.Text);
        Assert.Equal("UTF-16 BE", TextFileCodec.Describe(d.Format));
        AssertRoundTrip(bytes, d);
    }

    [Fact]
    public void Invalid_utf8_uses_legacy_code_page()
    {
        byte[] bytes = [0x47, 0xFC, 0x6C];
        var d = TextFileCodec.Decode(bytes, legacyCodePage: 1254);
        Assert.Equal("Gül", d.Text);
        Assert.False(d.Format.ReadOnly);
        Assert.Equal("Windows-1254", TextFileCodec.Describe(d.Format));
        AssertRoundTrip(bytes, d);
    }

    [Fact]
    public void Nul_byte_means_binary()
    {
        Assert.True(TextFileCodec.LooksBinary(new byte[] { 0x50, 0x4B, 0x03, 0x00 }));
        Assert.False(TextFileCodec.LooksBinary("plain"u8));
    }

    [Fact]
    public void DominantLineEnding_prefers_crlf_when_more_common()
    {
        Assert.Equal("\r\n", TextFileCodec.DominantLineEnding("a\r\nb\r\nc\n"));
    }

    [Fact]
    public void Utf8_bom_with_invalid_bytes_is_read_only()
    {
        var d = TextFileCodec.Decode([0xEF, 0xBB, 0xBF, 0x47, 0xFC, 0x6C]);
        Assert.True(d.Format.ReadOnly);
        Assert.True(d.Format.HasBom);
    }

    [Fact]
    public void Utf16_bom_with_odd_byte_count_does_not_throw_and_is_read_only()
    {
        var d = TextFileCodec.Decode([0xFF, 0xFE, 0x68, 0x00, 0x69]);
        Assert.True(d.Format.ReadOnly);
    }

    [Fact]
    public void Utf16_lone_surrogate_is_read_only()
    {
        var d = TextFileCodec.Decode([0xFF, 0xFE, 0x00, 0xD8]);
        Assert.True(d.Format.ReadOnly);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65001)]
    [InlineData(99999)]
    public void Unavailable_legacy_code_page_is_read_only(int codePage)
    {
        var d = TextFileCodec.Decode([0x47, 0xFC, 0x6C], codePage);
        Assert.True(d.Format.ReadOnly);
    }

    [Fact]
    public void Legacy_bytes_that_do_not_map_are_read_only()
    {
        // 0x81 0x20 is an invalid Shift-JIS sequence (bad trail byte), so decoding would be lossy.
        var d = TextFileCodec.Decode([0x47, 0x81, 0x20, 0xFF], 932);
        Assert.True(d.Format.ReadOnly);
    }
}

using System;
using System.Globalization;
using System.Text;

namespace DeveloperTools.Tools;

/// <summary>How a text file was encoded, so it can be written back byte-for-byte.</summary>
public sealed record TextFormat(Encoding Encoding, bool HasBom, string LineEnding, bool ReadOnly);

public sealed record DecodedText(string Text, TextFormat Format);

/// <summary>Decodes and encodes user files without changing encoding, BOM or line endings.</summary>
public static class TextFileCodec
{
    public const long MaxBytes = 20L * 1024 * 1024;
    public const long PreviewMaxBytes = 2L * 1024 * 1024;
    const int BinarySniffBytes = 8 * 1024;

    static readonly UTF8Encoding Utf8NoBom = new(false);
    static readonly UTF8Encoding Utf8Strict = new(false, throwOnInvalidBytes: true);
    static readonly UnicodeEncoding Utf16Le = new(false, true);
    static readonly UnicodeEncoding Utf16Be = new(true, true);
    static bool providerRegistered;

    static int BomLength(ReadOnlySpan<byte> b, out Encoding? encoding)
    {
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) { encoding = Utf8NoBom; return 3; }
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) { encoding = Utf16Le; return 2; }
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) { encoding = Utf16Be; return 2; }
        encoding = null;
        return 0;
    }

    /// <summary>True when the bytes are not text: a NUL byte in the first 8 KB, unless a UTF-16 BOM says NULs are expected.</summary>
    public static bool LooksBinary(ReadOnlySpan<byte> bytes)
    {
        var skip = BomLength(bytes, out var bom);
        if (bom is UnicodeEncoding) return false;
        var rest = bytes[skip..];
        if (rest.Length > BinarySniffBytes) rest = rest[..BinarySniffBytes];
        return rest.IndexOf((byte)0) >= 0;
    }

    public static DecodedText Decode(byte[] bytes, int? legacyCodePage = null)
    {
        var skip = BomLength(bytes, out var bom);
        if (bom != null)
        {
            var text = bom.GetString(bytes, skip, bytes.Length - skip);
            return new DecodedText(text, new TextFormat(bom, true, DominantLineEnding(text), false));
        }

        try
        {
            var text = Utf8Strict.GetString(bytes);
            return new DecodedText(text, new TextFormat(Utf8NoBom, false, DominantLineEnding(text), false));
        }
        catch (DecoderFallbackException) { }

        Encoding legacy;
        var readOnly = false;
        try
        {
            if (!providerRegistered)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                providerRegistered = true;
            }
            legacy = Encoding.GetEncoding(legacyCodePage ?? CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (Exception)
        {
            legacy = Encoding.Latin1;
            readOnly = true;
        }
        var legacyText = legacy.GetString(bytes);
        return new DecodedText(legacyText, new TextFormat(legacy, false, DominantLineEnding(legacyText), readOnly));
    }

    public static byte[] Encode(string text, TextFormat format)
    {
        var body = format.Encoding.GetBytes(text);
        if (!format.HasBom) return body;
        var preamble = format.Encoding.GetPreamble();
        if (preamble.Length == 0 && format.Encoding is UTF8Encoding) preamble = [0xEF, 0xBB, 0xBF];
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }

    /// <summary>"\r\n" when CRLF is more common than bare LF, otherwise "\n".</summary>
    public static string DominantLineEnding(string text)
    {
        int crlf = 0, lf = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            if (i > 0 && text[i - 1] == '\r') crlf++; else lf++;
        }
        return crlf > lf ? "\r\n" : "\n";
    }

    public static string Describe(TextFormat format)
    {
        var e = format.Encoding;
        if (e is UTF8Encoding) return format.HasBom ? "UTF-8 BOM" : "UTF-8";
        if (e is UnicodeEncoding) return e.CodePage == 1201 ? "UTF-16 BE" : "UTF-16 LE";
        if (e.CodePage is >= 1250 and <= 1258) return "Windows-" + e.CodePage;
        return e.WebName.ToUpperInvariant();
    }
}

using System;
using System.Collections.Generic;
using System.Text;

namespace DeveloperTools.Tools;

public enum JsonNodeKind { Object, Array, String, Number, True, False, Null }

/// <summary>A JSON value with the character spans it occupies in the source text.</summary>
public sealed class JsonSpanNode
{
    readonly List<JsonSpanNode> _children = [];

    internal JsonSpanNode(JsonNodeKind kind, JsonSpanNode? parent, string? key, int keyStart, int keyLength, int valueStart)
    {
        Kind = kind;
        Parent = parent;
        Key = key;
        KeyStart = keyStart;
        KeyLength = keyLength;
        ValueStart = valueStart;
        MemberStart = keyStart >= 0 ? keyStart : valueStart;
        Path = parent is null ? "$" : parent.Path + (key is null ? "[" + parent._children.Count + "]" : KeySegment(key));
        Index = parent?._children.Count ?? 0;
        parent?._children.Add(this);
    }

    public JsonNodeKind Kind { get; }
    /// <summary>Decoded key; null for array items and the root.</summary>
    public string? Key { get; }
    public int KeyStart { get; }
    public int KeyLength { get; }
    public int ValueStart { get; }
    public int ValueLength { get; private set; }
    public int MemberStart { get; }
    public int MemberEnd => ValueStart + ValueLength;
    public JsonSpanNode? Parent { get; }
    public IReadOnlyList<JsonSpanNode> Children => _children;
    public string Path { get; }
    public int Index { get; }

    internal void Close(int valueEnd) => ValueLength = valueEnd - ValueStart;

    static string KeySegment(string key)
    {
        if (IsIdentifier(key)) return "." + key;
        return "['" + key.Replace("\\", "\\\\").Replace("'", "\\'") + "']";
    }

    static bool IsIdentifier(string s)
    {
        if (s.Length == 0 || char.IsAsciiDigit(s[0])) return false;
        foreach (var c in s)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '$')) return false;
        return true;
    }
}

public sealed record JsoncParseResult(JsonSpanNode? Root, string? Error, int Line, int Column, int ErrorOffset, bool UsesTrailingCommas);

/// <summary>Reads JSON with comments and trailing commas, recording where every node sits in the text.</summary>
public static class JsoncReader
{
    const int MaxDepth = 512;

    public static JsoncParseResult Parse(string text)
    {
        text ??= "";
        var p = new Parser(text);
        try
        {
            p.SkipTrivia();
            var root = p.ParseValue(null, null, -1, 0, 0);
            p.SkipTrivia();
            if (p.Pos < text.Length) throw p.Fail("Unexpected content after the JSON value", p.Pos);
            return new JsoncParseResult(root, null, 0, 0, -1, p.TrailingCommas);
        }
        catch (JsoncException ex)
        {
            var offset = Math.Clamp(ex.Offset, 0, text.Length);
            var line = 1;
            var lineStart = 0;
            for (var i = 0; i < offset; i++)
                if (text[i] == '\n') { line++; lineStart = i + 1; }
            return new JsoncParseResult(null, ex.Message, line, offset - lineStart + 1, offset, p.TrailingCommas);
        }
    }

    sealed class JsoncException(string message, int offset) : Exception(message)
    {
        public int Offset { get; } = offset;
    }

    sealed class Parser(string text)
    {
        public int Pos;
        public bool TrailingCommas;

        public JsoncException Fail(string message, int offset) => new(message, offset);

        JsoncException Unexpected(string what) =>
            Pos >= text.Length ? Fail("Unexpected end of input, expected " + what, text.Length)
                               : Fail("Unexpected '" + text[Pos] + "', expected " + what, Pos);

        public void SkipTrivia()
        {
            while (Pos < text.Length)
            {
                var c = text[Pos];
                if (c is ' ' or '\t' or '\r' or '\n') Pos++;
                else if (c == '/' && Pos + 1 < text.Length && text[Pos + 1] == '/')
                {
                    Pos += 2;
                    while (Pos < text.Length && text[Pos] != '\n') Pos++;
                }
                else if (c == '/' && Pos + 1 < text.Length && text[Pos + 1] == '*')
                {
                    var start = Pos;
                    var end = text.IndexOf("*/", Pos + 2, StringComparison.Ordinal);
                    if (end < 0) throw Fail("Unterminated block comment", start);
                    Pos = end + 2;
                }
                else if (c == '/') throw Fail("Unexpected '/'", Pos);
                else break;
            }
        }

        public JsonSpanNode ParseValue(JsonSpanNode? parent, string? key, int keyStart, int keyLength, int depth)
        {
            if (Pos >= text.Length) throw Unexpected("a value");
            if (depth >= MaxDepth) throw Fail("Nesting is deeper than " + MaxDepth + " levels", Pos);
            var start = Pos;
            switch (text[Pos])
            {
                case '{': return ParseObject(parent, key, keyStart, keyLength, depth);
                case '[': return ParseArray(parent, key, keyStart, keyLength, depth);
                case '"':
                    {
                        var node = new JsonSpanNode(JsonNodeKind.String, parent, key, keyStart, keyLength, start);
                        ReadString();
                        node.Close(Pos);
                        return node;
                    }
                case 't': return Literal("true", JsonNodeKind.True, parent, key, keyStart, keyLength);
                case 'f': return Literal("false", JsonNodeKind.False, parent, key, keyStart, keyLength);
                case 'n': return Literal("null", JsonNodeKind.Null, parent, key, keyStart, keyLength);
                default:
                    if (text[Pos] == '-' || char.IsAsciiDigit(text[Pos]))
                    {
                        var node = new JsonSpanNode(JsonNodeKind.Number, parent, key, keyStart, keyLength, start);
                        ReadNumber();
                        node.Close(Pos);
                        return node;
                    }
                    throw Unexpected("a value");
            }
        }

        JsonSpanNode Literal(string word, JsonNodeKind kind, JsonSpanNode? parent, string? key, int keyStart, int keyLength)
        {
            if (string.CompareOrdinal(text, Pos, word, 0, word.Length) != 0)
                throw Fail("Invalid literal, expected '" + word + "'", Pos);
            var node = new JsonSpanNode(kind, parent, key, keyStart, keyLength, Pos);
            Pos += word.Length;
            node.Close(Pos);
            return node;
        }

        JsonSpanNode ParseObject(JsonSpanNode? parent, string? key, int keyStart, int keyLength, int depth)
        {
            var node = new JsonSpanNode(JsonNodeKind.Object, parent, key, keyStart, keyLength, Pos);
            Pos++;
            SkipTrivia();
            while (true)
            {
                if (Pos < text.Length && text[Pos] == '}') break;
                if (Pos >= text.Length || text[Pos] != '"') throw Unexpected("a property name or '}'");
                var ks = Pos;
                var name = ReadString();
                var kl = Pos - ks;
                SkipTrivia();
                if (Pos >= text.Length || text[Pos] != ':') throw Unexpected("':'");
                Pos++;
                SkipTrivia();
                ParseValue(node, name, ks, kl, depth + 1);
                SkipTrivia();
                if (Pos < text.Length && text[Pos] == ',')
                {
                    Pos++;
                    SkipTrivia();
                    if (Pos < text.Length && text[Pos] == '}') TrailingCommas = true;
                    continue;
                }
                if (Pos < text.Length && text[Pos] == '}') break;
                throw Unexpected("',' or '}'");
            }
            Pos++;
            node.Close(Pos);
            return node;
        }

        JsonSpanNode ParseArray(JsonSpanNode? parent, string? key, int keyStart, int keyLength, int depth)
        {
            var node = new JsonSpanNode(JsonNodeKind.Array, parent, key, keyStart, keyLength, Pos);
            Pos++;
            SkipTrivia();
            while (true)
            {
                if (Pos < text.Length && text[Pos] == ']') break;
                ParseValue(node, null, -1, 0, depth + 1);
                SkipTrivia();
                if (Pos < text.Length && text[Pos] == ',')
                {
                    Pos++;
                    SkipTrivia();
                    if (Pos < text.Length && text[Pos] == ']') TrailingCommas = true;
                    continue;
                }
                if (Pos < text.Length && text[Pos] == ']') break;
                throw Unexpected("',' or ']'");
            }
            Pos++;
            node.Close(Pos);
            return node;
        }

        /// <summary>Reads a string literal starting at the opening quote; returns the decoded value.</summary>
        string ReadString()
        {
            var start = Pos;
            Pos++;
            StringBuilder? sb = null;
            var runStart = Pos;
            while (true)
            {
                if (Pos >= text.Length) throw Fail("Unterminated string", start);
                var c = text[Pos];
                if (c == '"')
                {
                    string result;
                    if (sb is null) result = text.Substring(runStart, Pos - runStart);
                    else result = sb.Append(text, runStart, Pos - runStart).ToString();
                    Pos++;
                    return result;
                }
                if (c < ' ') throw Fail("Control character in string", Pos);
                if (c != '\\') { Pos++; continue; }

                sb ??= new StringBuilder();
                sb.Append(text, runStart, Pos - runStart);
                var escAt = Pos;
                Pos++;
                if (Pos >= text.Length) throw Fail("Unterminated string", start);
                var e = text[Pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        {
                            var code = 0;
                            for (var i = 0; i < 4; i++)
                            {
                                if (Pos >= text.Length || !char.IsAsciiHexDigit(text[Pos]))
                                    throw Fail("Invalid \\u escape", Pos >= text.Length ? text.Length : Pos);
                                code = code * 16 + Convert.ToInt32(text[Pos].ToString(), 16);
                                Pos++;
                            }
                            sb.Append((char)code);
                            break;
                        }
                    default: throw Fail("Invalid escape '\\" + e + "'", escAt);
                }
                runStart = Pos;
            }
        }

        void ReadNumber()
        {
            if (text[Pos] == '-') Pos++;
            if (Pos >= text.Length) throw Fail("Invalid number", text.Length);
            if (text[Pos] == '0') Pos++;
            else if (text[Pos] is >= '1' and <= '9') Digits();
            else throw Fail("Invalid number", Pos);
            if (Pos < text.Length && text[Pos] == '.')
            {
                Pos++;
                RequireDigits();
            }
            if (Pos < text.Length && text[Pos] is 'e' or 'E')
            {
                Pos++;
                if (Pos < text.Length && text[Pos] is '+' or '-') Pos++;
                RequireDigits();
            }
        }

        void Digits()
        {
            while (Pos < text.Length && char.IsAsciiDigit(text[Pos])) Pos++;
        }

        void RequireDigits()
        {
            if (Pos >= text.Length || !char.IsAsciiDigit(text[Pos])) throw Fail("Invalid number", Pos);
            Digits();
        }
    }
}

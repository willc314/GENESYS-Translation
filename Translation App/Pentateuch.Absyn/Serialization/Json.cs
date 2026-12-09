using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Pentateuch.Absyn.Serialization;

/// <summary>
/// Enough JSON to carry a behaviour model between the two programs, and no more.
///
/// Written by hand rather than taken from a package because this has to load in
/// the .NET Framework 4.8 process alongside the GENESYS assemblies, and those
/// already ship their own copies of System.Runtime.CompilerServices.Unsafe and
/// System.Threading.Tasks.Extensions, which a JSON package would also want. A
/// binding conflict there is expensive to diagnose and this is cheap to avoid.
/// Pentateuch.Absyn therefore still has no package references at all.
/// </summary>
public static class Json
{
    public static string Write(object? value, bool indented = true)
    {
        var text = new StringBuilder();
        WriteValue(text, value, indented, 0);
        return text.ToString();
    }

    /// <summary>
    /// Reads into dictionaries, lists, strings, doubles, bools and null, which is
    /// all the model needs. Throws JsonException on anything malformed.
    /// </summary>
    public static object? Read(string text) => new Parser(text).ReadDocument();

    // -- writing -----------------------------------------------------------------

    private static void WriteValue(StringBuilder text, object? value, bool indented, int depth)
    {
        switch (value)
        {
            case null: text.Append("null"); return;
            case string s: WriteString(text, s); return;
            case bool b: text.Append(b ? "true" : "false"); return;
            case int i: text.Append(i.ToString(CultureInfo.InvariantCulture)); return;
            case long l: text.Append(l.ToString(CultureInfo.InvariantCulture)); return;
            case double d: text.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
            case IDictionary<string, object?> map: WriteObject(text, map, indented, depth); return;
            case IEnumerable<object?> list: WriteArray(text, list, indented, depth); return;
            default: WriteString(text, Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""); return;
        }
    }

    private static void WriteObject(StringBuilder text, IDictionary<string, object?> map, bool indented, int depth)
    {
        if (map.Count == 0) { text.Append("{}"); return; }
        text.Append('{');
        var first = true;
        foreach (var pair in map)
        {
            if (!first) text.Append(',');
            first = false;
            Break(text, indented, depth + 1);
            WriteString(text, pair.Key);
            text.Append(':');
            if (indented) text.Append(' ');
            WriteValue(text, pair.Value, indented, depth + 1);
        }
        Break(text, indented, depth);
        text.Append('}');
    }

    private static void WriteArray(StringBuilder text, IEnumerable<object?> list, bool indented, int depth)
    {
        var any = false;
        var body = new StringBuilder();
        foreach (var item in list)
        {
            if (any) body.Append(',');
            any = true;
            Break(body, indented, depth + 1);
            WriteValue(body, item, indented, depth + 1);
        }
        if (!any) { text.Append("[]"); return; }
        text.Append('[').Append(body);
        Break(text, indented, depth);
        text.Append(']');
    }

    private static void Break(StringBuilder text, bool indented, int depth)
    {
        if (!indented) return;
        text.Append('\n').Append(new string(' ', depth * 2));
    }

    private static void WriteString(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (c < ' ') text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else text.Append(c);
                    break;
            }
        }
        text.Append('"');
    }

    // -- reading -----------------------------------------------------------------

    private sealed class Parser
    {
        private readonly string text;
        private int at;

        public Parser(string text) => this.text = text;

        public object? ReadDocument()
        {
            var value = ReadValue();
            SkipSpace();
            if (at < text.Length) throw Bad("trailing characters after the value");
            return value;
        }

        private object? ReadValue()
        {
            SkipSpace();
            if (at >= text.Length) throw Bad("the text ended where a value was expected");
            switch (text[at])
            {
                case '{': return ReadObject();
                case '[': return ReadArray();
                case '"': return ReadString();
                case 't': return ReadWord("true", true);
                case 'f': return ReadWord("false", false);
                case 'n': return ReadWord("null", null);
                default: return ReadNumber();
            }
        }

        private Dictionary<string, object?> ReadObject()
        {
            var map = new Dictionary<string, object?>(StringComparer.Ordinal);
            at++;
            SkipSpace();
            if (Peek() == '}') { at++; return map; }
            while (true)
            {
                SkipSpace();
                var key = ReadString();
                SkipSpace();
                if (Peek() != ':') throw Bad("a colon was expected after the name '" + key + "'");
                at++;
                map[key] = ReadValue();
                SkipSpace();
                var c = Peek();
                at++;
                if (c == '}') return map;
                if (c != ',') throw Bad("a comma or a closing brace was expected");
            }
        }

        private List<object?> ReadArray()
        {
            var list = new List<object?>();
            at++;
            SkipSpace();
            if (Peek() == ']') { at++; return list; }
            while (true)
            {
                list.Add(ReadValue());
                SkipSpace();
                var c = Peek();
                at++;
                if (c == ']') return list;
                if (c != ',') throw Bad("a comma or a closing bracket was expected");
            }
        }

        private string ReadString()
        {
            if (Peek() != '"') throw Bad("a string was expected");
            at++;
            var value = new StringBuilder();
            while (true)
            {
                if (at >= text.Length) throw Bad("the text ended inside a string");
                var c = text[at++];
                if (c == '"') return value.ToString();
                if (c != '\\') { value.Append(c); continue; }
                if (at >= text.Length) throw Bad("the text ended after a backslash");
                var escape = text[at++];
                switch (escape)
                {
                    case '"': value.Append('"'); break;
                    case '\\': value.Append('\\'); break;
                    case '/': value.Append('/'); break;
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case 'b': value.Append('\b'); break;
                    case 'f': value.Append('\f'); break;
                    case 'u':
                        if (at + 4 > text.Length) throw Bad("a short unicode escape");
                        value.Append((char)int.Parse(text.Substring(at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        at += 4;
                        break;
                    default: throw Bad("an unknown escape, backslash " + escape);
                }
            }
        }

        private object ReadNumber()
        {
            var start = at;
            if (Peek() == '-') at++;
            while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.'
                   || text[at] == 'e' || text[at] == 'E' || text[at] == '+' || text[at] == '-')) at++;
            var slice = text.Substring(start, at - start);
            if (double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return number;
            throw Bad("'" + slice + "' is not a number");
        }

        private object? ReadWord(string word, object? value)
        {
            if (at + word.Length > text.Length || string.CompareOrdinal(text, at, word, 0, word.Length) != 0)
                throw Bad("'" + word + "' was expected");
            at += word.Length;
            return value;
        }

        private char Peek() => at < text.Length ? text[at] : '\0';

        private void SkipSpace()
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
        }

        private JsonException Bad(string message) =>
            new JsonException("at character " + at + ", " + message);
    }
}

public class JsonException : Exception
{
    public JsonException(string message) : base(message) { }
}

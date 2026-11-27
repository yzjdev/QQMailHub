using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// 极简 JSON（解析 + 生成），避免额外依赖
public static class Json
{
    public static object Parse(string text)
    {
        int i = 0;
        return ParseValue(text, ref i);
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
    }

    private static object ParseValue(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i >= s.Length) throw new FormatException("JSON 意外结束");
        char c = s[i];
        if (c == '{') return ParseObject(s, ref i);
        if (c == '[') return ParseArray(s, ref i);
        if (c == '"') return ParseString(s, ref i);
        if (c == 't') { Expect(s, ref i, "true"); return true; }
        if (c == 'f') { Expect(s, ref i, "false"); return false; }
        if (c == 'n') { Expect(s, ref i, "null"); return null; }
        return ParseNumber(s, ref i);
    }

    private static void Expect(string s, ref int i, string word)
    {
        if (i + word.Length > s.Length || s.Substring(i, word.Length) != word)
            throw new FormatException("JSON 非法字面量");
        i += word.Length;
    }

    private static Dictionary<string, object> ParseObject(string s, ref int i)
    {
        Dictionary<string, object> dict = new Dictionary<string, object>();
        i++; // {
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == '}') { i++; return dict; }
        while (true)
        {
            SkipWs(s, ref i);
            string key = ParseString(s, ref i);
            SkipWs(s, ref i);
            if (s[i] != ':') throw new FormatException("JSON 缺少冒号");
            i++;
            object val = ParseValue(s, ref i);
            dict[key] = val;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            if (i < s.Length && s[i] == '}') { i++; break; }
            throw new FormatException("JSON 对象不完整");
        }
        return dict;
    }

    private static List<object> ParseArray(string s, ref int i)
    {
        List<object> list = new List<object>();
        i++; // [
        SkipWs(s, ref i);
        if (i < s.Length && s[i] == ']') { i++; return list; }
        while (true)
        {
            list.Add(ParseValue(s, ref i));
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ',') { i++; continue; }
            if (i < s.Length && s[i] == ']') { i++; break; }
            throw new FormatException("JSON 数组不完整");
        }
        return list;
    }

    private static string ParseString(string s, ref int i)
    {
        if (s[i] != '"') throw new FormatException("JSON 期望字符串");
        i++;
        StringBuilder sb = new StringBuilder();
        while (i < s.Length)
        {
            char c = s[i++];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            char e = s[i++];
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
                    sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                    i += 4; break;
                default: sb.Append(e); break;
            }
        }
        throw new FormatException("JSON 字符串未闭合");
    }

    private static object ParseNumber(string s, ref int i)
    {
        int start = i;
        while (i < s.Length && "-+.eE0123456789".IndexOf(s[i]) >= 0) i++;
        string num = s.Substring(start, i - start);
        double d;
        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
            throw new FormatException("JSON 数字非法: " + num);
        if (Math.Abs(d) < 9.2e18 && d == Math.Floor(d)) return (long)d;
        return d;
    }

    public static string Stringify(object value)
    {
        StringBuilder sb = new StringBuilder();
        Write(value, sb);
        return sb.ToString();
    }

    private static void Write(object v, StringBuilder sb)
    {
        if (v == null) { sb.Append("null"); return; }
        if (v is string) { WriteString((string)v, sb); return; }
        if (v is bool) { sb.Append(((bool)v) ? "true" : "false"); return; }
        if (v is int || v is long || v is uint) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
        if (v is double || v is float)
        {
            sb.Append(((double)v).ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        if (v is IDictionary)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry e in (IDictionary)v)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(Convert.ToString(e.Key, CultureInfo.InvariantCulture), sb);
                sb.Append(':');
                Write(e.Value, sb);
            }
            sb.Append('}');
            return;
        }
        if (v is IEnumerable)
        {
            sb.Append('[');
            bool first = true;
            foreach (object item in (IEnumerable)v)
            {
                if (!first) sb.Append(',');
                first = false;
                Write(item, sb);
            }
            sb.Append(']');
            return;
        }
        WriteString(Convert.ToString(v, CultureInfo.InvariantCulture), sb);
    }

    private static void WriteString(string s, StringBuilder sb)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}

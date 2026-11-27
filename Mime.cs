using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;

// 轻量 MIME 解析：只做收件箱只读展示需要的部分
// 头解码(RFC2047) / multipart 递归 / base64、quoted-printable / 常见中文字符集 / HTML 转文本
public class MimePart
{
    public string Type = "text/plain";
    public string Charset = "utf-8";
    public string Transfer = "";
    public string FileName = "";
    public string Disposition = "";
    public string ContentId = "";
    public byte[] Body;
}

public static class Mime
{
    // ---------------- 消息入口 ----------------

    public static Dictionary<string, string> ParseHeaders(byte[] raw)
    {
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string text = DecodeLatin1(raw);
        int split = IndexOfHeaderEnd(text);
        if (split < 0) split = text.Length;
        string headerBlock = text.Substring(0, split);

        string[] lines = headerBlock.Replace("\r\n", "\n").Split('\n');
        string last = null;
        foreach (string line in lines)
        {
            if (line.Length == 0) continue;
            if ((line[0] == ' ' || line[0] == '\t') && last != null)
            {
                map[last] = map[last] + " " + line.Trim();
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line.Substring(0, colon).Trim();
            string val = line.Substring(colon + 1).Trim();
            if (map.ContainsKey(key)) map[key] = map[key] + ", " + val;
            else map[key] = val;
            last = key;
        }
        return map;
    }

    public static int ParseHeadersOnly(byte[] raw, out string from, out string subject, out string date)
    {
        Dictionary<string, string> h = ParseHeaders(raw);
        from = Header(h, "From");
        subject = Header(h, "Subject");
        date = Header(h, "Date");
        return 0;
    }

    // 列表页只需要这三项
    public static void Summary(byte[] raw, out string fromName, out string subject, out string date)
    {
        Dictionary<string, string> h = ParseHeaders(raw);
        fromName = StripEntities(ExtractName(Header(h, "From")));
        subject = StripEntities(Header(h, "Subject"));
        if (subject.Trim().Length == 0) subject = "(无主题)";
        date = FormatDate(Header(h, "Date"));
    }

    public static string Header(Dictionary<string, string> h, string key)
    {
        string v;
        return h.TryGetValue(key, out v) ? DecodeWords(v) : "";
    }

    // ---------------- 完整解析 ----------------

    public static MailBody Parse(byte[] raw)
    {
        MailBody body = new MailBody();
        Dictionary<string, string> h = ParseHeaders(raw);
        body.Subject = StripEntities(Header(h, "Subject"));
        if (body.Subject.Length == 0) body.Subject = "(无主题)";
        body.From = Header(h, "From");
        body.FromName = ExtractName(body.From);
        body.FromAddr = ExtractAddr(body.From);
        body.When = FormatDate(Header(h, "Date"));

        List<MimePart> parts = new List<MimePart>();
        Collect(raw, parts);

        Dictionary<string, string> inlines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (MimePart p in parts)
        {
            if (p.ContentId.Length > 0 && p.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                byte[] bin = DecodeBinary(p);
                if (bin.Length > 0 && bin.Length < 4 * 1024 * 1024)
                    inlines[p.ContentId] = "data:" + p.Type + ";base64," + Convert.ToBase64String(bin);
            }
        }

        StringBuilder text = new StringBuilder();
        string html = null;
        foreach (MimePart p in parts)
        {
            string filename = p.FileName.Length > 0 ? DecodeWords(p.FileName) : "";
            bool attachment = p.Disposition.Equals("attachment", StringComparison.OrdinalIgnoreCase) || filename.Length > 0;
            if (attachment || !p.Type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                if (attachment && filename.Length > 0) body.Attachments.Add(filename);
                continue;
            }
            string content = DecodeText(p);
            if (p.Type.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            {
                if (html == null) html = content;
            }
            else if (p.Type.Equals("text/plain", StringComparison.OrdinalIgnoreCase) && !content.Trim().Equals(""))
            {
                text.Append(content);
            }
        }

        if (html != null)
        {
            foreach (KeyValuePair<string, string> kv in inlines)
                html = Regex.Replace(html, "cid:" + Regex.Escape(kv.Key), kv.Value, RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"cid:[^""'<>\s]+", "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7", RegexOptions.IgnoreCase);
            body.Text = HtmlToText(html);
            body.Html = Regex.Replace(html, "&(zwnj|zwj|lrm|rlm|shy|ZeroWidthSpace);", "",
                RegexOptions.IgnoreCase);
        }
        if (body.Text.Trim().Length == 0) body.Text = text.ToString();
        if (body.Text.Trim().Length == 0) body.Text = "（此邮件没有可显示的正文）";
        body.Text = Tidy(StripEntities(body.Text));
        return body;
    }

    // ---------------- 结构遍历 ----------------

    private static void Collect(byte[] raw, List<MimePart> parts)
    {
        Dictionary<string, string> h = ParseHeaders(raw);
        string ct = h.ContainsKey("Content-Type") ? h["Content-Type"] : "text/plain";
        string cte = h.ContainsKey("Content-Transfer-Encoding") ? h["Content-Transfer-Encoding"].Trim().ToLower() : "";
        string cd = h.ContainsKey("Content-Disposition") ? h["Content-Disposition"] : "";

        string type = ct;
        int semi = ct.IndexOf(';');
        if (semi > 0) type = ct.Substring(0, semi);
        type = type.Trim().ToLower();

        byte[] payload = BodyBytes(raw);

        if (type.StartsWith("multipart/", StringComparison.Ordinal))
        {
            string boundary = Param(ct, "boundary");
            if (boundary.Length == 0) return;
            foreach (byte[] child in SplitParts(payload, boundary)) Collect(child, parts);
            return;
        }

        MimePart p = new MimePart();
        p.Type = type;
        p.Charset = Param(ct, "charset");
        if (p.Charset.Length == 0) p.Charset = "utf-8";
        p.Transfer = cte;
        p.Disposition = DispositionType(cd);
        string cid = h.ContainsKey("Content-ID") ? h["Content-ID"] : "";
        p.ContentId = cid.Trim().Trim('<').Trim('>').Trim();
        p.FileName = Param(cd, "filename");
        if (p.FileName.Length == 0) p.FileName = Param(ct, "name");
        p.Body = payload;
        parts.Add(p);
    }

    private static string DispositionType(string cd)
    {
        if (cd.Length == 0) return "";
        int semi = cd.IndexOf(';');
        return (semi > 0 ? cd.Substring(0, semi) : cd).Trim().ToLower();
    }

    // ---------------- 参数 / 边界 ----------------

    private static string Param(string header, string name)
    {
        Match m = Regex.Match(header, name + "\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.Trim();
        m = Regex.Match(header, name + "\\s*=\\s*([^;\\s]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim().Trim('"') : "";
    }

    private static List<byte[]> SplitParts(byte[] payload, string boundary)
    {
        List<byte[]> list = new List<byte[]>();
        string marker = "--" + boundary;
        List<int> starts = FindAll(payload, Encoding.ASCII.GetBytes(marker));
        for (int i = 0; i < starts.Count; i++)
        {
            int from = starts[i] + marker.Length;
            if (from + 1 < payload.Length && payload[from] == (byte)'-' && payload[from + 1] == (byte)'-') break;
            while (from < payload.Length && (payload[from] == (byte)'\r' || payload[from] == (byte)'\n')) from++;
            int to = (i + 1 < starts.Count) ? starts[i + 1] : payload.Length;
            if (to > from)
            {
                while (to > from && (payload[to - 1] == (byte)'\n' || payload[to - 1] == (byte)'\r')) to--;
                byte[] part = new byte[to - from];
                Buffer.BlockCopy(payload, from, part, 0, part.Length);
                list.Add(part);
            }
        }
        return list;
    }

    private static List<int> FindAll(byte[] data, byte[] pattern)
    {
        List<int> hits = new List<int>();
        for (int i = 0; i + pattern.Length <= data.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < pattern.Length; j++)
                if (data[i + j] != pattern[j]) { ok = false; break; }
            if (ok) { hits.Add(i); i += pattern.Length - 1; }
        }
        return hits;
    }

    // ---------------- 编解码 ----------------

    private static byte[] DecodeBinary(MimePart p)
    {
        byte[] data = p.Body;
        if (p.Transfer == "base64") data = FromBase64(data);
        else if (p.Transfer == "quoted-printable") data = FromQP(data);
        return data;
    }

    private static string DecodeText(MimePart p)
    {
        byte[] data = p.Body;
        if (p.Transfer == "base64") data = FromBase64(data);
        else if (p.Transfer == "quoted-printable") data = FromQP(data);
        return DecodeCharset(data, p.Charset);
    }

    private static byte[] FromBase64(byte[] data)
    {
        string s = Encoding.ASCII.GetString(data);
        s = Regex.Replace(s, "[^A-Za-z0-9+/=]", "");
        int pad = s.Length % 4;
        if (pad == 2) s += "=="; else if (pad == 3) s += "=";
        try { return Convert.FromBase64String(s); } catch { return new byte[0]; }
    }

    private static byte[] FromQP(byte[] data)
    {
        MemoryStream ms = new MemoryStream();
        for (int i = 0; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == (byte)'=' && i + 2 < data.Length)
            {
                if (data[i + 1] == (byte)'\r' && data[i + 2] == (byte)'\n') { i += 2; continue; }
                if (data[i + 1] == (byte)'\n') { i += 1; continue; }
                int hi = Hex(data[i + 1]), lo = Hex(data[i + 2]);
                if (hi >= 0 && lo >= 0) { ms.WriteByte((byte)(hi * 16 + lo)); i += 2; continue; }
            }
            ms.WriteByte(b);
        }
        return ms.ToArray();
    }

    private static int Hex(byte b)
    {
        if (b >= '0' && b <= '9') return b - '0';
        if (b >= 'A' && b <= 'F') return b - 'A' + 10;
        if (b >= 'a' && b <= 'f') return b - 'a' + 10;
        return -1;
    }

    private static Encoding Charset(string name)
    {
        string n = (name ?? "").Trim().Trim('"').ToLower();
        if (n.Length == 0) n = "utf-8";
        try { return Encoding.GetEncoding(n); }
        catch
        {
            if (n.Contains("gb") || n.Equals("gbk") || n.Equals("gb2312"))
            {
                try { return Encoding.GetEncoding(936); } catch { }
            }
            try { return Encoding.GetEncoding("utf-8"); }
            catch { return Encoding.GetEncoding(28591); }
        }
    }

    private static string DecodeCharset(byte[] data, string charset)
    {
        try { return Charset(charset).GetString(data); }
        catch { return Encoding.UTF8.GetString(data); }
    }

    // RFC 2047: =?charset?B?base64?= / =?charset?Q?qp?=
    private static string DecodeWords(string input)
    {
        if (input == null) return "";
        return Regex.Replace(input, "=\\?(.+?)\\?(B|Q|b|q)\\?(.+?)\\?=", delegate (Match m)
        {
            string cs = m.Groups[1].Value;
            string enc = m.Groups[2].Value.ToUpper();
            string data = m.Groups[3].Value;
            byte[] bytes;
            if (enc == "B")
            {
                string clean = Regex.Replace(data, "[^A-Za-z0-9+/=]", "");
                try { bytes = Convert.FromBase64String(Pad(clean)); } catch { return m.Value; }
            }
            else
            {
                bytes = FromQP(Encoding.ASCII.GetBytes(data.Replace('_', ' ')));
            }
            return DecodeCharset(bytes, cs);
        });
    }

    private static string Pad(string s)
    {
        int p = s.Length % 4;
        return p == 2 ? s + "==" : p == 3 ? s + "=" : s;
    }

    // ---------------- 文本辅助 ----------------

    private static string DecodeLatin1(byte[] raw)
    {
        return Encoding.GetEncoding(28591).GetString(raw);
    }

    private static int IndexOfHeaderEnd(string text)
    {
        int a = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        int b = text.IndexOf("\n\n", StringComparison.Ordinal);
        if (a >= 0 && (b < 0 || a <= b)) return a;
        return b;
    }

    private static byte[] BodyBytes(byte[] raw)
    {
        string text = DecodeLatin1(raw);
        int split = IndexOfHeaderEnd(text);
        int offset;
        if (split < 0) return new byte[0];
        if (text.Substring(split, Math.Min(4, text.Length - split)) == "\r\n\r\n") offset = split + 4;
        else offset = split + 2;
        byte[] body = new byte[raw.Length - offset];
        Buffer.BlockCopy(raw, offset, body, 0, body.Length);
        return body;
    }

    private static string ExtractName(string from)
    {
        if (from.Length == 0) return "(未知)";
        Match m = Regex.Match(from, "\"([^\"]+)\"");
        if (m.Success) return m.Groups[1].Value;
        string addr = ExtractAddr(from);
        int at = from.IndexOf('<');
        if (at > 0) return from.Substring(0, at).Trim().Trim('"');
        return addr.Length > 0 ? addr : from;
    }

    private static string ExtractAddr(string from)
    {
        Match m = Regex.Match(from, "<([^<>]+@[^<>]+)>");
        if (m.Success) return m.Groups[1].Value.Trim();
        m = Regex.Match(from, "[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+");
        return m.Success ? m.Value : "";
    }

    private static string FormatDate(string raw)
    {
        if (raw.Length == 0) return "";
        try
        {
            DateTime dt = DateTime.Parse(raw);
            return dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        }
        catch { return raw; }
    }

    public static string ShortDate(string full)
    {
        if (string.IsNullOrEmpty(full)) return "";
        DateTime dt;
        bool ok = DateTime.TryParse(full, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out dt)
              || DateTime.TryParse(full, out dt);
        if (!ok)
        {
            // 11 Aug 2023 10:44:07 +0800 (CST)
            Match m = Regex.Match(full, "(\\d{1,2})\\s+([A-Za-z]{3})\\s+(\\d{4})(?:\\s+(\\d{1,2}):(\\d{2}))?");
            if (m.Success)
            {
                string[] mn = { "jan","feb","mar","apr","may","jun","jul","aug","sep","oct","nov","dec" };
                int month = Array.IndexOf(mn, m.Groups[2].Value.ToLowerInvariant()) + 1;
                if (month > 0)
                {
                    int hh = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
                    int mm = m.Groups[5].Success ? int.Parse(m.Groups[5].Value) : 0;
                    try { dt = new DateTime(int.Parse(m.Groups[3].Value), month, int.Parse(m.Groups[1].Value), hh, mm, 0); ok = true; }
                    catch { }
                }
            }
        }
        if (!ok) return full;
        DateTime now = DateTime.Now;
        if (dt.Date == now.Date) return dt.ToString("HH:mm");
        if (dt.Year == now.Year) return dt.ToString("MM-dd HH:mm");
        return dt.ToString("yyyy-MM-dd");
    }

    public static string HtmlToText(string html)
    {
        if (html == null) return "";
        html = Regex.Replace(html, "<(script|style)[^>]*>.*?</\\1>", "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        html = Regex.Replace(html, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "</?(p|div|tr|table|h[1-6])[^>]*>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<li[^>]*>", "\n· ", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "</?(ul|ol)[^>]*>", "\n", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "<a[^>]*href=\"([^\"]+)\"[^>]*>(.*?)</a>", delegate (Match m)
        {
            string href = StripTags(m.Groups[1].Value).Trim();
            string text = StripTags(m.Groups[2].Value).Trim();
            if (text.Length == 0 || LooksLikeUrl(text)) return CompactUrl(href);
            return text;   // 普通链接只保留可读文字，长跳转地址不铺满正文
        }, RegexOptions.IgnoreCase | RegexOptions.Singleline);
        html = Regex.Replace(html, "<[^>]+>", "");
        html = Regex.Replace(html, "&nbsp;", " ");
        html = Regex.Replace(html, "&lt;", "<");
        html = Regex.Replace(html, "&gt;", ">");
        html = Regex.Replace(html, "&quot;", "\"");
        html = Regex.Replace(html, "&#39;|&apos;", "'");
        html = Regex.Replace(html, "&amp;", "&");
        return StripEntities(html);
    }

    // HTML 实体统一清理：已知实体解码，零宽/未知实体直接丢弃
    public static string StripEntities(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = Regex.Replace(s, "&#x([0-9a-fA-F]+);", delegate (Match m)
        {
            int code = Convert.ToInt32(m.Groups[1].Value, 16);
            return code > 0 && code < 65536 ? ((char)code).ToString() : "";
        });
        s = Regex.Replace(s, "&#(\\d+);", delegate (Match m)
        {
            int code = int.Parse(m.Groups[1].Value);
            return code > 0 && code < 65536 ? ((char)code).ToString() : "";
        });
        s = Regex.Replace(s, "&nbsp;", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&ensp;|&emsp;|&thinsp;|&hairsp;", " ", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&lt;", "<", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&gt;", ">", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&quot;", "\"", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&apos;|&#39;", "'", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&zwnj;|&zwj;|&lrm;|&rlm;|&shy;", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "&amp;", "&", RegexOptions.IgnoreCase);
        // 其余形如 &xxx; 的未知名实体一律去掉
        s = Regex.Replace(s, "&[A-Za-z][A-Za-z0-9]{1,31};", "");
        return s;
    }

    private static string StripTags(string s)
    {
        return Regex.Replace(s ?? "", "<[^>]*>", "").Trim();
    }

    private static bool LooksLikeUrl(string s)
    {
        return Regex.IsMatch(s, "^(https?://|www\\.)", RegexOptions.IgnoreCase);
    }

    // 长链接压成「域名/…」，短链接原样保留
    public static string CompactUrl(string url)
    {
        string u = (url ?? "").Trim().Trim('"');
        if (u.Length == 0) return "";
        if (!LooksLikeUrl(u)) u = "http://" + u;
        Uri uri = null;
        try { uri = new Uri(u); } catch { }
        string host = uri != null ? uri.Host : "";
        if (host.Length == 0) return u.Length > 34 ? u.Substring(0, 34) + "…" : u;
        if (uri.AbsolutePath == "/" && (uri.Query ?? "").Length == 0 && u.Length <= 34) return u;
        return host + "/…";
    }

    // 正文里裸露的长链接同样压短，避免整段被一串参数淹没
    public static string CompactUrls(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return Regex.Replace(text, "(https?://|www\\.)[^\\s<>\"\"''）)，。；、]+", delegate (Match m)
        {
            string u = m.Value;
            if (u.Length < 36) return u;
            return CompactUrl(u);
        }, RegexOptions.IgnoreCase);
    }

    private static string Tidy(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = Regex.Replace(text, "[ \\t]+\\n", "\n");
        text = Regex.Replace(text, "\\n{3,}", "\n\n");
        return text.Trim();
    }
}

public class MailBody
{
    public string Subject = "";
    public string From = "";
    public string FromName = "";
    public string FromAddr = "";
    public string When = "";
    public string Text = "";
    public string Html = "";
    public List<string> Attachments = new List<string>();
}






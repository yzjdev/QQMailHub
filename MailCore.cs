using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

// ---------------- 诊断日志 ----------------

public static class Log
{
    private static readonly object Locker = new object();
    private static readonly string Path = System.IO.Path.Combine(
        System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "log.txt");

    public static void Write(string text)
    {
        try
        {
            lock (Locker)
            {
                System.IO.File.AppendAllText(Path,
                    DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { }
    }
}

// ---------------- 极简 IMAP 客户端 ----------------

public class ImapSession : IDisposable
{
    private TcpClient tcp;
    private Stream stream;
    private int tagNum;

    public void Connect(string host, int port)
    {
        tcp = new TcpClient();
        tcp.Connect(host, port);
        tcp.ReceiveTimeout = 25000;
        SslStream ssl = new SslStream(tcp.GetStream(), false);
        ssl.ReadTimeout = 25000;
        ssl.WriteTimeout = 25000;
        ssl.AuthenticateAsClient(host, null,
            System.Security.Authentication.SslProtocols.Tls12 |
            System.Security.Authentication.SslProtocols.Tls11 |
            System.Security.Authentication.SslProtocols.Tls, true);
        stream = ssl;
        ReadLineRaw();
    }

    public void Login(string user, string password)
    {
        Execute("LOGIN " + Quote(user) + " " + Quote(password));
    }

    public int SelectInbox()
    {
        List<ParsedLine> lines = Execute("SELECT INBOX");
        foreach (ParsedLine ln in lines)
        {
            Match m = Regex.Match(ln.Text, @"\*\s+(\d+)\s+EXISTS");
            if (m.Success) return int.Parse(m.Groups[1].Value);
        }
        try
        {
            List<ParsedLine> st = Execute("STATUS INBOX (MESSAGES)");
            foreach (ParsedLine ln in st)
            {
                Match m = Regex.Match(ln.Text, @"MESSAGES\s+(\d+)");
                if (m.Success) return int.Parse(m.Groups[1].Value);
            }
        }
        catch (Exception ex) { Log.Write("STATUS 兜底失败: " + ex.Message); }
        return 0;
    }

    public List<MailRow> FetchHeaders(int startSeq, int endSeq)
    {
        List<MailRow> rows = new List<MailRow>();
        List<ParsedLine> lines = Execute(string.Format("FETCH {0}:{1} (UID FLAGS BODY.PEEK[HEADER])", startSeq, endSeq));
        foreach (ParsedLine ln in lines)
        {
            Match m = Regex.Match(ln.Text, @"UID (\d+)");
            if (!m.Success || ln.Literals.Count == 0) continue;

            MailRow row = new MailRow();
            row.Uid = uint.Parse(m.Groups[1].Value);
            row.Seen = ln.Text.IndexOf("\\Seen", StringComparison.OrdinalIgnoreCase) >= 0;
            try
            {
                string from, subject, date;
                Mime.Summary(ln.Literals[0], out from, out subject, out date);
                row.From = string.IsNullOrEmpty(from) ? "(未知)" : from;
                row.Subject = subject;
                row.DateText = date.Length > 0 ? Mime.ShortDate(date) : "";
            }
            catch (Exception ex)
            {
                Log.Write("解析邮件头失败 uid=" + row.Uid + " : " + ex.Message);
                row.From = "(解析失败)";
                row.Subject = "(无法解析邮件头)";
                row.DateText = "";
            }
            rows.Add(row);
        }
        Log.Write("LIST " + startSeq + ":" + endSeq + " 拿到 " + rows.Count + " 条");
        return rows;
    }

    public MailBody FetchBody(uint uid)
    {
        List<ParsedLine> lines = Execute("UID FETCH " + uid + " (BODY.PEEK[])");
        foreach (ParsedLine ln in lines)
        {
            if (ln.Literals.Count > 0)
            {
                Log.Write("BODY uid=" + uid + " 收到 " + ln.Literals[0].Length + " 字节");
                return Mime.Parse(ln.Literals[0]);
            }
        }
        Log.Write("BODY uid=" + uid + " 未收到任何 literal");
        return null;
    }

    public void Logout()
    {
        try { Execute("LOGOUT"); } catch { }
    }

    public void Dispose()
    {
        try { if (stream != null) stream.Dispose(); } catch { }
        try { if (tcp != null) tcp.Close(); } catch { }
        stream = null;
        tcp = null;
    }

    private static string Quote(string s)
    {
        foreach (char c in s)
            if (c > 126 || c < 32) throw new Exception("账号或授权码含非 ASCII 字符，请检查输入");
        return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    public class ParsedLine
    {
        public string Text = "";
        public List<byte[]> Literals = new List<byte[]>();
    }

    private List<ParsedLine> Execute(string command)
    {
        string tag = "A" + (tagNum++).ToString("D4");
        string shown = command.StartsWith("LOGIN", StringComparison.OrdinalIgnoreCase)
            ? "LOGIN <账号> <授权码已隐藏>" : command;
        Log.Write(">> " + tag + " " + shown);
        Write(tag + " " + command + "\r\n");

        List<ParsedLine> lines = new List<ParsedLine>();
        while (true)
        {
            ParsedLine line = ReadLogicalLine();
            string preview = line.Text.Length > 90 ? line.Text.Substring(0, 90) + "…" : line.Text;
            string lit = line.Literals.Count > 0 ? "  [literal " + line.Literals[0].Length + " B]" : "";
            Log.Write("<< " + preview + lit);
            if (line.Text.StartsWith(tag + " ", StringComparison.Ordinal))
            {
                if (line.Text.IndexOf(" OK", StringComparison.OrdinalIgnoreCase) > 0) return lines;
                throw new Exception(Clean(line.Text));
            }
            if (line.Text.StartsWith("+", StringComparison.Ordinal)) continue;
            lines.Add(line);
        }
    }

    private static string Clean(string s)
    {
        string t = s.Trim();
        int sp = t.IndexOf(' ');
        return sp > 0 ? t.Substring(sp + 1) : t;
    }

    private ParsedLine ReadLogicalLine()
    {
        ParsedLine pl = new ParsedLine();
        StringBuilder sb = new StringBuilder();
        while (true)
        {
            string line = ReadLineRaw();
            int brace = line.LastIndexOf('{');
            if (brace >= 0 && line.EndsWith("}"))
            {
                int size;
                if (int.TryParse(line.Substring(brace + 1, line.Length - brace - 2), out size))
                {
                    sb.Append(line.Substring(0, brace));
                    pl.Literals.Add(ReadExact(size));
                    continue;
                }
            }
            sb.Append(line);
            break;
        }
        pl.Text = sb.ToString();
        return pl;
    }

    private string ReadLineRaw()
    {
        StringBuilder sb = new StringBuilder();
        while (true)
        {
            int b = stream.ReadByte();
            if (b < 0) throw new Exception("连接被服务器关闭");
            if (b == '\r') continue;
            if (b == '\n') break;
            sb.Append((char)b);
        }
        return sb.ToString();
    }

    private byte[] ReadExact(int count)
    {
        byte[] buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buf, read, count - read);
            if (n <= 0) throw new Exception("读取邮件内容时连接中断");
            read += n;
        }
        return buf;
    }

    private void Write(string text)
    {
        byte[] data = Encoding.ASCII.GetBytes(text);
        stream.Write(data, 0, data.Length);
        stream.Flush();
    }
}

public class MailRow
{
    public uint Uid;
    public bool Seen;
    public string From;
    public string Subject;
    public string DateText;
}



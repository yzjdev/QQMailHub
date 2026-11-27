using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// 本地邮件缓存：exe 所在目录\maildata\cache\<账号>\
//   index.json        列表（uid / 发件人 / 主题 / 时间 / 已读）
//   body\<uid>.json   正文
public static class MailCache
{
    public static readonly string Root = Path.Combine(AppDir(), "maildata");
    public static readonly string CacheRoot = Path.Combine(Root, "cache");

    public static string AppDir()
    {
        return Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
    }

    public static string DirOf(string account)
    {
        return Path.Combine(CacheRoot, SafeName(account));
    }

    static string SafeName(string s)
    {
        StringBuilder sb = new StringBuilder();
        foreach (char c in (s ?? "unknown"))
            sb.Append(char.IsLetterOrDigit(c) || c == '@' || c == '.' || c == '-' || c == '_' ? c : '_');
        return sb.ToString();
    }

    // ---------------- 列表 ----------------

    public class Snapshot
    {
        public int Total;
        public string SavedAt = "";
        public List<MailRow> Rows = new List<MailRow>();
    }

    public static Snapshot Load(string account)
    {
        Snapshot snap = new Snapshot();
        try
        {
            string path = Path.Combine(DirOf(account), "index.json");
            if (!File.Exists(path)) return snap;
            Dictionary<string, object> root = (Dictionary<string, object>)Json.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (root.ContainsKey("total")) snap.Total = Convert.ToInt32(root["total"]);
            if (root.ContainsKey("savedAt")) snap.SavedAt = Convert.ToString(root["savedAt"]);
            object arr = root.ContainsKey("rows") ? root["rows"] : null;
            if (arr is List<object>)
            {
                foreach (object o in (List<object>)arr)
                {
                    if (!(o is Dictionary<string, object>)) continue;
                    Dictionary<string, object> d = (Dictionary<string, object>)o;
                    MailRow r = new MailRow();
                    r.Uid = (uint)Convert.ToInt64(d.ContainsKey("uid") ? d["uid"] : 0);
                    r.Seen = d.ContainsKey("seen") && Convert.ToBoolean(d["seen"]);
                    r.From = Mime.StripEntities(d.ContainsKey("from") ? Convert.ToString(d["from"]) : "");
                    r.Subject = Mime.StripEntities(d.ContainsKey("subject") ? Convert.ToString(d["subject"]) : "");
                    r.DateText = Mime.ShortDate(d.ContainsKey("date") ? Convert.ToString(d["date"]) : "");
                    if (r.Uid > 0) snap.Rows.Add(r);
                }
            }
            snap.Rows.Sort(delegate (MailRow a, MailRow b) { return b.Uid.CompareTo(a.Uid); });
        }
        catch (Exception ex) { Log.Write("读取邮件缓存失败: " + ex.Message); }
        return snap;
    }

    public static void Save(string account, int total, List<MailRow> rows)
    {
        try
        {
            string dir = DirOf(account);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            List<object> arr = new List<object>();
            foreach (MailRow r in rows)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["uid"] = (long)r.Uid;
                d["seen"] = r.Seen;
                d["from"] = r.From;
                d["subject"] = r.Subject;
                d["date"] = r.DateText;
                arr.Add(d);
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["account"] = account;
            root["total"] = total;
            root["savedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            root["rows"] = arr;
            AtomicWrite(Path.Combine(dir, "index.json"), Json.Stringify(root));
        }
        catch (Exception ex) { Log.Write("写入邮件缓存失败: " + ex.Message); }
    }

    // ---------------- 正文 ----------------

    public static MailBody LoadBody(string account, uint uid)
    {
        try
        {
            string path = Path.Combine(DirOf(account), "body", uid + ".json");
            if (!File.Exists(path)) return null;
            Dictionary<string, object> d = (Dictionary<string, object>)Json.Parse(File.ReadAllText(path, Encoding.UTF8));
            MailBody mb = new MailBody();
            mb.Subject = Mime.StripEntities(Str(d, "subject"));
            mb.FromName = Str(d, "fromName");
            mb.FromAddr = Str(d, "fromAddr");
            mb.When = Str(d, "when");
            mb.Text = Mime.StripEntities(Str(d, "text"));
            mb.Html = Str(d, "html");
            object att = d.ContainsKey("attachments") ? d["attachments"] : null;
            if (att is List<object>)
                foreach (object o in (List<object>)att) mb.Attachments.Add(Convert.ToString(o));
            return mb;
        }
        catch (Exception ex) { Log.Write("读取正文缓存失败 uid=" + uid + " : " + ex.Message); return null; }
    }

    public static void SaveBody(string account, uint uid, MailBody mb)
    {
        try
        {
            string dir = Path.Combine(DirOf(account), "body");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["subject"] = mb.Subject;
            d["fromName"] = mb.FromName;
            d["fromAddr"] = mb.FromAddr;
            d["when"] = mb.When;
            d["text"] = mb.Text;
            d["html"] = mb.Html;
            List<object> att = new List<object>();
            foreach (string a in mb.Attachments) att.Add(a);
            d["attachments"] = att;
            AtomicWrite(Path.Combine(dir, uid + ".json"), Json.Stringify(d));
        }
        catch (Exception ex) { Log.Write("写入正文缓存失败: " + ex.Message); }
    }

    public static int BodyCount(string account)
    {
        try
        {
            string dir = Path.Combine(DirOf(account), "body");
            if (!Directory.Exists(dir)) return 0;
            return Directory.GetFiles(dir, "*.json").Length;
        }
        catch { return 0; }
    }

    // ---------------- 工具 ----------------

    static string Str(Dictionary<string, object> d, string key)
    {
        return d.ContainsKey(key) ? Convert.ToString(d[key]) : "";
    }

    static void AtomicWrite(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        if (File.Exists(path)) File.Delete(path);
        File.Move(tmp, path);
    }
}



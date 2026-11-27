using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// 界面全部交给 WebView2（HTML/CSS/JS），C# 只负责 IMAP、缓存、账号和消息桥
public class AppForm : Form
{
    const string ImapHost = "imap.qq.com";
    const int ImapPort = 993;

    WebView2 web;
    bool webReady;

    List<SavedAccount> accounts = new List<SavedAccount>();
    ImapSession session;
    string account;
    int total;
    List<MailRow> mails = new List<MailRow>();
    int seqCursor;
    long selectedUid;
    bool busy;

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public AppForm()
    {
        Text = "QQ 邮箱";
        BackColor = Color.FromArgb(8, 13, 25);
        ForeColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        Rectangle wa = Screen.PrimaryScreen.WorkingArea;
        Size = new Size(
            Math.Min(1520, Math.Max(1120, wa.Width - 120)),
            Math.Min(960, Math.Max(700, wa.Height - 120)));
        MinimumSize = new Size(1120, 700);
        Location = new Point(
            wa.Left + Math.Max(0, (wa.Width - Width) / 2),
            wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true;
        try { Icon = new Icon(Path.Combine(MailCache.AppDir(), "app.ico")); } catch { }
        AutoScaleMode = AutoScaleMode.Dpi;

        web = new WebView2();
        web.Dock = DockStyle.Fill;
        web.BackColor = Color.FromArgb(8, 13, 25);
        web.CreationProperties = new CoreWebView2CreationProperties();
        try { web.CreationProperties.UserDataFolder = Path.Combine(MailCache.Root, "webview"); } catch { }
        web.CoreWebView2InitializationCompleted += WebInitDone;
        Controls.Add(web);

        Load += delegate { LoadAccounts(); };
        Shown += delegate
        {
            try { web.EnsureCoreWebView2Async(null); } catch { }
        };
        FormClosing += delegate
        {
            try { if (session != null) { session.Logout(); session.Dispose(); } } catch { }
        };
    }

    // ================= WebView2 =================

    void WebInitDone(object s, CoreWebView2InitializationCompletedEventArgs e)
    {
        if (!e.IsSuccess || web.CoreWebView2 == null)
        {
            Log.Write("WebView2 初始化失败: " + (e.InitializationException != null ? e.InitializationException.Message : "unknown"));
            MessageBox.Show(this, "WebView2 运行时不可用，请安装 Edge WebView2 Runtime。", "QQ 邮箱",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        CoreWebView2 core = web.CoreWebView2;
        core.Settings.IsScriptEnabled = true;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;

        core.WebMessageReceived += delegate (object s2, CoreWebView2WebMessageReceivedEventArgs ev)
        {
            try { OnMessage(ev.WebMessageAsJson); }
            catch (Exception ex) { Log.Write("处理界面消息失败: " + ex.Message); }
        };
        core.NewWindowRequested += delegate (object s2, CoreWebView2NewWindowRequestedEventArgs ev)
        {
            ev.Handled = true;
            try { Process.Start(ev.Uri); } catch { }
        };

        webReady = true;
        Log.Write("WebView2 就绪");
        ShowUi();
    }

    void ShowUi()
    {
        try
        {
            string dir = Path.Combine(MailCache.Root, "ui");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "index.html");
            Stream res = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.html");
            if (res == null)
            {
                File.WriteAllText(file, "<h1 style=\"font-family:sans-serif\">界面资源缺失</h1>", new UTF8Encoding(false));
            }
            else
            {
                using (res)
                {
                    byte[] data = new byte[res.Length];
                    int read = 0;
                    while (read < data.Length) read += res.Read(data, read, data.Length - read);
                    File.WriteAllBytes(file, data);
                }
            }
            web.CoreWebView2.Navigate(new Uri(file).AbsoluteUri);
        }
        catch (Exception ex) { Log.Write("加载界面失败: " + ex.Message); }
    }

    void Send(Dictionary<string, object> msg)
    {
        if (!webReady) return;
        try { web.CoreWebView2.PostWebMessageAsJson(Json.Stringify(msg)); }
        catch (Exception ex) { Log.Write("推送界面消息失败: " + ex.Message); }
    }

    void SendStatus(bool on)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["t"] = "status";
        d["on"] = on;
        d["text"] = on ? "已连接" : "未连接";
        Send(d);
    }

    void Toast(string text, bool bad)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["t"] = "toast";
        d["text"] = text;
        d["ok"] = !bad;
        Send(d);
    }

    void Ui(Action action)
    {
        try { BeginInvoke(action); } catch { }
    }

    // ================= 界面消息 =================

    void OnMessage(string json)
    {
        Dictionary<string, object> m;
        try { m = (Dictionary<string, object>)Json.Parse(json); } catch { return; }
        string cmd = Str(m, "cmd");
        switch (cmd)
        {
            case "ready":
                LoadAccounts();
                SendStatus(session != null);
                if (session != null) ShowCache();
                break;
            case "connect":
                ConnectSaved(Str(m, "email"));
                break;
            case "login":
                DoLogin(Str(m, "email"), Str(m, "code"));
                break;
            case "remove":
                RemoveAccount(Str(m, "email"));
                break;
            case "refresh":
                RefreshList();
                break;
            case "more":
                LoadMore();
                break;
            case "select":
                SelectMail((uint)Convert.ToInt64(m.ContainsKey("uid") ? m["uid"] : 0));
                break;
            case "disconnect":
                Disconnect();
                break;
        }
    }

    static string Str(Dictionary<string, object> d, string key)
    {
        object v;
        if (!d.TryGetValue(key, out v) || v == null) return "";
        return Convert.ToString(v);
    }

    // ================= 账号 =================

    void LoadAccounts()
    {
        accounts = AccountStore.Load();
        SendAccounts();
    }

    void SendAccounts()
    {
        List<object> list = new List<object>();
        foreach (SavedAccount a in accounts)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["email"] = a.Email;
            d["lastUsed"] = a.LastUsed;
            list.Add(d);
        }
        Dictionary<string, object> msg = new Dictionary<string, object>();
        msg["t"] = "accounts";
        msg["list"] = list;
        msg["current"] = account ?? "";
        Send(msg);
    }

    void RemoveAccount(string email)
    {
        AccountStore.Remove(email);
        if (account != null && account.Equals(email, StringComparison.OrdinalIgnoreCase)) Disconnect();
        LoadAccounts();
        Toast("已移除 " + email, false);
    }

    void DoLogin(string email, string code)
    {
        if (busy) return;
        string raw = email.Trim();
        if (raw.Length == 0) { Toast("请填写 QQ 号或完整邮箱", true); return; }
        if (code.Trim().Length == 0) { Toast("请填写授权码（不是 QQ 密码）", true); return; }
        string full = raw.Contains("@") ? raw : raw + "@qq.com";
        if (!full.EndsWith("@qq.com", StringComparison.OrdinalIgnoreCase)
            && !full.EndsWith("@foxmail.com", StringComparison.OrdinalIgnoreCase))
        {
            Toast("本工具面向 QQ 邮箱，请填写 xxx@qq.com", true);
            return;
        }
        ConnectCore(full, code, true);
    }

    void ConnectSaved(string email)
    {
        if (busy) return;
        if (session != null && account != null && account.Equals(email, StringComparison.OrdinalIgnoreCase)) return;
        if (session != null) Disconnect();
        string secret = AccountStore.GetSecret(email);
        if (string.IsNullOrEmpty(secret))
        {
            Toast("该账号授权码不可用，请重新添加", true);
            return;
        }
        ConnectCore(email, secret, false);
    }

    void ConnectCore(string email, string code, bool save)
    {
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            ImapSession ses = new ImapSession();
            int count;
            try
            {
                ses.Connect(ImapHost, ImapPort);
                ses.Login(email, code);
                count = ses.SelectInbox();
            }
            catch (Exception ex)
            {
                try { ses.Dispose(); } catch { }
                Log.Write("登录失败: " + ex.Message);
                Ui(delegate { busy = false; Toast("登录失败：" + ex.Message, true); });
                return;
            }
            Ui(delegate
            {
                if (session != null) { try { session.Logout(); session.Dispose(); } catch { } }
                session = ses;
                account = email;
                total = count;
                seqCursor = count + 1;
                mails.Clear();
                selectedUid = 0;
                busy = false;

                if (save)
                {
                    AccountStore.Upsert(email, code);
                    LoadAccounts();
                }
                else
                {
                    AccountStore.Touch(email);
                    LoadAccounts();
                }
                SendStatus(true);
                ShowCache();
                Toast("已连接 " + email, false);
            });
        });
    }

    void Disconnect()
    {
        if (session != null) { try { session.Logout(); } catch { } try { session.Dispose(); } catch { } }
        session = null;
        account = null;
        total = 0;
        seqCursor = 0;
        mails.Clear();
        selectedUid = 0;
        busy = false;
        SendStatus(false);
        SendAccounts();
    }

    // ================= 列表 =================

    void ShowCache()
    {
        if (account == null) return;
        MailCache.Snapshot snap = MailCache.Load(account);
        mails.Clear();
        mails.AddRange(snap.Rows);
        if (snap.Total > 0) total = snap.Total;
        if (seqCursor <= 0) seqCursor = total + 1;
        SendList();
    }

    void SendList()
    {
        Dictionary<string, object> msg = new Dictionary<string, object>();
        msg["t"] = "list";
        msg["total"] = total;
        msg["mails"] = RowsJson(mails);
        msg["hasMore"] = seqCursor > 1;
        Send(msg);
    }

    List<object> RowsJson(List<MailRow> rows)
    {
        List<object> list = new List<object>();
        foreach (MailRow r in rows)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["uid"] = (long)r.Uid;
            d["from"] = r.From;
            d["subject"] = r.Subject;
            d["date"] = r.DateText;
            d["seen"] = r.Seen;
            list.Add(d);
        }
        return list;
    }

    void RefreshList()
    {
        if (session == null || busy) return;
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<MailRow> fresh;
            int newTotal;
            try
            {
                newTotal = session.SelectInbox();
                int end = newTotal;
                int start = Math.Max(1, end - 19);
                fresh = session.FetchHeaders(start, end);
            }
            catch (Exception ex)
            {
                Ui(delegate { busy = false; Toast("刷新失败：" + ex.Message, true); });
                return;
            }
            Ui(delegate
            {
                busy = false;
                total = newTotal;
                if (seqCursor > total + 1 || seqCursor <= 1) seqCursor = Math.Max(1, total - 19);
                MergeRows(fresh);
                MailCache.Save(account, total, mails);
                SendList();
            });
        });
    }

    void LoadMore()
    {
        if (session == null || busy || seqCursor <= 1) return;
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            int end = seqCursor - 1;
            int start = Math.Max(1, end - 19);
            List<MailRow> older;
            try { older = session.FetchHeaders(start, end); }
            catch (Exception ex)
            {
                Ui(delegate { busy = false; Toast("加载失败：" + ex.Message, true); });
                return;
            }
            Ui(delegate
            {
                busy = false;
                seqCursor = start;
                MergeRows(older);
                MailCache.Save(account, total, mails);
                Dictionary<string, object> msg = new Dictionary<string, object>();
                msg["t"] = "more";
                msg["mails"] = RowsJson(older);
                msg["hasMore"] = seqCursor > 1;
                Send(msg);
            });
        });
    }

    void MergeRows(List<MailRow> fresh)
    {
        Dictionary<long, MailRow> map = new Dictionary<long, MailRow>();
        foreach (MailRow r in mails) map[(long)r.Uid] = r;
        foreach (MailRow r in fresh) map[(long)r.Uid] = r;
        mails.Clear();
        foreach (MailRow r in map.Values) mails.Add(r);
        mails.Sort(delegate (MailRow a, MailRow b) { return b.Uid.CompareTo(a.Uid); });
    }

    // ================= 正文 =================

    void SelectMail(uint uid)
    {
        MailRow row = null;
        foreach (MailRow r in mails) if (r.Uid == uid) { row = r; break; }
        if (row == null) return;
        selectedUid = uid;

        if (!row.Seen)
        {
            row.Seen = true;
            if (account != null) MailCache.Save(account, total, mails);
            Dictionary<string, object> s = new Dictionary<string, object>();
            s["t"] = "seen";
            s["uid"] = (long)uid;
            Send(s);
        }

        MailBody cached = account == null ? null : MailCache.LoadBody(account, uid);
        bool staleCid = cached != null && cached.Html != null
            && cached.Html.IndexOf("cid:", StringComparison.OrdinalIgnoreCase) >= 0 && session != null;
        if (cached != null && !staleCid)
        {
            SendMail(row, cached);
            if (string.IsNullOrEmpty(cached.Html) && session != null) BackfillHtml(row);
            return;
        }

        if (session == null) { Toast("未连接，无法读取正文", true); return; }
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            MailBody mb = null;
            try { mb = session.FetchBody(uid); }
            catch (Exception ex) { Log.Write("读取正文失败: " + ex.Message); }
            Ui(delegate
            {
                busy = false;
                if (mb == null) { Toast("服务器没有返回正文", true); return; }
                if (selectedUid != (long)uid) return;
                MailCache.SaveBody(account, uid, mb);
                SendMail(row, mb);
            });
        });
    }

    void BackfillHtml(MailRow row)
    {
        ThreadPool.QueueUserWorkItem(delegate
        {
            MailBody mb = null;
            try { mb = session.FetchBody(row.Uid); }
            catch { return; }
            if (mb == null || string.IsNullOrEmpty(mb.Html)) return;
            Ui(delegate
            {
                if (selectedUid != (long)row.Uid) return;
                MailCache.SaveBody(account, row.Uid, mb);
                SendMail(row, mb);
            });
        });
    }

    void SendMail(MailRow row, MailBody mb)
    {
        Dictionary<string, object> d = new Dictionary<string, object>();
        d["t"] = "mail";
        d["uid"] = (long)row.Uid;
        d["subject"] = string.IsNullOrEmpty(mb.Subject) ? row.Subject : mb.Subject;
        d["from"] = string.IsNullOrEmpty(mb.FromName) ? row.From : mb.FromName;
        d["fromAddr"] = mb.FromAddr;
        d["date"] = mb.When.Length > 0 ? Mime.ShortDate(mb.When) : row.DateText;
        d["html"] = string.IsNullOrEmpty(mb.Html) ? "" : BuildHtmlPage(mb.Html);
        d["text"] = Mime.CompactUrls(mb.Text);
        List<object> att = new List<object>();
        foreach (string a in mb.Attachments) att.Add(a);
        d["attachments"] = att;
        Send(d);
    }

    // ================= 正文 HTML =================

    static string SanitizeHtml(string html)
    {
        html = Regex.Replace(html, "<(script|iframe|object|embed|noscript)[^>]*>.*?</\\1>", "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        html = Regex.Replace(html, "<(script|iframe|object|embed|noscript|meta|base|link)[^>]*>", "",
            RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "\\son[a-z]+\\s*=\\s*(\"[^\"]*\"|'[^']*'|[^\\s>]+)", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, "javascript:", "", RegexOptions.IgnoreCase);
        return html;
    }

    static string BuildHtmlPage(string bodyHtml)
    {
        return "<!doctype html><html><head><meta charset=\"utf-8\"><style>"
             + "html,body{margin:0;padding:0;background:#fff;overflow-x:hidden;}"
             + "body{font:15px/1.8 'Microsoft YaHei UI','Segoe UI',sans-serif;color:#1f2937;padding:10px 14px 22px;"
             + "word-break:break-word;}"
             + "img{max-width:100%!important;height:auto!important;}"
             + "table{max-width:100%!important;border-collapse:collapse;}"
             + "body *{max-width:100%!important;box-sizing:border-box;}"
             + "td,th{word-break:break-word;}"
             + "pre{overflow-x:auto;max-width:100%;}"
             + "a{color:#2563eb;text-decoration:none;}"
             + "blockquote{margin:10px 0;padding-left:12px;border-left:3px solid #e5e7eb;color:#6b7280;}"
             + "</style></head><body>" + SanitizeHtml(bodyHtml) + "</body></html>";
    }

    // ================= 启动 =================

    [STAThread]
    public static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new AppForm());
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }
        catch { }
    }
}





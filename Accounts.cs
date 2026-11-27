using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

// 本地账号配置：存于 %APPDATA%\QQMailViewer\accounts.json
// 授权码用 Windows DPAPI（当前用户）加密，换机器/换用户无法解密，需重新添加
public class SavedAccount
{
    public string Email;
    public string LastUsed;
    public string SecretB64;
}

public static class AccountStore
{
    // 账号配置与邮件缓存一起放在 exe 所在目录的 maildata 下，便于整体拷贝
    private static readonly string Dir = MailCache.Root;
    private static readonly string FilePath = Path.Combine(Dir, "accounts.json");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("QQMailViewer.v1");

    // 旧位置（%APPDATA%\QQMailViewer）存在时迁移过来，一次性
    static AccountStore()
    {
        try
        {
            string old = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "QQMailViewer", "accounts.json");
            if (!File.Exists(FilePath) && File.Exists(old))
            {
                if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
                File.Copy(old, FilePath);
                Log.Write("账号配置已迁移到 exe 目录: " + FilePath);
            }
        }
        catch (Exception ex) { Log.Write("迁移账号配置失败: " + ex.Message); }
    }

    public static string Path_ { get { return FilePath; } }

    public static List<SavedAccount> Load()
    {
        List<SavedAccount> list = new List<SavedAccount>();
        try
        {
            if (!File.Exists(FilePath)) return list;
            string text = File.ReadAllText(FilePath, Encoding.UTF8);
            Dictionary<string, object> root = (Dictionary<string, object>)Json.Parse(text);
            object arr = root.ContainsKey("accounts") ? root["accounts"] : null;
            if (arr == null) return list;

            foreach (object item in (List<object>)arr)
            {
                Dictionary<string, object> d = (Dictionary<string, object>)item;
                SavedAccount a = new SavedAccount();
                a.Email = Str(d, "email");
                a.LastUsed = Str(d, "lastUsed");
                a.SecretB64 = Str(d, "secret");
                if (!string.IsNullOrEmpty(a.Email)) list.Add(a);
            }
        }
        catch (Exception ex) { Log.Write("读取账号配置失败: " + ex.Message); }
        return list;
    }

    private static string Str(Dictionary<string, object> d, string key)
    {
        object v;
        if (!d.TryGetValue(key, out v) || v == null) return "";
        return Convert.ToString(v);
    }

    public static void Save(List<SavedAccount> list)
    {
        try
        {
            if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
            List<object> arr = new List<object>();
            foreach (SavedAccount a in list)
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["email"] = a.Email;
                d["lastUsed"] = a.LastUsed;
                d["secret"] = a.SecretB64;
                arr.Add(d);
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["version"] = 1;
            root["accounts"] = arr;
            string json = Json.Stringify(root);
            File.WriteAllText(FilePath, json, new UTF8Encoding(false));
        }
        catch (Exception ex) { Log.Write("保存账号配置失败: " + ex.Message); }
    }

    public static void Upsert(string email, string code)
    {
        List<SavedAccount> list = Load();
        SavedAccount target = null;
        foreach (SavedAccount a in list)
            if (string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase)) { target = a; break; }
        if (target == null)
        {
            target = new SavedAccount();
            target.Email = email;
            list.Add(target);
        }
        target.SecretB64 = Protect(code);
        target.LastUsed = Now();
        Save(list);
    }

    public static void Touch(string email)
    {
        List<SavedAccount> list = Load();
        foreach (SavedAccount a in list)
            if (string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                a.LastUsed = Now();
                break;
            }
        Save(list);
    }

    public static void Remove(string email)
    {
        List<SavedAccount> list = Load();
        for (int i = list.Count - 1; i >= 0; i--)
            if (string.Equals(list[i].Email, email, StringComparison.OrdinalIgnoreCase)) list.RemoveAt(i);
        Save(list);
    }

    public static string GetSecret(string email)
    {
        List<SavedAccount> list = Load();
        foreach (SavedAccount a in list)
        {
            if (string.Equals(a.Email, email, StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(a.SecretB64)) return null;
                return Unprotect(a.SecretB64);
            }
        }
        return null;
    }

    private static string Now()
    {
        return DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    }

    private static string Protect(string plain)
    {
        byte[] data = Encoding.UTF8.GetBytes(plain);
        byte[] enc = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(enc);
    }

    private static string Unprotect(string b64)
    {
        try
        {
            byte[] enc = Convert.FromBase64String(b64);
            byte[] data = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex)
        {
            Log.Write("解密授权码失败: " + ex.Message);
            return null;
        }
    }
}

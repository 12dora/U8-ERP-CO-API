using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // 读运行目录里的文件：config.json 的 JSON、secret.hex、sql.json。
    internal sealed partial class BridgeConfig
    {
        static void LoadSql(BridgeConfig cfg)
        {
            if (!File.Exists(Paths.SqlFile))
            {
                return;
            }
            Dictionary<string, object> map = ReadObject(Paths.SqlFile);
            RejectUnknown(map, SqlKeys, "sql.json");
            cfg.SqlUser = NeedString(map, "user");
            cfg.SqlPassword = NeedString(map, "password");
            // 拒绝 sa，避免误把特权登录写进配置。
            if (string.Equals(cfg.SqlUser, "sa", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("sql.json 禁止使用 sa");
            }
            if (cfg.SqlUser.IndexOf(';') >= 0 || cfg.SqlPassword.IndexOf(';') >= 0)
            {
                throw new InvalidOperationException("sql.json 的用户或口令含分号");
            }
        }

        static byte[] ReadSecret(string path)
        {
            if (!File.Exists(path))
            {
                throw new InvalidOperationException("缺少 secret.hex");
            }
            string text = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (text.Length > 0 && text[0] == '\uFEFF')
            {
                text = text.Substring(1).Trim();
            }
            byte[] raw = Crypto.ParseHexLower(text);
            if (raw == null || raw.Length != 32)
            {
                throw new InvalidOperationException("secret.hex 必须是 64 位小写十六进制");
            }
            return raw;
        }

        static Dictionary<string, object> ReadObject(string path)
        {
            if (!File.Exists(path))
            {
                throw new InvalidOperationException("缺少 " + path);
            }
            string text = File.ReadAllText(path, Encoding.UTF8);
            object obj;
            try
            {
                obj = new JavaScriptSerializer().DeserializeObject(text);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException(Path.GetFileName(path) + " 不是有效的 JSON：" + ex.Message);
            }
            Dictionary<string, object> map = obj as Dictionary<string, object>;
            if (map == null)
            {
                throw new InvalidOperationException(Path.GetFileName(path) + " 必须是 JSON 对象");
            }
            return map;
        }

        static void RejectUnknown(Dictionary<string, object> map, string[] known, string file)
        {
            foreach (string key in map.Keys)
            {
                if (!Listed(known, key))
                {
                    throw new InvalidOperationException(file + " 含未知字段 " + key);
                }
            }
        }

        static bool Listed(string[] known, string key)
        {
            for (int i = 0; i < known.Length; i++)
            {
                if (known[i] == key)
                {
                    return true;
                }
            }
            return false;
        }
    }
}

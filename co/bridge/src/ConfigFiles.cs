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
            UseSql(cfg, SqlObject(File.ReadAllText(Paths.SqlFile, Encoding.UTF8)));
        }

        // JSON 解析器的报错带原文（含密码），这里不带出来。
        static Dictionary<string, object> SqlObject(string text)
        {
            try
            {
                return AdminRoot.JsonObject(text, "config_invalid", "sql.json");
            }
            catch (AdminRefusal ex)
            {
                throw new InvalidOperationException(ex.Message);
            }
        }

        // 专用登录的唯一校验：sql.json 和 --database 的标准输入都走这里，通过后记进 cfg。报错不含密码。
        internal static void UseSql(BridgeConfig cfg, Dictionary<string, object> map)
        {
            RejectUnknown(map, SqlKeys, "sql.json");
            cfg.SqlUser = NeedString(map, "user");
            cfg.SqlPassword = NeedString(map, "password");
            CheckSqlUser(cfg.SqlUser);
            if (cfg.SqlPassword.IndexOf(';') >= 0)
            {
                throw new InvalidOperationException("sql.json 的密码不能含分号");
            }
            cfg.SqlServer = OptionalString(map, "server", null);
            if (cfg.SqlServer != null)
            {
                ConfigRules.CheckSqlServer(cfg.SqlServer);
            }
        }

        // 登录名的唯一校验（sql.json、--database 的标准输入和 --user）。连接串解析器会去掉首尾空白、把开头的引号当引用符，
        // 这类写法一律拒绝，之后才能按字面比较 sa。
        internal static void CheckSqlUser(string user)
        {
            if (!PlainLogin(user))
            {
                throw new InvalidOperationException(
                    "登录名无效：写 SQL Server 登录名，1 到 128 个字符，首尾不能有空白，不能以引号开头，不能含分号、反斜杠和控制字符");
            }
            // 拒绝 sa，避免误把特权登录写进配置。
            if (string.Equals(user, "sa", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("sql.json 禁止使用 sa");
            }
        }

        static bool PlainLogin(string user)
        {
            if (user.Length == 0 || user.Length > 128 || user != user.Trim() || user[0] == '"' || user[0] == '\'')
            {
                return false;
            }
            foreach (char c in user)
            {
                if (c == ';' || c == '\\' || char.IsControl(c))
                {
                    return false;
                }
            }
            return true;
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

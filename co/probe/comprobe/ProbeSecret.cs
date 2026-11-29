using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace U8Co
{
    // 不能出现在输出里、也不能进变量表的字符串，全进程一份规则（ProbeOut、NetOut、ProbeRun.Put 都用这里）：
    // 1) 登记过的整串（操作员口令、登录连接串、UFSystem 连接串、ConnString4Dn）和从连接串里拆出的数据库口令，不分大小写；
    // 2) 像连接串的字符串：含 Password= / Pwd= / User ID=（不分大小写）。
    // 结果字符串命中就整个换成 ***；报错原文里就地换成 ***。
    internal static class ProbeSecret
    {
        static readonly Regex ConnLike = new Regex(@"(?i)(password|pwd|user\s+id)\s*=");
        static readonly List<string> Hidden = new List<string>();

        public static void Hide(string text)
        {
            if (text == null || text.Length == 0)
            {
                return;
            }
            lock (Hidden)
            {
                if (!Hidden.Contains(text))
                {
                    Hidden.Add(text);
                }
            }
        }

        // 连接串整串登记，另把其中的 Password / Pwd 值单独登记（ADO 打开后会重排键、改大小写，整串比对不够）。
        public static void HideConn(string conn)
        {
            Hide(conn);
            try
            {
                DbConnectionStringBuilder b = new DbConnectionStringBuilder();
                b.ConnectionString = conn ?? "";
                foreach (string key in new string[] { "Password", "Pwd" })
                {
                    object value;
                    if (b.TryGetValue(key, out value))
                    {
                        Hide(Convert.ToString(value));
                    }
                }
            }
            catch (ArgumentException)
            {
                // 解析不了就只登记整串；出错不回显原文。
            }
        }

        // 判一个对象是否带密时用：像连接串，或整值就是登记过的串，或含有足够长（≥ MinInside 个字符）的登记串。
        // 短口令（如 4 位数字）做子串匹配会把普通单据字段误判成带密，这里不用。
        const int MinInside = 8;

        public static bool IsSecretValue(string text)
        {
            if (text == null || text.Length == 0)
            {
                return false;
            }
            if (ConnLike.IsMatch(text))
            {
                return true;
            }
            lock (Hidden)
            {
                foreach (string item in Hidden)
                {
                    bool whole = string.Equals(text, item, StringComparison.OrdinalIgnoreCase);
                    if (whole || (item.Length >= MinInside && text.IndexOf(item, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static bool IsSecret(string text)
        {
            if (text == null || text.Length == 0)
            {
                return false;
            }
            if (ConnLike.IsMatch(text))
            {
                return true;
            }
            lock (Hidden)
            {
                foreach (string item in Hidden)
                {
                    if (text.IndexOf(item, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public static string Replace(string text)
        {
            if (text == null)
            {
                return "";
            }
            lock (Hidden)
            {
                foreach (string item in Hidden)
                {
                    text = Regex.Replace(text, Regex.Escape(item), "***", RegexOptions.IgnoreCase);
                }
            }
            return text;
        }
    }
}

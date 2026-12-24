using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生成凭证的类别（dsign）的唯一属主。调用方给了 sign：须存在且不是调整期类别。没给：依次取首选名称中账套有的；
    // 都没有时账套只有一个非调整期类别就用它；有几个时不猜，409 请调用方用 sign 指定，并列出可用的类别。
    internal static class GlSign
    {
        const string ListSql = "select csign, convert(varchar(4), isnull(iAdjustFlag,0)) as adj from dsign order by isignseq, csign";
        const string OneSql = "select csign, convert(varchar(4), isnull(iAdjustFlag,0)) as adj from dsign where csign=?";

        public static string Resolve(object conn, string asked, params string[] preferred)
        {
            // 给了 sign 就按类别字查。
            return Pick(Usable(asked.Length > 0 ? Rows.Query(conn, OneSql, new object[] { asked }, 1) : All(conn)), asked, preferred);
        }

        // 交给 U8 制单引擎的暂定类别：定得下来就用定下来的，定不下来用首选名称；最后的类别仍由 Resolve 定（分录出来以后才知道收付）。
        public static string Tentative(object conn, string asked, string preferred)
        {
            return asked.Length > 0 ? asked : Default(Usable(All(conn)), preferred) ?? preferred;
        }

        // 账套只有一个非调整期类别时返回它，否则返回 null。
        public static string Only(object conn)
        {
            return Default(Usable(All(conn)));
        }

        static List<Dictionary<string, object>> All(object conn)
        {
            return Rows.Query(conn, ListSql, new object[0], int.MaxValue);
        }

        // 非调整期类别，保持行的顺序（类别序号）。纯函数，--selftest 用。
        internal static List<string> Usable(List<Dictionary<string, object>> rows)
        {
            List<string> list = new List<string>();
            foreach (Dictionary<string, object> row in rows)
            {
                string sign = CoRows.Col(row, "csign").Trim();
                if (sign.Length > 0 && CoRows.Col(row, "adj").Trim() != "1")
                {
                    list.Add(sign);
                }
            }
            return list;
        }

        // 纯函数，--selftest 用。
        internal static string Pick(List<string> usable, string asked, params string[] preferred)
        {
            if (asked.Length > 0)
            {
                string known = Find(usable, asked);
                if (known == null)
                {
                    throw GlState.Refuse("凭证类别 " + asked + " 不存在或是调整期凭证类别");
                }
                return asked;
            }
            string sign = Default(usable, preferred);
            if (sign == null)
            {
                throw GlState.Refuse(usable.Count == 0 ? "账套没有可用的凭证类别，请在 U8 里设置"
                    : "无法确定缺省的凭证类别，请用 sign 指定（可用：" + string.Join("、", usable.ToArray()) + "）");
            }
            return sign;
        }

        static string Default(List<string> usable, params string[] preferred)
        {
            foreach (string name in preferred)
            {
                string known = Find(usable, name);
                if (known != null)
                {
                    return known;
                }
            }
            return usable.Count == 1 ? usable[0] : null;
        }

        // 数据库按不分大小写比较类别字，这里相同。
        static string Find(List<string> usable, string name)
        {
            return usable.Find(delegate(string s) { return string.Equals(s, name, StringComparison.OrdinalIgnoreCase); });
        }
    }

    // 总账凭证的排程锁键（DocLocks）的唯一属主。锁键在入队前就要定，那时查不到账套有哪些凭证类别，
    // 所以新凭证编号只用一把键，不分类别：凡是给总账凭证取号的写入（新增、复制、冲销、结转、整理、应收应付和存货核算制单）都持它。
    internal static class GlLocks
    {
        public const string New = "new:gl";

        // 一张已有的凭证："gl:<年>:<期间>:<类别>:<号>"。
        public static string Voucher(string year, object period, object sign, object no)
        {
            return "gl:" + year + ":" + Requests.KeyPart(period) + ":" + Requests.KeyPart(sign) + ":" + Requests.KeyPart(no);
        }
    }
}

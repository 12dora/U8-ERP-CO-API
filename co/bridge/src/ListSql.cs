using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // vouchers/list 的 SQL。标识符和表达式只来自 ListKind；调用方的值只进 ? 参数。
    internal static class ListSql
    {
        // 文本筛选：键、列、比较片段。
        static readonly string[] TextKeys = new string[]
        {
            "code", "code_from", "code_to", "cus_code", "ven_code", "wh_code", "dep_code", "person_code", "maker"
        };
        static readonly int[] TextCols = new int[]
        {
            ListKind.Code, ListKind.Code, ListKind.Code, ListKind.Cus, ListKind.Ven, ListKind.Wh, ListKind.Dep,
            ListKind.Person, ListKind.Maker
        };
        static readonly string[] TextOps = new string[]
        {
            " = ?", " >= ?", " <= ?", " = ?", " = ?", " = ?", " = ?", " = ?", " = ?"
        };
        static readonly string[] DateKeys = new string[] { "date_from", "date_to" };
        // changed_since 的行版本比较，列表、现存量、货位流水共用。
        internal const string Newer = " > CONVERT(binary(8), CONVERT(bigint, ?))";
        internal static readonly string[] DateOps = new string[]
        {
            " >= CONVERT(date, ?, 23)", " < DATEADD(day, 1, CONVERT(date, ?, 23))"
        };
        static readonly string[] FlagKeys = new string[] { "verified", "closed", "red" };

        // 公共列：响应键与 ListKind 列一一对应（id、verified、closed、red、ufts 另算）。
        static readonly string[] CommonKeys = new string[]
        {
            "code", "doc_date", "cus_code", "ven_code", "wh_code", "dep_code", "person_code", "maker",
            "verifier", "verified_at", "closer"
        };
        static readonly int[] CommonCols = new int[]
        {
            ListKind.Code, ListKind.Date, ListKind.Cus, ListKind.Ven, ListKind.Wh, ListKind.Dep, ListKind.Person,
            ListKind.Maker, ListKind.Verifier, ListKind.VerifiedAt, ListKind.Closer
        };

        public static readonly string[] KeyOnlyKeys = new string[] { "id", "code", "ufts" };

        public static string[] FullKeys(ListKind kind)
        {
            List<string> keys = new List<string>();
            keys.Add("id");
            keys.AddRange(CommonKeys);
            keys.Add("verified");
            keys.Add("closed");
            keys.Add("red");
            keys.Add("ufts");
            keys.AddRange(kind.ExtraKeys);
            return keys.ToArray();
        }

        // { 物理列, 响应键 }：公共列和附加列的表达式读了哪些列（APPLY 给出的列追到子查询里）。字段权限按物理列登记，响应用通用键名。
        // id、verified、closed、red、ufts 是主键、状态和行版本，不是单据字段，不在内。
        internal static List<string[]> ColumnKeys(ListKind kind)
        {
            Dictionary<string, string> applied = PermColumnSql.Applied(kind[ListKind.Apply]);
            List<string[]> pairs = new List<string[]>();
            for (int i = 0; i < CommonCols.Length; i++)
            {
                AddColumns(pairs, applied, kind[CommonCols[i]], CommonKeys[i]);
            }
            foreach (string[] item in PermColumnSql.Items(kind[ListKind.Extra]))
            {
                AddColumns(pairs, applied, item[0], item[1]);
            }
            return pairs;
        }

        static void AddColumns(List<string[]> pairs, Dictionary<string, string> applied, string expr, string key)
        {
            foreach (string[] one in PermColumnSql.Refs(expr))
            {
                string inner;
                if (applied.TryGetValue(one[0] + "." + one[1], out inner))
                {
                    AddColumns(pairs, new Dictionary<string, string>(), inner, key);
                }
                else
                {
                    pairs.Add(new string[] { one[1], key });
                }
            }
        }

        // 校验 filter 对象；返回只含非 null 键的副本。该类型没有对应列的键 400。
        public static Dictionary<string, object> CheckFilters(ListKind kind, Dictionary<string, object> filter)
        {
            Dictionary<string, object> clean = new Dictionary<string, object>(StringComparer.Ordinal);
            if (filter == null)
            {
                return clean;
            }
            foreach (KeyValuePair<string, object> pair in filter)
            {
                if (pair.Value == null)
                {
                    continue;
                }
                if (!ListSourceFilter.Owns(pair.Key))
                {
                    clean[pair.Key] = CheckOne(kind, pair.Key, filter);
                }
            }
            ListSourceFilter.Parse(kind, filter, clean);
            return clean;
        }

        static object CheckOne(ListKind kind, string key, Dictionary<string, object> filter)
        {
            string label = "filter." + key;
            int at = Array.IndexOf(TextKeys, key);
            if (at >= 0 || key == ListLineFilters.InventoryKey)
            {
                RequireColumn((at >= 0 && kind.Has(TextCols[at])) || ListLineFilters.Column(kind, key) != null, key);
                return ListArgs.OptText(filter, key, label);
            }
            if (key == ListBomType.Key)
            {
                return ListBomType.Parse(kind, filter);
            }
            if (Array.IndexOf(DateKeys, key) >= 0)
            {
                return CheckDate(ListArgs.OptText(filter, key, label), label);
            }
            if (Array.IndexOf(FlagKeys, key) >= 0)
            {
                RequireColumn(FlagSql(kind, key) != null, key);
                return ListArgs.OptBool(filter, key, label);
            }
            throw new BridgeException(400, "bad_request", "未知筛选字段 " + ListArgs.Clip(key));
        }

        static void RequireColumn(bool present, string key)
        {
            if (!present)
            {
                throw new BridgeException(400, "bad_request", "该单据类型不支持筛选字段 " + key);
            }
        }

        internal static string CheckDate(string text, string label)
        {
            DateTime day;
            if (text == null || text.Length != 10 || !Requests.TryDay(text, out day))
            {
                throw new BridgeException(400, "bad_request", label + " 必须是 yyyy-MM-dd 日期" + Requests.LatestDay);
            }
            return text;
        }

        static string FlagSql(ListKind kind, string key)
        {
            if (key == "verified")
            {
                return kind.VerifiedSql();
            }
            if (key == "closed")
            {
                return kind.ClosedSql();
            }
            return kind[ListKind.Red];
        }

        // SELECT TOP (?) … FROM head h [APPLY] WHERE [类型条件 AND] h.id > ? [筛选] [变更] ORDER BY h.id
        public static string Vouchers(ListArgs args, List<object> ps, WorkContext ctx)
        {
            ListKind kind = args.Kind;
            string id = "h." + kind[ListKind.Id];
            ps.Add(args.Limit + 1);
            StringBuilder sb = new StringBuilder("SELECT TOP (?) ");
            sb.Append(args.KeysOnly ? KeySelect(kind) : FullSelect(kind, ctx));
            sb.Append(" FROM ").Append(kind[ListKind.Head]).Append(" h").Append(ApplyOf(kind, ctx, ps));
            sb.Append(" WHERE ");
            if (kind.Has(ListKind.Cond))
            {
                sb.Append(kind[ListKind.Cond]).Append(" AND ");
            }
            sb.Append(id).Append(" > ?");
            ps.Add(args.After);
            AppendFilters(sb, kind, args.Filters, ps, ctx);
            AppendSince(sb, kind, args.Since, ps);
            // 数据权限：受控对象的条件，表体对象按「表体为空或有一行放行」。
            PermHook.Where(sb, ps, ctx, "h");
            sb.Append(" ORDER BY ").Append(id);
            return sb.ToString();
        }

        static string KeySelect(ListKind kind)
        {
            return "h." + kind[ListKind.Id] + " AS id, " + kind[ListKind.Code] + " AS code, "
                + UftsSql(kind) + " AS ufts";
        }

        internal static string FullSelect(ListKind kind)
        {
            return FullSelect(kind, null);
        }

        internal static string FullSelect(ListKind kind, WorkContext ctx)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("h.").Append(kind[ListKind.Id]).Append(" AS id");
            for (int i = 0; i < CommonKeys.Length; i++)
            {
                sb.Append(", ").Append(kind[CommonCols[i]] ?? "NULL").Append(" AS ").Append(CommonKeys[i]);
            }
            sb.Append(", ").Append(kind.VerifiedSql()).Append(" AS verified");
            sb.Append(", ").Append(kind.ClosedSql() ?? "NULL").Append(" AS closed");
            sb.Append(", ").Append(kind[ListKind.Red] ?? "NULL").Append(" AS red");
            sb.Append(", ").Append(UftsSql(kind)).Append(" AS ufts");
            if (kind.Has(ListKind.Extra))
            {
                sb.Append(", ").Append(TaxInvoiceNo.FillExtra(kind[ListKind.Extra], ctx));
            }
            return sb.ToString();
        }

        // 表体有 rowversion 的类型取 max(表头, 表体)，下游只回写表体时也能看到变化；另有行版本表的类型（ListSince）一并取大。
        static string UftsSql(ListKind kind)
        {
            string head = "h." + kind[ListKind.Ufts];
            string own = !kind.HasBodyUfts ? head : "CASE WHEN b.bu > " + head + " THEN b.bu ELSE " + head + " END";
            return "CONVERT(varchar(20), CONVERT(bigint, " + ListSince.Max(kind, own) + "))";
        }

        internal static string ApplyOf(ListKind kind)
        {
            return ApplyOf(kind, null, null);
        }

        // sale_invoice 的 APPLY 带 {FILTER}：把表体存货/仓库等记录权限接到行上，没有权限的行不进 open_amount / amount。
        internal static string ApplyOf(ListKind kind, WorkContext ctx, List<object> ps)
        {
            if (kind.Has(ListKind.Apply))
            {
                return FillApply(kind, ctx, ps);
            }
            if (!kind.HasBodyUfts)
            {
                return "";
            }
            return " OUTER APPLY (SELECT MAX(d." + kind[ListKind.BodyUfts] + ") AS bu FROM " + kind[ListKind.Body]
                + " d WHERE d." + kind[ListKind.BodyFk] + " = h." + kind[ListKind.Id] + ") b";
        }

        static string FillApply(ListKind kind, WorkContext ctx, List<object> ps)
        {
            string apply = kind[ListKind.Apply];
            const string mark = "{FILTER}";
            int at = apply.IndexOf(mark, StringComparison.Ordinal);
            if (at < 0)
            {
                return apply;
            }
            string extra = LineFilter(kind, ctx, ps);
            return apply.Substring(0, at) + extra + apply.Substring(at + mark.Length);
        }

        static string LineFilter(ListKind kind, WorkContext ctx, List<object> ps)
        {
            if (ctx == null || ctx.Perm == null || ps == null)
            {
                return "";
            }
            StringBuilder sb = new StringBuilder();
            ReportsMfgPerm.ApplyBody(sb, ps, ctx, "voucher:" + kind[ListKind.Name], "b");
            return sb.ToString();
        }

        internal static void AppendFilters(StringBuilder sb, ListKind kind, Dictionary<string, object> filters, List<object> ps,
            WorkContext ctx)
        {
            for (int i = 0; i < TextKeys.Length; i++)
            {
                object value;
                if (filters.TryGetValue(TextKeys[i], out value) && kind.Has(TextCols[i]))
                {
                    sb.Append(" AND ").Append(kind[TextCols[i]]).Append(TextOps[i]);
                    ps.Add(value);
                }
            }
            for (int i = 0; i < DateKeys.Length; i++)
            {
                object value;
                if (filters.TryGetValue(DateKeys[i], out value))
                {
                    sb.Append(" AND ").Append(kind[ListKind.Date]).Append(DateOps[i]);
                    ps.Add(value);
                }
            }
            for (int i = 0; i < FlagKeys.Length; i++)
            {
                object value;
                if (filters.TryGetValue(FlagKeys[i], out value))
                {
                    sb.Append(" AND ").Append(FlagWhere(FlagSql(kind, FlagKeys[i]), (bool)value));
                }
            }
            ListBomType.Append(sb, kind, filters);
            ListLineFilters.Append(sb, kind, filters, ps);
            ListSourceFilter.Append(sb, kind, filters, ps, ctx);
        }

        // 红字列可能为 NULL，按 0 算。
        static string FlagWhere(string expr, bool wanted)
        {
            if (wanted)
            {
                return expr + " = 1";
            }
            return "ISNULL(" + expr + ", 0) = 0";
        }

        static void AppendSince(StringBuilder sb, ListKind kind, string since, List<object> ps)
        {
            if (since == null)
            {
                return;
            }
            sb.Append(" AND (h.").Append(kind[ListKind.Ufts]).Append(Newer);
            ps.Add(since);
            if (kind.HasBodyUfts)
            {
                sb.Append(" OR EXISTS (SELECT 1 FROM ").Append(kind[ListKind.Body]).Append(" d2 WHERE d2.")
                    .Append(kind[ListKind.BodyFk]).Append(" = h.").Append(kind[ListKind.Id]).Append(" AND d2.")
                    .Append(kind[ListKind.BodyUfts]).Append(Newer).Append(")");
                ps.Add(since);
            }
            ListSince.AppendOthers(sb, kind, since, ps);
            sb.Append(")");
        }
    }
}

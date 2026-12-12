using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 系统选项 options 的参数。字段名由 Requests.ReportSpecs 把关（不收 after、limit），这里只校验取值，登录前抛 400。
    internal sealed class OptionsArgs
    {
        public string SysId = ReportsOptionsReq.DefaultSystem;
        // 选项名；空数组表示全部。
        public string[] Names = new string[0];
        // 0 表示当前选项（AccInformation）；否则只读该年度的分年度选项（AccInformation_Year）。
        public int Year;
    }

    internal static class ReportsOptionsReq
    {
        internal const string Name = "options";
        internal const string DefaultSystem = "GL";
        internal const int MaxNames = 200;
        const int NameMax = 60;

        // { 子系统 cSysID, U8「选项查询」功能 id, 权限名 }。功能 id 按 U8 授权目录；目录里没有选项查询功能的子系统不开放。
        internal static readonly string[][] Systems = new string[][]
        {
            new string[] { "GL", "GL010801", "总账选项" }, new string[] { "AR", "AR0808", "应收款管理选项" },
            new string[] { "AP", "AP0808", "应付款管理选项" }, new string[] { "SA", "SA0201", "销售选项" },
            new string[] { "PU", "PU0205", "采购选项" }, new string[] { "ST", "ST0000001", "库存选项" },
            new string[] { "IA", "IA000001", "存货核算选项" }, new string[] { "CA", "CA010101", "成本管理选项" }
        };

        // 权限规则键：总账（缺省）report:options，其余 report:options:<子系统小写>。
        internal static string KeyOf(string sysId)
        {
            return sysId == DefaultSystem ? "report:" + Name : "report:" + Name + ":" + (sysId ?? "").ToLowerInvariant();
        }

        internal static string RuleKey(Dictionary<string, object> body)
        {
            object raw = Requests.Field(body, "sys_id");
            return KeyOf(raw == null ? DefaultSystem : raw as string);
        }

        internal static OptionsArgs Parse(Dictionary<string, object> body)
        {
            OptionsArgs a = new OptionsArgs();
            object sys = Requests.Field(body, "sys_id");
            if (sys != null)
            {
                a.SysId = sys as string;
                if (!Known(a.SysId))
                {
                    throw GlReq.Bad("sys_id 只能是 GL、AR、AP、SA、PU、ST、IA 或 CA", "sys_id");
                }
            }
            a.Names = OptionNames(Requests.Field(body, "names"));
            object year = Requests.Field(body, "fiscal_year");
            a.Year = year == null ? 0 : GlReq.IntIn(year, "fiscal_year", 2000, 2099);
            return a;
        }

        static bool Known(string sysId)
        {
            foreach (string[] one in Systems)
            {
                if (one[0] == sysId)
                {
                    return true;
                }
            }
            return false;
        }

        static string[] OptionNames(object raw)
        {
            if (raw == null)
            {
                return new string[0];
            }
            string message = "names 必须是 1 到 " + MaxNames.ToString(CultureInfo.InvariantCulture)
                + " 个选项名（每个 1 到 60 个字符，不含控制字符）";
            IList list = raw as IList;
            if (list == null || list.Count < 1 || list.Count > MaxNames)
            {
                throw GlReq.Bad(message, "names");
            }
            string[] names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                text = text == null ? "" : text.Trim();
                if (text.Length == 0 || text.Length > NameMax || HasControl(text))
                {
                    throw GlReq.Bad(message, FieldPath.Item("names", i));
                }
                names[i] = text;
            }
            return names;
        }

        static bool HasControl(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsControl(text[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }

    // 系统选项（只读，U8 各模块「选项」）：按子系统列出 AccInformation 的选项名、标题、类型、原始值和缺省值。
    // 值不做类型转换（U8 的布尔值写法不统一，空值表示取缺省值，由调用方按需解释）。口令、密钥类选项不返回值。
    // AR / AP 另给 writeoff_by_line：核销方式是否按行核销（WriteoffSql.LineMode），即 arap/writeoff 收不收按行项。
    internal static class ReportsOptions
    {
        const string Select = "SELECT cName name, cID id, cCaption caption, cType type, cValue value, cDefault def, "
            + "bVisible visible, bEnable enabled FROM ";
        const int MaxRows = 5000;

        // 选项名含这些片段（不分大小写）的按口令、密钥处理。
        static readonly string[] SecretParts = new string[] { "pwd", "password", "passwd", "psw", "secret", "key" };

        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            OptionsArgs q = ReportsOptionsReq.Parse(ctx.Item.Body);
            List<object> args = new List<object>();
            string sql = Sql(q, args);
            List<object> items = new List<object>();
            foreach (Dictionary<string, object> row in Rows.Query(ctx.Conn, sql, args.ToArray(), MaxRows))
            {
                items.Add(Item(row));
            }
            Dictionary<string, object> body = Reports.Body();
            body["sys_id"] = q.SysId;
            body["fiscal_year"] = q.Year > 0 ? (object)q.Year : null;
            body["items"] = items;
            if (q.SysId == "AR" || q.SysId == "AP")
            {
                // 核销能否按行落账（arap/writeoff 的 line_id），按当前选项，不看 fiscal_year、names。
                body["writeoff_by_line"] = WriteoffSql.LineMode(ctx.Conn, q.SysId);
            }
            return ApiResult.Ok(body);
        }

        // ? 顺序：子系统、年度（有时）、选项名。
        internal static string Sql(OptionsArgs q, List<object> args)
        {
            StringBuilder sql = new StringBuilder(Select);
            sql.Append(q.Year > 0 ? "AccInformation_Year" : "AccInformation").Append(" WHERE cSysID=?");
            args.Add(q.SysId);
            if (q.Year > 0)
            {
                sql.Append(" AND iYear=?");
                args.Add(q.Year);
            }
            if (q.Names.Length > 0)
            {
                sql.Append(" AND cName IN (?").Append(new StringBuilder().Insert(0, ", ?", q.Names.Length - 1)).Append(")");
                foreach (string name in q.Names)
                {
                    args.Add(name);
                }
            }
            return sql.Append(" ORDER BY cID, cName").ToString();
        }

        internal static bool Secret(string name)
        {
            string lower = (name ?? "").ToLowerInvariant();
            foreach (string part in SecretParts)
            {
                if (lower.IndexOf(part, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        // 一个选项。原样给值（不去空白）；库里为 NULL 的为 null。口令、密钥类 value、default 置空并标 redacted。
        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            bool secret = Secret(Raw(row, "name") as string);
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["name"] = Raw(row, "name");
            item["id"] = Raw(row, "id");
            item["caption"] = Raw(row, "caption");
            item["type"] = Raw(row, "type");
            item["value"] = secret ? null : Raw(row, "value");
            item["default"] = secret ? null : Raw(row, "def");
            item["visible"] = GlSql.Bit(row, "visible");
            item["enabled"] = GlSql.Bit(row, "enabled");
            if (secret)
            {
                item["redacted"] = true;
            }
            return item;
        }

        static object Raw(Dictionary<string, object> row, string name)
        {
            object value;
            return row.TryGetValue(name, out value) ? value : null;
        }
    }
}

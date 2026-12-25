using System;
using System.Collections;
using System.Collections.Generic;

namespace U8Co
{
    // 生产订单明细 mo_lines 的参数。DateTo 空串表示取登录日期。
    internal sealed class MoLinesArgs
    {
        // create 按订单制单日期，start 按订单行开工日期。
        public string DateField = "create";
        public string DateFrom = "";
        public string DateTo = "";
        public string[] Invs = new string[0];
        // null 不过滤。
        public string MoCode;
        public string Dept;
        public string Wh;
        // standard、nonstandard。
        public string MoClass;
        // 空数组不限状态；取值 planned、open、closed（同 mo_progress 的 status）。
        public string[] Statuses = new string[0];
        public bool IncludeIssued;
        // null 表示从头读。
        public DescCursor Cursor;
        public int Limit = 200;
    }

    // 生产订单明细 reports/mo_lines（U8「生产订单明细表」的行粒度，SQL 见 ReportsMfgMoLinesSql）：每个订单行一行，
    // 按（所选日期、MoId、MoDId）翻页。日期区间最多 366 天。U8 的报表只列已审核未关闭的行（status 传 ["open"] 时同口径）。
    // 数据权限对象同生产订单查询（存货、部门、仓库），逐行过滤。
    internal static class ReportsMfgMoLines
    {
        internal static readonly string[] DateFields = new string[] { "create", "start" };
        internal static readonly string[] StatusNames = new string[] { "planned", "open", "closed" };
        // 下标 + 1 即订单行 MoClass（1 标准、2 非标准）。
        internal static readonly string[] MoClasses = new string[] { "standard", "nonstandard" };

        internal static MoLinesArgs Parse(Dictionary<string, object> body)
        {
            MoLinesArgs a = new MoLinesArgs();
            a.DateField = ReportsMfgParse.Choice(body, "date_field", "create", DateFields);
            a.DateFrom = GlReq.OptDate(GlReq.Field(body, "date_from"), "date_from");
            if (a.DateFrom.Length == 0)
            {
                throw GlReq.Bad("缺少字段 date_from", "date_from");
            }
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            if (a.DateTo.Length > 0)
            {
                ReportsMfgParse.Span(a.DateFrom, a.DateTo);
            }
            a.Invs = ReportsMfgParse.Codes(body, "inv");
            a.MoCode = ReportsMfgParse.One(body, "mo_code");
            a.Dept = ReportsMfgParse.One(body, "dept");
            a.Wh = ReportsMfgParse.One(body, "wh");
            a.MoClass = ReportsMfgParse.Choice(body, "mo_class", null, MoClasses);
            a.Statuses = ParseStatus(GlReq.Field(body, "status"));
            a.IncludeIssued = ReportsMfgParse.Bool(body, "include_issued", false);
            a.Cursor = ParseCursor(GlReq.Field(body, "after"), a.DateField);
            a.Limit = ReportsMfgParse.Int(body, "limit", 200, 1, 1000);
            return a;
        }

        // 状态数组：没给为空数组；给了就是 1 到 3 个取值，重复的只留一个。
        internal static string[] ParseStatus(object raw)
        {
            if (raw == null)
            {
                return new string[0];
            }
            string message = "status 必须是数组，取值只能是 " + string.Join("、", StatusNames);
            IList list = raw as ArrayList;
            if (list == null)
            {
                list = raw as object[];
            }
            if (list == null || list.Count < 1 || list.Count > StatusNames.Length)
            {
                throw GlReq.Bad(message, "status");
            }
            List<string> names = new List<string>();
            for (int i = 0; i < list.Count; i++)
            {
                string text = list[i] as string;
                if (text == null || Array.IndexOf(StatusNames, text) < 0)
                {
                    throw GlReq.Bad(message, FieldPath.Item("status", i));
                }
                if (!names.Contains(text))
                {
                    names.Add(text);
                }
            }
            return names.ToArray();
        }

        // 游标：（日期、MoId、MoDId、日期口径）。换了 date_field 的游标无效，要从头读。
        static DescCursor ParseCursor(object raw, string dateField)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            if (text == null)
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            DescCursor c = DescPaging.Parse(text, 3);
            if (c != null && (c.Date == null || c.Ids[2] != FieldMark(dateField)))
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            return c;
        }

        // 游标里的日期口径标记；demand 只用于 mo_allocations。
        internal static int FieldMark(string dateField)
        {
            if (dateField == "demand")
            {
                return 3;
            }
            return dateField == "start" ? 2 : 1;
        }

        internal static string ClassText(int moClass)
        {
            return moClass >= 1 && moClass <= MoClasses.Length ? MoClasses[moClass - 1] : null;
        }

        internal static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            MoLinesArgs a = Parse(ctx.Item.Body);
            string to = ReportsStockSql.DateOr(ctx, a.DateTo);
            ReportsMfgParse.Span(a.DateFrom, to);
            List<object> ps = new List<object>();
            string sql = ReportsMfgMoLinesSql.Page(a, to, ps, ctx);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), a.Limit + 1);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < a.Limit; i++)
            {
                items.Add(Item(rows[i], a.IncludeIssued));
            }
            Dictionary<string, object> body = Reports.Body();
            body["date_field"] = a.DateField;
            body["date_from"] = a.DateFrom;
            body["date_to"] = to;
            body["items"] = items;
            body["next"] = rows.Count > a.Limit ? Next(rows[a.Limit - 1], a.DateField) : null;
            return ApiResult.Ok(body);
        }

        static string Next(Dictionary<string, object> row, string dateField)
        {
            return DescPaging.Encode(GlSql.Col(row, "cursor_date"), GlSql.Int(row, "mo_id"), GlSql.Int(row, "line_id"),
                FieldMark(dateField));
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row, bool issued)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            int status = GlSql.Int(row, "status");
            item["mo_id"] = GlSql.Int(row, "mo_id");
            item["line_id"] = GlSql.Int(row, "line_id");
            item["mo_line"] = GlSql.Int(row, "mo_line");
            item["mo_class"] = ClassText(GlSql.Int(row, "mo_class"));
            string[] texts = new string[]
            {
                "mo_code", "create_date", "start_date", "due_date", "inv_code", "inv_name", "inv_std", "unit", "dept_code",
                "dept_name", "wh_code", "wh_name"
            };
            for (int i = 0; i < texts.Length; i++)
            {
                item[texts[i]] = Reports.Text(row, texts[i]);
            }
            item["qty"] = Reports.Qty(row, "qty");
            item["qualified_in"] = Reports.Qty(row, "qualified_in");
            item["declared_qty"] = Reports.Qty(row, "declared_qty");
            item["status"] = ReportsMfgMo.StatusText(status);
            item["closed"] = status == ReportsMfgMo.ClosedStatus;
            if (issued)
            {
                item["issued_qty"] = Reports.Qty(row, "issued_qty");
            }
            return item;
        }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生产订单子件明细 mo_allocations 的参数。日期区间可缺省。
    internal sealed class MoAllocArgs
    {
        // demand 按子件需求日期，create 按订单制单日期，start 按订单行开工日期。
        public string DateField = "demand";
        public string DateFrom = "";
        public string DateTo = "";
        // 产品、子件存货编码（空数组不限）。
        public string[] Invs = new string[0];
        public string[] Comps = new string[0];
        // null 不过滤。
        public string MoCode;
        public string Dept;
        public string Wh;
        public string MoClass;
        public string[] Statuses = new string[0];
        public bool OnlyOpen;
        public bool OnlyShort;
        public bool IncludeStock;
        public string[] StockWh = new string[0];
        public DescCursor Cursor;
        public int Limit = 200;
    }

    // 生产订单子件明细 reports/mo_allocations（SQL 见 ReportsMfgAllocSql）：每个子件行一行（副产品不列），
    // 按（所选日期、AllocateId）翻页。include_stock 时逐行给现存量、在途和缺料：同一子件的多张订单按需求日期先后累计占用
    // 现存量和在途，需求日期相同按 AllocateId；销售订单、发货单在该需求日期及以前的未出库数量同样占用。
    // only_short 在桥里分批读候选行、算完缺料后再取够一页。
    internal static class ReportsMfgAlloc
    {
        internal const string Name = "mo_allocations";
        internal static readonly string[] DateFields = new string[] { "demand", "create", "start" };
        const int ShortBatch = 1000;

        sealed class Collect
        {
            public MoAllocArgs Args;
            public Dictionary<string, Supply> Stock = new Dictionary<string, Supply>(StringComparer.OrdinalIgnoreCase);
            public List<object> Items = new List<object>();
            public List<string> Cursors = new List<string>();
        }

        internal static MoAllocArgs Parse(Dictionary<string, object> body)
        {
            MoAllocArgs a = new MoAllocArgs();
            a.DateField = ReportsMfgParse.Choice(body, "date_field", "demand", DateFields);
            a.DateFrom = GlReq.OptDate(GlReq.Field(body, "date_from"), "date_from");
            a.DateTo = GlReq.OptDate(GlReq.Field(body, "date_to"), "date_to");
            if (a.DateFrom.Length > 0 && a.DateTo.Length > 0 && string.CompareOrdinal(a.DateFrom, a.DateTo) > 0)
            {
                throw GlReq.Bad("date_from 不能晚于 date_to", "date_from");
            }
            ParseFilters(a, body);
            ParseStock(a, body);
            a.Cursor = ParseCursor(GlReq.Field(body, "after"), a.DateField);
            a.Limit = ReportsMfgParse.Int(body, "limit", 200, 1, 1000);
            return a;
        }

        static void ParseFilters(MoAllocArgs a, Dictionary<string, object> body)
        {
            a.Invs = ReportsMfgParse.Codes(body, "inv");
            a.Comps = ReportsMfgParse.Codes(body, "comp");
            a.MoCode = ReportsMfgParse.One(body, "mo_code");
            a.Dept = ReportsMfgParse.One(body, "dept");
            a.Wh = ReportsMfgParse.One(body, "wh");
            a.MoClass = ReportsMfgParse.Choice(body, "mo_class", null, ReportsMfgMoLines.MoClasses);
            a.Statuses = ReportsMfgMoLines.ParseStatus(GlReq.Field(body, "status"));
            a.OnlyOpen = ReportsMfgParse.Bool(body, "only_open", false);
        }

        static void ParseStock(MoAllocArgs a, Dictionary<string, object> body)
        {
            a.IncludeStock = ReportsMfgParse.Bool(body, "include_stock", false);
            a.OnlyShort = ReportsMfgParse.Bool(body, "only_short", false);
            a.StockWh = ReportsMfgParse.Codes(body, "stock_wh");
            if (a.IncludeStock)
            {
                return;
            }
            if (a.OnlyShort)
            {
                throw GlReq.Bad("only_short 须与 include_stock 同时使用", "only_short");
            }
            if (a.StockWh.Length > 0)
            {
                throw GlReq.Bad("stock_wh 须与 include_stock 同时使用", "stock_wh");
            }
        }

        // 游标：（日期、AllocateId、日期口径）。
        static DescCursor ParseCursor(object raw, string dateField)
        {
            if (raw == null)
            {
                return null;
            }
            string text = raw as string;
            DescCursor c = text == null ? null : DescPaging.Parse(text, 2);
            if (c == null || c.Date == null || c.Ids[1] != ReportsMfgMoLines.FieldMark(dateField))
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            return c;
        }

        internal static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            MoAllocArgs a = Parse(ctx.Item.Body);
            if (a.IncludeStock)
            {
                ReportsStockSupply.RequireView(ctx);
            }
            Collect c = new Collect();
            c.Args = a;
            Fill(ctx, c);
            bool more = c.Items.Count > a.Limit;
            if (more)
            {
                c.Items.RemoveRange(a.Limit, c.Items.Count - a.Limit);
            }
            Dictionary<string, object> body = Reports.Body();
            body["date_field"] = a.DateField;
            body["items"] = c.Items;
            body["next"] = more ? c.Cursors[a.Limit - 1] : null;
            return ApiResult.Ok(body);
        }

        // 读到 limit + 1 行或读完为止；不按缺料筛选时只读一批。
        static void Fill(WorkContext ctx, Collect c)
        {
            MoAllocArgs a = c.Args;
            int batch = a.OnlyShort ? ShortBatch : a.Limit + 1;
            DescCursor after = a.Cursor;
            while (true)
            {
                List<object> ps = new List<object>();
                string sql = ReportsMfgAllocSql.Page(a, after, batch, ps, ctx);
                List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), batch);
                if (a.IncludeStock)
                {
                    // 首次读取的 demand_until 不早于后面每次的需求日期，读过的库存可以跨批沿用。
                    string until = rows.Count > 0 ? GlSql.Col(rows[0], "demand_until") : "";
                    ReportsStockSupply.Load(ctx, Comps(rows), a.StockWh, until, c.Stock);
                }
                Take(c, rows);
                if (!a.OnlyShort || c.Items.Count > a.Limit || rows.Count < batch)
                {
                    return;
                }
                after = ParseCursor(Cursor(rows[rows.Count - 1], a.DateField), a.DateField);
            }
        }

        static List<string> Comps(List<Dictionary<string, object>> rows)
        {
            List<string> codes = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in rows)
            {
                string code = GlSql.Col(row, "comp_code");
                if (seen.Add(code))
                {
                    codes.Add(code);
                }
            }
            return codes;
        }

        static void Take(Collect c, List<Dictionary<string, object>> rows)
        {
            for (int i = 0; i < rows.Count && c.Items.Count <= c.Args.Limit; i++)
            {
                Dictionary<string, object> item = Item(rows[i]);
                if (c.Args.IncludeStock)
                {
                    Supply s;
                    c.Stock.TryGetValue(GlSql.Col(rows[i], "comp_code"), out s);
                    AddStock(item, s, GlSql.Int(rows[i], "allocate_id"));
                }
                if (c.Args.OnlyShort && !(item["shortage"] is decimal && (decimal)item["shortage"] > 0m))
                {
                    continue;
                }
                c.Items.Add(item);
                c.Cursors.Add(Cursor(rows[i], c.Args.DateField));
            }
        }

        static string Cursor(Dictionary<string, object> row, string dateField)
        {
            return DescPaging.Encode(GlSql.Col(row, "cursor_date"), GlSql.Int(row, "allocate_id"),
                ReportsMfgMoLines.FieldMark(dateField));
        }

        internal static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            int status = GlSql.Int(row, "status");
            string[] ids = new string[] { "mo_id", "line_id", "allocate_id", "mo_line", "seq", "wip_type" };
            for (int i = 0; i < ids.Length; i++)
            {
                item[ids[i]] = GlSql.Int(row, ids[i]);
            }
            string[] texts = new string[]
            {
                "mo_code", "inv_code", "inv_name", "dept_code", "dept_name", "op_seq", "comp_code", "comp_name", "comp_std",
                "unit", "wh_code", "wh_name", "demand_date"
            };
            for (int i = 0; i < texts.Length; i++)
            {
                item[texts[i]] = Reports.Text(row, texts[i]);
            }
            item["mo_class"] = ReportsMfgMoLines.ClassText(GlSql.Int(row, "mo_class"));
            item["status"] = ReportsMfgMo.StatusText(status);
            item["closed"] = status == ReportsMfgMo.ClosedStatus;
            item["has_substitutes"] = GlSql.Int(row, "has_substitutes") == 1;
            decimal required = Reports.Qty(row, "required");
            decimal issued = Reports.Qty(row, "issued");
            item["required"] = required;
            item["issued"] = issued;
            item["remaining"] = Math.Max(0m, required - issued);
            return item;
        }

        // 逐行缺料 = 排到本行为止的占用超出现存量加在途的部分，不超过本行未领。没有库存数据权限时各项为 null；
        // 本行不计入预计出库时占用为 null，缺料在未领为 0 时为 0、否则为 null。
        internal static void AddStock(Dictionary<string, object> item, Supply s, int allocateId)
        {
            string[] keys = new string[] { "on_hand", "on_the_way", "other_demand", "mo_demand", "shortage" };
            for (int i = 0; i < keys.Length; i++)
            {
                item[keys[i]] = null;
            }
            if (s == null)
            {
                return;
            }
            string date = item["demand_date"] as string ?? "";
            decimal remaining = (decimal)item["remaining"];
            decimal onTheWay = s.InBy(date);
            decimal other = s.OtherOutBy(date);
            item["on_hand"] = s.OnHand;
            item["on_the_way"] = onTheWay;
            item["other_demand"] = other;
            string queued;
            decimal ahead;
            if (s.Queue(allocateId, out queued, out ahead))
            {
                item["mo_demand"] = ahead;
                item["shortage"] = Math.Min(remaining, Math.Max(0m, ahead + other - s.OnHand - onTheWay));
            }
            else if (remaining == 0m)
            {
                item["shortage"] = 0m;
            }
        }
    }
}

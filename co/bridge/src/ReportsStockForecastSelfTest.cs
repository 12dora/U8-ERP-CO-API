using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // --selftest 的库存展望 stock_forecast：参数校验、族接线、SQL 占位符个数与库存选项换入、明细行的先后与累计。不连库。
    internal static class ReportsStockForecastSelfTest
    {
        static readonly bool[] Off = new bool[] { false, false };
        static readonly bool[] On = new bool[] { true, true };

        public static void Run()
        {
            CheckParse();
            CheckRefused();
            CheckWiring();
            CheckSql();
            CheckEvents();
            CheckOptions();
            CheckPerm();
            CheckIncoming();
        }

        // 在途数量：直接入库、到货、经到货入库、退货、拒收、超收。按列名代入 SQL 里的两个表达式求值。
        // 订单行 { iQuantity, iReceivedQTY, iArrQTY, freceivedqty, fPoRetQuantity }（空串为 NULL）；
        // 到货、退货行 { iQuantity, fRefuseQuantity, fValidInQuan }；want 是 { 订单行在途, 各到货、退货行在途 }。
        static void CheckIncoming()
        {
            Incoming("ordered", Po("100,,,,"), "100");
            Incoming("direct receipt", Po("100,30,,,"), "70");
            Incoming("arrived", Po("100,,60,,"), "40,60", "60,,");
            Incoming("direct, arrival, received", Po("100,30,60,20,"), "10,40", "60,,20");
            Incoming("return before receipt", Po("100,,80,,20"), "20,100,-20", "100,,", "-20,,");
            Incoming("return after receipt", Po("100,,80,100,20"), "20,0,-20", "100,,100", "-20,,");
            Incoming("red receipt, order total reduced", Po("100,,80,80,20"), "20,0,0", "100,,100", "-20,,-20");
            Incoming("red receipt, order total kept", Po("100,,80,100,20"), "20,0,0", "100,,100", "-20,,-20");
            Incoming("part received, return", Po("100,,80,50,20"), "20,50,-20", "100,,50", "-20,,");
            Incoming("rejected", Po("100,,100,,"), "0,80", "100,20,");
            Incoming("rejected, arrival reduced", Po("100,,80,,"), "20,80", "100,20,");
            Incoming("over receipt", Po("100,,100,101,"), "-1,-1", "100,,101");
            StockForecastArgs a = ReportsStockForecastReq.Parse(Body("{}"));
            string sql = ReportsStockForecastSql.Page(null, a, "2026-12-08", Off, new List<object>());
            Expect("incoming sql", All(sql.Contains(ReportsStockForecastSql.PoLeft), sql.Contains(ReportsStockForecastSql.ArrivalLeft),
                sql.Contains("h.iBillType = 1 AND x.q < 0"), sql.Contains("ISNULL(h.bNegative, 0) = 0 AND x.q > 0")));
        }

        static string[] Po(string line)
        {
            return line.Split(',');
        }

        static void Incoming(string name, string[] po, string want, params string[] arrivals)
        {
            string[] wants = want.Split(',');
            Expect(name, wants.Length == arrivals.Length + 1);
            Expect(name + " po", Eval(ReportsStockForecastSql.PoLeft,
                new string[] { "iQuantity", "iReceivedQTY", "iArrQTY", "freceivedqty", "fPoRetQuantity" }, po) == Dec(wants[0]));
            for (int i = 0; i < arrivals.Length; i++)
            {
                decimal got = Eval(ReportsStockForecastSql.ArrivalLeft,
                    new string[] { "iQuantity", "fRefuseQuantity", "fValidInQuan", "fInValidInQuan" }, (arrivals[i] + ",").Split(','));
                Expect(name + " arrival " + i.ToString(CultureInfo.InvariantCulture), got == Dec(wants[i + 1]));
            }
        }

        static decimal Dec(string text)
        {
            return decimal.Parse(text, CultureInfo.InvariantCulture);
        }

        static decimal Eval(string sql, string[] columns, string[] values)
        {
            using (DataTable t = new DataTable())
            {
                object[] row = new object[columns.Length];
                for (int i = 0; i < columns.Length; i++)
                {
                    t.Columns.Add(columns[i], typeof(decimal));
                    row[i] = values[i].Length == 0 ? (object)DBNull.Value : Dec(values[i]);
                }
                string text = sql.Replace("d.", "").Replace("s.", "").Replace("CASE WHEN ", "IIF(").Replace(" THEN ", ", ")
                    .Replace(" ELSE ", ", ").Replace(" END", ")");
                t.Columns.Add("q", typeof(decimal), text);
                t.Rows.Add(row);
                return (decimal)t.Rows[0]["q"];
            }
        }

        // 库存选项 bCheckSaleOrderForKcView 是「是否包含未审核销售订单」：缺省（假、没有记录）只算已审核，为真才连未审核的也算。
        static void CheckOptions()
        {
            bool[] none = ReportsStockForecast.OptionsOf(null);
            bool[] dflt = ReportsStockForecast.OptionsOf(OptionRow("0", "0"));
            bool[] incl = ReportsStockForecast.OptionsOf(OptionRow("1", "1"));
            Expect("option default", All(none[0], !none[1], dflt[0], !dflt[1]));
            Expect("option include unverified", All(!incl[0], incl[1]));
            string verifiedOnly = ReportsStockForecastSql.Page(null, ReportsStockForecastReq.Parse(Body("{}")), "2026-12-08", dflt,
                new List<object>());
            string withUnverified = ReportsStockForecastSql.Page(null, ReportsStockForecastReq.Parse(Body("{}")), "2026-12-08", incl,
                new List<object>());
            string so = "AND NULLIF(LTRIM(RTRIM(h.cVerifier)), N'') IS NOT NULL";
            Expect("option sql", All(verifiedOnly.Contains("AND x.q > 0" + " " + so), !withUnverified.Contains("AND x.q > 0" + " " + so)));
        }

        static Dictionary<string, object> OptionRow(string so, string mo)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["so"] = so;
            row["mo"] = mo;
            return row;
        }

        // 数据权限（仓库、存货）必须在按 by_wh 合并仓库之前挂在现存量表和预计收发的来源上；
        // by_wh 为 false 时结果行的仓库都是空串，再按结果行过滤会整行放行（可空列），所以结果行上不再挂。
        static void CheckPerm()
        {
            foreach (bool byWh in new bool[] { true, false })
            {
                StockForecastArgs a = ReportsStockForecastReq.Parse(Body("{\"by_wh\":" + (byWh ? "true" : "false") + ",\"timeline\":true}"));
                WorkContext ctx = Context();
                string tag = byWh ? "by_wh" : "total";
                List<object> ps = new List<object>();
                string sql = ReportsStockForecastSql.Page(ctx, a, "2026-12-08", Off, ps);
                int stockAt = sql.IndexOf("FROM CurrentStock c", StringComparison.Ordinal);
                int firstAt = sql.IndexOf("c.cWhCode IN (?)", StringComparison.Ordinal);
                int eventAt = sql.IndexOf("x.cWhCode IN (?)", StringComparison.Ordinal);
                Expect("perm page " + tag, All(Count(sql, '?') == ps.Count, ps.Count == 1 + 1 + 1 + 1, Times(sql, "IN (?)") == 2,
                    stockAt > 0, firstAt > stockAt, eventAt > firstAt, !sql.Contains("t.cWhCode IN"),
                    (string)ps[0] == "W01" && (string)ps[2] == "W01"));
                ps = new List<object>();
                sql = ReportsStockForecastSql.Totals(ctx, a, "2026-12-08", Off, ps);
                Expect("perm totals " + tag, All(Count(sql, '?') == ps.Count, Times(sql, "IN (?)") == 2, !sql.Contains("t.cWhCode IN")));
                ps = new List<object>();
                sql = ReportsStockForecastSql.Timeline(ctx, a, "2026-12-08", Off, new string[] { "I0001" }, ps);
                Expect("perm timeline " + tag, All(Count(sql, '?') == ps.Count, Times(sql, "x.cWhCode IN (?)") == 1, ps.Count == 3,
                    (string)ps[1] == "W01" && (string)ps[2] == "I0001"));
            }
            StockForecastArgs plain = ReportsStockForecastReq.Parse(Body("{}"));
            WorkContext open = Context();
            open.Perm.Supervisor = true;
            string free = ReportsStockForecastSql.Timeline(open, plain, "2026-12-08", Off, new string[] { "I0001" }, new List<object>());
            Expect("perm supervisor", !free.Contains("cWhCode IN"));
        }

        // 只授权仓库 W01（仓库的数据权限已打开），存货不受控。
        static WorkContext Context()
        {
            PermContext p = new PermContext();
            p.Acc = "999";
            p.Operator = "op001";
            p.On.Add(PermObj.Warehouse);
            p.SetOption(PermModuleOptions.ST, PermObj.Warehouse, true);
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            codes.Add("W01");
            p.Codes[PermObj.Warehouse] = codes;
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = Requests.ReportRoot + ReportsStockForecastReq.Name;
            ctx.Item.Body = Body("{}");
            ctx.Perm = p;
            return ctx;
        }

        static int Times(string text, string part)
        {
            int n = 0;
            int at = text.IndexOf(part, StringComparison.Ordinal);
            while (at >= 0)
            {
                n++;
                at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal);
            }
            return n;
        }

        static void CheckParse()
        {
            StockForecastArgs a = ReportsStockForecastReq.Parse(Body("{}"));
            Expect("defaults", All(a.Inv.Length == 0, a.Wh.Length == 0, a.InvClass.Length == 0, a.DateTo.Length == 0, a.ByWh,
                a.NonZero, !a.IncludeFrozen, !a.Timeline, a.After == null, a.Limit == 200));
            a = ReportsStockForecastReq.Parse(Body("{\"inv\":[\"I0001\"],\"wh\":[\"W01\",\" W02 \"],\"inv_class\":\"01\","
                + "\"date_to\":\"2026-12-31\",\"by_wh\":false,\"nonzero\":false,\"include_frozen\":true,\"limit\":1000}"));
            Expect("full", All(a.Inv[0] == "I0001", a.Wh[1] == "W02", a.InvClass == "01", a.DateTo == "2026-12-31", !a.ByWh,
                !a.NonZero, a.IncludeFrozen, a.Limit == 1000));
            a = ReportsStockForecastReq.Parse(Body("{\"timeline\":true}"));
            Expect("timeline default limit", a.Timeline && a.Limit == 50);
            a = ReportsStockForecastReq.Parse(Body("{\"after\":\"" + Reports.Cursor("I0001", "W01") + "\"}"));
            Expect("cursor", a.After != null && a.After[0] == "I0001" && a.After[1] == "W01");
        }

        static void CheckRefused()
        {
            Refused("inv empty", "{\"inv\":[]}");
            Refused("wh scalar", "{\"wh\":\"W01\"}");
            Refused("wh blank", "{\"wh\":[\" \"]}");
            Refused("class wildcard", "{\"inv_class\":\"01%\"}");
            Refused("date_to format", "{\"date_to\":\"2026-13-01\"}");
            Refused("date_to text", "{\"date_to\":\"tomorrow\"}");
            Refused("by_wh text", "{\"by_wh\":\"true\"}");
            Refused("nonzero text", "{\"nonzero\":1}");
            Refused("frozen text", "{\"include_frozen\":\"yes\"}");
            Refused("timeline text", "{\"timeline\":\"true\"}");
            Refused("limit 0", "{\"limit\":0}");
            Refused("limit 1001", "{\"limit\":1001}");
            Refused("timeline limit 101", "{\"timeline\":true,\"limit\":101}");
            Refused("cursor garbage", "{\"after\":\"!!!\"}");
            Refused("cursor number", "{\"after\":123}");
            Refused("cursor bool", "{\"after\":true}");
            Refused("cursor parts", "{\"after\":\"" + Reports.Cursor("only") + "\"}");
        }

        static void CheckWiring()
        {
            Expect("owns", ReportsStockForecastReq.Owns("stock_forecast") && !ReportsStockForecastReq.Owns("stock_age"));
            Expect("sub", ReportsStockForecastReq.SubOf("stock_forecast", Body("{}")) == "ST"
                && ReportsStockForecastReq.SubOf("bom", Body("{}")) == null);
            Expect("spec", ReportsStockForecastReq.Specs.Length == 1
                && ReportsStockForecastReq.Specs[0][0] == "/u8co/v1/reports/stock_forecast"
                && Array.IndexOf(ReportsStockForecastReq.Specs[0], "timeline") > 0);
            ReportsStockForecastReq.Check("bom", Body("{\"limit\":0}"));
            Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>> map =
                new Dictionary<string, Func<WorkContext, ReportArgs, ApiResult>>();
            ReportsStockForecastReq.AddRunners(map);
            Expect("runner", map.ContainsKey("stock_forecast") && map.Count == 1);
        }

        static void CheckSql()
        {
            StockForecastArgs a = ReportsStockForecastReq.Parse(Body("{}"));
            List<object> ps = new List<object>();
            string sql = ReportsStockForecastSql.Page(null, a, "2026-12-08", Off, ps);
            Expect("page plain", All(Count(sql, '?') == ps.Count, ps.Count == 2, (string)ps[0] == "2026-12-08", (int)ps[1] == 201,
                !sql.Contains("{"), sql.Contains("FROM CurrentStock c"), sql.Contains("ORDER BY t.cInvCode, t.cWhCode"),
                sql.Contains("SELECT TOP (?)"), sql.Contains("c.cWhCode AS wh"), sql.Contains("ISNULL(d.Status, 0) <> 4"),
                !sql.Contains("AND x.q > 0 AND NULLIF(LTRIM(RTRIM(h.cVerifier))")));
            sql = ReportsStockForecastSql.Page(null, a, "2026-12-08", On, new List<object>());
            Expect("options on", All(sql.Contains("ISNULL(d.Status, 0) = 3"), sql.Contains("AND x.q > 0 AND NULLIF(LTRIM(RTRIM(h.cVerifier))")));
            a = ReportsStockForecastReq.Parse(Body("{\"inv\":[\"I0001\",\"I0002\"],\"wh\":[\"W01\"],\"inv_class\":\"01\",\"by_wh\":false,"
                + "\"nonzero\":false,\"after\":\"" + Reports.Cursor("I0001", "") + "\"}"));
            ps = new List<object>();
            sql = ReportsStockForecastSql.Page(null, a, "2026-12-08", Off, ps);
            Expect("page filtered", All(Count(sql, '?') == ps.Count, ps.Count == 1 + 2 + 1 + 1 + 2 + 1 + 1 + 3,
                (string)ps[0] == "W01" && (string)ps[3] == "2026-12-08" && (string)ps[4] == "W01" && (string)ps[6] == "I0002",
                (int)ps[7] == 201, (string)ps[8] == "01%", sql.Contains("c.cWhCode IN (?)"), sql.Contains("x.cInvCode IN (?, ?)"),
                !sql.Contains(", c.cWhCode"), !sql.Contains("ROUND(t.on_hand"), sql.Contains("t.cInvCode > ?")));
            Expect("values not inlined", !sql.Contains("I0001") && !sql.Contains("W01") && !sql.Contains("01%"));
            ps = new List<object>();
            sql = ReportsStockForecastSql.Totals(null, a, "2026-12-08", Off, ps);
            Expect("totals", All(Count(sql, '?') == ps.Count, !sql.Contains("TOP ("), !sql.Contains("ORDER BY"), sql.Contains("COUNT(*) AS n"),
                !sql.Contains("t.cInvCode > ?")));
            ps = new List<object>();
            sql = ReportsStockForecastSql.Timeline(null, a, "2026-12-08", Off, new string[] { "I0001" }, ps);
            Expect("timeline", All(Count(sql, '?') == ps.Count, sql.Contains("GROUP BY x.cInvCode, CONVERT"), sql.Contains("ORDER BY x.cInvCode, wh, d, x.kind"),
                (string)ps[ps.Count - 1] == "I0001"));
        }

        // 明细：同一天先入后出，balance 从现存量起逐笔累加；没有明细时为空列表。
        static void CheckEvents()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Event("2026-12-10", "so", "0", "30"));
            rows.Add(Event("2026-12-10", "po", "100", "0"));
            rows.Add(Event("2026-12-09", "mo_alloc", "0", "20"));
            List<object> events = ReportsStockForecast.Events(rows, 50m);
            Dictionary<string, object> first = (Dictionary<string, object>)events[0];
            Dictionary<string, object> second = (Dictionary<string, object>)events[1];
            Dictionary<string, object> third = (Dictionary<string, object>)events[2];
            Expect("event order", All(events.Count == 3, (string)first["kind"] == "mo_alloc", (string)second["kind"] == "po",
                (string)third["kind"] == "so"));
            Expect("event balance", All((decimal)first["balance"] == 30m, (decimal)second["balance"] == 130m, (decimal)third["balance"] == 100m));
            Expect("event empty", ReportsStockForecast.Events(null, 5m).Count == 0);
        }

        static Dictionary<string, object> Event(string day, string kind, string qin, string qout)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["d"] = day;
            row["kind"] = kind;
            row["qin"] = qin;
            row["qout"] = qout;
            return row;
        }

        static void Refused(string name, string json)
        {
            try
            {
                ReportsStockForecastReq.Check("stock_forecast", Body(json));
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static bool All(params bool[] checks)
        {
            return Array.IndexOf(checks, false) < 0;
        }

        static int Count(string text, char c)
        {
            int n = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == c)
                {
                    n++;
                }
            }
            return n;
        }

        static Dictionary<string, object> Body(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 库存展望 stock_forecast：按（存货，仓库）（by_wh=false 时按存货）给现存量、截止 date_to 的预计入库与预计出库，
    // 并把来源分开列出：入库 po 采购订单、arrival 到货单、mo 生产订单；出库 so 销售订单、dispatch 发货单、mo_alloc 生产订单子件。
    // available = 现存量 + 预计入库合计 − 预计出库合计，是截止 date_to 的可用量（逾期未结的按单据日期计入，不丢）。
    // 现存量默认不含冻结（整行冻结为 0，否则扣冻结量），include_frozen 为 true 时取整表数量。
    // 采购订单、销售订单没有仓库（销售订单行、采购订单行不带仓库），这部分预计收发在 by_wh 时单列一行 wh_code 为 null。
    // timeline 为 true 时每行另给 events：按日期排列的预计收发，balance 是该笔之后的可用量，最后一笔等于 available。
    // 只读，不调用 U8 组件；明细口径见 ReportsStockForecastSql。
    internal static class ReportsStockForecast
    {
        // 预计收发的来源类别（也是 events 里同一天的先后顺序：先入后出）。
        internal static readonly string[] Kinds = new string[] { "po", "arrival", "mo", "so", "dispatch", "mo_alloc" };

        public static ApiResult Run(WorkContext ctx, ReportArgs ignored)
        {
            StockForecastArgs a = ReportsStockForecastReq.Parse(ctx.Item.Body);
            string to = DateTo(ctx, a);
            bool[] options = Options(ctx);
            List<object> ps = new List<object>();
            string sql = ReportsStockForecastSql.Page(ctx, a, to, options, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), a.Limit + 1);
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < a.Limit; i++)
            {
                items.Add(Item(rows[i], a.ByWh));
            }
            if (a.Timeline)
            {
                AttachEvents(ctx, a, to, options, items);
            }
            Strip(items);
            Dictionary<string, object> body = Reports.Body();
            body["date_to"] = to;
            body["by_wh"] = a.ByWh;
            body["include_frozen"] = a.IncludeFrozen;
            // sale_order_checked：销售订单只算已审核（库存选项 bCheckSaleOrderForKcView 为假）。
            body["sale_order_checked"] = options[0];
            body["mo_state_checked"] = options[1];
            body["items"] = items;
            body["next"] = rows.Count > a.Limit
                ? Reports.Cursor(GlSql.Col(rows[a.Limit - 1], "inv"), GlSql.Col(rows[a.Limit - 1], "wh")) : null;
            List<object> totalPs = new List<object>();
            string totalSql = ReportsStockForecastSql.Totals(ctx, a, to, options, totalPs);
            body["totals"] = Totals(Rows.One(ctx.Conn, totalSql, totalPs.ToArray()));
            return ApiResult.Ok(body);
        }

        // 截止日期：缺省取登录日期；格式必须是 yyyy-MM-dd。
        static string DateTo(WorkContext ctx, StockForecastArgs a)
        {
            string text = ReportsStockSql.DateOr(ctx, a.DateTo);
            DateTime parsed;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                throw GlReq.Bad("缺少有效的登录日期 date（yyyy-MM-dd）", "date");
            }
            return text;
        }

        static bool[] Options(WorkContext ctx)
        {
            return OptionsOf(Rows.One(ctx.Conn, ReportsStockForecastSql.OptionsSql, new object[0]));
        }

        // { 销售订单只算已审核, 生产订单查状态 }。bCheckSaleOrderForKcView 是「是否包含未审核销售订单」：
        // 为真才包含未审核的，所以只算已审核 = 该选项为假（缺省）；bCheckMoOrderStateForKcView 为真就是查生产订单状态。
        internal static bool[] OptionsOf(Dictionary<string, object> row)
        {
            if (row == null)
            {
                return new bool[] { true, false };
            }
            return new bool[] { GlSql.Int(row, "so") == 0, GlSql.Int(row, "mo") == 1 };
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row, bool byWh)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["inv_code"] = GlSql.Col(row, "inv");
            item["inv_name"] = Reports.Text(row, "inv_name");
            item["inv_std"] = Reports.Text(row, "inv_std");
            item["inv_class"] = Reports.Text(row, "inv_class");
            item["unit"] = Reports.Text(row, "unit");
            item["wh_code"] = byWh ? Reports.Text(row, "wh") : null;
            item["wh_name"] = byWh ? Reports.Text(row, "wh_name") : null;
            decimal onHand = Reports.Qty(row, "on_hand");
            decimal inTotal = 0m;
            decimal outTotal = 0m;
            item["on_hand"] = onHand;
            string[] ins = new string[] { "in_po", "in_arrival", "in_mo" };
            string[] outs = new string[] { "out_so", "out_dispatch", "out_mo_alloc" };
            for (int i = 0; i < ins.Length; i++)
            {
                decimal qty = Reports.Qty(row, ins[i]);
                item[ins[i]] = qty;
                inTotal += qty;
            }
            item["in_total"] = inTotal;
            for (int i = 0; i < outs.Length; i++)
            {
                decimal qty = Reports.Qty(row, outs[i]);
                item[outs[i]] = qty;
                outTotal += qty;
            }
            item["out_total"] = outTotal;
            item["available"] = onHand + inTotal - outTotal;
            item["_wh"] = GlSql.Col(row, "wh");
            return item;
        }

        static Dictionary<string, object> Totals(Dictionary<string, object> row)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            decimal inTotal = Reports.Qty(row, "in_po") + Reports.Qty(row, "in_arrival") + Reports.Qty(row, "in_mo");
            decimal outTotal = Reports.Qty(row, "out_so") + Reports.Qty(row, "out_dispatch") + Reports.Qty(row, "out_mo_alloc");
            decimal onHand = Reports.Qty(row, "on_hand");
            map["rows"] = GlSql.Int(row, "n");
            map["on_hand"] = onHand;
            map["in_total"] = inTotal;
            map["out_total"] = outTotal;
            map["available"] = onHand + inTotal - outTotal;
            return map;
        }

        // 给这一页的行带上预计收发明细（一次查询取回这一页所有存货的明细，再按（存货，仓库）分给各行）。
        static void AttachEvents(WorkContext ctx, StockForecastArgs a, string to, bool[] options, List<object> items)
        {
            List<string> invs = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                string inv = (string)((Dictionary<string, object>)items[i])["inv_code"];
                if (!invs.Contains(inv))
                {
                    invs.Add(inv);
                }
            }
            Dictionary<string, List<Dictionary<string, object>>> byKey = new Dictionary<string, List<Dictionary<string, object>>>();
            if (invs.Count > 0)
            {
                List<object> ps = new List<object>();
                string sql = ReportsStockForecastSql.Timeline(ctx, a, to, options, invs.ToArray(), ps);
                List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), 200000);
                for (int i = 0; i < rows.Count; i++)
                {
                    string key = GlSql.Col(rows[i], "inv") + "\u001f" + GlSql.Col(rows[i], "wh");
                    if (!byKey.ContainsKey(key))
                    {
                        byKey[key] = new List<Dictionary<string, object>>();
                    }
                    byKey[key].Add(rows[i]);
                }
            }
            for (int i = 0; i < items.Count; i++)
            {
                Dictionary<string, object> item = (Dictionary<string, object>)items[i];
                string key = (string)item["inv_code"] + "\u001f" + (string)item["_wh"];
                List<Dictionary<string, object>> list;
                byKey.TryGetValue(key, out list);
                item["events"] = Events(list, (decimal)item["on_hand"]);
            }
        }

        // 同一天按来源的固定顺序（先入后出）排，balance 从现存量起逐笔累加。
        internal static List<object> Events(List<Dictionary<string, object>> rows, decimal onHand)
        {
            List<object> events = new List<object>();
            if (rows == null)
            {
                return events;
            }
            List<Dictionary<string, object>> sorted = new List<Dictionary<string, object>>(rows);
            sorted.Sort(CompareEvents);
            decimal balance = onHand;
            for (int i = 0; i < sorted.Count; i++)
            {
                decimal qin = Reports.Qty(sorted[i], "qin");
                decimal qout = Reports.Qty(sorted[i], "qout");
                balance = balance + qin - qout;
                Dictionary<string, object> map = new Dictionary<string, object>();
                map["date"] = GlSql.Col(sorted[i], "d");
                map["kind"] = GlSql.Col(sorted[i], "kind");
                map["qty_in"] = qin;
                map["qty_out"] = qout;
                map["balance"] = balance;
                events.Add(map);
            }
            return events;
        }

        static int CompareEvents(Dictionary<string, object> x, Dictionary<string, object> y)
        {
            int byDate = string.CompareOrdinal(GlSql.Col(x, "d"), GlSql.Col(y, "d"));
            if (byDate != 0)
            {
                return byDate;
            }
            return Array.IndexOf(Kinds, GlSql.Col(x, "kind")) - Array.IndexOf(Kinds, GlSql.Col(y, "kind"));
        }

        // 去掉只给内部配对用的键。
        static void Strip(List<object> items)
        {
            for (int i = 0; i < items.Count; i++)
            {
                ((Dictionary<string, object>)items[i]).Remove("_wh");
            }
        }
    }
}

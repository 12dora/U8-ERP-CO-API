using System;
using System.Collections.Generic;

namespace U8Co
{
    // 一笔未结收发（库存展望口径）。Rid 是生产订单子件行 AllocateId，其余来源为 0。
    internal sealed class SupplyEvent
    {
        public string Date = "";
        public bool Mo;
        public int Rid;
        public decimal In;
        public decimal Out;
    }

    // 一个存货的现存量和未结收发。按日期累计：日期在 date 当天及以前的都计入（逾期未结的按单据日期计入）。
    internal sealed class Supply
    {
        public decimal OnHand;
        public readonly List<SupplyEvent> Events = new List<SupplyEvent>();

        // 预计入库（采购订单、到货单、生产订单）。
        public decimal InBy(string date)
        {
            decimal sum = 0m;
            foreach (SupplyEvent e in Events)
            {
                sum += string.CompareOrdinal(e.Date, date) <= 0 ? e.In : 0m;
            }
            return sum;
        }

        // 销售订单、发货单的预计出库。
        public decimal OtherOutBy(string date)
        {
            return OutBy(date, false);
        }

        // 生产订单子件未领。
        public decimal MoOutBy(string date)
        {
            return OutBy(date, true);
        }

        decimal OutBy(string date, bool mo)
        {
            decimal sum = 0m;
            foreach (SupplyEvent e in Events)
            {
                sum += e.Mo == mo && string.CompareOrdinal(e.Date, date) <= 0 ? e.Out : 0m;
            }
            return sum;
        }

        // 子件行按（需求日期、AllocateId）排队，给出排到该行（含）为止的子件未领合计和该行的需求日期；
        // 该行不在预计出库里（已领完、订单状态不计或仓库不在范围内）时返回 false。
        public bool Queue(int rid, out string date, out decimal ahead)
        {
            ahead = 0m;
            SupplyEvent own = Events.Find(delegate(SupplyEvent e) { return e.Mo && e.Rid == rid; });
            date = own == null ? "" : own.Date;
            if (own == null)
            {
                return false;
            }
            foreach (SupplyEvent e in Events)
            {
                if (!e.Mo)
                {
                    continue;
                }
                int order = string.CompareOrdinal(e.Date, own.Date);
                ahead += order < 0 || (order == 0 && e.Rid <= rid) ? e.Out : 0m;
            }
            return true;
        }
    }

    // 子件供需（mo_allocations、material_check 共用）：现存量和未结收发取库存展望 stock_forecast 的口径和数据权限
    // （ReportsStockForecastSql），查看要有库存展望的功能权限。
    internal static class ReportsStockSupply
    {
        const int Batch = 500;
        const int MaxEvents = 200000;
        // SQL 的上界要加一天，不能传到 9999-12-31。
        const string LastDate = "9999-12-30";

        internal static void RequireView(WorkContext ctx)
        {
            PermCheck.RequireRule(PermCheck.Of(ctx), PermRegistry.ForKey(ReportsStockForecastReq.RuleKey));
        }

        // 只读到调用方用得到的最晚日期，之后的未结单据不读、不占行数上限。
        internal static string Cutoff(string until)
        {
            return string.CompareOrdinal(until, LastDate) < 0 ? until : LastDate;
        }

        // 把 invs 里还没有的存货补进 into；没有库存数据权限的存货记 null。wh 为仓库条件（空数组不限）。
        // until 是截止日期（含）；同一个 into 分批补时，后面的批次不能用到晚于已读存货截止日期的数据。
        internal static void Load(WorkContext ctx, List<string> invs, string[] wh, string until,
            Dictionary<string, Supply> into)
        {
            PermRule own = ctx.PermRule;
            ctx.PermRule = PermRegistry.ForKey(ReportsStockForecastReq.RuleKey);
            try
            {
                List<string> todo = new List<string>();
                foreach (string inv in invs)
                {
                    if (into.ContainsKey(inv))
                    {
                        continue;
                    }
                    bool allowed = PermHook.Allows(ctx, PermObj.Inventory, inv);
                    into[inv] = allowed ? new Supply() : null;
                    if (allowed)
                    {
                        todo.Add(inv);
                    }
                }
                bool[] options = ReportsStockForecast.OptionsOf(Rows.One(ctx.Conn, ReportsStockForecastSql.OptionsSql, new object[0]));
                for (int start = 0; start < todo.Count; start += Batch)
                {
                    StockForecastArgs a = new StockForecastArgs();
                    a.Wh = wh;
                    a.DateTo = Cutoff(until);
                    a.Inv = todo.GetRange(start, Math.Min(Batch, todo.Count - start)).ToArray();
                    Read(ctx, a, options, into);
                }
            }
            finally
            {
                ctx.PermRule = own;
            }
        }

        static void Read(WorkContext ctx, StockForecastArgs a, bool[] options, Dictionary<string, Supply> into)
        {
            List<object> ps = new List<object>();
            string sql = ReportsStockForecastSql.OnHand(ctx, a, ps);
            foreach (Dictionary<string, object> row in Rows.Query(ctx.Conn, sql, ps.ToArray(), Batch))
            {
                Find(into, GlSql.Col(row, "inv")).OnHand = Reports.Qty(row, "qty");
            }
            ps = new List<object>();
            sql = ReportsStockForecastSql.Ledger(ctx, a, a.DateTo, options, ps);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, ps.ToArray(), MaxEvents);
            if (rows.Count >= MaxEvents)
            {
                throw GlReq.Bad("未结单据过多，请缩小查询范围");
            }
            foreach (Dictionary<string, object> row in rows)
            {
                Add(Find(into, GlSql.Col(row, "inv")), row);
            }
        }

        // 账套库比较编码时忽略尾部空格，读回的编码已去掉首尾空白。
        static Supply Find(Dictionary<string, Supply> into, string inv)
        {
            Supply s;
            if (!into.TryGetValue(inv, out s) || s == null)
            {
                s = new Supply();
                into[inv] = s;
            }
            return s;
        }

        internal static void Add(Supply s, Dictionary<string, object> row)
        {
            SupplyEvent e = new SupplyEvent();
            e.Date = GlSql.Col(row, "d");
            e.Mo = GlSql.Col(row, "kind") == "mo_alloc";
            e.Rid = GlSql.Int(row, "rid");
            e.In = Reports.Qty(row, "qin");
            e.Out = Reports.Qty(row, "qout");
            s.Events.Add(e);
        }
    }
}

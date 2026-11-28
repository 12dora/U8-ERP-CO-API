using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 一段明细行的借贷合计。金额按四位小数累计，输出时到分。
    internal sealed class IaSum
    {
        public int Count;
        public decimal InQty;
        public decimal OutQty;
        public decimal InAmt;
        public decimal OutAmt;
    }

    // 结存（数量、金额）。
    internal sealed class IaBalance
    {
        public decimal Qty;
        public decimal Amt;

        public IaBalance(decimal qty, decimal amt)
        {
            Qty = qty;
            Amt = amt;
        }

        public void Add(IaSum s)
        {
            Qty += s.InQty - s.OutQty;
            Amt += s.InAmt - s.OutAmt;
        }

        public Dictionary<string, object> ToMap()
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            map["qty"] = Qty;
            map["amt"] = ReportsIaBook.Money(Amt);
            return map;
        }
    }

    // 存货流水账与明细账共用：期初、本页之前的结存、分页取行、行的组装。结存由服务端按过滤条件（含数据权限）现算。
    internal static class ReportsIaBook
    {
        internal static decimal Money(decimal value)
        {
            return decimal.Round(value, 2, MidpointRounding.AwayFromZero);
        }

        // 期间 from 到 to 的合计；from 为 0 时含年初行。upTo 非 null 时只算到该游标（含）。
        internal static IaSum Sum(WorkContext ctx, IaReportArgs q, int from, int to, IaCursor upTo)
        {
            List<object> ps = new List<object>(new object[] { q.Year, from, to });
            StringBuilder sql = new StringBuilder(ReportsIaSql.BookSum);
            if (from == 0)
            {
                sql.Append(ReportsIaSql.NoOpeningEstimate);
            }
            if (upTo != null)
            {
                ReportsIaSql.UpTo(sql, ps, upTo);
            }
            ReportsIaSql.BookFilter(sql, ps, ctx, q);
            return Read(Rows.One(ctx.Conn, sql.ToString(), ps.ToArray()));
        }

        internal static IaSum Read(Dictionary<string, object> row)
        {
            IaSum s = new IaSum();
            s.Count = GlSql.Int(row, "n");
            s.InQty = Reports.Qty(row, "in_qty");
            s.OutQty = Reports.Qty(row, "out_qty");
            s.InAmt = Reports.Qty(row, "in_amt");
            s.OutAmt = Reports.Qty(row, "out_amt");
            return s;
        }

        // 期初：年初结存加起始期间之前各期间的发生额。
        internal static IaBalance Opening(WorkContext ctx, IaReportArgs q)
        {
            IaBalance opening = new IaBalance(0m, 0m);
            opening.Add(Sum(ctx, q, 0, q.From - 1, null));
            return opening;
        }

        // 本页之前的结存：期初加本次查询里游标及之前的全部行。
        internal static IaBalance Carry(WorkContext ctx, IaReportArgs q, IaBalance opening)
        {
            IaBalance carry = new IaBalance(opening.Qty, opening.Amt);
            if (q.After != null)
            {
                carry.Add(Sum(ctx, q, q.From, q.After.Month, q.After));
            }
            return carry;
        }

        // 一页明细行（多取一行判断有无下一页）。
        internal static List<Dictionary<string, object>> Page(WorkContext ctx, IaReportArgs q)
        {
            int low = q.After == null ? q.From : q.After.Month;
            List<object> ps = new List<object>(new object[] { q.Limit + 1, q.Year, low, q.To });
            StringBuilder sql = new StringBuilder(ReportsIaSql.BookRows);
            if (q.After != null)
            {
                ReportsIaSql.After(sql, ps, q.After);
            }
            ReportsIaSql.BookFilter(sql, ps, ctx, q);
            sql.Append(ReportsIaSql.BookOrder);
            return Rows.Query(ctx.Conn, sql.ToString(), ps.ToArray(), q.Limit + 1);
        }

        // running 为 null 时不给结存；否则从它开始逐行累计（调用后是最后一行的结存）。
        internal static List<object> Items(List<Dictionary<string, object>> rows, int limit, bool withInv, IaBalance running)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < limit; i++)
            {
                items.Add(Item(rows[i], withInv, running));
            }
            return items;
        }

        // 下一页游标；没有下一页返回 null。
        internal static string Next(List<Dictionary<string, object>> rows, int limit)
        {
            if (rows.Count <= limit)
            {
                return null;
            }
            Dictionary<string, object> last = rows[limit - 1];
            return Reports.Cursor(GlSql.Col(last, "period"), GlSql.Col(last, "ts"), GlSql.Col(last, "line_id"));
        }

        internal static Dictionary<string, object> Item(Dictionary<string, object> row, bool withInv, IaBalance running)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["date"] = Reports.Text(row, "dt");
            item["period"] = GlSql.Int(row, "period");
            item["vou_type"] = Reports.Text(row, "vt");
            item["code"] = Reports.Text(row, "code");
            if (withInv)
            {
                item["inv_code"] = Reports.Text(row, "inv");
                item["inv_name"] = Reports.Text(row, "inv_name");
            }
            item["wh_code"] = Reports.Text(row, "wh");
            item["wh_name"] = Reports.Text(row, "wh_name");
            item["batch"] = Reports.Text(row, "batch");
            item["bus_type"] = Reports.Text(row, "bus_type");
            item["in_qty"] = Reports.Qty(row, "in_qty");
            item["out_qty"] = Reports.Qty(row, "out_qty");
            item["in_amt"] = GlSql.Money(row, "in_amt");
            item["out_amt"] = GlSql.Money(row, "out_amt");
            item["unit_cost"] = ReportsStockSql.OptQty(row, "unit_cost");
            if (running != null)
            {
                running.Add(Read(row));
                item["balance"] = running.Qty;
                item["balance_amt"] = Money(running.Amt);
            }
            item["pz_id"] = Reports.Text(row, "pz_id");
            item["line_id"] = GlSql.Int(row, "line_id");
            return item;
        }
    }
}

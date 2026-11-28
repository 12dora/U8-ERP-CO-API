using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 资金日报的一行（金额借正贷负的余额、当日借贷发生额和笔数；外币同口径）。
    internal sealed class FundsLine
    {
        public string Code;
        public string Name;
        public string Currency;
        public int Grade;
        public bool Leaf;
        public bool Bank;
        public bool Cash;
        public decimal Open;
        public decimal Debit;
        public decimal Credit;
        public decimal OpenFc;
        public decimal DebitFc;
        public decimal CreditFc;
        public int DebitCount;
        public int CreditCount;

        public decimal Close
        {
            get { return Open + Debit - Credit; }
        }

        public decimal CloseFc
        {
            get { return OpenFc + DebitFc - CreditFc; }
        }

        // 当日有发生：本币、外币发生额或笔数任一不为 0（标错凭证的分录只计金额、不计笔数）。
        public bool Moved
        {
            get
            {
                return Debit != 0m || Credit != 0m || DebitFc != 0m || CreditFc != 0m || DebitCount + CreditCount > 0;
            }
        }

        public void Add(FundsLine other)
        {
            Open += other.Open;
            Debit += other.Debit;
            Credit += other.Credit;
            OpenFc += other.OpenFc;
            DebitFc += other.DebitFc;
            CreditFc += other.CreditFc;
            DebitCount += other.DebitCount;
            CreditCount += other.CreditCount;
        }
    }

    // 资金日报 funds_daily：一个日期各资金科目的昨日余额、当日借贷、余额和笔数。末级科目先汇总，再按编码前缀并到上级。
    // 口径同 U8 资金日报（金额含 iflag 为 2 的分录，笔数不含）；只用 SQL，不调用 U8 的存储过程。
    internal static class ReportsCashierFunds
    {
        internal const int MaxRows = 2000;

        public static ApiResult Run(WorkContext ctx, ReportArgs a)
        {
            CashierFundsArgs q = ReportsCashierReq.Funds(ctx.Item.Body);
            int year = int.Parse(q.Date.Substring(0, 4), CultureInfo.InvariantCulture);
            int period = int.Parse(q.Date.Substring(5, 2), CultureInfo.InvariantCulture);
            CashierScope scope = Scope(q, year);
            List<object> args = new List<object>();
            string sql = ReportsCashierSql.AccountsQuery(ctx, scope, false, args);
            List<FundsLine> lines = Lines(ReportsCashier.Capped(ctx, sql, args, "kind"));
            args = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(ctx, scope, period, q.Date, args);
            Opening(lines, ReportsCashier.Capped(ctx, sql, args, "kind"));
            args = new List<object>();
            sql = ReportsCashierSql.MovementQuery(ctx, scope, period, q.Date, args);
            Movement(lines, ReportsCashier.Capped(ctx, sql, args, "kind"));
            RollUp(lines);
            List<FundsLine> shown = Select(lines, q);
            Dictionary<string, object> body = Echo(q, year, period);
            body["count"] = shown.Count;
            body["totals"] = Totals(lines);
            body["items"] = Items(shown);
            return ApiResult.Ok(body);
        }

        internal static CashierScope Scope(CashierFundsArgs q, int year)
        {
            CashierScope s = new CashierScope();
            s.Year = year;
            s.FlagCond = q.Kind == "bank" ? ReportsCashierSql.BankCond
                : (q.Kind == "cash" ? ReportsCashierSql.CashCond : ReportsCashierSql.BothCond);
            s.ValidCond = ReportsCashierSql.FundsValid;
            s.Unposted = q.Unposted;
            return s;
        }

        internal static List<FundsLine> Lines(List<Dictionary<string, object>> rows)
        {
            List<FundsLine> lines = new List<FundsLine>();
            for (int i = 0; i < rows.Count; i++)
            {
                FundsLine line = new FundsLine();
                line.Code = GlSql.Col(rows[i], "ccode");
                line.Name = GlSql.Col(rows[i], "ccode_name");
                line.Currency = Reports.Text(rows[i], "cexch_name");
                line.Grade = GlSql.Int(rows[i], "igrade");
                line.Leaf = GlSql.Int(rows[i], "bend") != 0;
                line.Bank = GlSql.Int(rows[i], "bbank") != 0;
                line.Cash = GlSql.Int(rows[i], "bcash") != 0;
                lines.Add(line);
            }
            return lines;
        }

        internal static void Opening(List<FundsLine> lines, List<Dictionary<string, object>> rows)
        {
            Dictionary<string, Dictionary<string, object>> map = ReportsCashier.ByCode(rows);
            for (int i = 0; i < lines.Count; i++)
            {
                Dictionary<string, object> row;
                if (lines[i].Leaf && map.TryGetValue(lines[i].Code, out row))
                {
                    lines[i].Open = GlSql.Money(row, "ob");
                    lines[i].OpenFc = GlSql.Money(row, "obf");
                }
            }
        }

        internal static void Movement(List<FundsLine> lines, List<Dictionary<string, object>> rows)
        {
            Dictionary<string, Dictionary<string, object>> map = ReportsCashier.ByCode(rows);
            for (int i = 0; i < lines.Count; i++)
            {
                Dictionary<string, object> row;
                if (!lines[i].Leaf || !map.TryGetValue(lines[i].Code, out row))
                {
                    continue;
                }
                lines[i].Debit = GlSql.Money(row, "td");
                lines[i].Credit = GlSql.Money(row, "tc");
                lines[i].DebitFc = GlSql.Money(row, "tdf");
                lines[i].CreditFc = GlSql.Money(row, "tcf");
                lines[i].DebitCount = GlSql.Int(row, "nd");
                lines[i].CreditCount = GlSql.Int(row, "nc");
            }
        }

        // 非末级资金科目 = 编码以它开头的末级资金科目之和。
        internal static void RollUp(List<FundsLine> lines)
        {
            List<FundsLine> leaves = lines.FindAll(delegate(FundsLine one) { return one.Leaf; });
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Leaf)
                {
                    continue;
                }
                for (int j = 0; j < leaves.Count; j++)
                {
                    if (leaves[j].Code.StartsWith(lines[i].Code, StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i].Add(leaves[j]);
                    }
                }
            }
        }

        // 级次范围和显示范围：all 全部；moved 当日有发生；nonzero 本币或外币有余额，或当日有发生。超过上限 400。
        internal static List<FundsLine> Select(List<FundsLine> lines, CashierFundsArgs q)
        {
            List<FundsLine> shown = lines.FindAll(delegate(FundsLine one)
            {
                return one.Grade >= q.GradeFrom && one.Grade <= q.GradeTo && Active(one, q.Activity);
            });
            if (shown.Count > MaxRows)
            {
                throw GlReq.Bad("结果超过 " + MaxRows.ToString(CultureInfo.InvariantCulture)
                    + " 行，请用 grade_from / grade_to 缩小级次范围", "grade_to");
            }
            return shown;
        }

        static bool Active(FundsLine line, string activity)
        {
            if (activity == "all" || line.Moved)
            {
                return true;
            }
            return activity == "nonzero" && HasBalance(line);
        }

        // 外币余额只看设了币种的科目（其他科目不给外币字段）。
        static bool HasBalance(FundsLine line)
        {
            return line.Close != 0m || (line.Currency != null && line.CloseFc != 0m);
        }

        static Dictionary<string, object> Echo(CashierFundsArgs q, int year, int period)
        {
            Dictionary<string, object> body = Reports.Body();
            body["date"] = q.Date;
            body["fiscal_year"] = year;
            body["period"] = period;
            body["include_unposted"] = q.Unposted;
            body["kind"] = q.Kind;
            body["grade_from"] = q.GradeFrom;
            body["grade_to"] = q.GradeTo;
            body["activity"] = q.Activity;
            return body;
        }

        // 合计只加末级科目（不重复计上级），不受级次和显示范围影响；外币币种不同，不合计。
        internal static Dictionary<string, object> Totals(List<FundsLine> lines)
        {
            FundsLine sum = new FundsLine();
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].Leaf)
                {
                    sum.Add(lines[i]);
                }
            }
            Dictionary<string, object> item = new Dictionary<string, object>();
            PutAmounts(item, sum);
            return item;
        }

        static List<object> Items(List<FundsLine> lines)
        {
            List<object> items = new List<object>();
            for (int i = 0; i < lines.Count; i++)
            {
                items.Add(Item(lines[i]));
            }
            return items;
        }

        internal static Dictionary<string, object> Item(FundsLine line)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["code"] = line.Code;
            item["name"] = line.Name;
            item["grade"] = line.Grade;
            item["leaf"] = line.Leaf;
            item["bank"] = line.Bank;
            item["cash"] = line.Cash;
            item["currency"] = line.Currency;
            PutAmounts(item, line);
            bool fx = line.Currency != null;
            item["opening_fc"] = fx ? (object)line.OpenFc : null;
            item["debit_fc"] = fx ? (object)line.DebitFc : null;
            item["credit_fc"] = fx ? (object)line.CreditFc : null;
            item["closing_fc"] = fx ? (object)line.CloseFc : null;
            return item;
        }

        static void PutAmounts(Dictionary<string, object> item, FundsLine line)
        {
            item["opening"] = line.Open;
            item["debit"] = line.Debit;
            item["credit"] = line.Credit;
            item["closing"] = line.Close;
            item["debit_count"] = line.DebitCount;
            item["credit_count"] = line.CreditCount;
        }
    }
}

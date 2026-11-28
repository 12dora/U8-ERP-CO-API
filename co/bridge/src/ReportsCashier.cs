using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 日记账里一个末级资金科目的期初、区间合计和游标之前的发生额。
    internal sealed class CashierAccount
    {
        public string Code;
        public string Name;
        public string Currency;
        public decimal Open;
        public decimal Debit;
        public decimal Credit;
        // 游标之前（含游标那一行）的借减贷，续页的滚动余额从期初加它起算。
        public decimal Carry;
        public int Count;
    }

    // 查询有没有行（权限判断用；自检时换成不连库的实现）。
    internal delegate bool CashierProbe(string sql, object[] args);

    // 银行日记账 bank_diary、现金日记账 cash_diary：口径同科目明细账 gl_detail（期初、含未记账、按日期时的期初），
    // 科目按标志 bbank / bcash 取末级；分录按科目、期间、日期、凭证排序，余额按科目逐行滚动，由服务端按游标重算。
    // 期间大于 12 的记录缺省不列。
    internal static class ReportsCashier
    {
        const string HeadSql = "SELECT ccode_name, CONVERT(int, bend) bend, CONVERT(int, bbank) bbank, CONVERT(int, bcash) bcash"
            + " FROM code WHERE iyear=? AND ccode=?";

        public static ApiResult Diary(WorkContext ctx, ReportArgs a)
        {
            CashierDiaryArgs q = ReportsCashierReq.Diary(a.Name, ctx.Item.Body);
            DetailArgs d = q.Range;
            int year = d.DateFrom.Length > 0 ? int.Parse(d.DateFrom.Substring(0, 4), CultureInfo.InvariantCulture)
                : a.FiscalYear;
            object[] after = CursorValues(Reports.Uncursor(a.After, ReportsCashierSql.CursorCols.Length));
            CashierScope scope = Scope(q, year);
            CheckAccess(ctx, scope, delegate(string text, object[] values)
            {
                return Rows.One(ctx.Conn, text, values) != null;
            });
            Dictionary<string, object> head = Rows.One(ctx.Conn, HeadSql, new object[] { year, d.Code });
            CheckHead(head, q, year);
            List<CashierAccount> accounts = Load(ctx, scope, q, after);
            List<object> args = new List<object>();
            string sql = ReportsCashierSql.PageQuery(ctx, scope, q, after, args);
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, args.ToArray(), d.Limit + 1);
            Dictionary<string, object> body = Echo(q, year);
            body["name"] = GlSql.Col(head, "ccode_name");
            body["leaf"] = GlSql.Int(head, "bend") != 0;
            Summary(body, accounts);
            body["items"] = Items(rows, accounts, d.Limit);
            body["next"] = rows.Count > d.Limit ? Next(rows[d.Limit - 1]) : null;
            return ApiResult.Ok(body);
        }

        // 科目数据权限要先于任何科目信息（总账选项控制到科目时）：对 code 没有权限，且（含下级时）对它下面带本账标志的
        // 末级科目也都没有权限，一律 403，不透露科目是否存在、名称和标志。
        internal static void CheckAccess(WorkContext ctx, CashierScope scope, CashierProbe any)
        {
            if (PermHook.Allows(ctx, PermObj.Account, scope.Code))
            {
                return;
            }
            if (scope.Prefix)
            {
                List<object> args = new List<object>();
                string sql = ReportsCashierSql.AccountsQuery(ctx, scope, true, args);
                if (any(sql, args.ToArray()))
                {
                    return;
                }
            }
            throw new BridgeException(403, "no_permission", "没有该科目的数据权限");
        }

        // 科目要在该年度存在、带本账的科目标志；不含下级时必须是末级。
        internal static void CheckHead(Dictionary<string, object> head, CashierDiaryArgs q, int year)
        {
            string code = q.Range.Code;
            if (head == null)
            {
                throw GlReq.Bad("科目 " + code + " 在 " + ReportsArap.Idx(year) + " 年度不存在", "code");
            }
            if (GlSql.Int(head, q.Flag) == 0)
            {
                string kind = q.Flag == ReportsCashierReq.BankFlag ? "银行科目" : "现金科目";
                throw GlReq.Bad("科目 " + code + " 不是" + kind, "code");
            }
            if (!q.Range.IncludeSub && GlSql.Int(head, "bend") == 0)
            {
                throw GlReq.Bad("科目 " + code + " 不是末级科目，include_sub 须为 true", "include_sub");
            }
        }

        internal static CashierScope Scope(CashierDiaryArgs q, int year)
        {
            CashierScope s = new CashierScope();
            s.Year = year;
            s.FlagCond = q.Flag == ReportsCashierReq.BankFlag ? ReportsCashierSql.BankCond : ReportsCashierSql.CashCond;
            s.ValidCond = ReportsCashierSql.DiaryValid;
            s.Code = q.Range.Code;
            s.Prefix = q.Range.IncludeSub;
            s.Unposted = q.Range.Unposted;
            return s;
        }

        static List<CashierAccount> Load(WorkContext ctx, CashierScope scope, CashierDiaryArgs q, object[] after)
        {
            List<object> args = new List<object>();
            string sql = ReportsCashierSql.AccountsQuery(ctx, scope, true, args);
            List<Dictionary<string, object>> codes = Capped(ctx, sql, args, "code");
            args = new List<object>();
            sql = ReportsCashierSql.OpeningQuery(ctx, scope, q.Range.PeriodFrom, q.Range.DateFrom, args);
            List<Dictionary<string, object>> opening = Capped(ctx, sql, args, "code");
            args = new List<object>();
            sql = ReportsCashierSql.TotalsQuery(ctx, scope, q, after, args);
            return Accounts(codes, opening, Capped(ctx, sql, args, "code"));
        }

        // 按科目一行的结果；超过上限时拒绝，不静默截断。field 是本接口用来缩小科目范围的参数。
        internal static List<Dictionary<string, object>> Capped(WorkContext ctx, string sql, List<object> args, string field)
        {
            List<Dictionary<string, object>> rows = Rows.Query(ctx.Conn, sql, args.ToArray(),
                ReportsCashierSql.MaxAccounts + 1);
            CheckCap(rows.Count, field);
            return rows;
        }

        internal static void CheckCap(int count, string field)
        {
            int max = ReportsCashierSql.MaxAccounts;
            if (count > max)
            {
                throw GlReq.Bad("资金科目超过 " + max.ToString(CultureInfo.InvariantCulture) + " 个，请用 " + field
                    + " 缩小科目范围", field);
            }
        }

        // 科目清单并上期初和区间合计（只认清单里的科目）。
        internal static List<CashierAccount> Accounts(List<Dictionary<string, object>> codes,
            List<Dictionary<string, object>> opening, List<Dictionary<string, object>> totals)
        {
            Dictionary<string, Dictionary<string, object>> open = ByCode(opening);
            Dictionary<string, Dictionary<string, object>> sum = ByCode(totals);
            List<CashierAccount> list = new List<CashierAccount>();
            for (int i = 0; i < codes.Count; i++)
            {
                CashierAccount one = new CashierAccount();
                one.Code = GlSql.Col(codes[i], "ccode");
                one.Name = GlSql.Col(codes[i], "ccode_name");
                one.Currency = Reports.Text(codes[i], "cexch_name");
                Dictionary<string, object> row;
                if (open.TryGetValue(one.Code, out row))
                {
                    one.Open = GlSql.Money(row, "ob");
                }
                if (sum.TryGetValue(one.Code, out row))
                {
                    one.Debit = GlSql.Money(row, "td");
                    one.Credit = GlSql.Money(row, "tc");
                    one.Carry = GlSql.Money(row, "carry");
                    one.Count = GlSql.Int(row, "n");
                }
                list.Add(one);
            }
            return list;
        }

        internal static Dictionary<string, Dictionary<string, object>> ByCode(List<Dictionary<string, object>> rows)
        {
            Dictionary<string, Dictionary<string, object>> map =
                new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rows.Count; i++)
            {
                map[GlSql.Col(rows[i], "ccode")] = rows[i];
            }
            return map;
        }

        static Dictionary<string, object> Echo(CashierDiaryArgs q, int year)
        {
            DetailArgs d = q.Range;
            bool dates = d.DateFrom.Length > 0;
            Dictionary<string, object> body = Reports.Body();
            body["fiscal_year"] = year;
            body["code"] = d.Code;
            body["include_sub"] = d.IncludeSub;
            body["include_unposted"] = d.Unposted;
            body["cashier_signed_only"] = q.SignedOnly;
            body["include_adjust"] = q.Adjust;
            body["period_from"] = d.PeriodFrom;
            body["period_to"] = d.PeriodTo;
            body["date_from"] = dates ? d.DateFrom : null;
            body["date_to"] = dates ? d.DateTo : null;
            return body;
        }

        // 全部科目合计，另按科目列出（滚动余额按科目计）。
        internal static void Summary(Dictionary<string, object> body, List<CashierAccount> accounts)
        {
            CashierAccount all = new CashierAccount();
            List<object> list = new List<object>();
            for (int i = 0; i < accounts.Count; i++)
            {
                CashierAccount one = accounts[i];
                all.Open += one.Open;
                all.Debit += one.Debit;
                all.Credit += one.Credit;
                all.Count += one.Count;
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["code"] = one.Code;
                item["name"] = one.Name;
                item["currency"] = one.Currency;
                PutTotals(item, one);
                list.Add(item);
            }
            PutTotals(body, all);
            body["accounts"] = list;
        }

        static void PutTotals(Dictionary<string, object> item, CashierAccount one)
        {
            Reports.PutBalance(item, "open", one.Open);
            item["total_debit"] = one.Debit;
            item["total_credit"] = one.Credit;
            Reports.PutBalance(item, "close", one.Open + one.Debit - one.Credit);
            item["line_count"] = one.Count;
        }

        // 本页分录和逐行余额：每个科目从期初加游标之前的发生额起算。
        internal static List<object> Items(List<Dictionary<string, object>> rows, List<CashierAccount> accounts, int limit)
        {
            Dictionary<string, decimal> balance = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < accounts.Count; i++)
            {
                balance[accounts[i].Code] = accounts[i].Open + accounts[i].Carry;
            }
            List<object> items = new List<object>();
            for (int i = 0; i < rows.Count && i < limit; i++)
            {
                Dictionary<string, object> item = Item(rows[i]);
                string code = (string)item["account"];
                decimal running;
                balance.TryGetValue(code, out running);
                running += (decimal)item["debit"] - (decimal)item["credit"];
                balance[code] = running;
                ReportsGlDetail.PutRunning(item, running);
                items.Add(item);
            }
            return items;
        }

        static Dictionary<string, object> Item(Dictionary<string, object> row)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["period"] = GlSql.Int(row, "iperiod");
            item["date"] = GlSql.Col(row, "dt");
            item["sign"] = Reports.Text(row, "csign");
            item["no"] = GlSql.Int(row, "vno");
            item["entry"] = GlSql.Int(row, "inid");
            item["account"] = GlSql.Col(row, "ccode");
            item["account_name"] = GlSql.Col(row, "ccode_name");
            item["digest"] = GlSql.Col(row, "cdigest");
            item["debit"] = GlSql.Money(row, "md");
            item["credit"] = GlSql.Money(row, "mc");
            item["posted"] = GlSql.Int(row, "ibook") != 0;
            item["settle"] = Reports.Text(row, "csettle");
            item["settle_name"] = Reports.Text(row, "cSSName");
            item["ticket_no"] = Reports.Text(row, "cn_id");
            item["ticket_date"] = Reports.Text(row, "tdate");
            item["contra"] = Reports.Text(row, "ccode_equal");
            item["cashier"] = Reports.Text(row, "ccashier");
            Foreign(item, row);
            return item;
        }

        // 外币字段只在科目设了币种时给出。
        static void Foreign(Dictionary<string, object> item, Dictionary<string, object> row)
        {
            string account = Reports.Text(row, "acct_cur");
            bool fx = account != null;
            item["currency"] = fx ? (Reports.Text(row, "cexch_name") ?? account) : null;
            item["debit_fc"] = fx ? (object)GlSql.Money(row, "md_f") : null;
            item["credit_fc"] = fx ? (object)GlSql.Money(row, "mc_f") : null;
            item["rate"] = fx ? (object)Reports.Qty(row, "nfrat") : null;
        }

        internal static string Next(Dictionary<string, object> row)
        {
            return Reports.Cursor(GlSql.Col(row, "ccode"), GlSql.Col(row, "iperiod"), GlSql.Col(row, "dt"),
                GlSql.Col(row, "sq"), GlSql.Col(row, "vno"), GlSql.Col(row, "inid"), GlSql.Col(row, "i_id"));
        }

        // 游标：科目、期间、日期、凭证类别序号、凭证号、分录号、行标识；日期或整数段不对时 400。
        internal static object[] CursorValues(string[] parts)
        {
            if (parts == null)
            {
                return null;
            }
            DateTime day;
            if (parts[0].Length == 0 || !DateTime.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out day))
            {
                throw GlReq.Bad("after 游标无效", "after");
            }
            return new object[]
            {
                parts[0], ReportsDetailReq.CursorInt(parts[1]), parts[2], ReportsDetailReq.CursorInt(parts[3]),
                ReportsDetailReq.CursorInt(parts[4]), ReportsDetailReq.CursorInt(parts[5]),
                ReportsDetailReq.CursorInt(parts[6])
            };
        }
    }
}

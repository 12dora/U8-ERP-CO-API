using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的会计期间是否自然月（FiscalCalendar）部分：各种期间表，以及处理函数之前的统一拒绝。不连库。
    internal static class FiscalCalendarSelfTest
    {
        const string V = "/u8co/v1/vouchers/";

        public static void Run()
        {
            CheckRows();
            CheckRoutes();
            CheckRefusal();
        }

        static void CheckRows()
        {
            Expect("normal", Ok(Year(2026, 1, 0)) && Ok(Year(2028, 1, 0)));
            Expect("no rows", Ok(new List<Dictionary<string, object>>()));
            Expect("26th to 25th", !Ok(Year(2026, 1, 6)));
            Expect("april start", !Ok(Year(2026, 4, 0)));
            // 任一年度有非自然月的期间即拒绝，与写入日期无关。
            List<Dictionary<string, object>> mixed = Year(2027, 1, 0);
            mixed.AddRange(Year(2025, 1, 6));
            Expect("any year", !Ok(mixed));
            List<Dictionary<string, object>> missing = Year(2026, 1, 0);
            missing.RemoveAt(11);
            Expect("missing row", Ok(missing));
            List<Dictionary<string, object>> adjust = Year(2026, 1, 0);
            adjust.Add(Row(2026, 13, "2026-12-31", "2026-12-31"));
            Expect("period 13", Ok(adjust));
            adjust.Add(Row(2025, 12, "", ""));
            Expect("blank dates", Ok(adjust));
        }

        static void CheckRoutes()
        {
            string[] ledger = new string[]
            {
                Requests.GlRoot + "create", Requests.GlRoot + "post", GlTransferReq.PnlPath, IaVoucherReq.Path, PeriodCloseReq.Path,
                OpeningPostReq.Path, Requests.WriteoffPath, Requests.ArapVoucherPath, NotesRegReq.CreatePath, FaChangeReq.Path
            };
            foreach (string path in ledger)
            {
                Expect("dated " + path, Depends(path));
            }
            Expect("receipt", Depends(V + "create", "type", "ar_receipt") && Depends(V + "verify", "type", "ap_bill"));
            Expect("invoice arap verify", Depends(V + "verify", "type", "sale_invoice", "action", "arap_verify")
                && Depends(V + "verify", "type", "sale_invoice", "action", "arap_unverify"));
            Expect("purchase invoice", Depends(V + "generate", "type", "purchase_invoice")
                && Depends(V + "update", "type", "purchase_invoice") && Depends(V + "delete", "type", "purchase_invoice"));
            Expect("stock opening", Depends(V + "create", "type", "stock_opening")
                && Depends(V + "delete", "type", "stock_opening")
                && Depends(V + "verify", "type", "stock_opening", "action", "unverify"));
            Expect("fixed asset", Depends(Requests.ArcRoot + "create", "archive", ArcFa.Name)
                && Depends(Requests.ArcRoot + "update", "archive", ArcFa.Name)
                && Depends(Requests.ArcRoot + "delete", "archive", ArcFa.Name));
            Expect("exchange rate", Depends(Requests.ArcRoot + "update", "archive", ArcExch.Name));
            Expect("documents", !Depends(V + "create", "type", "dispatch")
                && !Depends(V + "verify", "type", "sale_invoice", "action", "verify"));
            Expect("other archive", !Depends(Requests.ArcRoot + "update", "archive", "customer"));
            Expect("read", !Depends(Requests.GlRoot + "list"));
        }

        static void CheckRefusal()
        {
            WorkContext ctx = new WorkContext();
            ctx.Fiscal = new FiscalCalendar(Year(2026, 1, 6));
            ctx.Item = Item(Requests.GlRoot + "create", "2026-09-15");
            Expect("refused", Refused(ctx));
            WorkItem step = Item(V + "create", "2026-09-15", "type", "ar_bill");
            ctx.Item = step;
            Expect("step refused", Refused(ctx));
            ctx.Item = Item(ComposeReq.Path, "2026-09-15");
            ctx.Item.Compose = new ComposePlan();
            ComposeStep one = new ComposeStep();
            one.RawBody = step.Body;
            one.PreInfo = WriteClass.Of(step);
            ctx.Item.Compose.Steps.Add(one);
            Expect("compose refused", Refused(ctx));
            // 无关的写入不查库：没有连接也不报错。
            WorkContext plain = new WorkContext();
            plain.Item = Item(V + "create", "2026-09-15", "type", "dispatch");
            FiscalCalendar.Check(plain);
            ctx.Fiscal = new FiscalCalendar(Year(2026, 1, 0));
            FiscalCalendar.Check(ctx);
        }

        static bool Refused(WorkContext ctx)
        {
            try
            {
                DispatchMore.Try(ctx, ctx.Item.Path);
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 && ex.Code == "state_mismatch" && ex.Message == FiscalCalendar.Refusal;
            }
        }

        static bool Depends(string path, params object[] fields)
        {
            return FiscalCalendar.DependsOnPeriods(Item(path, "2026-09-15", fields));
        }

        static WorkItem Item(string path, string date, params object[] fields)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Date = date;
            item.Body = new Dictionary<string, object>();
            for (int i = 0; i < fields.Length; i += 2)
            {
                item.Body[(string)fields[i]] = fields[i + 1];
            }
            return item;
        }

        static bool Ok(List<Dictionary<string, object>> rows)
        {
            return new FiscalCalendar(rows).CalendarMonths;
        }

        // 一个年度的 12 期：从 month 月开始，每期起止日期提前 back 天。
        static List<Dictionary<string, object>> Year(int year, int month, int back)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            DateTime first = new DateTime(year, month, 1);
            for (int p = 1; p <= 12; p++)
            {
                rows.Add(Row(year, p, Day(first.AddMonths(p - 1).AddDays(-back)), Day(first.AddMonths(p).AddDays(-back - 1))));
            }
            return rows;
        }

        static string Day(DateTime day)
        {
            return day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        static Dictionary<string, object> Row(int year, int period, string begin, string end)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["y"] = year;
            row["p"] = period;
            row["b"] = begin;
            row["e"] = end;
            return row;
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("fiscal " + name);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace U8Co
{
    // 账套的会计期间是否自然月（年度从 1 月开始）的唯一属主。桥的写入按自然月算期间，所以期间不是自然月的账套，
    // 结果取决于期间的写入在处理函数之前统一 409（Check，由 DispatchMore.Try 调用，组合写入的各步骤也经过）；读和其余单据不受影响。
    // 期间取自 UFSYSTEM..UA_Period；没有对应的行、行已删除、12 期以后的调整期、SQL 登录读不到系统库，都按自然月。
    internal sealed class FiscalCalendar
    {
        public const string Refusal = "账套的会计期间不是自然月，接口不支持该写入";
        const string LoadSql = "SELECT iYear AS y, iId AS p, CONVERT(varchar(10), dBegin, 23) AS b, CONVERT(varchar(10), dEnd, 23) AS e"
            + " FROM UFSYSTEM..UA_Period WHERE cAcc_Id = ? AND (bIsDelete = 0 OR bIsDelete IS NULL) ORDER BY iYear, iId";
        const int MaxRows = 5000;
        const int Periods = 12;

        // 结果取决于会计期间的写入分类（WriteClass 的 type）；应收应付单据、汇率档案、发票的应收 / 应付审核见 Dated。
        static readonly string[] Types = new string[]
        {
            "gl", "arap", "notes", "openings", "periods", "ia", "purchase_invoice", "stock_opening", ArcFa.Name
        };

        readonly bool _calendar = true;

        // 账套的期间行：y、p、b、e（起止日期 yyyy-MM-dd）。任一年度的 1–12 期与自然月不同即不是自然月。
        internal FiscalCalendar(List<Dictionary<string, object>> rows)
        {
            foreach (Dictionary<string, object> row in rows)
            {
                if (Odd(row))
                {
                    _calendar = false;
                }
            }
        }

        public bool CalendarMonths
        {
            get { return _calendar; }
        }

        public static FiscalCalendar Load(object conn, string acc)
        {
            try
            {
                SqlNativeError.Clear(conn);
                return new FiscalCalendar(Rows.Query(conn, LoadSql, new object[] { acc ?? "" }, MaxRows));
            }
            catch (COMException)
            {
                if (!ReportsMgmtSales.SysUnreadable(conn))
                {
                    throw;
                }
                return new FiscalCalendar(new List<Dictionary<string, object>>());
            }
        }

        static bool Odd(Dictionary<string, object> row)
        {
            int year = GlSql.Int(row, "y");
            int period = GlSql.Int(row, "p");
            string begin = GlSql.Col(row, "b");
            string end = GlSql.Col(row, "e");
            if (year < 1 || year > 9998 || period < 1 || period > Periods || begin.Length == 0 || end.Length == 0)
            {
                return false;
            }
            DateTime first = new DateTime(year, period, 1);
            return begin != Ymd(first) || end != Ymd(first.AddMonths(1).AddDays(-1));
        }

        static string Ymd(DateTime day)
        {
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // 登录之后、处理函数之前。与期间无关的写入和读路由不查库。
        public static void Check(WorkContext ctx)
        {
            if (ctx != null && DependsOnPeriods(ctx.Item) && !ctx.Fiscal.CalendarMonths)
            {
                throw GlState.Refuse(Refusal);
            }
        }

        // 组合写入任一步骤取决于期间即算（带引用的步骤只看写明的字段，执行时再按解析后的请求体判一次）。
        internal static bool DependsOnPeriods(WorkItem item)
        {
            if (item == null)
            {
                return false;
            }
            if (item.Compose == null)
            {
                return Dated(item.WriteInfo ?? WriteClass.Of(item), item.Body);
            }
            foreach (ComposeStep step in item.Compose.Steps)
            {
                if (Dated(step.PreInfo, step.RawBody))
                {
                    return true;
                }
            }
            return false;
        }

        // 结果取决于会计期间的写入；info 为 null（读路由）不算。
        static bool Dated(WriteRequestInfo info, Dictionary<string, object> body)
        {
            if (info == null)
            {
                return false;
            }
            if (Array.IndexOf(Types, info.Type) >= 0)
            {
                return true;
            }
            if (info.Type == "archives")
            {
                return (Requests.Field(body, "archive") as string) == ArcExch.Name;
            }
            string action = Requests.Field(body, "action") as string;
            VoucherKind kind = Kinds.Find(info.Type);
            return action == ArapAudit.Verify || action == ArapAudit.Unverify
                || (kind != null && (kind.SubId == "AR" || kind.SubId == "AP"));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 固定资产写入（卡片新增、撤销新增）的期间闸门：登录日期必须落在固定资产当前未结账的期间。
    // 当前期间在 AccInformation（cSysID='FA'）：iLastPeriod 是正在处理的月份，dWritableDate 是该月第一天；结账标志是
    // GL_mend.bflag_FA（桥不做固定资产结账）。U8 的 EAI 导入按登录期间写卡片和变动单，桥在调用前先拒绝（409），不交给 U8。
    // 会计期间按自然月划分。只用登录日期的年月：账套库年度（请求的 year）可以早于固定资产当前期间，
    // 不拿它比较；GL_mend 按登录日期的年份取行。
    internal sealed class FaPeriod
    {
        public int Year;
        public int Period;
        // 当前期间的第一天、最后一天（yyyy-MM-dd）。
        public string First;
        public string Last;

        const string OptSqlPlain = "SELECT cName AS n,"
            + " CONVERT(nvarchar(40), LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(cValue)), N''), ISNULL(cDefault, N''))))) AS v"
            + " FROM AccInformation WHERE cSysID=N'FA' AND cName IN (N'iLastPeriod', N'dWritableDate')";
        const string OptSqlHeld = "SELECT cName AS n,"
            + " CONVERT(nvarchar(40), LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(cValue)), N''), ISNULL(cDefault, N''))))) AS v"
            + " FROM AccInformation WITH (HOLDLOCK, ROWLOCK) WHERE cSysID=N'FA' AND cName IN (N'iLastPeriod', N'dWritableDate')";

        internal static string OptionSql(bool held)
        {
            return held ? OptSqlHeld : OptSqlPlain;
        }

        // 读选项、结账标志并判断；不通过 409 state_mismatch。
        internal static FaPeriod Require(WorkContext ctx)
        {
            return Require(ctx, false);
        }

        // held 为真时在事务内持锁复核 AccInformation 与 GL_mend，防止并发结账。
        internal static FaPeriod Require(WorkContext ctx, bool held)
        {
            DateTime login = DateTime.ParseExact(ctx.Item.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Dictionary<string, string> opts = Options(ctx, held);
            PeriodState closed = PeriodFlag.Read(ctx.Conn, PeriodFlag.FixedAsset, login.Year, login.Month, held);
            string lastPeriod = Opt(opts, "iLastPeriod");
            string writable = Opt(opts, "dWritableDate");
            string refusal = Judge(login, lastPeriod, writable, closed);
            if (refusal != null)
            {
                BridgeException ex = ArcGuard.State(refusal);
                if (IsClosedRefusal(login, lastPeriod, writable, closed))
                {
                    Reasons.WithReason(ex, Reasons.PeriodClosed);
                }
                throw ex;
            }
            return Of(login);
        }

        static Dictionary<string, string> Options(WorkContext ctx, bool held)
        {
            Dictionary<string, string> opts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in Rows.Query(ctx.Conn, OptionSql(held), new object[0], 10))
            {
                opts[ArcRead.Cell(row, "n") ?? ""] = ArcRead.Cell(row, "v");
            }
            return opts;
        }

        // 固定资产当前期间本身，不要求登录日期落在期间内（变动单的日期按期间取，FaChange）：year 取可写日期的年份，
        // closed 是该期间的结账标志。读不到当前期间 409 state_mismatch。
        internal static FaPeriod Current(WorkContext ctx, out bool closed)
        {
            return Current(ctx, false, out closed);
        }

        internal static FaPeriod Current(WorkContext ctx, bool held, out bool closed)
        {
            DateTime login = DateTime.ParseExact(ctx.Item.Date.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Dictionary<string, string> opts = Options(ctx, held);
            FaPeriod p = Resolve(login, Opt(opts, "iLastPeriod"), Opt(opts, "dWritableDate"));
            if (p == null)
            {
                throw ArcGuard.State("账套未启用固定资产，或未能读取固定资产的当前期间");
            }
            closed = PeriodFlag.Read(ctx.Conn, PeriodFlag.FixedAsset, p.Year, p.Period, held) == PeriodState.Closed;
            return p;
        }

        // 纯判断（自检覆盖）：当前期间；年度取可写日期的年份（月份与 iLastPeriod 一致时），否则取登录年度；读不到期间返回 null。
        internal static FaPeriod Resolve(DateTime login, string lastPeriod, string writable)
        {
            int period;
            if (lastPeriod == null || !int.TryParse(lastPeriod.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out period)
                || period < 1 || period > 12)
            {
                return null;
            }
            int year = login.Year;
            DateTime open;
            if (writable != null && DateTime.TryParse(writable.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out open)
                && open.Month == period)
            {
                year = open.Year;
            }
            return Of(new DateTime(year, period, 1));
        }

        // 把日期夹进当前期间（yyyy-MM-dd 文本比较）。
        internal string Clamp(string day)
        {
            if (string.CompareOrdinal(day, First) < 0)
            {
                return First;
            }
            return string.CompareOrdinal(day, Last) > 0 ? Last : day;
        }

        static string Opt(Dictionary<string, string> opts, string name)
        {
            string value;
            return opts.TryGetValue(name, out value) ? value : null;
        }

        internal static FaPeriod Of(DateTime login)
        {
            FaPeriod p = new FaPeriod();
            p.Year = login.Year;
            p.Period = login.Month;
            DateTime first = new DateTime(login.Year, login.Month, 1);
            p.First = first.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            p.Last = first.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return p;
        }

        // 纯判断（自检覆盖）：返回拒绝原因，null 放行。lastPeriod、writable 是选项原文，closed 是结账状态（没有行 Missing 按未结账）。
        internal static string Judge(DateTime login, string lastPeriod, string writable, PeriodState closed)
        {
            int period;
            if (lastPeriod == null || !int.TryParse(lastPeriod.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out period)
                || period < 1 || period > 12)
            {
                return "账套未启用固定资产，或未能读取固定资产的当前期间";
            }
            string day = login.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (login.Month != period)
            {
                return "固定资产当前期间是第 " + Num(period) + " 期，登录日期 " + day + " 不在该期间，请将登录日期置于固定资产当前期间内";
            }
            string other = Writable(login, writable);
            if (other != null)
            {
                return other;
            }
            if (closed == PeriodState.Closed)
            {
                return "固定资产 " + Num(login.Year) + " 年第 " + Num(period) + " 期已结账";
            }
            return null;
        }

        // 是否因固定资产当前期间已结账而拒绝（纯判断，--selftest 用）。
        internal static bool IsClosedRefusal(DateTime login, string lastPeriod, string writable, PeriodState closed)
        {
            return closed == PeriodState.Closed && Judge(login, lastPeriod, writable, PeriodState.Open) == null;
        }

        // dWritableDate 解析得出、且年月与登录日期不同时给原因；解析不了不判断（以 iLastPeriod 为准）。
        static string Writable(DateTime login, string writable)
        {
            DateTime open;
            if (writable == null || !DateTime.TryParse(writable.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out open))
            {
                return null;
            }
            if (open.Year == login.Year && open.Month == login.Month)
            {
                return null;
            }
            return "固定资产当前期间是 " + Num(open.Year) + " 年 " + Num(open.Month) + " 月，登录日期 "
                + login.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 不在该期间";
        }

        internal string Label()
        {
            return Num(Year) + " 年第 " + Num(Period) + " 期";
        }

        static string Num(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 凭证整理的闸门与计划（只读 SQL，在请求连接上）。计划照 U8 VoucherRule.FilingVoucher 的口径：每个凭证类别（dsign）
    // 从本期已记账的最大号 + 1 起，把号码不小于它的未记账凭证（ibook=0，按 order 排序）连续编号；已记账最大号到 32767 的类别跳过。
    internal static class GlCompactCheck
    {
        public const string PeriodCode = "period_closed";
        public const string BusyCode = "busy";
        // 与 U8 GetRepeatVoucherNo 同口径：同一类别同一号码有不止一张凭证（按首行 inid=1 计）。
        const string RepeatSql = "SELECT TOP 21 csign + N'-' + CONVERT(nvarchar(12), ino_id) k FROM GL_accvouch"
            + " WHERE iyear=? AND iperiod=? AND inid=1 GROUP BY csign, ino_id HAVING COUNT(*)>1 ORDER BY csign, ino_id";
        const string EditingSql = "SELECT TOP 1 ISNULL(cuser,N'') u FROM GL_mvcontrol WHERE (iyear=? OR iyear IS NULL) AND iperiod=?";
        // 凭证内控（U8 VoucherOptionDao.IsStartupLog）：开了以后 U8 不允许整理凭证号。
        const string StartupLogSql = "SELECT TOP 1 CONVERT(varchar(1), bStartupLog) b FROM VariationBillOptions"
            + " WHERE BillTypeName=N'gl_accvouch' AND bStartupLog=1";
        const string MonthSql = "SELECT CONVERT(varchar(1), ISNULL(bflag,0)) f FROM GL_mend WHERE iyear=? AND iperiod=?";
        const string PlanHead = "WITH p AS (SELECT isignseq, MAX(ino_id) mx FROM GL_accvouch WHERE iyear=? AND iperiod=? AND ibook=1"
            + " GROUP BY isignseq), u AS (SELECT a.isignseq, a.ino_id, ISNULL(p.mx,0) b, ROW_NUMBER() OVER (PARTITION BY a.isignseq ORDER BY ";
        const string PlanTail = ") rn FROM GL_accvouch a LEFT JOIN p ON p.isignseq=a.isignseq"
            + " WHERE a.iyear=? AND a.iperiod=? AND a.ibook=0 AND a.inid=1 AND a.ino_id>ISNULL(p.mx,0) AND ISNULL(p.mx,0)<32767)"
            + " SELECT s.csign, CONVERT(varchar(12), u.isignseq) q, CONVERT(varchar(12), MAX(u.b)) b, CONVERT(varchar(12), COUNT(*)) n,"
            + " CONVERT(varchar(12), SUM(CASE WHEN u.ino_id<>u.b+u.rn THEN 1 ELSE 0 END)) m, CONVERT(varchar(12), MAX(u.ino_id)) x"
            + " FROM u JOIN dsign s ON s.isignseq=u.isignseq GROUP BY s.csign, u.isignseq ORDER BY u.isignseq";
        // 排序同 U8 GetVoucherDataReOrder（sortType 0 / 1 / 2）。
        static readonly string[] OrderBy = new string[]
        {
            "a.ino_id", "a.dbill_date, a.ino_id", "ISNULL(a.daudit_date, a.dbill_date), a.ino_id"
        };

        // 闸门顺序：期间存在且未结账、凭证内控未启用、没人在填制凭证、没有重号。都不写入。
        public static void Gates(object conn, GlCompactAsk ask)
        {
            Month(conn, ask);
            if (Rows.Scalar(conn, StartupLogSql, new object[0]) != null)
            {
                throw GlState.Refuse("已启用凭证内控，不能整理凭证号");
            }
            Dictionary<string, object> editing = Rows.One(conn, EditingSql, new object[] { ask.Year, ask.Period });
            if (editing != null)
            {
                string user = GlSql.Col(editing, "u");
                throw new BridgeException(409, BusyCode, "有用户正在填制凭证，请稍后重试" + (user.Length > 0 ? "（" + user + "）" : ""));
            }
            List<string> repeat = Repeats(conn, ask);
            if (repeat.Count > 0)
            {
                bool more = repeat.Count > 20;
                if (more)
                {
                    repeat.RemoveRange(20, repeat.Count - 20);
                }
                Dictionary<string, object> detail = new Dictionary<string, object>();
                detail["duplicates"] = repeat;
                throw GlState.Refuse("以下凭证重号，不能进行凭证整理：" + string.Join("，", repeat.ToArray())
                    + (more ? " 等" : "")).WithDetail(detail);
            }
        }

        static void Month(object conn, GlCompactAsk ask)
        {
            string flag = Rows.Scalar(conn, MonthSql, new object[] { ask.Year, ask.Period });
            if (flag == null)
            {
                throw GlState.Refuse("总账没有 " + ask.Year.ToString(CultureInfo.InvariantCulture) + " 年第 "
                    + ask.Period.ToString(CultureInfo.InvariantCulture) + " 期");
            }
            if (flag.Trim() != "0")
            {
                throw new BridgeException(409, PeriodCode, "该期间总账已结账，不能整理凭证");
            }
        }

        // 最多 21 条（「类别-号码」），多出的一条只用来判断「等」。
        static List<string> Repeats(object conn, GlCompactAsk ask)
        {
            List<string> list = new List<string>();
            foreach (Dictionary<string, object> row in Rows.Query(conn, RepeatSql, new object[] { ask.Year, ask.Period }, 21))
            {
                list.Add(GlSql.Col(row, "k"));
            }
            return list;
        }

        public static string PlanSql(int sortType)
        {
            return PlanHead + OrderBy[sortType] + PlanTail;
        }

        // 每个有未记账凭证可整理的类别一行，按 isignseq 排序。
        public static List<GlCompactSign> Plan(object conn, GlCompactAsk ask)
        {
            List<GlCompactSign> list = new List<GlCompactSign>();
            object[] args = new object[] { ask.Year, ask.Period, ask.Year, ask.Period };
            foreach (Dictionary<string, object> row in Rows.Query(conn, PlanSql(ask.SortType), args, 1000))
            {
                GlCompactSign s = new GlCompactSign();
                s.Sign = GlSql.Col(row, "csign");
                s.Seq = Int(row, "q");
                s.Base = Int(row, "b");
                s.Count = Int(row, "n");
                s.Moved = Int(row, "m");
                s.Max = Int(row, "x");
                list.Add(s);
            }
            return list;
        }

        static int Int(Dictionary<string, object> row, string name)
        {
            int value;
            return int.TryParse(GlSql.Col(row, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0;
        }

        // 整理后（同一排序）每个类别都应是 Base+1 起连续、没有要改号的凭证，张数与已记账最大号不变。
        public static string Mismatch(List<GlCompactSign> before, List<GlCompactSign> after)
        {
            Dictionary<int, GlCompactSign> now = new Dictionary<int, GlCompactSign>();
            foreach (GlCompactSign s in after)
            {
                now[s.Seq] = s;
            }
            foreach (GlCompactSign s in before)
            {
                GlCompactSign a;
                if (!now.TryGetValue(s.Seq, out a) || a.Count != s.Count || a.Base != s.Base || a.Moved != 0 || a.Max != a.LastNo)
                {
                    return s.Sign;
                }
            }
            return null;
        }

        // 失败后核对：计划与调用前完全相同，说明 U8 的事务没有留下改动。
        public static bool Same(List<GlCompactSign> before, List<GlCompactSign> after)
        {
            if (before.Count != after.Count)
            {
                return false;
            }
            for (int i = 0; i < before.Count; i++)
            {
                GlCompactSign x = before[i];
                GlCompactSign y = after[i];
                if (x.Seq != y.Seq || x.Base != y.Base || x.Count != y.Count || x.Moved != y.Moved || x.Max != y.Max)
                {
                    return false;
                }
            }
            return true;
        }
    }
}

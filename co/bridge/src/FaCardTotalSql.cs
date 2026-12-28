using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 新建卡片在 fa_Objects 中分配的 4 个内部计数器。
    internal sealed class FaCardIds
    {
        public int CardId;
        public int OptId;
        public string CardNum;
        public int DeptScaleId;
    }

    // 固定资产卡片受控 SQL 共用操作：账套选项、fa_Objects 锁与编号、fa_Total 增减与对账、引用计数 lByUsed。
    // 表名列名全部常量，参数只走 ?，调用方负责在单个 CoTrans 事务内执行。
    internal static class FaCardTotalSql
    {
        internal const string OptSql = "SELECT cName AS n,"
            + " CONVERT(nvarchar(60), LTRIM(RTRIM(ISNULL(NULLIF(LTRIM(RTRIM(cValue)), N''), ISNULL(cDefault, N''))))) AS v"
            + " FROM AccInformation WITH (HOLDLOCK, ROWLOCK)"
            + " WHERE cSysID=N'FA' AND cName IN (N'bAutoFillNumber', N'iCardNumLen', N'sBeginCardNum',"
            + " N'bDeprBySource', N'bDeprByProject', N'bGetDeprSubjectByType',"
            + " N'iCardNumType', N'iCardNumAutoType', N'dStartDate')";
        const string LockObjSql = "SELECT iObjectNum AS num, ISNULL(lMaxID, 0) AS mx FROM fa_Objects WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE iObjectNum IN (1, 2, 5, 11)";
        const string InsertObjSql = "INSERT INTO fa_Objects (iObjectNum, lMaxID) VALUES (?, ?)";
        const string UpdateObjSql = "UPDATE fa_Objects SET lMaxID=? WHERE iObjectNum=?";
        const string CardExistsSql = "SELECT TOP 1 sCardNum AS c FROM fa_Cards WITH (UPDLOCK, HOLDLOCK) WHERE sCardNum=?";
        const string CardRangeCountSql = "SELECT COUNT(DISTINCT sCardNum) FROM fa_Cards"
            + " WHERE TRY_CONVERT(int, sCardNum) >= ? AND TRY_CONVERT(int, sCardNum) < ?";
        const string CardFirstGapSql = "SELECT TOP 1 a.n + 1 AS gap FROM ("
            + " SELECT DISTINCT TRY_CONVERT(int, sCardNum) AS n FROM fa_Cards"
            + " WHERE TRY_CONVERT(int, sCardNum) >= ? AND TRY_CONVERT(int, sCardNum) < ?) a"
            + " WHERE NOT EXISTS (SELECT 1 FROM fa_Cards b WHERE TRY_CONVERT(int, b.sCardNum) = a.n + 1)"
            + " ORDER BY a.n";
        const string CardMaxBelowSql = "SELECT MAX(TRY_CONVERT(int, sCardNum)) FROM fa_Cards"
            + " WHERE TRY_CONVERT(int, sCardNum) < ?";
        const string LockTotalSql = "SELECT"
            + " CONVERT(decimal(28,6), ISNULL(lMonthCount, 0)) AS mcnt,"
            + " CONVERT(decimal(28,6), ISNULL(lCount, 0)) AS cnt,"
            + " CONVERT(decimal(28,6), ISNULL(dblMonthValue, 0)) AS mval,"
            + " CONVERT(decimal(28,6), ISNULL(dblValue, 0)) AS val,"
            + " CONVERT(decimal(28,6), ISNULL(dblAddValue, 0)) AS addv,"
            + " CONVERT(decimal(28,6), ISNULL(dblDecValue, 0)) AS decv,"
            + " CONVERT(decimal(28,6), ISNULL(dblMonthDeprTotal, 0)) AS mdeprt,"
            + " CONVERT(decimal(28,6), ISNULL(dblDeprTotal, 0)) AS deprt,"
            + " CONVERT(decimal(28,6), ISNULL(dblDepr, 0)) AS depr,"
            + " CONVERT(decimal(28,6), ISNULL(dblTransInDeprTotal, 0)) AS tin,"
            + " CONVERT(decimal(28,6), ISNULL(dblTransOutDeprTotal, 0)) AS tout,"
            + " CONVERT(decimal(28,6), ISNULL(dblYearValue, 0)) AS yval,"
            + " CONVERT(decimal(28,6), ISNULL(dblYearDeprTotal, 0)) AS ydeprt,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastAccrualValue, 0)) AS lacc,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastDepr, 0)) AS ldepr,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastAddValue, 0)) AS ladd,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastDecValue, 0)) AS ldec,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastWork, 0)) AS lwork,"
            + " CONVERT(decimal(28,6), ISNULL(dblLastWorkTotal, 0)) AS lworkt,"
            + " CONVERT(decimal(28,6), ISNULL(dblWork, 0)) AS work,"
            + " CONVERT(decimal(28,6), ISNULL(dblWorkT, 0)) AS workt,"
            + " CONVERT(decimal(28,6), ISNULL(dblAccrualValue, 0)) AS acc"
            + " FROM fa_Total WITH (UPDLOCK, HOLDLOCK)"
            + " WHERE sDeptNum=? AND sTypeNum=? AND iPeriod=? AND iyear=?";
        const string InsertTotalSql = "INSERT INTO fa_Total (sDeptNum, sTypeNum, iPeriod, lMonthCount, lCount,"
            + " dblYearValue, dblYearDeprTotal, dblLastAccrualValue, dblLastDepr, dblLastAddValue, dblLastDecValue,"
            + " dblLastWork, dblLastWorkTotal, dblWork, dblWorkT, dblMonthValue, dblValue, dblMonthDeprTotal,"
            + " dblDeprTotal, dblAddValue, dblDecValue, dblTransInDeprTotal, dblTransOutDeprTotal,"
            + " dblAccrualValue, dblDepr, iyear)"
            + " VALUES (?, ?, ?, 0, 1, CONVERT(float, ?), CONVERT(float, ?), 0, 0, 0, 0, 0, 0, 0, 0, 0,"
            + " CONVERT(float, ?), 0, CONVERT(float, ?), CONVERT(float, ?), 0, CONVERT(float, ?), 0, 0, 0, ?)";
        const string AddTotalSql = "UPDATE fa_Total SET lCount = ISNULL(lCount, 0) + 1,"
            + " dblValue = ISNULL(dblValue, 0) + CONVERT(float, ?),"
            + " dblAddValue = ISNULL(dblAddValue, 0) + CONVERT(float, ?),"
            + " dblDeprTotal = ISNULL(dblDeprTotal, 0) + CONVERT(float, ?),"
            + " dblTransInDeprTotal = ISNULL(dblTransInDeprTotal, 0) + CONVERT(float, ?),"
            + " dblYearValue = ISNULL(dblYearValue, 0) + CONVERT(float, ?),"
            + " dblYearDeprTotal = ISNULL(dblYearDeprTotal, 0) + CONVERT(float, ?)"
            + " WHERE sDeptNum=? AND sTypeNum=? AND iPeriod=? AND iyear=?";
        const string SubTotalSql = "UPDATE fa_Total SET lCount = ISNULL(lCount, 0) - 1,"
            + " dblValue = ISNULL(dblValue, 0) - CONVERT(float, ?),"
            + " dblAddValue = ISNULL(dblAddValue, 0) - CONVERT(float, ?),"
            + " dblDeprTotal = ISNULL(dblDeprTotal, 0) - CONVERT(float, ?),"
            + " dblTransInDeprTotal = ISNULL(dblTransInDeprTotal, 0) - CONVERT(float, ?),"
            + " dblYearValue = ISNULL(dblYearValue, 0) - CONVERT(float, ?),"
            + " dblYearDeprTotal = ISNULL(dblYearDeprTotal, 0) - CONVERT(float, ?)"
            + " WHERE sDeptNum=? AND sTypeNum=? AND iPeriod=? AND iyear=?";
        internal const string DelTotalSql = "DELETE FROM fa_Total"
            + " WHERE sDeptNum=? AND sTypeNum=? AND iPeriod=? AND iyear=?"
            + " AND ABS(ISNULL(lMonthCount, 0)) < 0.0001"
            + " AND ABS(ISNULL(lCount, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblYearValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblYearDeprTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastAccrualValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastDepr, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastAddValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastDecValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastWork, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblLastWorkTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblWork, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblWorkT, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblMonthValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblMonthDeprTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblDeprTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblAddValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblDecValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblTransInDeprTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblTransOutDeprTotal, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblAccrualValue, 0)) < 0.0001"
            + " AND ABS(ISNULL(dblDepr, 0)) < 0.0001";
        const string ReconcileSql = "SELECT"
            + " CONVERT(decimal(28,6), ISNULL(SUM(ds.dblScale), 0)) AS cnt,"
            + " CONVERT(decimal(28,6), ISNULL(SUM(cd.dblValue), 0)) AS val,"
            + " CONVERT(decimal(28,6), ISNULL(SUM(CASE ?"
            + " WHEN 1 THEN dd.dblDeprT1 WHEN 2 THEN dd.dblDeprT2 WHEN 3 THEN dd.dblDeprT3"
            + " WHEN 4 THEN dd.dblDeprT4 WHEN 5 THEN dd.dblDeprT5 WHEN 6 THEN dd.dblDeprT6"
            + " WHEN 7 THEN dd.dblDeprT7 WHEN 8 THEN dd.dblDeprT8 WHEN 9 THEN dd.dblDeprT9"
            + " WHEN 10 THEN dd.dblDeprT10 WHEN 11 THEN dd.dblDeprT11 WHEN 12 THEN dd.dblDeprT12"
            + " ELSE 0 END), 0)) AS deprt"
            + " FROM (SELECT sCardNum, MAX(sCardID) AS sCardID FROM fa_Cards"
            + " WHERE dInputDate <= CONVERT(datetime, CONVERT(date, ?, 23))"
            + " AND (dTransDate IS NULL OR dTransDate <= CONVERT(datetime, CONVERT(date, ?, 23)))"
            + " AND (dDisposeDate IS NULL OR dDisposeDate <= CONVERT(datetime, CONVERT(date, ?, 23)))"
            + " GROUP BY sCardNum) cur"
            + " JOIN fa_Cards c ON c.sCardID = cur.sCardID"
            + " JOIN fa_Cards_Detail cd ON cd.sCardID = c.sCardID"
            + " JOIN fa_DeptScale ds ON ds.sCardNum = c.sCardNum AND ds.lOptID = c.lOptID AND ds.sDeptNum = cd.sDeptNum"
            + " JOIN fa_DeprTransactions_Detail dd ON dd.sCardNum = c.sCardNum AND dd.sDeptNum = cd.sDeptNum AND dd.iyear = ?"
            + " WHERE c.dDisposeDate IS NULL AND cd.sDeptNum = ? AND c.sTypeNum = ?";

        internal static FaCardOptions ReadOptions(object conn, int fiscalYear)
        {
            Dictionary<string, string> raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in Rows.Query(conn, OptSql, new object[0], 20))
            {
                raw[ArcRead.Cell(row, "n") ?? ""] = ArcRead.Cell(row, "v");
            }
            return FaCardOptions.Parse(raw, fiscalYear);
        }

        // 锁定 fa_Objects 计数器行并返回当前值（缺失则补 0）。
        internal static Dictionary<int, int> LockCounters(object conn)
        {
            Dictionary<int, int> map = new Dictionary<int, int>();
            foreach (Dictionary<string, object> row in Rows.Query(conn, LockObjSql, new object[0], 10))
            {
                map[GlSql.Int(row, "num")] = GlSql.Int(row, "mx");
            }
            int[] needed = new int[] { 1, 2, 5, 11 };
            for (int i = 0; i < needed.Length; i++)
            {
                if (!map.ContainsKey(needed[i]))
                {
                    GlSql.Exec(conn, InsertObjSql, new object[] { needed[i], 0 });
                    map[needed[i]] = 0;
                }
            }
            return map;
        }

        // 分配 sCardID(1)、lOptID(2)、sCardNum(5)、fa_DeptScale.sID(11)（调用方已通过 LockCounters 加锁）。
        internal static FaCardIds AllocateIds(object conn, FaCardOptions opts, Dictionary<int, int> counters)
        {
            FaCardIds ids = new FaCardIds();
            ids.CardId = Bump(conn, 1, counters[1]);
            ids.OptId = Bump(conn, 2, counters[2]);
            ids.DeptScaleId = Bump(conn, 11, counters[11]);
            ids.CardNum = AllocateCardNum(conn, opts, counters[5]);
            return ids;
        }

        static int Bump(object conn, int objNum, int current)
        {
            int next = current + 1;
            GlSql.Exec(conn, UpdateObjSql, new object[] { next, objNum });
            return next;
        }

        // 按 bAutoFillNumber、sBeginCardNum、iCardNumLen 分配卡片编号（同 U8 fa_Q_GetCardNum 规则）。
        static string AllocateCardNum(object conn, FaCardOptions opts, int currentMax)
        {
            int start = FaCardCalc.NextCardStart(opts.BeginCardNum, currentMax);
            int chosen = opts.AutoFillNumber ? FindGapOrNext(conn, opts, start) : NextFree(conn, opts, start);
            if (chosen > currentMax)
            {
                GlSql.Exec(conn, UpdateObjSql, new object[] { chosen, 5 });
            }
            return FaCardCalc.FormatCardNum(chosen, opts.CardNumLen);
        }

        static int FindGapOrNext(object conn, FaCardOptions opts, int start)
        {
            int begin = opts.BeginCardNum;
            if (start <= begin)
            {
                return NextFree(conn, opts, begin);
            }
            string first = FaCardCalc.FormatCardNum(begin, opts.CardNumLen);
            if (Rows.Scalar(conn, CardExistsSql, new object[] { first }) == null)
            {
                return begin;
            }
            int count = FaCardCalc.ParsePositiveInt(
                Rows.Scalar(conn, CardRangeCountSql, new object[] { begin, start }), 0);
            if (count >= start - begin)
            {
                return NextFree(conn, opts, start);
            }
            int gap = FaCardCalc.ParsePositiveInt(
                Rows.Scalar(conn, CardFirstGapSql, new object[] { begin, start }), start);
            return NextFree(conn, opts, gap);
        }

        static int NextFree(object conn, FaCardOptions opts, int start)
        {
            int candidate = start < 1 ? 1 : start;
            for (int i = 0; i < 1000; i++)
            {
                string code = FaCardCalc.FormatCardNum(candidate, opts.CardNumLen);
                if (Rows.Scalar(conn, CardExistsSql, new object[] { code }) == null)
                {
                    return candidate;
                }
                candidate++;
            }
            throw ArcGuard.State("未能分配可用的固定资产卡片编号");
        }

        // 撤销最大卡片编号时回退 fa_Objects(5)，保留 sBeginCardNum 下界（同 U8 fa_Q_DelCardNum）。
        internal static void RollbackCardNum(object conn, string deletedCardNum, int currentMax, FaCardOptions opts)
        {
            int deleted = FaCardCalc.ParsePositiveInt(deletedCardNum, 0);
            if (deleted <= 0 || deleted != currentMax)
            {
                return;
            }
            string prev = Rows.Scalar(conn, CardMaxBelowSql, new object[] { deleted });
            int nextMax = FaCardCalc.RollbackCounter(opts.BeginCardNum, FaCardCalc.ParsePositiveInt(prev, 0));
            GlSql.Exec(conn, UpdateObjSql, new object[] { nextMax, 5 });
        }

        internal static void AddTotal(object conn, FaCardPlan plan, FaCardResolved r, FaPeriod period)
        {
            FaTotalRow cur = ReadTotal(conn, plan.Dept, plan.Type, period);
            string v = FaCardReq.Format(r.Value);
            string d = FaCardReq.Format(r.DeprTotal);
            string pv = FaCardReq.Format(r.PeriodValue);
            string pd = FaCardReq.Format(r.PeriodDeprTotal);
            if (cur == null)
            {
                GlSql.Exec(conn, InsertTotalSql, new object[]
                {
                    plan.Dept, plan.Type, period.Period, pv, pd, v, d, v, d, period.Year
                });
                return;
            }
            GlSql.Exec(conn, AddTotalSql, new object[]
            {
                v, v, d, d, pv, pd, plan.Dept, plan.Type, period.Period, period.Year
            });
        }

        internal static void SubTotal(object conn, string dept, string type, FaPeriod period, decimal[] amounts)
        {
            FaTotalRow cur = ReadTotal(conn, dept, type, period);
            if (cur == null)
            {
                throw new BridgeException(500, "internal", "未找到对应的固定资产汇总行，已回滚");
            }
            string v = FaCardReq.Format(amounts[0]);
            string d = FaCardReq.Format(amounts[1]);
            string pv = FaCardReq.Format(amounts[2]);
            string pd = FaCardReq.Format(amounts[3]);
            GlSql.Exec(conn, SubTotalSql, new object[]
            {
                v, v, d, d, pv, pd, dept, type, period.Period, period.Year
            });
            FaTotalRow after = ReadTotal(conn, dept, type, period);
            if (FaCardCalc.TotalEmpty(after))
            {
                GlSql.Exec(conn, DelTotalSql, new object[] { dept, type, period.Period, period.Year });
            }
        }

        // 事务内对账：汇总行 fa_Total 必须与该部门、类别全部在役卡片明细合计一致，否则抛异常回滚。
        internal static void Reconcile(object conn, string dept, string type, FaPeriod period)
        {
            FaTotalRow total = ReadTotal(conn, dept, type, period);
            Dictionary<string, object> sum = Rows.One(conn, ReconcileSql, new object[]
            {
                period.Period, period.Last, period.Last, period.Last, period.Year, dept, type
            });
            decimal cnt = Dec(sum, "cnt");
            decimal val = Dec(sum, "val");
            decimal deprt = Dec(sum, "deprt");
            if (!FaCardCalc.TotalMatches(total, cnt, val, deprt))
            {
                throw new BridgeException(500, "internal", "固定资产汇总对账不一致，已回滚");
            }
        }

        internal static void IncUsage(object conn, string type, string dept, string origin, string status, string method)
        {
            GlSql.Exec(conn, "UPDATE fa_AssetTypes SET lByUsed = ISNULL(lByUsed, 0) + 1 WHERE sNum=?", new object[] { type });
            GlSql.Exec(conn, "UPDATE fa_Departments SET lByUsed = ISNULL(lByUsed, 0) + 1 WHERE sNum=?", new object[] { dept });
            GlSql.Exec(conn, "UPDATE fa_Origins SET lByUsed = ISNULL(lByUsed, 0) + 1 WHERE sID=?", new object[] { origin });
            GlSql.Exec(conn, "UPDATE fa_Status SET lByUsed = ISNULL(lByUsed, 0) + 1 WHERE sID=?", new object[] { status });
            GlSql.Exec(conn, "UPDATE fa_Depreciations SET lByUsed = ISNULL(lByUsed, 0) + 1 WHERE sID=?", new object[] { method });
        }

        internal static void DecUsage(object conn, string type, string dept, string origin, string status, string method)
        {
            GlSql.Exec(conn, "UPDATE fa_AssetTypes SET lByUsed = CASE WHEN ISNULL(lByUsed, 0) > 0 THEN lByUsed - 1 ELSE 0 END WHERE sNum=?",
                new object[] { type });
            GlSql.Exec(conn, "UPDATE fa_Departments SET lByUsed = CASE WHEN ISNULL(lByUsed, 0) > 0 THEN lByUsed - 1 ELSE 0 END WHERE sNum=?",
                new object[] { dept });
            GlSql.Exec(conn, "UPDATE fa_Origins SET lByUsed = CASE WHEN ISNULL(lByUsed, 0) > 0 THEN lByUsed - 1 ELSE 0 END WHERE sID=?",
                new object[] { origin });
            GlSql.Exec(conn, "UPDATE fa_Status SET lByUsed = CASE WHEN ISNULL(lByUsed, 0) > 0 THEN lByUsed - 1 ELSE 0 END WHERE sID=?",
                new object[] { status });
            GlSql.Exec(conn, "UPDATE fa_Depreciations SET lByUsed = CASE WHEN ISNULL(lByUsed, 0) > 0 THEN lByUsed - 1 ELSE 0 END WHERE sID=?",
                new object[] { method });
        }

        static FaTotalRow ReadTotal(object conn, string dept, string type, FaPeriod period)
        {
            Dictionary<string, object> row = Rows.One(conn, LockTotalSql,
                new object[] { dept, type, period.Period, period.Year });
            if (row == null)
            {
                return null;
            }
            FaTotalRow t = new FaTotalRow();
            t.MonthCount = Dec(row, "mcnt");
            t.Count = Dec(row, "cnt");
            t.MonthValue = Dec(row, "mval");
            t.Value = Dec(row, "val");
            t.AddValue = Dec(row, "addv");
            t.DecValue = Dec(row, "decv");
            t.MonthDeprTotal = Dec(row, "mdeprt");
            t.DeprTotal = Dec(row, "deprt");
            t.Depr = Dec(row, "depr");
            t.TransInDeprTotal = Dec(row, "tin");
            t.TransOutDeprTotal = Dec(row, "tout");
            t.YearValue = Dec(row, "yval");
            t.YearDeprTotal = Dec(row, "ydeprt");
            t.LastAccrualValue = Dec(row, "lacc");
            t.LastDepr = Dec(row, "ldepr");
            t.LastAddValue = Dec(row, "ladd");
            t.LastDecValue = Dec(row, "ldec");
            t.LastWork = Dec(row, "lwork");
            t.LastWorkTotal = Dec(row, "lworkt");
            t.Work = Dec(row, "work");
            t.WorkT = Dec(row, "workt");
            t.AccrualValue = Dec(row, "acc");
            return t;
        }

        internal static decimal Dec(Dictionary<string, object> row, string col)
        {
            string text = GlSql.Col(row, col);
            decimal v;
            return text.Length > 0 && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0m;
        }
    }
}

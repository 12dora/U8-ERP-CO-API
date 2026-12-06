using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 一次事务里写暂估成本的连接和参数：账套的存货数量、单价小数位（传给 Pu_WBRkdCostPrice，同 PU_AutoSettleSingle），
    // 以及已经动过的入库单表头（第一次动表头带 ufts 乐观检查）。
    internal sealed class IaEstimateRun
    {
        public object Conn;
        public int Quan;
        public int Pri;
        public HashSet<int> Touched = new HashSet<int>();
    }

    // 暂估成本录入的写：照 U8 窗体 frmBatchInputPUCost（CHHSSQL，授权 IA0020）对普通采购入库单行执行的语句，按它的顺序：
    // 1. 入库单表头 cMemo 自赋值（只为推进表头 ufts）；2. 行上写不含税单价 iUnitCost、暂估单价 faCost、不含税金额 iPrice（以及暂估金额 iAPrice，
    // 与 iPrice 保持一致：窗体列表里的暂估行两者恒等）；3. Exec Pu_WBRkdCostPrice：按 iPrice / iUnitCost 重算该行的税额、价税合计、原币列。
    // 只写这些列。事务里先「证明可恢复」（把当前值按同一套语句写回，所有相关列必须与原样相同），再写目标值并回读核对。
    internal static class IaEstimateWrite
    {
        const string TouchSql = "UPDATE rdrecord01 SET cMemo = RdRecord.cMemo FROM rdrecord01 AS RdRecord"
            + " INNER JOIN rdrecords01 AS RdRecords ON RdRecord.ID = RdRecords.ID WHERE RdRecords.AutoID = ?";
        const string TouchGuard = " AND RdRecord.ufts = CONVERT(binary(8), CONVERT(bigint, ?))";
        const string CostSql = "UPDATE rdrecords01 SET iUnitCost = CONVERT(decimal(30,10), ?), faCost = CONVERT(decimal(30,10), ?),"
            + " iPrice = CONVERT(money, ?), iAPrice = CONVERT(money, ?) WHERE AutoID = ? AND ISNULL(cbAccounter, N'') = N''"
            + " AND ISNULL(iSQuantity, 0) = 0";
        const string ProcSql = "SET NOCOUNT ON; DECLARE @e int; SET @e = 0; EXEC Pu_WBRkdCostPrice ?, ?, ?, 0, @e OUTPUT;"
            + " SELECT CONVERT(varchar(10), @e) AS e";
        const string SnapSql = "SELECT CONVERT(varchar(60), a.iUnitCost) AS uc, CONVERT(varchar(60), a.faCost) AS fa,"
            + " CONVERT(varchar(60), CONVERT(decimal(30,4), a.iPrice)) AS pr, CONVERT(varchar(60), CONVERT(decimal(30,4), a.iAPrice)) AS ap,"
            + " CONVERT(varchar(60), CONVERT(decimal(30,4), a.iTaxPrice)) AS tax, CONVERT(varchar(60), CONVERT(decimal(30,4), a.iSum)) AS sm,"
            + " CONVERT(varchar(60), CONVERT(decimal(30,4), a.iOriMoney)) AS om, CONVERT(varchar(60), CONVERT(decimal(30,4), a.iOriSum)) AS os,"
            + " CONVERT(varchar(60), CONVERT(decimal(30,4), a.iOriTaxPrice)) AS ot, CONVERT(varchar(60), a.iOriCost) AS oc,"
            + " CONVERT(varchar(60), a.iOriTaxCost) AS otc, CONVERT(varchar(60), (SELECT MAX(m.iUnitCost) FROM mainbatch m"
            + " WHERE m.RdID = a.AutoID AND m.cvouchtype = N'01')) AS mb, CONVERT(varchar(60), (SELECT MIN(m.iUnitCost) FROM mainbatch m"
            + " WHERE m.RdID = a.AutoID AND m.cvouchtype = N'01')) AS mn FROM rdrecords01 a WHERE a.AutoID = ?";
        static readonly string[] Keys = new string[] { "uc", "fa", "pr", "ap", "tax", "sm", "om", "os", "ot", "oc", "otc", "mb", "mn" };
        const decimal Eps = 0.0001m;
        const decimal Limit = 1000000000000m;

        // 事务里依次：证明可恢复、写目标值、核对。
        public static void Apply(IaEstimateRun run, List<IaEstimateRow> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                Prove(run, rows[i]);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                IaEstimateRow row = rows[i];
                row.After = Put(run, row, Plain(row.Cost), Plain(row.Amount));
                if (!Landed(row.After, row))
                {
                    throw new BridgeException(409, "u8_rejected", "入库单行 " + IaEstimateReq.Int(row.Line)
                        + " 写入后单价、金额或税额列不一致，已回滚");
                }
            }
        }

        // 当前有单价和金额的行：把它们按同一套语句写回，相关列必须与原样完全相同，才能保证按 previous 再调一次就恢复原状；
        // 当前没有值（从未录入）的行没有可恢复的目标，不证明（响应 previous 为 null，要清空只能在 U8 客户端做）。
        static void Prove(IaEstimateRun run, IaEstimateRow row)
        {
            decimal? uc = Num(row.Before, "uc");
            decimal? pr = Num(row.Before, "pr");
            if (uc == null || pr == null)
            {
                return;
            }
            if (uc.Value < 0m || pr.Value < 0m || uc.Value >= Limit || pr.Value >= Limit)
            {
                throw new BridgeException(409, "state_mismatch", "入库单行 " + IaEstimateReq.Int(row.Line)
                    + " 当前的单价或金额为负或超出接口范围（12 位整数），无法保证按原值恢复，请在 U8 客户端修改");
            }
            Dictionary<string, string> again = Put(run, row, row.Before["uc"], row.Before["pr"]);
            if (!SameAll(row.Before, again))
            {
                throw new BridgeException(409, "state_mismatch", "入库单行 " + IaEstimateReq.Int(row.Line)
                    + " 当前的暂估单价、金额与税额等列不是按 U8 同一规则算出的，接口无法保证按原值恢复，请在 U8 客户端修改");
            }
        }

        static Dictionary<string, string> Put(IaEstimateRun run, IaEstimateRow row, string cost, string amount)
        {
            Touch(run, row);
            int n = Affected(run.Conn, CostSql, new object[] { cost, cost, amount, amount, row.Line });
            if (n != 1)
            {
                throw Concurrent(row);
            }
            string err = Rows.Scalar(run.Conn, ProcSql, new object[] { row.Line, run.Quan, run.Pri });
            if (err == null || err.Trim() != "1")
            {
                throw new BridgeException(409, "u8_rejected", "U8 过程 Pu_WBRkdCostPrice 重算入库单行 "
                    + IaEstimateReq.Int(row.Line) + " 的税额没有成功（返回 " + (err ?? "空") + "），已回滚");
            }
            return Snapshot(run.Conn, row.Line);
        }

        // 表头 cMemo 自赋值：第一次动这张入库单带 ufts 乐观检查（读到之后表头被别人改过则没有命中）。
        static void Touch(IaEstimateRun run, IaEstimateRow row)
        {
            bool first = run.Touched.Add(row.Head);
            int n = first ? Affected(run.Conn, TouchSql + TouchGuard, new object[] { row.Line, row.Ts })
                : Affected(run.Conn, TouchSql, new object[] { row.Line });
            if (n != 1)
            {
                throw Concurrent(row);
            }
        }

        static BridgeException Concurrent(IaEstimateRow row)
        {
            return new BridgeException(409, "state_mismatch", "入库单行 " + IaEstimateReq.Int(row.Line) + " 已被他人修改（已记账、已结算或表头已变）");
        }

        // 执行一条写语句并返回命中行数（销售发票税额修正推进表头 ufts 也用）。
        internal static int Affected(object conn, string sql, object[] args)
        {
            string n = Rows.Scalar(conn, "SET NOCOUNT ON; " + sql + "; SELECT CONVERT(varchar(10), @@ROWCOUNT) AS n", args);
            return CoRows.AsId(n);
        }

        // 一行当前的单价、金额、税额等相关列（文本，空值为空串）。
        public static Dictionary<string, string> Snapshot(object conn, int line)
        {
            Dictionary<string, object> raw = Rows.One(conn, SnapSql, new object[] { line });
            Dictionary<string, string> snap = new Dictionary<string, string>();
            for (int i = 0; i < Keys.Length; i++)
            {
                snap[Keys[i]] = CoRows.Col(raw, Keys[i]);
            }
            return snap;
        }

        internal static bool SameAll(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            for (int i = 0; i < Keys.Length; i++)
            {
                decimal? x = Num(a, Keys[i]);
                decimal? y = Num(b, Keys[i]);
                if (x.HasValue != y.HasValue || (x.HasValue && x.Value != y.Value))
                {
                    return false;
                }
            }
            return true;
        }

        // 写后核对：单价、暂估单价、金额、暂估金额等于目标；价税合计 = 金额 + 税额，原币价税合计 = 原币金额 + 原币税额。
        internal static bool Landed(Dictionary<string, string> s, IaEstimateRow row)
        {
            decimal? uc = Num(s, "uc");
            decimal? fa = Num(s, "fa");
            decimal? pr = Num(s, "pr");
            decimal? ap = Num(s, "ap");
            if (!Has(uc, fa, pr, ap))
            {
                return false;
            }
            return uc.Value == row.Cost && fa.Value == row.Cost && pr.Value == row.Amount && ap.Value == row.Amount
                && Sums(s);
        }

        // 全部有值。
        static bool Has(params decimal?[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (!values[i].HasValue)
                {
                    return false;
                }
            }
            return true;
        }

        static bool Sums(Dictionary<string, string> s)
        {
            decimal? tax = Num(s, "tax");
            decimal? sm = Num(s, "sm");
            decimal? om = Num(s, "om");
            decimal? os = Num(s, "os");
            decimal? ot = Num(s, "ot");
            if (!Has(tax, sm, om, os, ot))
            {
                return false;
            }
            return Math.Abs(sm.Value - Num(s, "pr").Value - tax.Value) < Eps && Math.Abs(os.Value - om.Value - ot.Value) < Eps;
        }

        // 提交后在新连接上回读：单价、金额等于目标，否则 504（事务已提交）。
        public static void Confirm(WorkContext ctx, List<IaEstimateRow> rows)
        {
            object conn = null;
            bool ok = true;
            try
            {
                conn = ctx.OpenFresh();
                for (int i = 0; ok && i < rows.Count; i++)
                {
                    Dictionary<string, string> s = Snapshot(conn, rows[i].Line);
                    ok = Num(s, "uc") == rows[i].Cost && Num(s, "pr") == rows[i].Amount;
                }
            }
            catch (Exception ex)
            {
                CoRows.Note(ctx.Item, "estimate_cost readback " + ex.Message);
                ok = false;
            }
            finally
            {
                AdoXml.Close(conn);
            }
            if (!ok)
            {
                throw new BridgeException(504, "outcome_unknown", "暂估成本已提交，但回读与写入不一致，结果未知；请先按入库单行核对，不要直接重发");
            }
        }

        // 数字列；空值（NULL）返回 null。
        internal static decimal? Num(Dictionary<string, string> snap, string key)
        {
            string text;
            decimal n;
            if (!snap.TryGetValue(key, out text) || text.Length == 0
                || !decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out n))
            {
                return null;
            }
            return n;
        }

        // 响应里的数字：去尾零；null 保持 null。
        internal static object Shown(decimal? value)
        {
            return value.HasValue ? (object)Norm(value.Value) : null;
        }

        internal static decimal Norm(decimal value)
        {
            return decimal.Parse(Plain(value), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        static string Plain(decimal value)
        {
            return IaEstimateReq.Plain(value);
        }
    }
}

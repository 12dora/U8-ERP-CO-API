using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace U8Co
{
    // 销售发票行税额拆分修正的受控 SQL：一个事务里 UPDLOCK, ROWLOCK 读发票表头，核对状态（TaxFixPlan.CheckState）
    // 与发票日期所在月份的销售管理结账状态（SalePeriodGate.RefuseClosed），锁读请求的发票行，核对 expect 与范围并算出计划，
    // 预演到此回滚，否则表头 cMemo 自赋值推进 ufts（带读到的 ufts 条件），逐行 UPDATE 四个金额列，回读核对。
    internal static class VoucherTaxFixSql
    {
        internal const string HeadSql = "SELECT LTRIM(RTRIM(ISNULL(cSBVCode,''))) AS code, LTRIM(RTRIM(ISNULL(cVouchType,''))) AS vt,"
            + " CONVERT(varchar(10), dDate, 23) AS ddate,"
            + " bReturnFlag AS red, LTRIM(RTRIM(ISNULL(cVerifier,''))) AS ar_verifier, CONVERT(decimal(30,10), iExchRate) AS rate,"
            + " LTRIM(RTRIM(ISNULL(cexch_name,''))) AS exch,"
            + " LTRIM(RTRIM(ISNULL(cCusCode,''))) AS cCusCode, LTRIM(RTRIM(ISNULL(cDepCode,''))) AS cDepCode,"
            + " LTRIM(RTRIM(ISNULL(cPersonCode,''))) AS cPersonCode, LTRIM(RTRIM(ISNULL(cSTCode,''))) AS cSTCode,"
            + " LTRIM(RTRIM(ISNULL(cInvalider,''))) AS invalider, CONVERT(varchar(20), CONVERT(bigint, ufts)) AS ts,"
            + " (SELECT COUNT(*) FROM SaleBillVouchs b WHERE b.SBVID=SaleBillVouch.SBVID"
            + " AND (ISNULL(b.cClue,N'')<>N'' OR ISNULL(b.cPZNum,N'')<>N'')) AS vouchered"
            + " FROM SaleBillVouch WITH (UPDLOCK, ROWLOCK) WHERE SBVID=?";
        // 这张发票的任何应收明细行（原始行在应收审核时写入；制单、核销等后续行也挂在同一单据号上）。
        const string ArSql = "SELECT TOP 1 1 FROM Ar_Detail WHERE cFlag=N'AR' AND cVouchType=? AND cVouchID=?";
        const string LineCols = "SELECT AutoID AS id, iMoney AS imoney, iTax AS itax, iSum AS isum,"
            + " iNatMoney AS inatmoney, iNatTax AS inattax, iNatSum AS inatsum FROM SaleBillVouchs";
        // 表头备注自赋值，只为推进表头 ufts（同暂估成本录入的做法），条件 ufts 仍是读到的值。
        const string TouchSql = "UPDATE SaleBillVouch SET cMemo=cMemo WHERE SBVID=? AND ufts=CONVERT(binary(8), CONVERT(bigint, ?))";
        const string WriteSql = "UPDATE SaleBillVouchs SET iMoney=CONVERT(money, ?), iTax=CONVERT(money, ?),"
            + " iNatMoney=CONVERT(money, ?), iNatTax=CONVERT(money, ?) WHERE AutoID=? AND SBVID=?";

        public static ApiResult Run(WorkContext ctx, TaxFixAsk ask)
        {
            return ArcCustomerRow.Transact(ctx, "tax_fix sale_invoice " + ask.Id.ToString(CultureInfo.InvariantCulture),
                delegate(object conn) { return Apply(conn, ctx, ask); });
        }

        static ApiResult Apply(object conn, WorkContext ctx, TaxFixAsk ask)
        {
            Dictionary<string, object> head = Rows.One(conn, HeadSql, new object[] { ask.Id });
            if (head == null)
            {
                throw new BridgeException(404, "not_found", "销售发票不存在");
            }
            VoucherTaxFix.Permit(ctx, head);
            string code = GlSql.Col(head, "code");
            bool hasAr = Rows.Scalar(conn, ArSql, new object[] { GlSql.Col(head, "vt"), code }) != null;
            CheckGates(conn, ctx.Item.Acc, head, hasAr);
            CurrencyCalc fx = CurrencyCalc.Of(conn, GlSql.Col(head, "exch"), TaxFixPlan.Rate(head));
            TaxFixPlan.Fill(ask, ReadLines(conn, ask, true), fx);
            List<TaxFixLine> changing = TaxFixPlan.Changing(ask);
            bool changed = changing.Count > 0;
            if (DryRun.Active)
            {
                DryRun.StopWith(ctx, VoucherTaxFix.DryBody(ask, code, changed));
            }
            if (!changed)
            {
                return ApiResult.Ok(VoucherTaxFix.Body(ask, code, false));
            }
            if (IaEstimateWrite.Affected(conn, TouchSql, new object[] { ask.Id, GlSql.Col(head, "ts") }) != 1)
            {
                throw new BridgeException(409, "state_mismatch", "销售发票表头已被他人修改，未写入");
            }
            for (int i = 0; i < changing.Count; i++)
            {
                TaxFixLine line = changing[i];
                GlSql.Exec(conn, WriteSql, new object[]
                {
                    TaxFixPlan.Amount(line.Money), TaxFixPlan.Amount(line.NewTax), TaxFixPlan.Amount(line.NewNatMoney),
                    TaxFixPlan.Amount(line.NewNatTax), line.Id, ask.Id
                });
            }
            Confirm(conn, ask, changing);
            return ApiResult.Ok(VoucherTaxFix.Body(ask, code, true));
        }

        // 状态门槛与发票日期所在月份的销售管理结账检查（先查状态再查结账，都在锁读行、预演回滚与写入之前）。
        internal static void CheckGates(object conn, string acc, Dictionary<string, object> head, bool hasAr)
        {
            TaxFixPlan.CheckState(head, hasAr);
            SalePeriodGate.RefuseClosed(conn, acc, TaxFixPlan.HeadDate(head), "id");
        }

        // 请求的行（属于这张发票的），按 AutoID 取；lockRows 为 true 时加 UPDLOCK, ROWLOCK。
        static Dictionary<int, Dictionary<string, object>> ReadLines(object conn, TaxFixAsk ask, bool lockRows)
        {
            StringBuilder sql = new StringBuilder(LineCols);
            sql.Append(lockRows ? " WITH (UPDLOCK, ROWLOCK)" : "").Append(" WHERE SBVID=? AND AutoID IN (");
            object[] args = new object[ask.Lines.Count + 1];
            args[0] = ask.Id;
            for (int i = 0; i < ask.Lines.Count; i++)
            {
                sql.Append(i == 0 ? "?" : ",?");
                args[i + 1] = ask.Lines[i].Id;
            }
            sql.Append(")");
            Dictionary<int, Dictionary<string, object>> rows = new Dictionary<int, Dictionary<string, object>>();
            List<Dictionary<string, object>> found = Rows.Query(conn, sql.ToString(), args, VoucherTaxFix.MaxLines + 1);
            for (int i = 0; i < found.Count; i++)
            {
                rows[GlSql.Int(found[i], "id")] = found[i];
            }
            return rows;
        }

        // 同一事务内回读被写的行，必须与计划一致（价税合计不变），否则 504（结果未知，事务随之回滚）。
        static void Confirm(object conn, TaxFixAsk ask, List<TaxFixLine> changing)
        {
            Dictionary<int, Dictionary<string, object>> rows = ReadLines(conn, ask, false);
            for (int i = 0; i < changing.Count; i++)
            {
                Dictionary<string, object> row;
                rows.TryGetValue(changing[i].Id, out row);
                if (!TaxFixPlan.Same(changing[i], row))
                {
                    throw new BridgeException(504, "outcome_unknown",
                        "销售发票 " + ask.Id.ToString(CultureInfo.InvariantCulture) + " 已写入，但回读与写入不一致，结果未知");
                }
            }
        }
    }
}

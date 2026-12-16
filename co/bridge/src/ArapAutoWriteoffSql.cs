using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // 自动核销的候选查询。表名、列名、单据类型都是这里的常量，调用方的值（往来单位、日期、id）只进参数。
    // 候选只做粗筛（已审核、币种汇率有效、不受审批流控制、未网络锁、日期不晚于 date_to、有未核销余额），
    // 每一批真正核销前还要过手工核销同一道闸门（ArapWriteoffGate.Plan，带锁重读）。
    // 币种随行带出（cur 为空按本位币），配对时只在同币种之间进行（ArapAutoWriteoffPlan.Allocate）；单据汇率不比，
    // 核销按收付款单汇率（同 U8）。
    internal static class AutoWriteoffSql
    {
        // 收付款单 / 退款单有余额的行：按单据日期、主键、行主键排序（先来先核）。
        // 预收 / 预付行（bPrePay=1）缺省不参加，请求 include_prepay 为 true 时参加（报文带 bprepay="1"）。
        const string ReceiptSql = "select top (?) convert(varchar(20), h.iID) as id, convert(varchar(20), b.ID) as line, "
            + "h.cVouchType as vtype, h.cVouchID as code, convert(varchar(10), h.dVouchDate, 23) as vdate, {rem} as rem, "
            + "isnull(h.cexch_name,N'') as cur, "
            + "coalesce(nullif(ltrim(rtrim(b.cDepCode)),N''), ltrim(rtrim(isnull(h.cDeptCode,N'')))) as r_dept, "
            + "coalesce(nullif(ltrim(rtrim(b.cPersonCode)),N''), ltrim(rtrim(isnull(h.cPerson,N'')))) as r_person, "
            + "coalesce(nullif(ltrim(rtrim(b.cConID)),N''), ltrim(rtrim(isnull(h.cContractID,N'')))) as r_contract, "
            + "coalesce(nullif(ltrim(rtrim(b.cOrderID)),N''), ltrim(rtrim(isnull(h.cOrderNo,N'')))) as r_order, "
            + "coalesce(nullif(ltrim(rtrim(b.cXmClass)),N''), ltrim(rtrim(isnull(h.cItem_Class,N''))))+N'|'+"
            + "coalesce(nullif(ltrim(rtrim(b.cXm)),N''), ltrim(rtrim(isnull(h.cItemCode,N'')))) as r_item, "
            + "coalesce(nullif(ltrim(rtrim(b.cDLCode)),N''), ltrim(rtrim(isnull(h.sDLCode,N'')))) as r_dl "
            + "from Ap_CloseBill h inner join Ap_CloseBills b on b.iID=h.iID "
            + "where h.cFlag=? and {vtypes} and h.cDwCode=? and b.iRAmt_f>0{prepay} "
            + "and ltrim(rtrim(isnull(h.cCheckMan,N'')))<>N'' and {fx} and isnull(h.IsWfControlled,0)=0 "
            + "and h.dVouchDate<=cast(convert(date, ?, 23) as datetime)";

        // 币种汇率有效：本位币（或空）汇率为 1，外币汇率大于 0。参数：本位币 × 2。
        static string Fx(string rate)
        {
            return "(((h.cexch_name=? or isnull(h.cexch_name,N'')=N'') and isnull(h." + rate + ",0)=1) "
                + "or (isnull(h.cexch_name,N'') not in (?,N'') and isnull(h." + rate + ",0)>0))";
        }

        public static List<Dictionary<string, object>> Receipts(object conn, AutoWriteoffAsk ask, string local, int top)
        {
            string only = string.IsNullOrEmpty(ask.ReceiptKind) ? null : ArapWriteoffReq.ReceiptVouchType(ask.ReceiptKind);
            string sql = ReceiptSql.Replace("{rem}", WriteoffSql.Dec("b.iRAmt_f", 2))
                .Replace("{fx}", Fx("iExchRate"))
                .Replace("{vtypes}", only == null ? "h.cVouchType in (N'48',N'49')" : "h.cVouchType=?")
                .Replace("{prepay}", ask.IncludePrepay ? "" : " and isnull(b.bPrePay,0)=0");
            List<object> args = new List<object>();
            args.Add(top);
            args.Add(ask.Flag);
            if (only != null)
            {
                args.Add(only);
            }
            args.Add(ask.Partner);
            args.Add(local);
            args.Add(local);
            args.Add(ask.Cutoff);
            if (ask.ReceiptId > 0)
            {
                sql += " and h.iID=?";
                args.Add(ask.ReceiptId);
            }
            if (ask.ReceiptLine > 0)
            {
                sql += " and b.ID=?";
                args.Add(ask.ReceiptLine);
            }
            sql += " order by h.dVouchDate, h.iID, b.ID";
            return Rows.Query(conn, sql, args.ToArray(), top);
        }

        // 被核销单据：与 U8 Save 同一口径的往来明细余额（cCoVouchType / cCoVouchID，iFlag<3，往来单位），按整张单据
        // 各行之和；正余额配收款/付款单，负余额（红字单据）配退款单。同时带出原始往来行上的规则列（iHxRule 位掩码配对用）。
        public static List<Dictionary<string, object>> Targets(object conn, AutoWriteoffAsk ask, string local, int top)
        {
            List<object> args = new List<object>();
            string types = ask.Flag == "AP" ? "N'01',N'02',N'P0'" : "N'26',N'27',N'R0'";
            string open = ask.Flag == "AP" ? "isnull(d.iCAmount_f,0)-isnull(d.iDAmount_f,0)"
                : "isnull(d.iDAmount_f,0)-isnull(d.iCAmount_f,0)";
            string having = SignHaving(ask.ReceiptKind);
            StringBuilder sql = new StringBuilder();
            sql.Append("with o1 as (select d.cCoVouchType as t, d.cCoVouchID as c, isnull(d.iBVid,0) as l, sum(").Append(open)
                .Append(") as v, ").Append(RuleColsO1())
                .Append(" from ").Append(WriteoffSql.Detail(ask.Flag))
                .Append(" d where d.cFlag=? and d.cDwCode=? and d.iFlag<3 and d.cCoVouchType in (")
                .Append(types).Append(") group by d.cCoVouchType, d.cCoVouchID, isnull(d.iBVid,0)), ")
                .Append("o as (select t, c, case when sum(v)>0 then N'+' else N'-' end as sgn, ")
                .Append("isnull(min(case when l>0 and v>0 then l end),0) as lp, ")
                .Append("isnull(min(case when l>0 and v<0 then l end),0) as ln, ")
                .Append("max(l) as lmax, sum(v) as v, ").Append(RuleColsO())
                .Append(" from o1 group by t, c having ").Append(having).Append(") ")
                .Append("select top (?) x.kind, x.id, x.code, x.vtype, convert(varchar(20), x.ln) as line, x.bal, ")
                .Append("convert(varchar(10), x.dd, 23) as vdate, x.cur, x.sgn, ")
                .Append("x.r_dept, x.r_person, x.r_contract, x.r_order, x.r_item, x.r_dl, convert(varchar(10), x.r_diff) as r_diff from (");
            args.Add(ask.Flag);
            args.Add(ask.Partner);
            args.Add(top);
            string[] kinds = ask.Flag == "AP" ? new string[] { "purchase_invoice", "ap_bill" }
                : new string[] { "sale_invoice", "ar_bill" };
            int used = 0;
            foreach (string kind in kinds)
            {
                List<int> ids = IdsOf(ask, kind);
                if (ids != null && ids.Count == 0)
                {
                    continue;
                }
                sql.Append(used > 0 ? " union all " : "").Append(Branch(kind, ask.Flag, ids));
                args.Add(local);
                args.Add(local);
                args.Add(ask.Cutoff);
                foreach (int id in ids ?? new List<int>())
                {
                    args.Add(id);
                }
                used++;
            }
            sql.Append(") x order by x.dd, x.code, x.ln");
            return Rows.Query(conn, sql.ToString(), args.ToArray(), top);
        }

        static string RuleColsO1()
        {
            return RuleAgg("max", "d.cDeptCode", "r_dept") + ", " + RuleAgg("min", "d.cDeptCode", "r_dept_min") + ", "
                + RuleAgg("max", "d.cPerson", "r_person") + ", " + RuleAgg("min", "d.cPerson", "r_person_min") + ", "
                + RuleAgg("max", "d.cContractID", "r_contract") + ", " + RuleAgg("min", "d.cContractID", "r_contract_min") + ", "
                + RuleAgg("max", "d.cOrderNo", "r_order") + ", " + RuleAgg("min", "d.cOrderNo", "r_order_min") + ", "
                + "max(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cItem_Class,N'')))+N'|'+ltrim(rtrim(isnull(d.cItemCode,N''))) end) as r_item, "
                + "min(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(d.cItem_Class,N'')))+N'|'+ltrim(rtrim(isnull(d.cItemCode,N''))) end) as r_item_min, "
                + RuleAgg("max", "d.cDLCode", "r_dl") + ", " + RuleAgg("min", "d.cDLCode", "r_dl_min");
        }

        static string RuleColsO()
        {
            return "isnull(max(r_dept),N'') as r_dept, isnull(max(r_person),N'') as r_person, "
                + "isnull(max(r_contract),N'') as r_contract, isnull(max(r_order),N'') as r_order, "
                + "isnull(max(r_item),N'|') as r_item, isnull(max(r_dl),N'') as r_dl, " + DiffMaskExpr() + " as r_diff";
        }

        static string RuleAgg(string fn, string col, string alias)
        {
            return fn + "(case when d.cProcStyle=d.cVouchType then ltrim(rtrim(isnull(" + col + ",N''))) end) as " + alias;
        }

        // 各规则位在多行单据上是否存在不同值（按位汇总成掩码 r_diff；忽略大小写差异按库排序规则）。
        static string DiffMaskExpr()
        {
            return "(case when isnull(min(r_dept_min),N'')<>isnull(max(r_dept),N'') then 1 else 0 end"
                + " + case when isnull(min(r_person_min),N'')<>isnull(max(r_person),N'') then 2 else 0 end"
                + " + case when isnull(min(r_contract_min),N'')<>isnull(max(r_contract),N'') then 4 else 0 end"
                + " + case when isnull(min(r_order_min),N'')<>isnull(max(r_order),N'') then 8 else 0 end"
                + " + case when isnull(min(r_item_min),N'|')<>isnull(max(r_item),N'|') then 16 else 0 end"
                + " + case when isnull(min(r_dl_min),N'')<>isnull(max(r_dl),N'') then 32 else 0 end)";
        }

        static string SignHaving(string receiptKind)
        {
            if (string.IsNullOrEmpty(receiptKind))
            {
                return "(sum(v)>0 and max(v)>0) or (sum(v)<0 and min(v)<0)";
            }
            return ArapWriteoffReq.IsRefund(receiptKind) ? "sum(v)<0 and min(v)<0" : "sum(v)>0 and max(v)>0";
        }

        // targets 没给时返回 null（不限）；给了返回该类型的 id（可能为空，这一类就不查）。
        static List<int> IdsOf(AutoWriteoffAsk ask, string kind)
        {
            if (ask.Targets == null || ask.Targets.Count == 0)
            {
                return null;
            }
            List<int> ids = new List<int>();
            foreach (AutoWriteoffTarget t in ask.Targets)
            {
                if (t.Kind == kind)
                {
                    ids.Add(t.Id);
                }
            }
            return ids;
        }

        // 一类单据：列 kind、id、code、vtype、ln（第一行有余额的 iBVid）、bal（整张余额）、dd（单据日期）、cur（币种）。
        // 参数：本位币 × 2、date_to、[id…]。
        static string Branch(string kind, string flag, List<int> ids)
        {
            string[] c = Cols(kind, flag);
            string sql = "select N'" + kind + "' as kind, convert(varchar(20), h." + c[0] + ") as id, o.c as code, o.t as vtype, "
                + "case when o.v>0 then o.lp else o.ln end as ln, " + WriteoffSql.Dec("abs(o.v)", 2)
                + " as bal, h." + c[4] + " as dd, isnull(h.cexch_name,N'') as cur, o.sgn, "
                + "o.r_dept, o.r_person, o.r_contract, o.r_order, o.r_item, o.r_dl, o.r_diff "
                + "from o inner join " + c[1]
                + " h on h." + c[2] + "=o.c and h." + c[3] + "=o.t" + c[7]
                + " where o.t in (" + c[8] + ") and ltrim(rtrim(isnull(h." + c[5] + ",N'')))<>N'' "
                + "and " + Fx(c[6]) + " "
                + "and h." + c[4] + "<=cast(convert(date, ?, 23) as datetime) and " + c[9];
            if (ids != null)
            {
                string[] marks = new string[ids.Count];
                for (int i = 0; i < marks.Length; i++)
                {
                    marks[i] = "?";
                }
                sql += " and h." + c[0] + " in (" + string.Join(",", marks) + ")";
            }
            return sql;
        }

        // 主键、表、单号列、类型列、日期列、审核人列、汇率列、另加的连接条件、类型、另加的筛选（审批流、网络锁、整单行 0）。
        static string[] Cols(string kind, string flag)
        {
            switch (kind)
            {
                case "sale_invoice":
                    return new string[] { "SBVID", "SaleBillVouch", "cSBVCode", "cVouchType", "dDate", "cVerifier", "iExchRate", "",
                        "N'26',N'27'", "isnull(h.iswfcontrolled,0)=0 and (case when o.v>0 then o.lp else o.ln end)>0" };
                case "purchase_invoice":
                    return new string[] { "PBVID", "PurBillVouch", "cPBVCode", "cPBVBillType", "dPBVDate", "cPBVVerifier",
                        "cExchRate", "", "N'01',N'02'",
                        "isnull(h.IsWfControlled,0)=0 and isnull(h.iNetLock,0)=0 and (case when o.v>0 then o.lp else o.ln end)>0" };
            }
            // 应收单、应付单（Ap_Vouch）按整单核销：往来明细 iBVid 为 0。
            return new string[] { "Auto_ID", "Ap_Vouch", "cVouchID", "cVouchType", "dVouchDate", "cCheckMan", "iExchRate",
                " and h.cFlag=N'" + (flag == "AP" ? "AP" : "AR") + "'", flag == "AP" ? "N'P0'" : "N'R0'",
                "isnull(h.IsWfControlled,0)=0 and o.lmax=0" };
        }

        // 账套的核销规则位掩码（AccInformation.iHxRule；AR 6 个单比特均在测试通道实测，组合掩码由单比特探针推断；
        // AP 非 0 掩码未取得 U8 样本，暂不放开）：1 部门、2 业务员、4 合同、8 订单、16 项目、32 发货单。
        public static int RuleMask(object conn, string flag)
        {
            return ParseRuleMask(AccOption.Text(conn, flag, "iHxRule"), flag);
        }

        // AP 自动核销另检查未实测的 bAPAutoCancelWithHxRule（应付付款申请单自动核销未按核销规则核销）。
        public static void RefuseAutoOption(object conn, string flag)
        {
            if (flag == "AP" && AccOption.Bool(conn, "AP", "bAPAutoCancelWithHxRule", false))
            {
                throw ArapWriteoffGate.State("账套设置了 bAPAutoCancelWithHxRule，自动核销暂不支持");
            }
        }

        internal static int ParseRuleMask(string raw, string flag)
        {
            string text = raw == null ? "" : raw.Trim();
            if (text.Length == 0 || text == "0")
            {
                return 0;
            }
            int mask;
            int allowed = flag == "AP" ? 0 : 63;
            if (!int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
                out mask) || mask < 0 || (mask & ~allowed) != 0)
            {
                if (flag == "AP")
                {
                    throw ArapWriteoffGate.State("应付账套核销规则 iHxRule=" + text + " 未取得 U8 样本，暂不放开");
                }
                throw ArapWriteoffGate.State("账套核销规则 iHxRule=" + text + " 含未支持的条件");
            }
            return mask;
        }
    }
}

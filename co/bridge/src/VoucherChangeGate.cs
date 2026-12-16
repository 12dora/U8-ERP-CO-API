using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 变更（VoucherChange）的闸门与核对：权限、已审核、被改 / 删的行未关闭、保存后仍已审核。
    // SQL 只读前置条件和结果；参数一律 ADO ?。
    internal static class VoucherChangeGate
    {
        const string DispHeadSql = "select cCusCode, cDepCode, cPersonCode, cSTCode from DispatchList where DLID=?";
        const string DispLinesSql = "select cInvCode, cWhCode from DispatchLists where DLID=?";
        const string SoHeadSql = "select cCusCode, cDepCode, cPersonCode, cSTCode from SO_SOMain where ID=?";
        const string SoLinesSql = "select cInvCode from SO_SODetails where ID=?";
        const string PoHeadSql = "select cVenCode, cDepCode, cPersonCode, cPTCode from PO_Pomain where POID=?";
        const string PoLinesSql = "select cInvCode from PO_Podetails where POID=?";
        const string ArrHeadSql = "select cVenCode, cDepCode, cPersonCode, cPTCode from PU_ArrivalVouch where ID=?";
        const string ArrLinesSql = "select cInvCode, cWhCode from PU_ArrivalVouchs where ID=?";
        const string DispCloseSql = "select iDLsID as id, isnull(cSCloser,N'') as closer from DispatchLists where DLID=?";
        const string SoCloseSql = "select iSOsID as id, isnull(cSCloser,N'') as closer from SO_SODetails where ID=?";
        const string PoCloseSql = "select ID as id, isnull(cbCloser,N'') as closer from PO_Podetails where POID=?";
        const string ArrCloseSql = "select Autoid as id, isnull(cbcloser,N'') as closer from PU_ArrivalVouchs where ID=?";
        const string DispKeptSql = "select isnull(cVerifier,N'') as v from DispatchList where DLID=?";
        const string SoKeptSql = "select isnull(cVerifier,N'') as v from SO_SOMain where ID=?";
        const string PoKeptSql = "select isnull(cVerifier,N'') as v, convert(varchar(5), isnull(cState,0)) as s from PO_Pomain where POID=?";
        const string ArrKeptSql = "select isnull(cVerifier,N'') as v, isnull(cChanger,N'') as c from PU_ArrivalVouch where ID=?";

        internal const string RateClosedMsg = "单据存在已关闭明细，不能变更汇率";
        internal const string TaxRateClosedMsg = "单据存在已关闭明细，不能变更税率";

        // 功能权限（各类型的「变更」功能 id）+ 数据权限（表头对象全放行，表体对象至少一行放行；同读取规则）。
        internal static void Permit(WorkContext ctx, VoucherKind kind, int id)
        {
            PermContext p = PermCheck.Of(ctx);
            PermRule rule = PermRegistry.ForKey(VoucherChange.RuleKey(kind.Name));
            PermCheck.RequireRule(p, rule);
            string headSql = HeadSqlOf(kind.Name);
            string linesSql = LinesSqlOf(kind.Name);
            Dictionary<string, object> head = Rows.One(ctx.Conn, headSql, new object[] { id });
            if (head == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            List<Dictionary<string, object>> lines = Rows.Query(ctx.Conn, linesSql, new object[] { id }, 500);
            PermCheck.CheckVoucher(p, rule, head, lines);
        }

        // 已审核（审核人 cVerifier 有值，与保存后回读 RequireKept 同一口径；采购订单另要 cState=1）。未审核 409 请用修改。
        internal static void RequireVerified(Dictionary<string, object> snap, bool po)
        {
            bool signed = CoRows.Col(snap, "verifier").Length > 0;
            bool verified = signed && (!po || CoRows.Col(snap, "cstate") == "1");
            if (!verified)
            {
                throw new BridgeException(409, "state_mismatch", VoucherChange.UnverifiedMsg);
            }
        }

        // 请求里要改、要删的行（op 不是 add 的 line_id）有关闭人 → 409。整单关闭由调用方先判。
        internal static void RefuseClosedLines(object conn, VoucherKind kind, int id, object[] lines)
        {
            List<int> touched = Touched(lines);
            if (touched.Count == 0)
            {
                return;
            }
            string sql = CloseSqlOf(kind.Name);
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { id }, LineCap.Max + 1);
            for (int i = 0; i < rows.Count; i++)
            {
                int lineId = CoRows.AsId(CoRows.Col(rows[i], "id"));
                if (touched.Contains(lineId) && CoRows.Col(rows[i], "closer").Length > 0)
                {
                    throw new BridgeException(409, "state_mismatch",
                        "明细行 " + lineId.ToString(CultureInfo.InvariantCulture) + " 已关闭");
                }
            }
        }

        // 表头改汇率（订单）或改税率（发货单）会重算整张单据的行（采购 Touch 的 FlatChanged、销售 RecalcOpen / CascadeHeadRate）：
        // 有任一已关闭行就拒绝，不跳过关闭行（否则表头汇率 / 税率与关闭行不一致）。
        internal static void RefuseRateOnClosed(object conn, VoucherKind kind, int id)
        {
            string sql = kind.Name == "dispatch" ? DispCloseSql
                : (kind.Name == "sale_order" ? SoCloseSql : PoCloseSql);
            string msg = kind.Name == "dispatch" ? TaxRateClosedMsg : RateClosedMsg;
            List<Dictionary<string, object>> rows = Rows.Query(conn, sql, new object[] { id }, 1000);
            for (int i = 0; i < rows.Count; i++)
            {
                if (CoRows.Col(rows[i], "closer").Length > 0)
                {
                    throw new BridgeException(409, "state_mismatch", msg);
                }
            }
        }

        internal static List<int> Touched(object[] lines)
        {
            List<int> ids = new List<int>();
            for (int i = 0; lines != null && i < lines.Length; i++)
            {
                Dictionary<string, object> map = lines[i] as Dictionary<string, object>;
                if (map == null)
                {
                    continue;
                }
                string op = Values.Text(Pick(map, "op")).Trim().ToLowerInvariant();
                int lineId = CoRows.AsId(Pick(map, "line_id"));
                if (op != "add" && lineId > 0)
                {
                    ids.Add(lineId);
                }
            }
            return ids;
        }

        // 保存后、提交前：单据仍已审核，否则 409 u8_rejected（调用方回滚）。
        internal static void RequireKept(object conn, VoucherKind kind, int id)
        {
            string sql = KeptSqlOf(kind.Name);
            Dictionary<string, object> row = Rows.One(conn, sql, new object[] { id });
            bool kept = row != null && CoRows.Col(row, "v").Length > 0;
            if (kept && kind.Name == "purchase_order")
            {
                kept = CoRows.Col(row, "s") == "1";
            }
            if (!kept)
            {
                throw new BridgeException(409, "u8_rejected", VoucherChange.KeptMsg);
            }
            if (kind.Name == "arrival" && CoRows.Col(row, "c").Length == 0)
            {
                throw new BridgeException(409, "u8_rejected", "U8 保存后未写入到货单变更人 cChanger");
            }
        }

        static string HeadSqlOf(string name)
        {
            if (name == "dispatch")
            {
                return DispHeadSql;
            }
            if (name == "sale_order")
            {
                return SoHeadSql;
            }
            return name == "arrival" ? ArrHeadSql : PoHeadSql;
        }

        static string LinesSqlOf(string name)
        {
            if (name == "dispatch")
            {
                return DispLinesSql;
            }
            if (name == "sale_order")
            {
                return SoLinesSql;
            }
            return name == "arrival" ? ArrLinesSql : PoLinesSql;
        }

        static string CloseSqlOf(string name)
        {
            if (name == "dispatch")
            {
                return DispCloseSql;
            }
            if (name == "sale_order")
            {
                return SoCloseSql;
            }
            return name == "arrival" ? ArrCloseSql : PoCloseSql;
        }

        static string KeptSqlOf(string name)
        {
            if (name == "dispatch")
            {
                return DispKeptSql;
            }
            if (name == "sale_order")
            {
                return SoKeptSql;
            }
            return name == "arrival" ? ArrKeptSql : PoKeptSql;
        }

        static object Pick(Dictionary<string, object> map, string name)
        {
            foreach (KeyValuePair<string, object> pair in map)
            {
                if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }
            return null;
        }
    }
}

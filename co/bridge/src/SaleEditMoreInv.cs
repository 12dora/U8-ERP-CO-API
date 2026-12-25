using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售发票修改的 DOM 补丁。GetVoucherData 读入后原样 Save 状态 1，U8 报
    // 「单据[..]第1行 存货[..]的记录不正确，先开票不可以参照发货单！」，什么也没改。
    // 读代码和账套数据的结论：U8 靠表头 iDisp 区分开票方式。界面参照发货单开的蓝字发票 iDisp 是 1；
    // 为 0 的是先开票（复核时才生成发货单并写行上的 iDLsID，DispatchList.SBVID 指回发票；弃复时删掉并清空）。SaleBillVouch.iDisp
    // 的列缺省是 0，桥早先的生单从来源视图 Sales_FHD_T 拷表头，那里没有 idisp，于是那些发票都是 iDisp=0，
    // U8 修改时把它当先开票，再看到行上有 iDLsID 就拒绝。读入的 DOM 来自 SaleBillVouchZT，其中有 idisp。
    // 所以：先开票（iDisp=0 且行上没有发货单，或有发货单 SBVID 指回本发票）和红冲蓝字生成的发票没有外部发货单来源，
    // 行上的 iDLsID（U8 自己生成的发货单行）不当来源，idisp 不动，发货行累计不核对（plan.NoDispatch，TakeSources）；
    // iDisp=1 又有行没有发货单来源的，登录前 409 拒绝。
    // 其余（每行都有 iDLsID）读入的 idisp 为 0 或空时写 1，已是 1 不动。表头 cdlcode、表体 cbdlcode 为空时
    // 按行上的 iDLsID 补发货单号（界面开的发票这两列都有值，生单时 cbdlcode 在 InvBodySkip 里被跳过）。
    internal static partial class SaleEditMore
    {
        const string DlCodeSql = "select h.cDLCode from DispatchLists d inner join DispatchList h on h.DLID=d.DLID "
            + "where d.iDLsID=?";
        const string AdvanceSql = "select top 1 DLID from DispatchList where SBVID=?";
        const string FirstBillSql = "select isnull(iDisp,0) as disp from SaleBillVouch where SBVID=?";
        const string MadeKeepMsg = "先开票的发票已生成发货单，不能改单号";
        const string AdvanceMsg = "发票行没有发货单来源，不能修改";

        // 登录前：先开票、红冲的发票标成没有发货单来源；其余每行都要有发货单来源（plan.Rows 的 Src 是 iDLsID）。
        static void TakeSources(object conn, SaleEditPlan plan)
        {
            bool made = !plan.Flush && Rows.Scalar(conn, AdvanceSql, new object[] { plan.Id }) != null;
            if (!plan.Flush && !made && !FirstBill(conn, plan))
            {
                if (plan.Rows.Exists(delegate(SaleEditRow row) { return row.Src <= 0; }))
                {
                    throw new BridgeException(409, "state_mismatch", AdvanceMsg);
                }
                return;
            }
            // 生成的发货单上记着发票号（DispatchList.cSBVCode）；红字发票由 CodeKeep 拒绝。
            if (made && CodeKeep.Active(plan.Keep) && !plan.RedInvoice)
            {
                throw new BridgeException(409, "state_mismatch", MadeKeepMsg);
            }
            plan.NoDispatch = true;
            plan.Rows.ForEach(delegate(SaleEditRow row) { row.Src = 0; });
        }

        static bool FirstBill(object conn, SaleEditPlan plan)
        {
            return PuInv.Num(CoRows.Col(Rows.One(conn, FirstBillSql, new object[] { plan.Id }), "disp")) == 0m
                && plan.Rows.TrueForAll(delegate(SaleEditRow row) { return row.Src <= 0; });
        }

        // 红冲生成的红字发票改日期：不能早于蓝字发票日期（同生单）。
        static void CheckBlueDate(object conn, SaleEditPlan plan)
        {
            string date;
            if (plan.Flush && plan.Head.TryGetValue("ddate", out date))
            {
                SaleGen.RequireAfterBlue(conn, plan.BlueId, date);
            }
        }

        // 红冲生成的红字发票增加数量：不超过所指蓝字行的剩余；locked 用于事务内复核。
        static void CheckBlueRoom(object conn, SaleEditPlan plan, bool locked)
        {
            SaleGen.RequireBlueRoom(conn, plan.BlueId, BlueDeltas(plan.Rows), locked);
        }

        // 纯计算（--selftest 用）：蓝字行 → 红冲数量的净增加（正数为增加）。
        internal static Dictionary<int, decimal> BlueDeltas(List<SaleEditRow> rows)
        {
            Dictionary<int, decimal> need = new Dictionary<int, decimal>();
            for (int i = 0; i < rows.Count; i++)
            {
                AddDelta(need, rows[i].BlueLine, Math.Abs(rows[i].New) - Math.Abs(rows[i].Old));
            }
            return need;
        }

        // 保存后每行仍指向原来的蓝字行（剩余数量靠这个关联）。
        static void RequireBlueLinks(WorkItem item, SaleEditPlan plan, List<Dictionary<string, object>> now)
        {
            if (!plan.Flush)
            {
                return;
            }
            Dictionary<int, SaleEditRow> byId = IndexRows(plan);
            for (int i = 0; i < now.Count; i++)
            {
                SaleEditRow row;
                int lineId = CoRows.AsId(CoRows.Col(now[i], "id"));
                if (!byId.TryGetValue(lineId, out row) || row.BlueLine != CoRows.AsId(CoRows.Col(now[i], "blue")))
                {
                    CoRows.Note(item, "回写核对 红字行 " + lineId.ToString(CultureInfo.InvariantCulture) + " 与蓝字行的关联有变");
                    throw new BridgeException(409, "u8_rejected", "U8 保存的明细与请求不一致");
                }
            }
        }

        static void PinInvoice(WorkContext ctx, object[] doms)
        {
            string first = PinBodyCodes(ctx, doms[1]);
            List<string> schema = DomRows.Schema(doms[0]);
            object head = HeadRow(doms[0]);
            string disp = Match(schema, "idisp");
            if (disp.Length == 0)
            {
                CoRows.Note(ctx.Item, "发票表头没有 idisp");
            }
            else if (DomRows.Get(head, disp).Trim().Length == 0 || DomRows.Get(head, disp).Trim() == "0")
            {
                CoRows.Note(ctx.Item, "idisp " + DomRows.Get(head, disp) + "→1");
                DomRows.Set(doms[0], head, disp, "1", schema);
            }
            string code = Match(schema, "cdlcode");
            if (code.Length > 0 && first.Length > 0 && DomRows.Get(head, code).Trim().Length == 0)
            {
                DomRows.Set(doms[0], head, code, first, schema);
            }
        }

        // 返回第一张发货单号（表头补 cdlcode 用）。读入的行没有 iDLsID 同 TakeSources 拒绝。
        static string PinBodyCodes(WorkContext ctx, object body)
        {
            List<string> schema = DomRows.Schema(body);
            string col = Match(schema, "cbdlcode");
            string first = "";
            List<object> rows = DomRows.RowsOf(body);
            for (int i = 0; i < rows.Count; i++)
            {
                int dl = CoRows.AsId(DomRows.Get(rows[i], "idlsid"));
                if (dl <= 0)
                {
                    throw new BridgeException(409, "state_mismatch", AdvanceMsg);
                }
                string have = col.Length == 0 ? "" : DomRows.Get(rows[i], col).Trim();
                string no = have.Length > 0 ? have : Values.Text(Rows.Scalar(ctx.Conn, DlCodeSql, new object[] { dl })).Trim();
                if (first.Length == 0)
                {
                    first = no;
                }
                if (col.Length > 0 && have.Length == 0 && no.Length > 0)
                {
                    DomRows.Set(body, rows[i], col, no, schema);
                }
            }
            return first;
        }
    }
}

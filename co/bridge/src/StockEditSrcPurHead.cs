using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购入库单修改新增行（StockEditSrcPurAdd）的来源单据。本单已引用的订单 / 到货单直接接受；还没有引用的，
    // 须已审核、未关闭，并与本单表头同供应商、币种、汇率、业务类型（PuGenSame）。
    // 采购退货单不论是否已引用，都按生单的条件核对（StockGen.LoadRet）。订单来源的表头订单号不改；到货单来源见 ClearOneArrival、SyncOrderCode。
    internal static partial class StockEditSrc
    {
        const string PurAddPoOfLineSql = "select convert(varchar(20), d.POID) as POID, p.cPOID, p.cVerifier as Verifier,"
            + " p.cCloser as Closer, p.cVenCode, p.cBusType, p.cexch_name,"
            + " convert(varchar(40), convert(decimal(28,10), isnull(p.nflat,1))) as nflat"
            + " from PO_Podetails d join PO_Pomain p on p.POID=d.POID where d.ID=?";
        const string PurAddPoByCodeSql = "select convert(varchar(20), POID) as POID, cPOID from PO_Pomain where cPOID=?";
        const string PurAddArrOfLineSql = "select convert(varchar(20), h.ID) as ArrId, h.cCode as ArrCode,"
            + " convert(varchar(10), h.dDate, 23) as ArrDate, h.cverifier as Verifier, h.ccloser as Closer,"
            + " convert(varchar(5), isnull(h.iBillType,0)) as BillType, h.cVenCode, h.cBusType, h.cexch_name,"
            + " convert(varchar(40), convert(decimal(28,10), isnull(h.iExchRate,1))) as nflat, p.cPOID"
            + " from PU_ArrivalVouchs s join PU_ArrivalVouch h on h.ID=s.ID left join PO_Podetails d on d.ID=s.iPOsID"
            + " left join PO_Pomain p on p.POID=d.POID where s.Autoid=?";

        static Dictionary<string, object> MatchPoHead(LineRun run, List<object> rows, int poLineId)
        {
            HashSet<int> refs = CollectPoRefs(run, rows);
            if (refs.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无法确定本单来源采购订单");
            }
            Dictionary<string, object> po = Rows.One(run.Conn, PurAddPoOfLineSql, new object[] { poLineId });
            if (po == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源采购订单行不存在");
            }
            if (!refs.Contains(CoRows.AsId(CoRows.Col(po, "POID"))))
            {
                RequireNewSource(run, po, "来源采购订单");
            }
            DocMark.Source("purchase_order", CoRows.AsId(CoRows.Col(po, "POID")));
            return po;
        }

        static Dictionary<string, object> MatchArrHead(LineRun run, List<object> rows, int arrLineId)
        {
            bool red = IsRed(run.Req.Source);
            string name = red ? "采购退货单" : "到货单";
            HashSet<int> refs = CollectArrRefs(run, rows);
            if (refs.Count == 0)
            {
                throw new BridgeException(409, "state_mismatch", "无法确定本单来源" + name);
            }
            Dictionary<string, object> arr = Rows.One(run.Conn, PurAddArrOfLineSql, new object[] { arrLineId });
            if (arr == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "来源" + name + "行不存在");
            }
            int arrId = CoRows.AsId(CoRows.Col(arr, "ArrId"));
            if (red)
            {
                StockGen.LoadRet(run.Conn, arrId);
            }
            if (!refs.Contains(arrId))
            {
                if (!red && CoRows.Col(arr, "BillType") != "0")
                {
                    throw new BridgeException(409, "state_mismatch", "来源须为蓝字到货单");
                }
                RequireNewSource(run, arr, "来源" + name);
                ClearOneArrival(run);
            }
            DocMark.Source(red ? "purchase_return" : "arrival", arrId);
            return arr;
        }

        // 各行不再是同一张到货单：表头的到货单号、日期、主键留空（同多张到货单生成的入库单）。
        static void ClearOneArrival(LineRun run)
        {
            ClearHead(run, "cARVCode");
            ClearHead(run, "dARVDate");
            ClearHead(run, "ipurarriveid");
        }

        // 到货单、退货单来源新增行后的表头订单号：按修改后保留的行取，各行不再是同一张订单时为空（StockGen.OnePo，与参照到货单生成同一规则）；
        // 原来为空的不补。
        static void SyncOrderCode(LineRun run)
        {
            if (run.Adds.Count == 0 || (run.Req.Source != "采购到货单" && run.Req.Source != RedArrival))
            {
                return;
            }
            string code = DomRows.Get(run.HeadRow, "cOrderCode").Trim();
            string one = StockGen.OnePo(KeptPos(run));
            if (code.Length > 0 && !string.Equals(code, one, StringComparison.OrdinalIgnoreCase))
            {
                StockDom.SetCell(run.Head, run.HeadRow, "cOrderCode", one);
            }
        }

        // 没有标删除的行（含新增行）的来源订单号。
        static List<string> KeptPos(LineRun run)
        {
            List<string> codes = new List<string>();
            List<object> rows = DomRows.RowsOf(run.Dom);
            for (int i = 0; i < rows.Count; i++)
            {
                if (DomRows.Get(rows[i], "editprop").Trim() != "D")
                {
                    codes.Add(DomRows.Get(rows[i], "cPOID").Trim());
                }
            }
            Release(rows);
            return codes;
        }

        static void ClearHead(LineRun run, string name)
        {
            if (DomRows.Get(run.HeadRow, name).Length > 0)
            {
                StockDom.SetCell(run.Head, run.HeadRow, name, "");
            }
        }

        static void RequireNewSource(LineRun run, Dictionary<string, object> source, string name)
        {
            if (CoRows.Col(source, "Verifier").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", name + "未审核");
            }
            if (CoRows.Col(source, "Closer").Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", name + "已关闭");
            }
            PuGenSame.Of(DomRows.Get(run.HeadRow, "cVenCode"), DomRows.Get(run.HeadRow, "cExch_Name"),
                DomRows.Get(run.HeadRow, "iExchRate"), DomRows.Get(run.HeadRow, "cBusType"))
                .Require(PuGenSame.Of(source), PuGenSame.ThisDoc);
        }

        static HashSet<int> CollectPoRefs(LineRun run, List<object> rows)
        {
            HashSet<int> refs = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(DomRows.Get(rows[i], "iPOsID"));
                if (id <= 0)
                {
                    continue;
                }
                Dictionary<string, object> found = Rows.One(run.Conn, PurAddPoOfLineSql, new object[] { id });
                int poid = found == null ? 0 : CoRows.AsId(CoRows.Col(found, "POID"));
                if (poid > 0)
                {
                    refs.Add(poid);
                }
            }
            string code = DomRows.Get(run.HeadRow, "cOrderCode").Trim();
            if (code.Length > 0)
            {
                Dictionary<string, object> byCode = Rows.One(run.Conn, PurAddPoByCodeSql, new object[] { code });
                int poid = byCode == null ? 0 : CoRows.AsId(CoRows.Col(byCode, "POID"));
                if (poid > 0)
                {
                    refs.Add(poid);
                }
            }
            return refs;
        }

        static HashSet<int> CollectArrRefs(LineRun run, List<object> rows)
        {
            HashSet<int> refs = new HashSet<int>();
            int headArrId = CoRows.AsId(DomRows.Get(run.HeadRow, "iPurArriveId"));
            if (headArrId > 0)
            {
                refs.Add(headArrId);
            }
            for (int i = 0; i < rows.Count; i++)
            {
                int id = CoRows.AsId(DomRows.Get(rows[i], "iArrsId"));
                if (id <= 0)
                {
                    continue;
                }
                Dictionary<string, object> found = Rows.One(run.Conn, PurAddArrOfLineSql, new object[] { id });
                int arrId = found == null ? 0 : CoRows.AsId(CoRows.Col(found, "ArrId"));
                if (arrId > 0)
                {
                    refs.Add(arrId);
                }
            }
            return refs;
        }
    }
}

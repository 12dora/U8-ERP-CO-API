using System;
using System.Collections.Generic;

namespace U8Co
{
    // 采购发票直接参照采购订单行（没有入库单）：行写 iposid，不写 rdsid、upsotype；U8 回写订单行 iInvQTY，提交前核对。
    // 蓝字缺省；表头 red=true 是红字发票（bNegative=1，请求数量为正、写负数）。单价、税率缺省取订单行。
    internal static partial class PuInv
    {
        static readonly string PoHeadSql = "select m.cPOID as cCode, m.cVerifier as cHandler, m.cBusType, m.cPTCode, t.cPTName,"
            + " m.cVenCode, m.cDepCode, m.cPersonCode, m.cexch_name as cExch_Name, c.cexch_code, m.cMemo,"
            + " convert(varchar(40), isnull(m.iTaxRate,0)) as HeadRate,"
            + " convert(varchar(40), convert(decimal(28,10), isnull(m.nflat,1))) as ExchRate" + GenDefines.HeadCols("m")
            + " from PO_Pomain m left join PurchaseType t on t.cPTCode=m.cPTCode"
            + " left join foreigncurrency c on c.cexch_name=m.cexch_name where m.POID=?";
        static readonly string PoLineSql = "select d.cInvCode, convert(varchar(20), d.ID) as PoLine, m.cPOID,"
            + " convert(varchar(5), isnull(d.bTaxCost,0)) as bTaxCost, convert(varchar(40), d.iTaxPrice) as iTaxPrice,"
            + " convert(varchar(40), d.iUnitPrice) as iUnitPrice, convert(varchar(40), d.iPerTaxRate) as iPerTaxRate,"
            + " convert(varchar(40), case when isnull(c.iChangRate,0)>0 then c.iChangRate"
            + " when isnull(d.iNum,0)<>0 then d.iQuantity/d.iNum else 0 end) as InvRate, d.cUnitID as Unit, d.cbMemo,"
            + " convert(varchar(5), isnull(i.iGroupType,0)) as GroupType, i.cGroupCode, i.cComUnitCode,"
            + " convert(varchar(5), isnull(i.bService,0)) as Service, convert(varchar(5), isnull(i.bInvBatch,0)) as InvBatch,"
            + " convert(varchar(5), isnull(i.bInvType,0)) as InvType" + GenDefines.LineCols("d")
            + " from PO_Podetails d inner join PO_Pomain m on m.POID=d.POID left join Inventory i on i.cInvCode=d.cInvCode"
            + " left join ComputationUnit c on c.cComunitCode=d.cUnitID"
            + " where d.ID=? and d.POID=?";

        // 来源订单：已审核、普通采购。已关闭的订单和订单行 U8 照常接受（实测），不拦。
        static Dictionary<string, object> LoadPo(object conn, int poId)
        {
            Dictionary<string, object> po = Rows.One(conn, PoHeadSql, new object[] { poId });
            if (po == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (CoRows.Col(po, "cHandler").Length == 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据未审核");
            }
            if (CoRows.Col(po, "cBusType") != "普通采购")
            {
                throw new BridgeException(409, "state_mismatch", "只支持普通采购的订单");
            }
            return po;
        }

        static void LoadPoLine(InvJob job, InvLine line, int poLine, int poId, CurrencyCalc fx)
        {
            line.Src = Rows.One(job.Ctx.Conn, PoLineSql, new object[] { poLine, poId });
            if (line.Src == null)
            {
                throw BridgeException.BadField("lines.source_line_id", "明细行不存在");
            }
            Dictionary<string, object> priced = PuPriceOverride.Apply(line.Src, line.Raw, fx, false);
            if (!PuPriceOverride.HasEffectivePrice(priced, job.BillType))
            {
                throw new BridgeException(409, "state_mismatch", "订单行没有单价");
            }
            line.Amt = StockGen.PoAmounts(PriceSrc(priced, job.BillType), line.Qty, fx, CoRows.Col(line.Rd, "HeadRate"));
        }
    }
}

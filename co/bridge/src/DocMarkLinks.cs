using System;
using System.Collections.Generic;

namespace U8Co
{
    // 预演：一张销售 / 采购单据的上游单据（生单来源、回写累计数量的单据）。按本单主键在请求连接上查，
    // 生单在新单保存之后、提交之前查；修改、删除在调用 U8 之前查（删除之后本单行已不在）。
    // 发货单与退货单同表（DispatchList），按 bReturnFlag 分成 dispatch / sale_return。
    internal static class DocMarkLinks
    {
        const int MaxDocs = 10;

        const string SoOfDispatch = "select distinct top 10 convert(varchar(20), s.ID) as id from SO_SODetails s "
            + "inner join DispatchLists d on d.iSOsID=s.iSOsID where d.DLID=?";
        const string DispatchOfReturn = "select distinct top 10 convert(varchar(20), o.DLID) as id from DispatchLists o "
            + "inner join DispatchLists d on d.iCorID=o.iDLsID where d.DLID=?";
        const string SoOfInvoice = "select distinct top 10 convert(varchar(20), s.ID) as id from SO_SODetails s "
            + "inner join SaleBillVouchs b on b.iSOsID=s.iSOsID where b.SBVID=?";
        const string DlOfInvoice = "select distinct top 10 convert(varchar(20), h.DLID) as id from DispatchList h "
            + "inner join DispatchLists d on d.DLID=h.DLID inner join SaleBillVouchs b on b.iDLsID=d.iDLsID "
            + "where b.SBVID=? and isnull(h.bReturnFlag,0)=0";
        const string RetOfInvoice = "select distinct top 10 convert(varchar(20), h.DLID) as id from DispatchList h "
            + "inner join DispatchLists d on d.DLID=h.DLID inner join SaleBillVouchs b on b.iDLsID=d.iDLsID "
            + "where b.SBVID=? and isnull(h.bReturnFlag,0)=1";
        // 先开票发票：U8 按发票生成的发货单（红字发票为退货单）指回发票（DispatchList.SBVID）。
        const string AdvanceDlOfInvoice = "select distinct top 10 convert(varchar(20), DLID) as id from DispatchList "
            + "where SBVID=? and isnull(bReturnFlag,0)=0";
        const string AdvanceRetOfInvoice = "select distinct top 10 convert(varchar(20), DLID) as id from DispatchList "
            + "where SBVID=? and isnull(bReturnFlag,0)=1";
        internal static readonly string[] MadeByInvoice = new string[] { "dispatch", AdvanceDlOfInvoice,
            "sale_return", AdvanceRetOfInvoice };
        // 参照报价单生成的销售订单：订单行 iQuoID 指报价单行，U8 回写报价单累计订货数量。
        const string QuoOfOrder = "select distinct top 10 convert(varchar(20), q.ID) as id from SA_QuoDetails q "
            + "inner join SO_SODetails s on s.iQuoID=q.AutoID where s.ID=?";
        const string AppOfOrder = "select distinct top 10 convert(varchar(20), a.ID) as id from PU_AppVouchs a "
            + "inner join PO_Podetails d on d.iAppIds=a.AutoID where d.POID=?";
        const string PoOfArrival = "select distinct top 10 convert(varchar(20), p.POID) as id from PO_Podetails p "
            + "inner join PU_ArrivalVouchs s on s.iPOsID=p.ID where s.ID=?";
        const string ArrOfReturn = "select distinct top 10 convert(varchar(20), a.ID) as id from PU_ArrivalVouchs a "
            + "inner join PU_ArrivalVouchs s on s.iCorId=a.Autoid where s.ID=?";
        const string InOfPuInvoice = "select distinct top 10 convert(varchar(20), r.ID) as id from rdrecords01 r "
            + "inner join PurBillVouchs b on b.RdsId=r.AutoID where b.PBVID=?";
        // 直接参照采购订单的发票行（没有入库行）。
        const string PoOfPuInvoice = "select distinct top 10 convert(varchar(20), p.POID) as id from PO_Podetails p "
            + "inner join PurBillVouchs b on b.iPOsID=p.ID where b.PBVID=? and isnull(b.RdsId,0)=0";

        static readonly Dictionary<string, string[]> Map = Build();

        // 值成对：上游类型、查询。
        static Dictionary<string, string[]> Build()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            map["dispatch"] = new string[] { "sale_order", SoOfDispatch };
            map["sale_return"] = new string[] { "dispatch", DispatchOfReturn, "sale_order", SoOfDispatch };
            map["sale_invoice"] = new string[] { "dispatch", DlOfInvoice, "sale_return", RetOfInvoice,
                "dispatch", AdvanceDlOfInvoice, "sale_return", AdvanceRetOfInvoice, "sale_order", SoOfInvoice };
            map["sale_order"] = new string[] { SaleQuoteRead.KindName, QuoOfOrder };
            map["purchase_order"] = new string[] { "purchase_requisition", AppOfOrder };
            map["arrival"] = new string[] { "purchase_order", PoOfArrival };
            map["purchase_return"] = new string[] { "arrival", ArrOfReturn, "purchase_order", PoOfArrival };
            map["arrival_reject"] = new string[] { "arrival", ArrOfReturn, "purchase_order", PoOfArrival };
            map["purchase_invoice"] = new string[] { "purchase_in", InOfPuInvoice, "purchase_order", PoOfPuInvoice };
            return map;
        }

        internal static void Touch(object conn, VoucherKind kind, int id)
        {
            string[] links;
            if (kind == null || id <= 0 || !Map.TryGetValue(kind.Name, out links))
            {
                return;
            }
            TouchLinks(conn, links, id);
        }

        // 销售发票复核之后、弃复之前登记 U8 按先开票发票生成的发货单、退货单；其他发票查不到，不登记。
        internal static void TouchMade(object conn, int invoiceId)
        {
            TouchLinks(conn, MadeByInvoice, invoiceId);
        }

        static void TouchLinks(object conn, string[] links, int id)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i + 1 < links.Length && seen.Count < MaxDocs; i += 2)
            {
                TouchAll(conn, links[i], links[i + 1], id, seen);
            }
        }

        static void TouchAll(object conn, string kindName, string sql, int id, HashSet<string> seen)
        {
            List<Dictionary<string, object>> rows;
            try
            {
                rows = Rows.Query(conn, sql, new object[] { id }, MaxDocs);
            }
            catch (Exception)
            {
                // 只影响预演回读哪几张单，不影响写入本身。
                return;
            }
            for (int i = 0; rows != null && i < rows.Count && seen.Count < MaxDocs; i++)
            {
                int found = CoRows.AsId(CoRows.Col(rows[i], "id"));
                if (found > 0 && seen.Add(kindName + ":" + found.ToString()))
                {
                    DocMark.Touched(kindName, found);
                }
            }
        }
    }
}

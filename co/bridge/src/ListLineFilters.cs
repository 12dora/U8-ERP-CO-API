using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // vouchers/list、vouchers/search 按表体过滤的唯一定义：按存货，以及表头没有部门、仓库列的类型按行上的部门、仓库。
    // 同时给几个条件时落在同一行上（一个 EXISTS）。标识符只来自本表，调用方的值只进 ? 参数。
    internal static class ListLineFilters
    {
        public const string InventoryKey = "inventory";
        static readonly string[] Keys = new string[] { InventoryKey, "dep_code", "wh_code" };

        // 存货条件：{ 类型, FROM 片段, 外键表达式, 存货表达式 }。FROM 为 null 表示表头列（检验单、不良品处理单一张一个存货）。
        // 列名按 U8 表结构（sys.columns）；收付款单、应收应付单的表体没有存货列，不支持按存货搜索。
        static readonly string[][] Rows = new string[][]
        {
            new string[] { "sale_order", "SO_SODetails d", "d.ID", "d.cInvCode" },
            new string[] { "dispatch", "DispatchLists d", "d.DLID", "d.cInvCode" },
            new string[] { "sale_return", "DispatchLists d", "d.DLID", "d.cInvCode" },
            new string[] { "sale_invoice", "SaleBillVouchs d", "d.SBVID", "d.cInvCode" },
            new string[] { "purchase_order", "PO_Podetails d", "d.POID", "d.cInvCode" },
            new string[] { "arrival", "PU_ArrivalVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "purchase_return", "PU_ArrivalVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "arrival_reject", "PU_ArrivalVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "purchase_invoice", "PurBillVouchs d", "d.PBVID", "d.cInvCode" },
            new string[] { "purchase_requisition", "PU_AppVouchs d", "d.ID", "d.cInvCode" },
            new string[] { PuPriceReq.KindName, "PU_PriceJustDetail d", "d.id", "d.cinvcode" },
            new string[] { "purchase_in", "rdrecords01 d", "d.ID", "d.cInvCode" },
            new string[] { "other_in", "rdrecords08 d", "d.ID", "d.cInvCode" },
            new string[] { "other_out", "rdrecords09 d", "d.ID", "d.cInvCode" },
            new string[] { "product_in", "rdrecords10 d", "d.ID", "d.cInvCode" },
            new string[] { "material_out", "rdrecords11 d", "d.ID", "d.cInvCode" },
            new string[] { "sale_out", "rdrecords32 d", "d.ID", "d.cInvCode" },
            new string[] { "stock_opening", "rdrecords34 d", "d.ID", "d.cInvCode" },
            new string[] { "transfer", "TransVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "transfer_request", "ST_AppTransVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "shape_change", "AssemVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "assembly", "AssemVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "disassembly", "AssemVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "stock_check", "CheckVouchs d", "d.ID", "d.cInvCode" },
            new string[] { StockScrap.RecordName, "ScrapVouchs d", "d.ID", "d.cInvCode" },
            new string[] { StockScrap.DisposalName, "ScrapVouchs d", "d.ID", "d.cInvCode" },
            new string[] { StockLimit.KindName, "MatchVouchs d", "d.ID", "d.cInvCode" },
            // 货位调整单：按调整行的存货。
            new string[] { "position_adjust", "AdjustPVouchs d", "d.ID", "d.cInvCode" },
            new string[] { MaterialApp.KindName, "MaterialAppVouchs d", "d.ID", "d.cInvCode" },
            new string[] { "production_order", "mom_orderdetail d", "d.MoId", "d.InvCode" },
            new string[] { "qm_incoming_inspect", "QMINSPECTVOUCHERS d", "d.ID", "d.CINVCODE" },
            new string[] { "qm_product_inspect", "QMINSPECTVOUCHERS d", "d.ID", "d.CINVCODE" },
            new string[] { "qm_incoming_check", null, null, "h.CINVCODE" },
            new string[] { "qm_product_check", null, null, "h.CINVCODE" },
            new string[] { "qm_incoming_reject", null, null, "h.CINVCODE" },
            new string[] { "qm_product_reject", null, null, "h.CINVCODE" },
            // 其他报检单按表体、其他检验单按表头（一张一个存货）。
            new string[] { "qm_other_inspect", "QMINSPECTVOUCHERS d", "d.ID", "d.CINVCODE" },
            new string[] { "qm_other_check", null, null, "h.CINVCODE" },
            // 物料清单按子件：子件行的 ComponentId 是物料 PartId，经 bas_part 取存货编码（母件编码就是列表的 code）。
            new string[] { "bom", "bom_opcomponent d JOIN bas_part dp ON dp.PartId = d.ComponentId", "d.BomId", "dp.InvCode" },
            // 采购结算单：按结算行的存货。
            new string[] { PuSettleRead.KindName, "PurSettleVouchs d", "d.PSVID", "d.cInvCode" },
            // 出入库调整单（表体按单号 cJVCode 挂，经表头换成 id）、存货调价单：按表体存货。
            new string[] { IaAdjustRead.KindName, "JustInVouchs d JOIN JustInVouch dh ON dh.cJVCode = d.cJVCode", "dh.id",
                "d.cInvCode" },
            new string[] { InvPriceAdjustRead.KindName, "SA_InvPriceJustDetail d", "d.id", "d.cinvcode" },
            // 退货申请单：按表体存货。
            new string[] { ReturnsApplyRead.KindName, "SA_ReturnsApplyDetail d", "d.ID", "d.cInvCode" },
            // 销售报价单：按表体存货。
            new string[] { SaleQuoteRead.KindName, "SA_QuoDetails d", "d.ID", "d.cInvCode" }
        };

        // { 类型, 行上的部门列, 行上的仓库列 }：表头没有这两列的类型。
        static readonly string[][] PlaceRows = new string[][]
        {
            new string[] { "production_order", "d.MDeptCode", "d.WhCode" }
        };

        static readonly Dictionary<string, string[]> Inv = BuildInv();

        static Dictionary<string, string[]> BuildInv()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>(StringComparer.Ordinal);
            for (int i = 0; i < Rows.Length; i++)
            {
                map.Add(Rows[i][0], Rows[i]);
            }
            return map;
        }

        public static bool HasInventory(ListKind kind)
        {
            return kind != null && Inv.ContainsKey(kind[ListKind.Name]);
        }

        // 该筛选键在表体（或表头的存货列）上对应的列；不由本表处理的返回 null。
        public static string Column(ListKind kind, string key)
        {
            if (key == InventoryKey)
            {
                return HasInventory(kind) ? Inv[kind[ListKind.Name]][3] : null;
            }
            for (int i = 0; i < PlaceRows.Length; i++)
            {
                if (PlaceRows[i][0] == kind[ListKind.Name])
                {
                    return key == "dep_code" ? PlaceRows[i][1] : key == "wh_code" ? PlaceRows[i][2] : null;
                }
            }
            return null;
        }

        public static void Append(StringBuilder sb, ListKind kind, Dictionary<string, object> filters, List<object> ps)
        {
            List<string> columns = new List<string>();
            for (int i = 0; i < Keys.Length; i++)
            {
                object value;
                if (!filters.TryGetValue(Keys[i], out value))
                {
                    continue;
                }
                string column = Column(kind, Keys[i]);
                if (column != null)
                {
                    columns.Add(column);
                    ps.Add(value);
                }
            }
            if (columns.Count == 0)
            {
                return;
            }
            string[] row = Inv[kind[ListKind.Name]];
            if (row[1] == null)
            {
                sb.Append(" AND ").Append(row[3]).Append(" = ?");
                return;
            }
            sb.Append(" AND EXISTS (SELECT 1 FROM ").Append(row[1]).Append(" WHERE ").Append(row[2]).Append(" = h.")
                .Append(kind[ListKind.Id]);
            for (int i = 0; i < columns.Count; i++)
            {
                sb.Append(" AND ").Append(columns[i]).Append(" = ?");
            }
            sb.Append(")");
        }
    }
}

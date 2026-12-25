using System;
using System.Collections.Generic;

namespace U8Co
{
    // 生单库存单据按单据类型提供可写字段名单（SrcField 唯一定义），
    // 以及来源为发货单的销售出库单表头仓库变更入口（全部校验与现存量核对委托给 SaleOutWhRule 唯一属主）。
    internal static partial class StockEditSrc
    {
        // 按单据类型返回可写字段判定：各族独立配置。
        // 通用基线：表头 cmemo + cdefine1–16；表体 iquantity + cbmemo + 项目（StockProject）+ cdefine22–37。
        // 来源为发货单的销售出库单另收表头 cwhcode（受 ST.bCanModifySaleoutWh 控制，运行时由 SaleOutWhRule 把关），存货 cinvcode 不收；
        // 有来源的采购入库单表体另收单价与税率（PuPriceOverride.IsKey）。
        internal static bool SrcField(VoucherKind kind, bool head, string name)
        {
            string low = name == null ? "" : name.Trim().ToLowerInvariant();
            if (head && kind != null && kind.Name == "sale_out" && low == "cwhcode")
            {
                return true;
            }
            if (!head && kind != null && kind.Name == "purchase_in" && PuPriceOverride.IsKey(low, true, true))
            {
                return true;
            }
            return BaseSrcField(head, low);
        }

        static bool BaseSrcField(bool head, string low)
        {
            if (head)
            {
                return low == "cmemo" || ArapReq.Span(low, "cdefine", 1, 16);
            }
            return low == "iquantity" || low == "cbmemo" || StockProject.IsKey(low) || ArapReq.Span(low, "cdefine", 22, 37);
        }

        // 来源为发货单的销售出库单改仓库：委托给唯一属主 SaleOutWhRule。
        static void CheckWhChange(WorkContext ctx, EditReq req, object headRow)
        {
            if (req.Kind == null || req.Kind.Name != "sale_out")
            {
                return;
            }
            string want = SentWh(req.Head);
            if (want == null)
            {
                return;
            }
            if (want.Length == 0)
            {
                throw BridgeException.BadField("head.cwhcode", "仓库编码不能为空");
            }
            string old = DomRows.Get(headRow, "cWhCode").Trim();
            if (string.Equals(old, want, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            req.OldWh = old;
            req.NewWh = SaleOutWhRule.RequireCanChange(ctx, req.Id, req.Bins, want, null);
        }

        static string SentWh(Dictionary<string, object> head)
        {
            if (head == null)
            {
                return null;
            }
            foreach (KeyValuePair<string, object> kv in head)
            {
                if (Same(kv.Key, "cwhcode"))
                {
                    if (kv.Value == null || kv.Value is DBNull)
                    {
                        throw BridgeException.BadField("head.cwhcode", "字段 cwhcode 不能为 null");
                    }
                    return Values.Text(kv.Value).Trim();
                }
            }
            return null;
        }
    }
}

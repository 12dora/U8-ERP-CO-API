using System.Collections.Generic;

namespace U8Co
{
    // 不经 EditMore / SaleEdit 的受控 SQL 单据表头修正路由：历史发货单表头修正（VoucherHeadFix）、
    // 销售订单表头自定义项写入（VoucherSoDefines）、销售发票行税额拆分修正（VoucherTaxFix）；另在这里登记取消货位（StockPosClear，经 U8 库存组件）
    // 和已审核单据变更（VoucherChange，经 U8 销售 / 采购组件）。
    internal static partial class Dispatch
    {
        static void AddFixes(Dictionary<string, Handler> map)
        {
            map.Add(VoucherHeadFix.Path, VoucherHeadFix.Run);
            map.Add(VoucherSoDefines.Path, VoucherSoDefines.Run);
            map.Add(VoucherTaxFix.Path, VoucherTaxFix.Run);
            map.Add(StockPosClear.Path, StockPosClear.Run);
            map.Add(VoucherChange.Path, VoucherChange.Run);
        }
    }
}

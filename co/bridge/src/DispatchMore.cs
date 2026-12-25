using System;

namespace U8Co
{
    // Dispatch.Handle 在路由表之前的一段（Dispatch.cs 已到文件行数上限，接在这里）：先过登录后的共用闸门，
    // 再按类型前段分派，有一个接手就返回它的结果；都返回 null 再走原来的路由表。
    internal static class DispatchMore
    {
        static readonly Func<WorkContext, string, ApiResult>[] Chain = new Func<WorkContext, string, ApiResult>[]
        {
            // 请购单：vouchers/verify|create|update|delete|close（读取在 VoucherRead）。
            PuAppRoutes.Try,
            // 供应商存货调价单：vouchers/verify|create|update|delete（读取在 VoucherRead）。
            PuPrice.Try,
            // 物料清单（type=bom）：vouchers/verify|create|update|delete（读取在 VoucherRead）。
            BomRoutes.Try,
            // 形态转换单、调拨申请单、盘点单：vouchers/verify|create|update|delete（读取仍在 VoucherRead）。
            StockMisc.Try,
            // 货位调整单：vouchers/verify|create|delete（读取在 VoucherRead）。
            PositionAdjust.Try,
            // 库存期初结存单：测试账套、存货核算闸门、固定单据日期、换登录日期之后，新增走 EAI 导入（StockOpeningAdd），
            // 删除、审核、弃审交给 StockCo；修改 400（StockOpening）。
            StockOpening.Try,
            // 销售报价单：vouchers/create|update|delete|verify，以及销售订单参照报价单生成（SaleQuote）。
            SaleQuote.Try,
            // 退货申请单：vouchers/create|update|delete|verify，以及退货单参照退货申请单生成（ReturnsApply）。
            ReturnsApply.Try
        };

        internal static ApiResult Try(WorkContext ctx, string path)
        {
            // 写入策略 sameMonth（跨月检查）：所有写路由（含旁路由、应收审核）在处理函数之前判一次，读路由直接放过。
            DocMonthGate.Check(ctx);
            // 会计期间不是自然月的账套：结果取决于期间的写入 409；组合写入在开事务之前按各步骤判一次。
            FiscalCalendar.Check(ctx);
            for (int i = 0; i < Chain.Length; i++)
            {
                ApiResult result = Chain[i](ctx, path);
                if (result != null)
                {
                    return result;
                }
            }
            return null;
        }
    }
}

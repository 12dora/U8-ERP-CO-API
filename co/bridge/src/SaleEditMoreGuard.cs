using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 销售生单修改 / 变更的业务一致闸门：
    // 1. 表头 itaxrate：改了表头税率自动级联到全部未删明细行（同卡片行为，走 SaleCalc 重算）；
    //    若某行单独传了 itaxrate，须与最终表头税率一致（400），防止头体税率分裂导致整单容差或 P07 漂移。
    // 2. 已开票发货行禁改价：发货单行 iSettleQuantity ≠ 0 时拒绝价格 / 税率 / 折扣字段（409「第 N 行已开票，不能改单价」）。
    // 3. 已开票发货单禁改收付款协议 cgatheringplan（409），避免与已有发票的立账依据冲突。
    internal static partial class SaleEditMore
    {
        const string DispHeadRateSql = "select convert(varchar(40), isnull(iTaxRate, 0)) from DispatchList where DLID=?";
        const string InvHeadRateSql = "select convert(varchar(40), isnull(iTaxRate, 0)) from SaleBillVouch where SBVID=?";

        static void CheckTaxRateCascade(object conn, SaleEditPlan plan)
        {
            decimal oldRate = PuInv.Num(Rows.Scalar(conn, plan.Invoice ? InvHeadRateSql : DispHeadRateSql, new object[] { plan.Id }));
            string sentHead = "";
            bool headChanged = plan.Head != null && plan.Head.TryGetValue("itaxrate", out sentHead);
            decimal finalRate = oldRate;
            if (headChanged)
            {
                CheckRate(sentHead, "head.itaxrate");
                StockUnits.Dec(sentHead, out finalRate);
            }
            VerifyLineRatesMatchHead(plan, finalRate, headChanged);
            if (headChanged && Math.Abs(finalRate - oldRate) > 0.000001m)
            {
                if (plan.Change != null)
                {
                    VoucherChangeGate.RefuseRateOnClosed(conn, plan.Kind, plan.Id);
                }
                CascadeHeadRate(plan, sentHead);
            }
        }

        static void VerifyLineRatesMatchHead(SaleEditPlan plan, decimal headRate, bool headSent)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                string raw;
                if (row.Deleted || row.Fields == null || !row.Fields.TryGetValue("itaxrate", out raw))
                {
                    continue;
                }
                decimal lr;
                if (!StockUnits.Dec(raw, out lr))
                {
                    continue;
                }
                if (Math.Abs(lr - headRate) > 0.000001m)
                {
                    string msg = headSent ? "表体税率必须与表头 itaxrate 一致"
                        : "修改表体税率须同时传表头 itaxrate，且与表头税率一致";
                    throw BridgeException.BadField(FieldPath.Join(FieldPath.Item("lines", row.At), "itaxrate"), msg);
                }
            }
        }

        static void CascadeHeadRate(SaleEditPlan plan, string headRateText)
        {
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                SaleEditRow row = plan.Rows[i];
                if (row.Deleted)
                {
                    continue;
                }
                if (row.Fields == null)
                {
                    row.Fields = new Dictionary<string, string>();
                }
                if (!row.Fields.ContainsKey("itaxrate"))
                {
                    row.Fields["itaxrate"] = headRateText;
                    if (!row.Added)
                    {
                        row.Touched = true;
                    }
                }
            }
        }

        // 已开票发货行改价与 cgatheringplan：只针对蓝字发货单（修改与变更）。
        static void CheckInvoicedDispatch(object conn, SaleEditPlan plan)
        {
            if (plan.Kind == null || plan.Kind.Name != "dispatch")
            {
                return;
            }
            RefuseInvoicedPlan(conn, plan);
            bool headTax = plan.Head != null && plan.Head.ContainsKey("itaxrate");
            for (int i = 0; i < plan.Rows.Count; i++)
            {
                RefuseInvoicedRow(plan.Rows[i], i, headTax);
            }
        }

        static void RefuseInvoicedPlan(object conn, SaleEditPlan plan)
        {
            if (plan.Head != null && plan.Head.ContainsKey("cgatheringplan")
                && Rows.Scalar(conn, SaleEdit.BillSql, new object[] { plan.Id }) != null)
            {
                throw new BridgeException(409, "state_mismatch", "发货单已开票，不能修改收付款协议");
            }
        }

        static void RefuseInvoicedRow(SaleEditRow row, int index, bool headTax)
        {
            if (row.Added || row.Deleted || row.Settled == 0m)
            {
                return;
            }
            if (headTax || HasAnyPrice(row.Fields))
            {
                int n = row.RowNo > 0 ? row.RowNo : (index + 1);
                throw new BridgeException(409, "state_mismatch",
                    "第 " + n.ToString(CultureInfo.InvariantCulture) + " 行已开票，不能改单价");
            }
        }
    }
}

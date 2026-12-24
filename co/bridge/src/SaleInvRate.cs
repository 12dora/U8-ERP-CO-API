using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 蓝字销售发票参照发货单时请求给出的表头汇率 iexchrate（唯一属主：取值规则与保存后的本币核对）。
    // - 不给时照来源发货单的汇率抄。给了时币种仍是来源的，取值规则用无来源销售单据的同一属主 SrcLessReq.Exch：
    //   外币大于 0，本位币只能是 1，否则 400 head.iexchrate。
    // - 汇率在建表体之前写进表头 DOM，各行的 BodyCheck（iquantity、isum）按它算本币列，桥不自己写本币列。
    // - Save 之后、提交之前：表头 iExchRate 由 SalePins 回读；各行本币列在这里核对，不符 409 u8_rejected 回滚。
    internal static class SaleInvRate
    {
        internal const string Key = "iexchrate";
        const string LinesSql = "select AutoID, convert(varchar(40), convert(decimal(38,8), isnull(iQuantity,0))) as q, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iUnitPrice,0))) as u, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iNatUnitPrice,0))) as nu, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iMoney,0))) as m, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iNatMoney,0))) as nm, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iTax,0))) as t, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iNatTax,0))) as nt, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iSum,0))) as s, "
            + "convert(varchar(40), convert(decimal(38,8), isnull(iNatSum,0))) as ns from SaleBillVouchs where SBVID=?";
        // {原币列, 本币列, 说明}
        static readonly string[][] Amounts = new string[][] {
            new string[] { "m", "nm", "无税金额" },
            new string[] { "t", "nt", "税额" },
            new string[] { "s", "ns", "价税合计" }
        };
        const decimal PriceTol = 0.0051m;

        // 请求给了（非 null）iexchrate 时的汇率；currency 是来源发货单的币种，home 是账套本位币。
        internal static decimal Of(object value, string currency, string home)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["cexch_name"] = currency ?? "";
            head[Key] = value;
            return decimal.Parse(SrcLessReq.Exch(head, home)[1], NumberStyles.Any, CultureInfo.InvariantCulture);
        }

        internal static string Text(decimal rate)
        {
            return rate.ToString("0.############", CultureInfo.InvariantCulture);
        }

        internal static void Check(object conn, WorkItem item, int id, decimal rate)
        {
            List<Dictionary<string, object>> rows = LineCap.QueryLines(conn, LinesSql, new object[] { id });
            for (int i = 0; i < rows.Count; i++)
            {
                string problem = Problem(rows[i], rate);
                if (problem.Length > 0)
                {
                    CoRows.Note(item, "本币核对 发票行 " + CoRows.Col(rows[i], "AutoID") + " 汇率 " + Text(rate) + "：" + problem);
                    throw new BridgeException(409, "u8_rejected", "保存后本币金额与汇率不一致");
                }
            }
        }

        // 纯核对（--selftest 用）：一行的本币列与 原币 × 汇率 一致，返回空串，否则说明。
        // 金额容差 0.01 + 0.005 × 汇率：U8 先折算还是先拆税未定，原币到分的舍入会按汇率放大。本币无税 + 税额须等于本币价税合计。
        internal static string Problem(Dictionary<string, object> row, decimal rate)
        {
            decimal tol = 0.01m + 0.005m * rate;
            for (int i = 0; i < Amounts.Length; i++)
            {
                decimal native = Num(row, Amounts[i][1]);
                if (Math.Abs(native - Num(row, Amounts[i][0]) * rate) > tol)
                {
                    return "本币" + Amounts[i][2] + " " + Text(native) + "，原币 " + Text(Num(row, Amounts[i][0]));
                }
            }
            if (Math.Abs(Num(row, "nm") + Num(row, "nt") - Num(row, "ns")) > 0.005m)
            {
                return "本币无税金额与税额之和不等于本币价税合计 " + Text(Num(row, "ns"));
            }
            return PriceOk(row, rate) ? "" : "本币单价 " + Text(Num(row, "nu")) + "，原币单价 " + Text(Num(row, "u"));
        }

        // 本币单价 = 原币单价 × 汇率，或 = 本币无税金额 / 数量（单价小数位少时两种算法差得多），任一相符即可。
        static bool PriceOk(Dictionary<string, object> row, decimal rate)
        {
            decimal native = Num(row, "nu");
            decimal qty = Num(row, "q");
            return Math.Abs(native - Num(row, "u") * rate) <= PriceTol
                || (qty != 0m && Math.Abs(native - Num(row, "nm") / qty) <= PriceTol);
        }

        static decimal Num(Dictionary<string, object> row, string col)
        {
            return PuInv.Num(CoRows.Col(row, col));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购入库单、到货单、采购发票参照多张来源单据时的合单条件：供应商、币种、汇率、业务类型相同（表头只有一套）。
    // 生单的各张来源对第一张、修改新增行的来源对本单表头都用这一处核对。
    // 部门、业务员、采购类型、税率、备注不在条件内：表头取第一张来源，行税率取各行自己的来源。
    internal sealed class PuGenSame
    {
        internal const string FirstSource = "第一张来源";
        internal const string ThisDoc = "本单";
        public string Vendor;
        public string Currency;
        public decimal Rate;
        public string Business;

        internal static PuGenSame Of(string vendor, string currency, string rate, string business)
        {
            PuGenSame one = new PuGenSame();
            one.Vendor = Trim(vendor);
            one.Currency = Trim(currency);
            decimal number;
            one.Rate = StockUnits.Dec(Trim(rate), out number) && number > 0m ? number : 1m;
            one.Business = Trim(business);
            return one;
        }

        // 来源表头查询结果（采购订单、到货单同一组列名，汇率列是 nflat）。
        internal static PuGenSame Of(Dictionary<string, object> source)
        {
            return Of(CoRows.Col(source, "cVenCode"), CoRows.Col(source, "cexch_name"), CoRows.Col(source, "nflat"),
                CoRows.Col(source, "cBusType"));
        }

        // 不一致时 409，写明是哪一项；against 是比较基准的称呼（FirstSource / ThisDoc）。
        internal void Require(PuGenSame source, string against)
        {
            Same("供应商", Vendor, source.Vendor, against);
            Same("币种", Currency, source.Currency, against);
            if (Rate != source.Rate)
            {
                throw Differs("汇率", Show(Rate), Show(source.Rate), against);
            }
            Same("业务类型", Business, source.Business, against);
        }

        static void Same(string name, string mine, string other, string against)
        {
            if (!string.Equals(mine, other, StringComparison.OrdinalIgnoreCase))
            {
                throw Differs(name, mine, other, against);
            }
        }

        static BridgeException Differs(string name, string mine, string other, string against)
        {
            return new BridgeException(409, "state_mismatch", "来源单据的" + name + "须与" + against + "相同：" + against + " "
                + Shown(mine) + "，来源 " + Shown(other));
        }

        static string Shown(string text)
        {
            return text.Length == 0 ? "空" : text;
        }

        static string Show(decimal rate)
        {
            return rate.ToString("0.##########", CultureInfo.InvariantCulture);
        }

        static string Trim(string text)
        {
            return text == null ? "" : text.Trim();
        }
    }
}

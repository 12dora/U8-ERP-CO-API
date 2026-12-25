using System;
using System.Collections.Generic;

namespace U8Co
{
    // 供应商存货调价单一行表体的取值（纯函数）。来源从先到后：调用方字段；变价、删除行取所指的价格行，修改取行上现值；
    // 新增价格的行取缺省值。单价、含税单价以调用方给的一个为准，另一个按税率换算（CurrencyCalc，位数按账套选项）。
    internal static class PuPriceRow
    {
        // 价格行（PuPriceSql.PriceRow 的列）带到调价单表体的字段；cfree1–10 另加。
        internal static readonly string[] Carried = new string[]
        {
            "cvencode", "cinvcode", "dstartdate", "denddate", "cexch_name", "bsales", "cbodymemo", "ctermcode",
            "fminquantity", "iunitprice", "itaxrate", "itaxunitprice"
        };
        static readonly string[] PriceKeys = new string[] { "iunitprice", "itaxunitprice", "itaxrate" };

        // 变价、删除行：所指价格行的值打底。
        internal static Dictionary<string, string> FromPrice(Dictionary<string, object> price)
        {
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Carried.Length; i++)
            {
                row[Carried[i]] = CoRows.Col(price, Carried[i]);
            }
            for (int i = 1; i <= 10; i++)
            {
                string name = "cfree" + PuCalc.Text(i);
                row[name] = CoRows.Col(price, name);
            }
            return row;
        }

        // 新增价格的行：生效日期取单据日期，币种取本位币，数量下限和促销标志 0，
        // 自动失效标志取账套选项 PU.bNewPriceJustAutoEndPriceList。
        internal static Dictionary<string, string> Defaults(string date, string currency, bool endOld)
        {
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            row["dstartdate"] = date;
            row["cexch_name"] = currency;
            row["fminquantity"] = "0";
            row["bsales"] = "0";
            row["bendpricelist"] = endOld ? "1" : "0";
            return row;
        }

        // 写到行上的全部字段：start 是起点（价格行或缺省值；修改已有行时为行上单价三列，只用来换算），fields 是调用方字段。
        internal static Dictionary<string, string> Merge(
            Dictionary<string, string> start, Dictionary<string, string> fields, PriceRule rule, bool adding)
        {
            Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (adding)
            {
                Copy(start, put);
            }
            Copy(fields, put);
            if (Touched(fields))
            {
                Copy(Prices(start, fields, rule), put);
            }
            return put;
        }

        static bool Touched(Dictionary<string, string> fields)
        {
            for (int i = 0; i < PriceKeys.Length; i++)
            {
                if (fields.ContainsKey(PriceKeys[i]))
                {
                    return true;
                }
            }
            return false;
        }

        // 只改税率时，按表头价格标识 btaxcost 决定保留含税单价还是无税单价。
        static Dictionary<string, string> Prices(
            Dictionary<string, string> start, Dictionary<string, string> fields, PriceRule rule)
        {
            bool tax = fields.ContainsKey("itaxunitprice") || (!fields.ContainsKey("iunitprice") && rule.TaxIncluded);
            string key = tax ? "itaxunitprice" : "iunitprice";
            decimal price = PuCalc.Need(fields.ContainsKey(key) ? fields[key] : PuAppFields.Get(start, key), "单价不正确");
            string rateText = fields.ContainsKey("itaxrate") ? fields["itaxrate"] : PuAppFields.Get(start, "itaxrate");
            decimal rate = PuCalc.Need(rateText.Trim().Length > 0 ? rateText : rule.TaxRate(), "税率不正确");
            try
            {
                PriceLine line = rule.Calc.FromPrice(1m, price, tax, rate / 100m);
                Dictionary<string, string> put = new Dictionary<string, string>();
                put["iunitprice"] = PuCalc.Text(line.Unit);
                put["itaxunitprice"] = PuCalc.Text(line.TaxPrice);
                put["itaxrate"] = PuCalc.Text(rate);
                return put;
            }
            catch (OverflowException)
            {
                throw BridgeException.BadField("lines." + key, "单价超出范围");
            }
        }

        // 新增行不写空值，由 U8 取列缺省。
        internal static Dictionary<string, string> Filled(Dictionary<string, string> values)
        {
            Dictionary<string, string> kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in values)
            {
                if (pair.Value != null && pair.Value.Trim().Length > 0)
                {
                    kept[pair.Key] = pair.Value;
                }
            }
            return kept;
        }

        static void Copy(Dictionary<string, string> from, Dictionary<string, string> to)
        {
            foreach (KeyValuePair<string, string> pair in from)
            {
                to[pair.Key] = pair.Value;
            }
        }

        // VerifyVenAndInvPrice 的结果。text 是 U8 原文，blocked 表示有行被标 multilineserror=1。
        // 返回 true 表示价格已存在且调用方确认覆盖；客户端直接拒绝的、没有确认覆盖的 409。
        internal static bool Judge(string text, bool blocked, bool overwrite)
        {
            string message = (text ?? "").Trim();
            if (message.Length == 0)
            {
                return false;
            }
            if (blocked)
            {
                throw new BridgeException(409, "u8_rejected", message);
            }
            if (overwrite)
            {
                return true;
            }
            Dictionary<string, object> detail = new Dictionary<string, object>();
            detail["reason"] = "price_exists";
            throw new BridgeException(409, "u8_rejected", message).WithDetail(detail)
                .WithHint("确认覆盖时传 " + PuPriceReq.OverwriteKey + "=true");
        }
    }

    // 一次请求里换算单价用的规则：单价位数、表头价格标识、缺省税率（用到时才查）。
    internal sealed class PriceRule
    {
        public CurrencyCalc Calc;
        public bool TaxIncluded;
        public Func<string> TaxRate;
    }
}

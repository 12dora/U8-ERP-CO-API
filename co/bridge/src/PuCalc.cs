using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 采购订单金额。PU 的 BodyCheck 不算价。折算与取整见 CurrencyCalc。
    // 含税：10000 × 1.13、税率 13 → 价税合计 11300、无税 10000.00、税额 1300.00、无税单价 1.000000。
    internal static class PuCalc
    {
        // 存货档案税率，采购订单（PurchaseEdit）和请购单（PuAppCalc）新行缺省税率共用。
        internal const string InvTaxSql = "select iTaxRate from Inventory where cInvCode=?";

        public static void Apply(Dictionary<string, string> line, CurrencyCalc fx)
        {
            if (line == null)
            {
                throw new BridgeException(500, "internal", "缺少表体行");
            }
            decimal qty = Need(Get(line, "iquantity"), "数量不正确");
            if (qty <= 0m)
            {
                throw new BridgeException(400, "bad_request", "数量必须大于 0");
            }
            decimal rate = Need(Get(line, "ipertaxrate"), "税率不正确");
            if (rate < 0m || rate >= 1000m)
            {
                throw new BridgeException(400, "bad_request", "税率不正确");
            }
            decimal r = rate / 100m;
            if (1m + r == 0m)
            {
                throw new BridgeException(400, "bad_request", "税率不正确");
            }
            bool tax = Tax(Get(line, "btaxcost"));
            try
            {
                Fill(line, fx.FromPrice(qty, fx.Price(PriceOf(line, tax)), tax, r), fx);
                Put(line, "btaxcost", tax ? "1" : "0");
            }
            catch (OverflowException)
            {
                throw new BridgeException(400, "bad_request", "数量或单价超出范围");
            }
        }

        static decimal PriceOf(Dictionary<string, string> line, bool tax)
        {
            decimal price = Need(Get(line, tax ? "itaxprice" : "iunitprice"), "单价不正确");
            if (price < 0m)
            {
                throw new BridgeException(400, "bad_request", "单价不正确");
            }
            return price;
        }

        static void Fill(Dictionary<string, string> line, PriceLine calc, CurrencyCalc fx)
        {
            Put(line, "iunitprice", Text(calc.Unit));
            Put(line, "itaxprice", Text(calc.TaxPrice));
            Put(line, "imoney", Text(calc.Net));
            Put(line, "itax", Text(calc.Tax));
            Put(line, "isum", Text(calc.Sum));
            Put(line, "inatunitprice", Text(fx.HomePrice(calc.Unit)));
            Put(line, "inatmoney", Text(fx.HomeMoney(calc.Net)));
            Put(line, "inattax", Text(fx.HomeMoney(calc.Tax)));
            Put(line, "inatsum", Text(fx.HomeMoney(calc.Sum)));
        }

        public static bool Tax(string text)
        {
            if (text == null)
            {
                return false;
            }
            string value = text.Trim();
            if (value.Length == 0 || value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (value == "1" || value == "-1" || value.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            decimal number;
            if (!TryDec(value, out number))
            {
                return false;
            }
            return number != 0m;
        }

        public static decimal Need(string text, string message)
        {
            decimal number;
            if (!TryDec(text, out number))
            {
                throw new BridgeException(400, "bad_request", message);
            }
            return number;
        }

        public static bool TryDec(string text, out decimal value)
        {
            value = 0m;
            if (text == null)
            {
                return false;
            }
            string raw = text.Trim();
            if (raw.Length == 0)
            {
                return false;
            }
            return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        public static string Text(decimal value)
        {
            return value.ToString("0.#############################", CultureInfo.InvariantCulture);
        }

        public static string Qty6(decimal value)
        {
            return Text(Round6(value));
        }

        static decimal Round6(decimal value)
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        static void Put(Dictionary<string, string> line, string name, string value)
        {
            line[name] = value;
        }

        static string Get(Dictionary<string, string> line, string name)
        {
            string text;
            if (line.TryGetValue(name, out text) && text != null)
            {
                return text;
            }
            return "";
        }
    }
}

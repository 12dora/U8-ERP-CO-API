using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的运费发票部分：发票类型、请求规则、金额。金额的期望值是采购组件 BodyCheck 的返回值（实测）。只测纯逻辑，不连库。
    internal static class PuInvFeeSelfTest
    {
        delegate void Act();

        public static void Run()
        {
            CheckTypes();
            CheckRequest();
            CheckInside();
            CheckOutside();
            CheckForeign();
            CheckDigits();
            CheckEdit();
            CheckRate();
        }

        static void CheckTypes()
        {
            Expect("keys", PuBillType.Key("01") == "purbill" && PuBillType.Key("02") == "ppurbill" && PuBillType.Key("03") == "ypurbill");
            Expect("settles", PuBillType.Settles("01") && PuBillType.Settles("02") && !PuBillType.Settles("03"));
            Expect("sql list", PuBillType.SqlIn == "N'" + string.Join("',N'", PuBillType.List()) + "'");
        }

        static void CheckRequest()
        {
            PuInv.CheckTaxKind(Map("idiscounttaxtype", 0), "03");
            Bad("head.idiscounttaxtype", delegate { PuInv.CheckTaxKind(Map("idiscounttaxtype", 2), "03"); });
            Bad("head.idiscounttaxtype", delegate { PuInv.CheckTaxKind(Map("idiscounttaxtype", 1), "01"); });
            PuInv.CheckFeeLine(Map("iorisum", "100.01"), "03");
            Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("iorisum", 100), "01"); });
            Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("iorisum", "1.001"), "03"); });
            Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("iorisum", 0), "03"); });
            Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("iorisum", 100, "ioricost", 1), "03"); });
            Bad("lines.itaxrate", delegate { PuInv.CheckFeeLine(Map("ioricost", 1, "itaxrate", 100), "03"); });
            Bad("lines.itaxrate", delegate { PuInv.CheckFeeLine(Map("ioricost", 1, "itaxrate", -1), "03"); });
            foreach (string type in new string[] { "01", "02", "03" })
            {
                Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("ioricost", 1, "iorisum", ""), type); });
                Bad("lines.iorisum", delegate { PuInv.CheckFeeLine(Map("iorisum", null), type); });
            }
            Bad("head.ipbvtaxrate", delegate { PuInv.CheckFeeHeadRate(Map("ipbvtaxrate", 110), "03"); });
            Bad("head.ipbvtaxrate", delegate { PuInv.CheckFeeHeadRate(Map("ipbvtaxrate", 100), "03"); });
            PuInv.CheckFeeHeadRate(Map("ipbvtaxrate", "99.9"), "03");
            PuInv.CheckFeeHeadRate(Map("ipbvtaxrate", 110), "01");
            PuInv.CheckFeeHeadRate(Map(), "03");
            Expect("quantity optional", PuInv.QtyOptional("03", Map("iorisum", 100)) && !PuInv.QtyOptional("03", Map("ioricost", 1))
                && !PuInv.QtyOptional("03", Map("iorisum", 100, "ipbvquantity", 2)));
        }

        static void CheckInside()
        {
            Amounts("tax price", Ask("tax", 3m, 33.33m, 7m, true), "30.996667 33.33 92.99 7.00 99.99 33.33");
            Amounts("tax price rounded", Ask("tax", 7m, 33.337m, 7m, true), "31.002857 33.337 217.02 16.34 233.36 33.337");
            Amounts("net price", Ask("net", 3m, 33.33m, 7m, true), "33.33 35.84 99.99 7.53 107.52 35.84");
            Amounts("sum", Ask("sum", 3m, 100m, 7m, true), "31 33.333333 93.00 7.00 100.00 33.333333");
            Amounts("sum only", Ask("sum", 0m, 100m, 7m, true), "- - 93.00 7.00 100.00 -");
            Amounts("money", Ask("money", 3m, 100m, 7m, true), "33.333333 35.843333 100.00 7.53 107.53 35.843333");
            Bad("lines.itaxrate", delegate { PuInv.FeeAmounts(Ask("net", 1m, 100m, 110m, true), new CurrencyCalc(1m, 6)); });
            Bad("lines.itaxrate", delegate { PuInv.FeeAmounts(Ask("net", 1m, 100m, 100m, true), new CurrencyCalc(1m, 6)); });
            Amounts("red", Ask("tax", -3m, 33.33m, 7m, true), "30.996667 33.33 -92.99 -7.00 -99.99 33.33");
        }

        static void CheckOutside()
        {
            Amounts("outside tax price", Ask("tax", 3m, 33.33m, 7m, false), "31.15 33.33 93.45 6.54 99.99 33.33");
            Amounts("outside net price", Ask("net", 3m, 33.33m, 7m, false), "33.33 35.663333 99.99 7.00 106.99 35.663333");
            Amounts("outside sum", Ask("sum", 0m, 100m, 7m, false), "- - 93.46 6.54 100.00 -");
            Amounts("outside money", Ask("money", 3m, 100m, 7m, false), "33.333333 35.666667 100.00 7.00 107.00 35.666667");
        }

        // 外币：本币无税金额、价税合计各按汇率折算，税额取差；iCost 是本币含税单价。
        static void CheckForeign()
        {
            Dictionary<string, string> amt = PuInv.FeeAmounts(Ask("tax", 3m, 100m, 9m, true), new CurrencyCalc(6.7809m, 6));
            Expect("home amounts", amt["iprice"] == "1851.19" && amt["itaxprice"] == "183.08" && amt["isum"] == "2034.27");
            Expect("home cost", amt["iunitcost"] == "678.09");
        }

        // 单价先取到账套位数再算金额，写入的单价与金额才一致。
        static void CheckDigits()
        {
            Dictionary<string, string> amt = PuInv.FeeAmounts(Ask("net", 100m, 1.234m, 0m, true), new CurrencyCalc(7m, 2));
            Expect("digits net", amt["ioricost"] == "1.23" && amt["iorimoney"] == "123.00" && amt["iunitcost"] == "8.61");
            amt = PuInv.FeeAmounts(Ask("tax", 100m, 1.236m, 0m, false), new CurrencyCalc(1m, 2));
            Expect("digits tax", amt["ioritaxcost"] == "1.24" && amt["iorisum"] == "124.00" && amt["iunitcost"] == "1.24");
            amt = PuInv.FeeAmounts(Ask("net", 1000000m, 1.2345678m, 0m, true), new CurrencyCalc(1m, 6));
            Expect("digits 6", amt["ioricost"] == "1.234568" && amt["iorimoney"] == "1234567.80");
        }

        // 税率按写入的 4 位小数校验和算价。
        static void CheckRate()
        {
            Bad("lines.itaxrate", delegate { PuInv.CheckFeeLine(Map("ioricost", 1, "itaxrate", "99.99999"), "03"); });
            Bad("head.ipbvtaxrate", delegate { PuInv.CheckFeeHeadRate(Map("ipbvtaxrate", "99.99995"), "03"); });
            PuInv.CheckFeeLine(Map("ioricost", 1, "itaxrate", "99.99994"), "03");
            Bad("lines.itaxrate", delegate { PuInv.FeeAmounts(Ask("sum", 0m, 100m, 99.99999m, true), new CurrencyCalc(1m, 6)); });
            Bad("lines.itaxrate", delegate { PuInv.FeeAmounts(Ask("sum", 0m, 100m, -0.00001m, true), new CurrencyCalc(1m, 6)); });
            Dictionary<string, string> amt = PuInv.FeeAmounts(Ask("sum", 0m, 1000000m, 9.00004m, true), new CurrencyCalc(1m, 6));
            Expect("rate stored", amt["itaxrate"] == "9" && amt["ioritaxprice"] == "90000.00" && amt["iorimoney"] == "910000.00");
            Expect("rate kept", StockUnits.TaxRate(9.1234m) == 9.1234m && StockUnits.TaxRate(9.12345m) == 9.1235m);
            Dictionary<string, object> src = Map("bTaxCost", "0", "iPerTaxRate", "9.00004", "iUnitPrice", "1000000", "iTaxPrice", "");
            amt = StockGen.PoAmounts(src, 1m, new CurrencyCalc(1m, 6));
            Expect("rate stored on other lines", amt["itaxrate"] == "9" && amt["ioritaxprice"] == "90000.00");
        }

        static void CheckEdit()
        {
            Dictionary<string, string> priced = Row("9", "91", "273", "300");
            Same("quantity keeps the net price", PuInv.FeeEdit(priced, Map("ipbvquantity", 4), 4m, 1), "net", 91m, 9m);
            Same("new rate keeps the net price", PuInv.FeeEdit(priced, Map("itaxrate", 6), 3m, 1), "net", 91m, 6m);
            Same("new sum", PuInv.FeeEdit(priced, Map("iorisum", 200), -3m, -1), "sum", -200m, 9m);
            Dictionary<string, string> bare = Row("9", "", "910.3", "1000.33");
            Same("quantity keeps the sum", PuInv.FeeEdit(bare, Map("ipbvquantity", 2), 2m, 1), "sum", 1000.33m, 9m);
            Same("new rate keeps the net amount", PuInv.FeeEdit(bare, Map("itaxrate", 6), 0m, 1), "money", 910.3m, 6m);
            Bad("lines.ipbvquantity", delegate { PuInv.FeeEdit(bare, Map("ioricost", 100), 0m, 1); });
            Bad("lines.ipbvquantity", delegate { PuInv.FeeEdit(bare, Map("ioritaxcost", 100), 0m, -1); });
            Same("new price with a quantity", PuInv.FeeEdit(bare, Map("ioricost", 100, "ipbvquantity", 2), 2m, 1), "net", 100m, 9m);
            Same("new sum without a quantity", PuInv.FeeEdit(bare, Map("iorisum", 50), 0m, 1), "sum", 50m, 9m);
        }

        static void Same(string name, PuInv.FeeAsk ask, string mode, decimal value, decimal rate)
        {
            Expect(name, ask.Mode == mode && ask.Value == value && ask.Rate == rate);
        }

        static Dictionary<string, string> Row(string rate, string price, string money, string sum)
        {
            Dictionary<string, string> row = new Dictionary<string, string>();
            row["itaxrate"] = rate;
            row["ioricost"] = price;
            row["iorimoney"] = money;
            row["iorisum"] = sum;
            return row;
        }

        static PuInv.FeeAsk Ask(string mode, decimal qty, decimal value, decimal rate, bool inside)
        {
            PuInv.FeeAsk ask = new PuInv.FeeAsk();
            ask.Mode = mode;
            ask.Qty = qty;
            ask.Value = value;
            ask.Rate = rate;
            ask.Inside = inside;
            return ask;
        }

        // want：无税单价 含税单价 无税金额 税额 价税合计 iCost；空单价写 -。
        static void Amounts(string name, PuInv.FeeAsk ask, string want)
        {
            Dictionary<string, string> amt = PuInv.FeeAmounts(ask, new CurrencyCalc(1m, 6));
            string[] keys = new string[] { "ioricost", "ioritaxcost", "iorimoney", "ioritaxprice", "iorisum", "iunitcost" };
            string[] got = Array.ConvertAll(keys, delegate(string key) { return amt[key].Length == 0 ? "-" : amt[key]; });
            Expect(name + " " + string.Join(" ", got), string.Join(" ", got) == want);
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Bad(string field, Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(field + " " + ex.Field, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("应拒绝：" + field);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}

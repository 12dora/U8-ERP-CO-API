using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的账套缺省值部分：币种折算与取整（CurrencyCalc）、税率与单价位数解析（AccDefaults）、
    // 采购金额公式、模板候选次序（MetaFieldsVt）和采购结账标志。只测纯函数，不连库。
    internal static class CurrencyCalcSelfTest
    {
        public static void Run()
        {
            CheckMode();
            CheckConvert();
            CheckDefaults();
            CheckOrderLine();
            CheckInLine();
            CheckPriceDigits();
            CheckTemplates();
        }

        // 只有按除法折算的外币拒绝；本位币、折算方式为空、档案里没有的币种照乘。
        static void CheckMode()
        {
            CurrencyCalc.CheckMode("外币A", Row("home", "0", "bcal", "1"));
            CurrencyCalc.CheckMode("外币A", Row("home", "0", "bcal", ""));
            CurrencyCalc.CheckMode("外币A", null);
            CurrencyCalc.CheckMode("本位币", Row("home", "-1", "bcal", "0"));
            CurrencyCalc.RequireMultiply(null, " ");
            string said = "";
            try
            {
                CurrencyCalc.CheckMode("外币A", Row("home", "0", "bcal", "0"));
            }
            catch (BridgeException ex)
            {
                said = ex.Status + " " + ex.Code + " " + ex.Message;
            }
            Expect("mode divide", said == "409 state_mismatch 币种 外币A 按除法折算，接口不支持");
        }

        static void CheckConvert()
        {
            CurrencyCalc fx = new CurrencyCalc(7.3071m, 6);
            Expect("home", fx.HomeMoney(10.05m) == 73.44m && fx.HomePrice(1m) == 7.3071m);
            CurrencyCalc four = new CurrencyCalc(20m, 4);
            Expect("foreign", four.ToForeign(50m) == 2.5m);
            Expect("price", four.HomePrice(1.234567m) == 24.6913m && four.PriceText(0.5m) == "0.5");
            Expect("away from zero", CurrencyCalc.Money(1.005m) == 1.01m && CurrencyCalc.Money(-1.005m) == -1.01m);
            Refused("rate zero", delegate { new CurrencyCalc(0m, 6); });
        }

        static void CheckDefaults()
        {
            Expect("tax first", AccDefaults.TaxRateOf("6", "9") == "6");
            Expect("tax second", AccDefaults.TaxRateOf("", "9") == "9" && AccDefaults.TaxRateOf("x", "9.0") == "9");
            Expect("tax zero", AccDefaults.TaxRateOf("0", "9") == "0");
            Expect("tax fallback", AccDefaults.TaxRateOf(null, "-1") == "13" && AccDefaults.TaxRateOf("1000", null) == "13");
            Expect("price digits", AccDefaults.PriceDigitsOf(4) == 4 && AccDefaults.PriceDigitsOf(0) == 0);
            Expect("price digits fallback", AccDefaults.PriceDigitsOf(-1) == 6 && AccDefaults.PriceDigitsOf(11) == 6);
            Expect("home match", PuSettleManGate.IsHome("", "USD") && PuSettleManGate.IsHome(" USD ", "USD")
                && !PuSettleManGate.IsHome("人民币", "USD"));
            Expect("settle cap", PuSettleReq.CapOf(0) == PuSettleReq.LinesMax && PuSettleReq.CapOf(1200) == 1200
                && PuSettleReq.CapOf(5000) == LineCap.Max);
        }

        // 采购订单行：含税单价 11.3、税率 13、数量 10。
        static void CheckOrderLine()
        {
            Dictionary<string, string> line = Order();
            PuCalc.Apply(line, new CurrencyCalc(7m, 6));
            Expect("order direct", line["isum"] == "113" && line["imoney"] == "100" && line["itax"] == "13"
                && line["inatmoney"] == "700" && line["inatsum"] == "791" && line["inatunitprice"] == "70");
        }

        static Dictionary<string, string> Order()
        {
            Dictionary<string, string> line = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            line["iquantity"] = "10";
            line["ipertaxrate"] = "13";
            line["itaxprice"] = "11.3";
            line["btaxcost"] = "1";
            return line;
        }

        // 采购入库、到货、发票共用的行公式；单价位数按账套。
        static void CheckInLine()
        {
            Dictionary<string, object> src = Row("bTaxCost", "0", "iPerTaxRate", "13", "iUnitPrice", "10", "iTaxPrice", "");
            Dictionary<string, string> amt = StockGen.PoAmounts(src, 3m, new CurrencyCalc(7m, 6));
            Expect("in direct", amt["iorimoney"] == "30.00" && amt["iorisum"] == "33.90" && amt["iprice"] == "210.00"
                && amt["isum"] == "237.30" && amt["itaxprice"] == "27.30" && amt["iunitcost"] == "70");
            Dictionary<string, object> raw = Row("iunitcost", "2");
            Dictionary<string, object> priced = PuPriceOverride.Apply(src, raw, new CurrencyCalc(4m, 6), true);
            Expect("in local cost", CoRows.Col(priced, "iUnitPrice") == "0.5" && CoRows.Col(priced, "_localUnitCost") == "2");
        }

        // 口径单价先取到账套位数再算金额；按 6 位的账套，来源单价第 6 位以后仍参与算金额（采购订单例外，单价先取 6 位）。
        static void CheckPriceDigits()
        {
            Dictionary<string, object> src = Row("bTaxCost", "0", "iPerTaxRate", "0", "iUnitPrice", "1.234", "iTaxPrice", "1.234");
            Dictionary<string, string> amt = StockGen.PoAmounts(src, 100m, new CurrencyCalc(1m, 2));
            Expect("digits 2", amt["ioricost"] == "1.23" && amt["iunitcost"] == "1.23" && amt["iprice"] == "123.00");
            src["bTaxCost"] = "1";
            amt = StockGen.PoAmounts(src, 100m, new CurrencyCalc(1m, 2));
            Expect("digits 2 tax", amt["ioritaxcost"] == "1.23" && amt["isum"] == "123.00");
            src["iTaxPrice"] = "1.2345678";
            amt = StockGen.PoAmounts(src, 1000000m, new CurrencyCalc(1m, 6));
            Expect("digits 6", amt["ioritaxcost"] == "1.234568" && amt["isum"] == "1234567.80");
            PriceLine line = new CurrencyCalc(1m, 2).FromPrice(3m, 1m, true, 0.13m);
            Expect("digits unit", line.Unit == 0.88m && line.Net == 2.65m && line.Tax == 0.35m && line.Sum == 3m);
            Dictionary<string, object> raw = Row("iunitcost", "1.23456789");
            Dictionary<string, object> priced = PuPriceOverride.Apply(src, raw, new CurrencyCalc(1m, 8), true);
            Expect("local cost 8", CoRows.Col(priced, "iUnitPrice") == "1.23456789" && CoRows.Col(priced, "_localUnitCost") == "1.23456789");
            priced = PuPriceOverride.Apply(src, raw, new CurrencyCalc(1m, 2), true);
            Expect("local cost 2", CoRows.Col(priced, "iUnitPrice") == "1.23" && CoRows.Col(priced, "_localUnitCost") == "1.23");
        }

        static void CheckTemplates()
        {
            string[] card = MetaFieldsVt.Plan(Kinds.Find("purchase_in"));
            Order("vt card first", MetaFieldsVt.Order(card, 0, 9001), 9001, 27);
            Order("vt factory", MetaFieldsVt.Order(card, 0, 0), 27, 0);
            Order("vt same", MetaFieldsVt.Order(card, 0, 27), 27, 0);
            string[] qm = MetaFieldsVt.Plan(Kinds.Find("qm_incoming_check"));
            Order("vt fixed first", MetaFieldsVt.Order(qm, 0, 9001), 353, 9001);
            string[] po = MetaFieldsVt.Plan(Kinds.Find("purchase_order"));
            Order("vt user first", MetaFieldsVt.Order(po, 9002, 9001), 9002, 9001);
        }

        static void Order(string name, List<KeyValuePair<int, string>> list, int first, int second)
        {
            Expect(name, list.Count == (second > 0 ? 2 : 1) && list[0].Key == first && (second == 0 || list[1].Key == second));
        }

        static Dictionary<string, object> Row(params string[] pairs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static void Refused(string name, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("CurrencyCalcSelfTest 失败: " + name);
            }
        }
    }
}

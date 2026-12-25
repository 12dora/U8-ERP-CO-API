using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的采购入库行税价部分（不连库）：本币、外币、红字的单价和金额，修改时沿用的口径。
    internal static class StockDomPurInSelfTest
    {
        static readonly CurrencyCalc Home = new CurrencyCalc(1m, 6);
        static readonly CurrencyCalc Seven = new CurrencyCalc(7m, 6);

        public static void Run()
        {
            CheckHome();
            CheckForeign();
            CheckMoney();
            CheckRed();
            CheckNothing();
            CheckRedAdd();
        }

        // 红字新增行：只有参照采购退货单的可以，不按来料检验拒绝；行已关闭的都拒绝。剩余数量不在这里查。
        static void CheckRedAdd()
        {
            Expect("red add rules", StockEditSrc.CanAdd("purchase_in", StockEditSrc.RedArrival) && !StockEditSrc.CanAdd("purchase_in", "采购订单/红字"));
            Dictionary<string, object> src = new Dictionary<string, object>();
            src["PropCheck"] = "1";
            Expect("red inspected", !Refused(src, true));
            Expect("blue inspected", Refused(src, false));
            src["PropCheck"] = "0";
            Expect("blue free", !Refused(src, false));
            src["LineCloser"] = "u1";
            Expect("closed", Refused(src, false) && Refused(src, true));
        }

        static bool Refused(Dictionary<string, object> src, bool red)
        {
            try
            {
                StockEditSrc.RequireArrLine(src, red);
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409;
            }
        }

        static void CheckHome()
        {
            Dictionary<string, string> row = Row("iQuantity", "3", "iTaxRate", "13", "bTaxCost", "1", "iOriTaxCost", "11.3", "iUnitCost", "9.99");
            Want("kept tax price", Amounts(row, Row(), Home), "iOriCost", "10", "ioriSum", "33.90", "iOriMoney", "30.00", "iUnitCost", "10",
                "iPrice", "30.00", "iTaxPrice", "3.90", "iSum", "33.90", "bTaxCost", "1");
            row["bTaxCost"] = "0";
            row["iOriCost"] = "8";
            Want("home currency keeps the unit cost", Amounts(row, Row(), Home), "iOriCost", "9.99", "iUnitCost", "9.99", "iPrice", "29.97");
        }

        static void CheckForeign()
        {
            Dictionary<string, string> row = Row("iQuantity", "3", "iTaxRate", "0", "bTaxCost", "0", "iOriCost", "1.234567", "iUnitCost", "8.64");
            Want("kept foreign price", Amounts(row, Row(), Seven), "iOriCost", "1.234567", "iOriMoney", "3.70", "iUnitCost", "8.641969",
                "iPrice", "25.90", "iSum", "25.90");
            row["iOriCost"] = "";
            Want("only the home unit cost", Amounts(row, Row(), Seven), "iUnitCost", "8.64", "iOriCost", "1.234286");
            Dictionary<string, string> kept = Row("iQuantity", "2", "iTaxRate", "0", "bTaxCost", "0", "iOriCost", "0.142857", "iUnitCost", "1");
            Want("rounded foreign price keeps the home unit cost", Amounts(kept, Row(), Seven), "iOriCost", "0.142857", "iUnitCost", "1");
            Want("foreign price given", Amounts(kept, Row("ioricost", "0.142857"), Seven), "iUnitCost", "0.999999");
            kept["iOriCost"] = "0.14";
            Want("two decimals", Amounts(kept, Row(), new CurrencyCalc(7m, 2)), "iOriCost", "0.14", "iUnitCost", "1");
            row["iUnitCost"] = "14";
            Want("home unit cost given", Amounts(row, Row("iunitcost", "14"), Seven), "iOriCost", "2", "iUnitCost", "14", "iOriMoney", "6.00",
                "iPrice", "42.00");
            row["iOriTaxCost"] = "5";
            row["iTaxRate"] = "13";
            Want("tax price given", Amounts(row, Row("ioritaxcost", "5"), Seven), "ioriSum", "15.00", "iOriMoney", "13.27", "iSum", "105.00",
                "iPrice", "92.89", "iTaxPrice", "12.11", "bTaxCost", "0");
        }

        static void CheckMoney()
        {
            Dictionary<string, string> row = Row("iQuantity", "3", "iTaxRate", "13", "iPrice", "100");
            Want("money given", Amounts(row, Row("iprice", "100"), Home), "iUnitCost", "33.333333", "iOriMoney", "100.00", "iPrice", "100.00",
                "iSum", "113.00");
            Want("home money given", Amounts(row, Row("iprice", "100"), Seven), "iPrice", "100.00", "iSum", "113.00", "iUnitCost", "33.333333",
                "iOriMoney", "14.29", "iOriCost", "4.761905");
        }

        static void CheckRed()
        {
            Dictionary<string, string> row = Row("iQuantity", "-2", "iTaxRate", "13", "bTaxCost", "0", "iUnitCost", "10", "iPrice", "50");
            Want("red kept price", Amounts(row, Row(), Home), "iOriCost", "10", "iPrice", "-20.00", "iSum", "-22.60", "iTaxPrice", "-2.60");
            Want("red money given", Amounts(row, Row("iprice", "50"), Home), "iUnitCost", "25", "iPrice", "-50.00", "iSum", "-56.50");
        }

        static void CheckNothing()
        {
            Expect("no price", Amounts(Row("iQuantity", "3", "iTaxRate", "13"), Row(), Home) == null);
            Expect("no quantity", Amounts(Row("iUnitCost", "3", "iTaxRate", "13"), Row(), Home) == null);
        }

        static Dictionary<string, string> Amounts(Dictionary<string, string> row, Dictionary<string, string> sent, CurrencyCalc fx)
        {
            Dictionary<string, object> fields = new Dictionary<string, object>();
            foreach (KeyValuePair<string, string> kv in sent)
            {
                fields[kv.Key] = kv.Value;
            }
            Func<string, string> get = delegate(string name)
            {
                string value;
                return row.TryGetValue(name, out value) ? value : "";
            };
            return StockDom.PurAmounts(get, fields, true, fx);
        }

        static Dictionary<string, string> Row(params string[] pairs)
        {
            Dictionary<string, string> row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Length; i += 2)
            {
                row[pairs[i]] = pairs[i + 1];
            }
            return row;
        }

        static void Want(string name, Dictionary<string, string> got, params string[] pairs)
        {
            for (int i = 0; i < pairs.Length; i += 2)
            {
                Expect(name + " " + pairs[i] + "=" + (got == null ? "null" : got[pairs[i]]), got != null && got[pairs[i]] == pairs[i + 1]);
            }
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("purchase_in amounts " + name);
            }
        }
    }
}

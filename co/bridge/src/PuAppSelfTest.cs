using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的请购单部分：行币种与汇率、本币金额、销售订单行跟踪。不连库。
    internal static class PuAppSelfTest
    {
        const string Home = "人民币";

        public static void Run()
        {
            Rates();
            Money();
            Fields();
            Links();
        }

        static void Rates()
        {
            Dictionary<string, string> put = PuAppCalc.Rate(Home, Map(), Map());
            Expect("default", put["cexch_name"] == Home && put["iexchrate"] == "1");
            put = PuAppCalc.Rate(Home, Map(), Map("cexch_name", "美元", "iexchrate", "7.2"));
            Expect("given", put["cexch_name"] == "美元" && put["iexchrate"] == "7.2");
            Dictionary<string, string> row = Map("cexch_name", "美元", "iexchrate", "7.100000");
            put = PuAppCalc.Rate(Home, row, Map("fquantity", "2"));
            Expect("kept", put["cexch_name"] == "美元" && PuInv.Num(put["iexchrate"]) == 7.1m);
            put = PuAppCalc.Rate(Home, row, Map("cexch_name", Home));
            Expect("to home", put["cexch_name"] == Home && put["iexchrate"] == "1");
            Refused("no rate", "lines.iexchrate", delegate { PuAppCalc.Rate(Home, Map(), Map("cexch_name", "美元")); });
            Refused("other currency", "lines.iexchrate", delegate { PuAppCalc.Rate(Home, row, Map("cexch_name", "欧元")); });
            Refused("home rate", "lines.iexchrate", delegate { PuAppCalc.Rate(Home, Map(), Map("iexchrate", "2")); });
            put = PuAppCalc.Rate("USD", Map(), Map("cexch_name", "usd"));
            Expect("home case", put["cexch_name"] == "USD" && put["iexchrate"] == "1");
            Refused("home case rate", "lines.iexchrate",
                delegate { PuAppCalc.Rate("USD", Map(), Map("cexch_name", "usd", "iexchrate", "7")); });
        }

        static void Money()
        {
            Dictionary<string, string> put = PuAppCalc.Amounts(new CurrencyCalc(7.2m, 6), 10m, 11.3m, true, 0.13m);
            Expect("original", put["ioritaxcost"] == "11.3" && put["iorisum"] == "113" && put["iorimoney"] == "100"
                && put["ioritaxprice"] == "13" && put["ioricost"] == "10");
            Expect("home", put["ftaxprice"] == "81.36" && put["fmoney"] == "813.6" && put["imoney"] == "720"
                && put["itaxprice"] == "93.6" && put["funitprice"] == "72");
            Reconciled();
        }

        // 本币税额取价税合计与无税金额之差，不单独折算（0.01 × 7.1 会得 0.07）。
        static void Reconciled()
        {
            Dictionary<string, string> put = PuAppCalc.Amounts(new CurrencyCalc(7.1m, 6), 1m, 0.04m, false, 0.13m);
            Expect("home reconciled", put["imoney"] == "0.28" && put["itaxprice"] == "0.08" && put["fmoney"] == "0.36");
        }

        static void Fields()
        {
            PuAppFields.CreateLines(new object[] { Line("cexch_name", "美元", "iexchrate", 7.2m, "sodid", 801) });
            Refused("rate zero", "lines.0.iexchrate", delegate { PuAppFields.CreateLines(new object[] { Line("iexchrate", 0) }); });
            Refused("blank currency", "lines.0.cexch_name", delegate { PuAppFields.CreateLines(new object[] { Line("cexch_name", "") }); });
            Refused("type alone", "lines.0.sodid", delegate { PuAppFields.CreateLines(new object[] { Line("sotype", 1) }); });
            PuAppFields.CreateLines(new object[] { Line("sotype", 5, "sodid", "SO-0001") });
            Refused("other type", "lines.0.sotype", delegate { PuAppFields.CreateLines(new object[] { Line("sotype", 6, "sodid", 801) }); });
            Refused("long order", "lines.0.sodid",
                delegate { PuAppFields.CreateLines(new object[] { Line("sotype", 5, "sodid", new string('1', 31)) }); });
            Refused("not a line", "lines.0.sodid", delegate { PuAppFields.CreateLines(new object[] { Line("sodid", "SO1") }); });
            Refused("derived", "lines.0.csocode", delegate { PuAppFields.CreateLines(new object[] { Line("csocode", "0000000001") }); });
            Refused("bool line id", "lines.0.sodid", delegate { PuAppFields.CreateLines(new object[] { Line("sodid", true) }); });
            Refused("bool rate", "lines.0.iexchrate",
                delegate { PuAppFields.CreateLines(new object[] { Line("cexch_name", "美元", "iexchrate", true) }); });
            Refused("bool type", "lines.0.sotype",
                delegate { PuAppFields.CreateLines(new object[] { Line("sotype", true, "sodid", 801) }); });
        }

        static void Links()
        {
            Dictionary<string, object> order = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            order["code"] = "0000000001";
            order["verifier"] = "张三";
            order["rowno"] = "2";
            Dictionary<string, string> line = Map("sodid", "801");
            PuAppLink.Stamp(line, order);
            Expect("link", line["sotype"] == "1" && line["sodid"] == "801" && line["csocode"] == "0000000001"
                && line["irowno"] == "2" && PuAppLink.Cleared(line).Count == 0);
            line = Map("sodid", "");
            PuAppLink.Stamp(line, null);
            Expect("clear", line["sotype"] == "0" && PuAppLink.Cleared(line).Count == 3);
            Refused("missing", "lines.sodid", delegate { PuAppLink.Stamp(Map("sodid", "801"), null); });
            Held(order);
            ByOrderNo(order);
            LockOrder();
            order["verifier"] = "";
            Refused("unverified", null, delegate { PuAppLink.Stamp(Map("sodid", "801"), order); });
        }

        // 加锁顺序与请求里各行的顺序无关：先订单、后订单行，各按主键从小到大，不重复。
        static void LockOrder()
        {
            Func<int, int> orderOf = delegate(int id) { return id == 804 ? 0 : id == 803 ? 11 : 12; };
            List<Dictionary<string, string>> one = new List<Dictionary<string, string>> { Map("sodid", "803"), Map("sodid", "801"),
                null, Map("sodid", ""), Map("cmemo", "x"), Map("sodid", "802"), Map("sodid", "804"), Map("sodid", "803") };
            List<Dictionary<string, string>> other = new List<Dictionary<string, string>>(one);
            other.Reverse();
            Func<string, int> orderNo = delegate(string code) { return 13; };
            string plan = string.Join(",", PuAppLink.LockOf(one, orderOf, orderNo).Plan().ToArray());
            Expect("lock order", plan == "0:11,0:12,1:801,1:802,1:803,1:804");
            Expect("lock reversed", plan == string.Join(",", PuAppLink.LockOf(other, orderOf, orderNo).Plan().ToArray()));
            List<Dictionary<string, string>> whole = new List<Dictionary<string, string>> { Map("sodid", "0000000001", "sotype", "5") };
            Expect("lock by order no", string.Join(",", PuAppLink.LockOf(whole, orderOf, orderNo).Plan().ToArray()) == "0:13");
        }

        // 按订单号跟踪：sodid 和订单号都是订单号，没有行号。
        static void ByOrderNo(Dictionary<string, object> order)
        {
            Dictionary<string, object> head = new Dictionary<string, object>(order, StringComparer.OrdinalIgnoreCase);
            head["rowno"] = "";
            Dictionary<string, string> line = Map("sodid", "0000000001", "sotype", "5");
            PuAppLink.Stamp(line, head);
            Expect("order link", line["sotype"] == "5" && line["sodid"] == "0000000001" && line["csocode"] == "0000000001"
                && line["irowno"].Length == 0);
            PuAppLink.Unchanged(line, head);
            Refused("order gone", "lines.sodid", delegate { PuAppLink.Unchanged(line, null); });
        }

        // 保存事务内的重查：订单行与解析时一致才放行。
        static void Held(Dictionary<string, object> order)
        {
            Dictionary<string, string> line = Map("sodid", "801");
            PuAppLink.Stamp(line, order);
            PuAppLink.Unchanged(line, order);
            Refused("gone", "lines.sodid", delegate { PuAppLink.Unchanged(line, null); });
            order["rowno"] = "3";
            Refused("moved", null, delegate { PuAppLink.Unchanged(line, order); });
            order["rowno"] = "2";
            order["verifier"] = "";
            Refused("reopened", null, delegate { PuAppLink.Unchanged(line, order); });
            order["verifier"] = "张三";
        }

        static Dictionary<string, object> Line(params object[] pairs)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["cinvcode"] = "I0001";
            line["fquantity"] = 1;
            for (int i = 0; i < pairs.Length; i += 2)
            {
                line[(string)pairs[i]] = pairs[i + 1];
            }
            return line;
        }

        static Dictionary<string, string> Map(params string[] pairs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Refused(string name, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, field == null || ex.Field == field);
                return;
            }
            Expect(name, false);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("请购单自检失败：" + name);
            }
        }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的到货单、采购退货单、到货拒收单新行辅计量（PuSrcUnit）与自由项（PuSrcFree）部分。不连库、不建 COM。
    internal static class PuSrcUnitSelfTest
    {
        public static void Run()
        {
            Fixed();
            Floating();
            NoUnit();
            Items();
            Frees();
        }

        static void Fixed()
        {
            Is("fixed rate", PuSrcUnit.OfSource(Row("1", "0102", "4", "10", "2.5"), 2m, null), "0102", 4m, 0.5m);
            Is("fixed from qty", PuSrcUnit.OfSource(Row("1", "0102", "", "10", "2.5"), 2m, null), "0102", 4m, 0.5m);
            Is("fixed thirds", PuSrcUnit.OfSource(Row("1", "0102", "3", "10", ""), 1m, null), "0102", 3m, 0.333333m);
        }

        // 浮动换算：缺省按来源行件数折算；给了件数时换算率 = 数量 ÷ 件数；整行参照时件数与来源行相同。
        static void Floating()
        {
            Dictionary<string, object> src = Row("2", "0102", "9", "10", "4");
            Is("float part", PuSrcUnit.OfSource(src, 5m, null), "0102", 2.5m, 2m);
            Is("float whole", PuSrcUnit.OfSource(Row("2", "0102", "", "10", "3"), 10m, null), "0102", 3.333333m, 3m);
            Is("float own", PuSrcUnit.OfSource(src, 5m, Map("iNum", 1.25m)), "0102", 4m, 1.25m);
            Is("float own only", PuSrcUnit.OfSource(Row("2", "0102", "", "10", ""), 5m, Map("inum", "2")), "0102", 2.5m, 2m);
            Is("float no num", PuSrcUnit.OfSource(Row("2", "0102", "", "10", ""), 5m, null), "", 0m, 0m);
        }

        static void NoUnit()
        {
            Is("plain", PuSrcUnit.OfSource(Row("0", "", "", "10", ""), 5m, null), "", 0m, 0m);
            Is("plain ignores unit", PuSrcUnit.OfSource(Row("0", "0102", "4", "10", "2"), 5m, null), "", 0m, 0m);
            Field("plain num", delegate { PuSrcUnit.OfSource(Row("0", "", "", "10", ""), 5m, Map("inum", 1)); });
            Field("negative num", delegate { PuSrcUnit.CheckNum(Map("inum", -1)); });
            Field("text num", delegate { PuSrcUnit.CheckNum(Map("inum", "x")); });
            Field("seven decimals", delegate { PuSrcUnit.CheckNum(Map("inum", 0.0000001m)); });
            PuSrcUnit.CheckNum(Map("inum", ""));
            PuSrcUnit.CheckNum(null);
        }

        // 无来源：存货没有采购默认单位、调用方也没给单位时不写辅计量，不查库。
        static void Items()
        {
            Dictionary<string, object> item = Row("1", "", "", "", "");
            item["cInvCode"] = "I0001";
            Is("item without unit", PuSrcUnit.OfItem(null, item, 5m, Map("iquantity", 5)), "", 0m, 0m);
            VoucherKind kind = Kinds.Find("arrival");
            Expect("create keys", SrcLessReq.LineAllowed(kind, "cunitid") && SrcLessReq.LineAllowed(kind, "inum")
                && SrcLessReq.LineAllowed(kind, "cfree10") && !SrcLessReq.LineAllowed(kind, "cfree11"));
            Field("create num", delegate
            {
                SrcLessReq.Check(kind, Map("cVenCode", "S900001"), new object[] { Map("cInvCode", "I0001", "iQuantity", 1, "iNum", 0) });
            }, "lines.0.inum");
        }

        static void Frees()
        {
            string cols = PuSrcFree.Cols("s");
            Expect("free cols", cols.StartsWith(", s.cFree1 as cfree1, s.cFree2 as cfree2") && cols.EndsWith("s.cFree10 as cfree10"));
            Expect("free keys", PuSrcFree.Key("cfree1") && !PuSrcFree.Key("cfree0") && !PuSrcFree.Key("cfree"));
        }

        static Dictionary<string, object> Row(string group, string unit, string rate, string qty, string num)
        {
            return Map("GroupType", group, "cUnitID", unit, "ChangRate", rate, "SrcQty", qty, "SrcNum", num);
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

        static void Is(string name, PuSrcUnit got, string unit, decimal rate, decimal num)
        {
            Expect(name + " " + got.Unit + "|" + got.Rate + "|" + got.Num, got.Unit == unit && got.Rate == rate && got.Num == num);
        }

        static void Field(string name, Action act, string field = "lines.inum")
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " " + ex.Field + " " + ex.Message, ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("pu_src_unit " + name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("pu_src_unit " + name);
            }
        }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的采购发票、到货单生单部分：自定义项、表头规则、来源组合与一致性、无来源新增的字段。只测纯逻辑，不连库。
    internal static class PuInvSelfTest
    {
        delegate void Act();

        public static void Run()
        {
            CheckDefineKeys();
            CheckDefineValues();
            CheckDefinePick();
            CheckHeadRules();
            CheckPickHead();
            CheckSame();
            CheckInvoiceRequest();
            CheckArrivalRequest();
            CheckFree();
            CheckTable();
            CheckStarted();
        }

        static void CheckStarted()
        {
            PuInv.RequireStarted("2024-01-01");
            string[] blank = new string[] { null, "" };
            for (int i = 0; i < blank.Length; i++)
            {
                try
                {
                    PuInv.RequireStarted(blank[i]);
                    Expect("not started", false);
                }
                catch (BridgeException ex)
                {
                    Expect("not started", ex.Status == 409 && ex.Message.Contains("未启用采购管理"));
                }
            }
        }

        static void CheckDefineKeys()
        {
            Expect("head keys", GenDefines.HeadKey("cdefine1") && GenDefines.HeadKey("cdefine16"));
            Expect("head key range", !GenDefines.HeadKey("cdefine17") && !GenDefines.HeadKey("cdefine0") && !GenDefines.HeadKey("cdefine01"));
            Expect("line keys", GenDefines.LineKey("cdefine22") && GenDefines.LineKey("cdefine37"));
            Expect("line key range", !GenDefines.LineKey("cdefine21") && !GenDefines.LineKey("cdefine38"));
            string cols = GenDefines.HeadCols("m");
            Expect("head cols", cols.StartsWith(", m.cDefine1 as cdefine1", StringComparison.Ordinal) && !cols.Contains("cdefine22"));
        }

        static void CheckDefineValues()
        {
            GenDefines.Check(Map("cDefine4", "2026-01-31", "cDefine5", 3, "cDefine7", "1.5", "cDefine1", "文本A", "cDefine6", ""), "head");
            Bad("head.cDefine4", delegate { GenDefines.Check(Map("cDefine4", "2026-02-30"), "head"); });
            Bad("head.cDefine5", delegate { GenDefines.Check(Map("cDefine5", 1.5m), "head"); });
            Bad("head.cDefine15", delegate { GenDefines.Check(Map("cDefine15", "3000000000"), "head"); });
            Bad("lines.cDefine26", delegate { GenDefines.Check(Map("cDefine26", "x"), "lines"); });
        }

        // 请求优先，空串即留空；没给的取来源。
        static void CheckDefinePick()
        {
            Dictionary<string, string> got = GenDefines.Pick(Map("cDefine1", "文本A", "cDefine2", ""),
                Map("cdefine1", "文本B", "cdefine2", "文本B", "cdefine3", "文本C", "cdefine22", "文本D"), 1, 16);
            Expect("pick", got.Count == 2 && got["cdefine1"] == "文本A" && got["cdefine3"] == "文本C");
        }

        static void CheckHeadRules()
        {
            Bad("head.cdepcode", delegate { PuGenHead.Check(Map("cDepCode", 1), "itaxrate", "iexchrate"); });
            Bad("head.cptcode", delegate { PuGenHead.Check(Map("cPTCode", "001"), "itaxrate", "iexchrate"); });
            Bad("head.itaxrate", delegate { PuGenHead.Check(Map("iTaxRate", -1), "itaxrate", "iexchrate"); });
            Bad("head.iexchrate", delegate { PuGenHead.Check(Map("iExchRate", 0), "itaxrate", "iexchrate"); });
            Expect("exch from source", PuGenHead.Exch(null, "cexchrate", false, 7.1m) == 7.1m);
            Expect("exch from request", PuGenHead.Exch(Map("cExchRate", 7.2m), "cexchrate", false, 7.1m) == 7.2m);
            Expect("home exch", PuGenHead.Exch(Map("cExchRate", 1), "cexchrate", true, 1m) == 1m);
            Bad("head.cexchrate", delegate { PuGenHead.Exch(Map("cExchRate", 2), "cexchrate", true, 1m); });
            Dictionary<string, object> own = Map("itaxrate", 9);
            Expect("own rate kept", object.ReferenceEquals(PuGenHead.WithRate(own, "6"), own));
            Dictionary<string, object> plain = Map("quantity", 1);
            Expect("head rate", MfgReq.Text(PuGenHead.WithRate(plain, "6"), "itaxrate") == "6" && !plain.ContainsKey("itaxrate"));
            Expect("pick empty", PuGenHead.Pick(Map("cMemo", ""), "cmemo", "文本A").Length == 0);
            Expect("pick source", PuGenHead.Pick(null, "cmemo", "文本A") == "文本A");
        }

        // 红蓝来源的组合：蓝字在前在后都取第一张蓝字；红字并入蓝字须为负数。
        static void CheckPickHead()
        {
            object red = new object();
            object blue = new object();
            Expect("tax rate from the head source", PuInv.HeadRow(blue, new List<object>(new object[] { red, blue, blue })) == 1
                && PuInv.HeadRow(blue, new List<object>(new object[] { red })) == 0);
            Head("all blue", new bool[] { false, false }, new bool[] { false, false }, 0, -1);
            Head("all red", new bool[] { true, true }, new bool[] { false, false }, 0, -1);
            Head("red beside blue", new bool[] { true, false }, new bool[] { true, false }, 1, -1);
            Head("positive red beside blue", new bool[] { false, true }, new bool[] { false, false }, 0, 1);
            Head("negative blue", new bool[] { false }, new bool[] { true }, 0, 0);
            Head("negative red alone", new bool[] { true }, new bool[] { true }, 0, 0);
        }

        static void Head(string name, bool[] red, bool[] negative, int first, int wrong)
        {
            int got;
            int at = PuInv.PickHead(red, negative, out got);
            Expect(name, at == first && got == wrong);
        }

        static void CheckSame()
        {
            Dictionary<string, object> first = Source("V1", "普通采购", "美元", "7.1");
            PuInv.RequireSame(first, Source("v1", "普通采购", "美元", "7.10"), "sources.1.id", PuGenSame.FirstSource);
            Differs(first, Source("V2", "普通采购", "美元", "7.1"), "供应商");
            Differs(first, Source("V1", "受托代销", "美元", "7.1"), "业务类型");
            Differs(first, Source("V1", "普通采购", "人民币", "7.1"), "币种");
            Differs(first, Source("V1", "普通采购", "美元", "7.2"), "汇率");
        }

        static Dictionary<string, object> Source(string ven, string bus, string currency, string rate)
        {
            return Map("cVenCode", ven, "cBusType", bus, "cExch_Name", currency, "ExchRate", rate);
        }

        static void Differs(Dictionary<string, object> first, Dictionary<string, object> next, string what)
        {
            BridgeException ex = Thrown(delegate { PuInv.RequireSame(first, next, "sources.1.id", PuGenSame.FirstSource); });
            Expect("differs " + what, ex != null && ex.Status == 409 && ex.Field == "sources.1.id" && ex.Message.Contains(what));
        }

        static void CheckInvoiceRequest()
        {
            Dictionary<string, object> head = Map("cPBVCode", "X1", "cDefine1", "文本A", "iPBVTaxRate", 13);
            PuInvReq.CheckGenerate(head, Sources(1, 1, 2, 1), true, false);
            Bad("sources.1.lines.0.source_line_id", delegate { PuInvReq.CheckGenerate(head, Sources(1, 1, 1, 1), true, false); });
            PuInvReq.CheckGenerate(Map("cPBVCode", "X1", "red", true), Sources(1, 1), false, true);
            Bad("head.red", delegate { PuInvReq.CheckGenerate(Map("cPBVCode", "X1", "red", true), Sources(1, 1), false, false); });
            Bad("head.ipbvtaxrate", delegate { PuInvReq.CheckGenerate(Map("cPBVCode", "X1", "cPBVBillType", "02", "iPBVTaxRate", 13), Sources(1, 1), false, false); });
            Bad("head.cpbvcode", delegate { PuInvReq.CheckGenerate(Map("cPBVMemo", "m"), Sources(1, 1), false, false); });
            Expect("negative quantity", PuInvReq.LineQty(Map("quantity", -2)) == -2m && PuInvReq.LineQty(Map("quantity", 2)) == 2m);
            Expect("line keys", PuInvReq.GenLineKey("cdefine22", false) && PuInvReq.GenLineKey("cbmemo", false)
                && !PuInvReq.GenLineKey("cwhcode", false) && PuInvReq.GenLineKey("cwhcode", true));
        }

        static void CheckArrivalRequest()
        {
            object[] lines = Sources(1, 1)[0].Lines;
            PuArr.CheckGenerate(Map("cPersonCode", "P01", "cDefine16", 1.5m, "iTaxRate", 6), lines);
            Bad("head.cPersonCode", delegate { PuArr.CheckPlainGenerate(null, Map("cPersonCode", "P01"), lines); });
            Bad("head.cDefine17", delegate { PuArr.CheckGenerate(Map("cDefine17", "x"), lines); });
        }

        static void CheckFree()
        {
            VoucherKind kind = Kinds.Find("purchase_invoice");
            Expect("free handled", SrcLessReq.Handles(kind) && kind.Creatable);
            Dictionary<string, object> head = Map("cVenCode", "V1", "cPBVCode", "X1", "red", true, "cDefine1", "文本A");
            SrcLessReq.Check(kind, head, new object[] { Map("cInvCode", "I1", "iPBVQuantity", 2, "iOriCost", 3, "cDefine22", "文本B") });
            Bad("lines.0.iQuantity", delegate { SrcLessReq.Check(kind, head, new object[] { Map("cInvCode", "I1", "iQuantity", 2) }); });
            Bad("lines.0.ipbvquantity", delegate { SrcLessReq.Check(kind, head, new object[] { Map("cInvCode", "I1", "iPBVQuantity", -2) }); });
            Bad("head.cvencode", delegate { SrcLessReq.Check(kind, Map("cPBVCode", "X1"), new object[] { Map("cInvCode", "I1", "iPBVQuantity", 2) }); });
            PuInv.RequireFreeRow(Map("Neg", "0", "RdsId", "0", "PoLine", "0", "Qty", "2"), false);
            PuInv.RequireFreeRow(Map("Neg", "1", "RdsId", "0", "PoLine", "0", "Qty", "-2"), true);
            Rejected("free red flag", Map("Neg", "0", "RdsId", "0", "PoLine", "0", "Qty", "-2"), true);
            Rejected("free sign", Map("Neg", "0", "RdsId", "0", "PoLine", "0", "Qty", "-2"), false);
            Rejected("free source", Map("Neg", "0", "RdsId", "9", "PoLine", "0", "Qty", "2"), false);
        }

        static void Rejected(string name, Dictionary<string, object> row, bool red)
        {
            BridgeException ex = Thrown(delegate { PuInv.RequireFreeRow(row, red); });
            Expect(name, ex != null && ex.Status == 409 && ex.Code == "u8_rejected");
        }

        static void CheckTable()
        {
            GenSourceTarget target = GenSources.Find("purchase_invoice");
            Expect("declared", target != null && string.Join(",", target.Allowed(null)) == "purchase_in," + PuInvReq.PoSource);
            Expect("signed", target.Signed(null, "purchase_in") && !target.Signed(null, PuInvReq.PoSource));
            Expect("meta red only from order", Array.IndexOf(Writable("purchase_in"), "red") < 0
                && Array.IndexOf(Writable(PuInvReq.PoSource), "red") >= 0);
        }

        static string[] Writable(string source)
        {
            return (string[])((Dictionary<string, object>)MetaGenerate.Of("purchase_invoice", source)["head"])["exact"];
        }

        // 每对数是（来源行 id，数量），各成一张来源。
        static GenSource[] Sources(params int[] pairs)
        {
            GenSource[] sources = new GenSource[pairs.Length / 2];
            for (int i = 0; i < sources.Length; i++)
            {
                sources[i] = new GenSource();
                sources[i].Id = 801 + i;
                sources[i].Lines = new object[] { Map("source_line_id", pairs[2 * i], "quantity", pairs[2 * i + 1]) };
            }
            return sources;
        }

        static Dictionary<string, object> Map(params object[] pairs)
        {
            Dictionary<string, object> map = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[(string)pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static BridgeException Thrown(Act act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex;
            }
            return null;
        }

        static void Bad(string field, Act act)
        {
            BridgeException ex = Thrown(act);
            Expect("bad " + field + " got " + (ex == null ? "none" : ex.Status + " " + ex.Field), ex != null && ex.Status == 400 && ex.Field == field);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("puinv " + name);
            }
        }
    }
}

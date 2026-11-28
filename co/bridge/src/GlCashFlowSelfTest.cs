using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的现金流量录入部分（GlCashFlow）：请求校验、XML 拼装（沿用 U8 的 struct 与原有行的 key）、回读核对、
    // 组件参数、ComIface 的按值参数打包、路由与权限登记。不连库、不建 COM。由 GlPostSelfTest 调用。
    internal static class GlCashFlowSelfTest
    {
        // U8 现金流量 XML 的根元素名。
        const string R = "root";

        const string Struct = "<struct>\r\n<item name='key' type='string' isnull='false' default='' save='false' />\r\n"
            + "<item name='RowGuid' type='string' isnull='true' default='' save='true' />\r\n"
            + "<item name='iYear' type='num' isnull='false' default='' save='true' />\r\n"
            + "<item name='iPeriod' type='num' isnull='false' default='' save='true' />\r\n"
            + "<item name='iSignSeq' type='num' isnull='false' default='' save='true' />\r\n"
            + "<item name='csign' type='string' isnull='false' default='' save='true' />\r\n"
            + "<item name='iNo_id' type='num' isnull='false' default='' save='true' />\r\n"
            + "<item name='inid' type='num' isnull='true' default='' save='true' />\r\n"
            + "<item name='cCashItem' type='string' isnull='false' default=''  save='true' />\r\n"
            + "<item name='md' type='num' isnull='false' default='0' save='true' />\r\n"
            + "<item name='mc' type='num' isnull='false' default='0' save='true' />\r\n"
            + "<item name='ccode' type='string' isnull='false' default='' save='true' />\r\n"
            + "<item name='md_f' type='num' isnull='false' default='0' save='true' />\r\n"
            + "<item name='cdept_id' type='string' isnull='true' default='' save='true' />\r\n"
            + "<item name='cDefine1' type='string' isnull='true' default='' save='true' />\r\n"
            + "<item name='dbill_date' type='date' isnull='true' default='' save='true' />\r\n</struct>";

        public static void Run()
        {
            CheckParse();
            CheckXml();
            CheckConfirm();
            CheckArgs();
            CheckRegistered();
        }

        static Dictionary<string, object> Flow(string item, string side, object amount)
        {
            Dictionary<string, object> flow = new Dictionary<string, object>();
            flow["item"] = item;
            flow[side] = amount;
            return flow;
        }

        static Dictionary<string, object> Line(int entry, params object[] flows)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["entry"] = entry;
            line["cash_flow"] = flows;
            return line;
        }

        static Dictionary<string, object> Body(params object[] lines)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["period"] = 9;
            body["sign"] = "付";
            body["no"] = 12;
            body["lines"] = lines;
            return body;
        }

        static void CheckParse()
        {
            GlCfAsk ask = GlCashFlowReq.Parse(Body(Line(1, Flow("07", "debit", 600.0), Flow("07", "debit", 400))), 2026);
            Expect("parse", ask.Key.Year == 2026 && ask.Key.No == 12 && ask.Lines.Count == 1 && ask.Rows() == 2
                && ask.Lines[0].Flows[1].Debit == 400m && ask.Lines[0].Flows[1].Credit == 0);
            Expect("clear", GlCashFlowReq.Parse(Body(), 0).Rows() == 0);
            Expect("red", GlCashFlowReq.Parse(Body(Line(2, Flow("07", "credit", -5))), 0).Lines[0].Flows[0].Credit == -5m);
            Bad("lines missing", NoLines(), "lines");
            Bad("dup entry", Body(Line(1, Flow("07", "debit", 1)), Line(1, Flow("08", "debit", 1))), "lines.1.entry");
            Bad("no flows", Body(Line(1)), "lines.0.cash_flow");
            Bad("zero", Body(Line(1, Flow("07", "debit", 0))), "lines.0.cash_flow.0.debit");
            Bad("cents", Body(Line(1, Flow("07", "debit", 1.001))), "lines.0.cash_flow.0.debit");
            Dictionary<string, object> both = Flow("07", "debit", 1);
            both["credit"] = 1;
            Bad("both sides", Body(Line(1, both)), "lines.0.cash_flow.0.debit");
            Bad("no item", Body(Line(1, Flow("", "debit", 1))), "lines.0.cash_flow.0.item");
            Dictionary<string, object> extra = Line(1, Flow("07", "debit", 1));
            extra["account"] = "801";
            Bad("extra key", Body(extra), "lines.0.account");
            Bad("entry", Body(Line(0, Flow("07", "debit", 1))), "lines.0.entry");
        }

        static Dictionary<string, object> NoLines()
        {
            Dictionary<string, object> body = Body();
            body.Remove("lines");
            return body;
        }

        static GlCfVoucher Voucher()
        {
            GlCfVoucher v = new GlCfVoucher();
            v.Key = new GlKey();
            v.Key.Year = 2026;
            v.Key.Period = 9;
            v.Key.Sign = "付";
            v.Key.No = 12;
            v.Seq = 2;
            v.Date = "2026-09-05";
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["ccode"] = "801";
            line["ccode_name"] = "示例&费用";
            line["dept"] = "D901";
            v.Lines[1] = line;
            v.ItemNames["07"] = "示例项目";
            return v;
        }

        static GlCfSrc U8Src()
        {
            string u8 = "<" + R + " iperiod='9' isignseq='2' ino_id='12'>" + Struct + "\r\n<rows>\r\n<row key='K1' RowGuid='G1' iYear='2026'"
                + " iPeriod='9' iSignSeq='2' csign='付' iNo_id='12' inid='1' cCashItem='07' md='1000' mc='0' ccode='801'"
                + " md_f='0' cdept_id='D901' cDefine1='x' dbill_date='2026/9/5' />\r\n</rows></" + R + ">";
            GlCfSrc src = GlCashFlowXml.Parse(u8);
            Expect("src", src.Fields.Count == 16 && src.Rows.Count == 1);
            Expect("src struct", src.Struct.StartsWith("<struct>", StringComparison.Ordinal)
                && src.Struct.EndsWith("</struct>", StringComparison.Ordinal));
            return src;
        }

        static void CheckXml()
        {
            GlCfSrc src = U8Src();
            GlCfAsk ask = GlCashFlowReq.Parse(Body(Line(1, Flow("07", "debit", 600.0), Flow("07", "debit", 400))), 2026);
            string xml = GlCashFlowXml.Build(src, Voucher(), ask);
            Expect("struct kept", xml.Contains(Struct));
            Expect("root", xml.StartsWith("<" + R + " iperiod='9' isignseq='2' ino_id='12'>", StringComparison.Ordinal));
            GlCfSrc back = GlCashFlowXml.Parse(xml);
            Expect("rows", back.Rows.Count == 2);
            CheckReused(back.Rows[0]);
            CheckNew(back.Rows[1]);
            Expect("escape", GlCashFlowXml.Esc("a&<'\"") == "a&amp;&lt;&apos;&quot;");
            string empty = GlCashFlowXml.Build(src, Voucher(), GlCashFlowReq.Parse(Body(), 2026));
            Expect("clear rows", GlCashFlowXml.Parse(empty).Rows.Count == 0);
            Rejected("no struct", "<" + R + " iperiod='9'><rows></rows></" + R + ">");
            Rejected("bad xml", "<" + R + "><struct></struct><rows>");
        }

        // 原来就有的（分录 1、项目 07）：沿用 key、RowGuid、自定义项，金额换成请求的。
        static void CheckReused(Dictionary<string, string> one)
        {
            Expect("reuse key", one["key"] == "K1" && one["RowGuid"] == "G1");
            Expect("reuse values", one["cDefine1"] == "x" && one["md"] == "600");
        }

        // 新行：生成 40 位 key、RowGuid 空，取凭证分录的科目、辅助核算，原币份额 0，日期照 U8 的写法。
        static void CheckNew(Dictionary<string, string> two)
        {
            Expect("new key", two["key"].Length == 40 && two["key"] != "K1" && two["RowGuid"] == "");
            Expect("new amounts", two["md"] == "400" && two["mc"] == "0" && two["md_f"] == "0" && two["cDefine1"] == "");
            Expect("new line", two["ccode"] == "801" && two["cdept_id"] == "D901" && two["csign"] == "付");
            Expect("new key fields", two["iSignSeq"] == "2" && two["inid"] == "1" && two["dbill_date"] == "2026/9/5");
        }

        static void CheckConfirm()
        {
            GlCfAsk ask = GlCashFlowReq.Parse(Body(Line(1, Flow("07", "debit", 600.0), Flow("07", "debit", 400))), 2026);
            List<string> saved = new List<string>();
            saved.Add(GlCashFlowGate.Sig(1, "07 ", 400m, 0));
            saved.Add(GlCashFlowGate.Sig(1, "07", 600m, 0));
            Expect("same", GlCashFlowGate.Same(saved, GlCashFlowGate.Wanted(ask)));
            saved[0] = GlCashFlowGate.Sig(1, "07", 399.9m, 0);
            Expect("differs", !GlCashFlowGate.Same(saved, GlCashFlowGate.Wanted(ask)));
            saved.RemoveAt(0);
            Expect("count", !GlCashFlowGate.Same(saved, GlCashFlowGate.Wanted(ask)));
            GlHead a = new GlHead();
            a.Lines = 2;
            a.Checker = "";
            a.Cashier = "";
            GlHead b = new GlHead();
            b.Lines = 2;
            b.Checker = "";
            b.Cashier = "";
            Expect("state same", GlCashFlowGate.SameState(a, b));
            b.Posted = true;
            Expect("state posted", !GlCashFlowGate.SameState(a, b));
        }

        // 组件参数同实测：期间 int、类别序号 short、凭证号 int；读取末位日期，保存末两位 XML 与 true。
        static void CheckArgs()
        {
            GlCfVoucher v = Voucher();
            object[] read = GlCashFlow.Key("c", v, null);
            Expect("read args", read.Length == 6 && (string)read[1] == "GL_accvouch");
            Expect("read types", read[2] is int && read[3] is short && read[4] is int && read[5] is DateTime);
            Expect("read date", ((DateTime)read[5]).Day == 5);
            object[] save = GlCashFlow.Key("c", v, "<root/>");
            Expect("save args", save.Length == 7 && (string)save[5] == "<root/>" && save[6] is bool && (bool)save[6]);
            CheckPack();
        }

        static void CheckPack()
        {
            using (ComIfaceArgs pack = ComIfaceArgs.Pack(new object[] { 9, (short)2, "x", true }, false))
            {
                // VT_I4=3、VT_I2=2、VT_BSTR=8、VT_BOOL=11，全是按值（没有 VT_BYREF）。
                Expect("pack types", pack.TypeAt(0) == 3 && pack.TypeAt(1) == 2 && pack.TypeAt(2) == 8 && pack.TypeAt(3) == 11);
                Expect("pack values", (int)pack.Read(0) == 9 && (short)pack.Read(1) == 2 && (string)pack.Read(2) == "x");
                Expect("pack bool", (bool)pack.Read(3) && pack.Params().cArgs == 4 && pack.Params().cNamedArgs == 0);
            }
            using (ComIfaceArgs put = ComIfaceArgs.Pack(new object[] { "v" }, true))
            {
                Expect("put named", put.Params().cNamedArgs == 1);
            }
        }

        static void CheckRegistered()
        {
            Expect("write gate", WriteGate.IsWrite(GlCashFlowReq.Path));
            Expect("write class", WriteClass.RuleOps(GlCashFlowReq.Path).Count == 1
                && WriteClass.RuleOps(GlCashFlowReq.Path)[0] == "cash_flow" && WriteClass.IsOp("cash_flow"));
            Expect("op names", Array.IndexOf(WritePolicySnapshot.OpNames, "cash_flow") >= 0);
            PermRule rule = PermRegistry.ForKey(GlCashFlowReq.RuleKey);
            Expect("perm rule", rule != null && rule.Auths.Length == 1 && rule.Auths[0] == "GL0077");
        }

        static void Rejected(string name, string xml)
        {
            try
            {
                GlCashFlowXml.Parse(xml);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Code == "u8_rejected");
                return;
            }
            throw new InvalidOperationException("gl cash flow " + name + " 未拒绝");
        }

        static void Bad(string name, Dictionary<string, object> body, string field)
        {
            try
            {
                GlCashFlowReq.Parse(body, 0);
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("gl cash flow " + name + " 未拒绝");
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("gl cash flow " + name);
            }
        }
    }
}

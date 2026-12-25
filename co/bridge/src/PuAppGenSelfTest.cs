using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的采购订单参照请购单部分：请求校验、可参照条件、表头币种汇率与行字段的取值顺序。不连库。
    internal static class PuAppGenSelfTest
    {
        const string Home = "人民币";

        public static void Run()
        {
            Declared();
            Requests();
            Refusals();
            Heads();
            Currency();
            Lines();
            Units();
            Relocked();
            PreviewSources();
            Prices();
            Cost();
        }

        static void Declared()
        {
            VoucherKind order = Kinds.Find("purchase_order");
            Expect("source", order.GenerateFrom == PuAppGen.SourceName && order.Sources.Length == 1);
            WorkItem item = new WorkItem();
            item.Type = order;
            item.Source = Kinds.Find(PuAppGen.SourceName);
            item.GenSources = new GenSource[] { Source(801, Row(1)), Source(802, Row(2)) };
            item.Id = 801;
            Expect("keys", string.Join(",", GenSources.LockKeys(item, GenSources.Find("purchase_order")))
                == "purchase_requisition:801,purchase_requisition:802,new:purchase_order");
        }

        static void Requests()
        {
            WorkItem item = new WorkItem();
            item.Id = 801;
            item.Lines = new object[] { Row(1) };
            item.Head = new Dictionary<string, object>();
            Refused("no vendor", 400, "head.cvencode", delegate { PuAppGen.CheckRequest(item); });
            item.Head["cVenCode"] = "S900001";
            PuAppGen.CheckRequest(item);
            foreach (string name in new string[] { "cinvcode", "iquantity", "cfree1", "iappids", "csource" })
            {
                Dictionary<string, object> bad = Row(1);
                bad[name] = "1";
                item.Lines = new object[] { Row(2), bad };
                Refused("line " + name, 400, "lines.1." + name, delegate { PuAppGen.CheckRequest(item); });
            }
            item.GenSources = new GenSource[] { Source(801, Row(1)), Source(802, With(Row(2), "itaxprice", -1)) };
            Refused("line price", 400, "sources.1.lines.0", delegate { PuAppGen.CheckRequest(item); });
            Expect("line keys", PuAppGen.LineKey("itaxprice") && PuAppGen.LineKey("cdefine22") && !PuAppGen.LineKey("cfree2"));
        }

        static void Refusals()
        {
            Expect("open", PuAppGen.Refusal(App()) == null);
            Expect("unverified", PuAppGen.Refusal(With(App(), "cVerifier", "")) == "单据未审核");
            Expect("closed", PuAppGen.Refusal(With(App(), "cCloser", "张三")) == "单据已关闭");
            Expect("flow", PuAppGen.Refusal(With(App(), "FlowOk", "0")) != null);
            Expect("business", PuAppGen.Refusal(With(App(), "cBusType", "代管采购")) != null);
            Dictionary<string, object> changed = With(App(), "cChanger", "张三");
            Expect("changing", PuAppGen.Refusal(changed) == "请购单变更后未审核");
            Expect("changed", PuAppGen.Refusal(With(changed, "cChangVerifier", "李四")) == null);
        }

        static void Heads()
        {
            Dictionary<string, string> head = Map("cvencode", "S900001", "cmemo", "文本A");
            PuAppGen.FillHead(head, App());
            Expect("head", head["cdepcode"] == "D901" && head["cmemo"] == "文本A" && !head.ContainsKey("cpersoncode"));
            Dictionary<string, object> defined = With(With(With(App(), "cdefine1", "文本A"), "cdefine2", "文本A"), "cdefine3", "文本A");
            head = Map("cvencode", "S900001", "cdefine2", "", "cdefine3", "文本B");
            PuAppGen.FillHead(head, defined);
            Expect("defines", head["cdefine1"] == "文本A" && !head.ContainsKey("cdefine2") && head["cdefine3"] == "文本B");
            Refused("no dept", 400, "head.cdepcode", delegate { PuAppGen.FillHead(Map(), With(App(), "cDepCode", "")); });
        }

        static void Currency()
        {
            List<PuAppGenLine> home = Plan(Line(1), Line(2));
            Dictionary<string, string> head = Map();
            PuAppGen.FillCurrency(head, home, Home, false);
            Expect("home", head["cexch_name"] == Home && !head.ContainsKey("nflat"));
            Refused("differs", 409, null, delegate { PuAppGen.FillCurrency(Map("cexch_name", "美元", "nflat", "7"), home, Home, false); });
            PuAppGen.FillCurrency(Map("cexch_name", "美元", "nflat", "7"), home, Home, true);
            Refused("rate", 400, "head.nflat", delegate { PuAppGen.FillCurrency(Map("cexch_name", "美元"), home, Home, true); });
            PuAppGenLine usd = Line(3);
            usd.Row["cexch_name"] = "美元";
            usd.Row["Rate"] = "7.1000000000";
            Dictionary<string, string> foreign = Map();
            PuAppGen.FillCurrency(foreign, Plan(usd), Home, false);
            Expect("foreign", foreign["cexch_name"] == "美元" && PuInv.Num(foreign["nflat"]) == 7.1m);
            Refused("mixed", 400, "head.cexch_name", delegate { PuAppGen.FillCurrency(Map(), Plan(Line(1), usd), Home, true); });
            Refused("mixed off", 409, null, delegate { PuAppGen.FillCurrency(Map(), Plan(Line(1), usd), Home, false); });
        }

        static void Lines()
        {
            PuAppGenLine line = Line(7, "itaxprice", "11.3", "cbmemo", "文本B");
            PuAppGen.FillLine(line, Map("cexch_name", Home), Home, false);
            Dictionary<string, string> to = line.Fields;
            Expect("link", to["iappids"] == "7" && to["csource"] == "app" && to["cupsocode"] == "0000000001"
                && to["corufts"] == "123.45");
            Expect("carry", to["cinvcode"] == "I0001" && to["cdefine22"] == "文本A" && to["cbmemo"] == "文本B"
                && to["darrivedate"] == "2026-01-20" && to["ipertaxrate"] == "13" && !to.ContainsKey("cfree1"));
            PuAppGenLine other = Line(8, "itaxprice", "11.3");
            PuAppGen.FillLine(other, Map("cexch_name", Home, "darrivedate", "2026-02-01", "itaxrate", "6"), Home, false);
            Expect("head first", !other.Fields.ContainsKey("darrivedate") && !other.Fields.ContainsKey("ipertaxrate"));
        }

        static void Units()
        {
            PuAppGenLine line = Line(1, "itaxprice", "1");
            line.Row["cUnitID"] = "0102";
            PuAppGen.FillLine(line, Map("cexch_name", Home), Home, false);
            Expect("plain unit", !line.Fields.ContainsKey("cunitid"));
            line = Line(1, "itaxprice", "1");
            line.Row["cUnitID"] = "0102";
            line.Row["GroupType"] = "2";
            line.Row["Qty"] = "10";
            line.Row["Num"] = "4";
            PuAppGen.FillLine(line, Map("cexch_name", Home), Home, false);
            Expect("float unit", line.Fields["cunitid"] == "0102" && PuInv.Num(line.Fields["inum"]) == 0.8m
                && PuFields.FloatRate(2m, line.Fields, line.Fields) == 2.5m && PuFields.FloatRate(1m, line.Fields, line.Fields) == 0m);
            Expect("float own num", FloatRow("inum", "0.5").Fields["iinvexchrate"] == PuCalc.Qty6(4m));
            Expect("float other unit", PuFields.FloatRate(2m, FloatRow("cunitid", "0103").Fields, Map()) == 0m);
            Expect("fixed unit", PuFields.FloatRate(1m, Map("iinvexchrate", "3"), Map()) == 0m && PuFields.FloatRate(2m, Map(), Map()) == 0m);
            KeptRate();
        }

        // 修改已有行：存货、单位没变时保留行上的浮动换算率；给了对不上的件数时按数量 ÷ 件数重算。
        static void KeptRate()
        {
            Expect("float kept", EditRate(Map("iquantity", "4")) == 2.5m && EditRate(Map("cunitid", "0102", "cinvcode", "i0001")) == 2.5m);
            Expect("float dropped", EditRate(Map("cunitid", "0103")) == 0m && EditRate(Map("cinvcode", "I0002")) == 0m
                && EditRate(Map("cinvcode", "I0002", "cunitid", "0102")) == 0m);
            Expect("float same num", EditRate(Map("inum", "4")) == 2.5m && EditRate(Map("inum", "5")) == 2m);
        }

        static decimal EditRate(Dictionary<string, string> fields)
        {
            Dictionary<string, string> calc = Map("cinvcode", "I0001", "cunitid", "0102", "iquantity", "10", "inum", "4", "iinvexchrate", "2.5");
            foreach (KeyValuePair<string, string> kv in fields)
            {
                calc[kv.Key] = kv.Value;
            }
            PurchaseEdit.DropStaleUnit("I0001", "0102", calc, fields);
            return PuFields.FloatRate(2m, calc, fields);
        }

        static PuAppGenLine FloatRow(string name, string value)
        {
            PuAppGenLine line = Line(1, "itaxprice", "1", name, value);
            line.Row["cUnitID"] = "0102";
            line.Row["GroupType"] = "2";
            line.Row["Qty"] = "10";
            line.Row["Num"] = "4";
            PuAppGen.FillLine(line, Map("cexch_name", Home), Home, false);
            return line;
        }

        // 事务里重新核对行：关闭、合同数量、行版本。
        static void Relocked()
        {
            PuAppGenLine line = Line(1);
            Expect("line open", PuAppGen.LineRefusal(line.Row) == null);
            Expect("line closed", PuAppGen.LineRefusal(With(line.Row, "cbcloser", "张三")) == "请购单行已关闭");
            Expect("line contract", PuAppGen.LineRefusal(With(line.Row, "Contract", "1.0000000000")) != null);
            PuAppGen.RequireSame(line, With(line.Row, "Received", "3"));
            Refused("line changed", 409, null, delegate { PuAppGen.RequireSame(line, With(line.Row, "LineUfts", "123.46")); });
        }

        // 预演映像的来源权限核对覆盖每张来源，不受映像张数上限影响。
        static void PreviewSources()
        {
            WorkItem item = new WorkItem();
            item.Path = "/u8co/v1/vouchers/generate";
            item.Source = Kinds.Find(PuAppGen.SourceName);
            item.HasId = true;
            item.Id = 801;
            Expect("preview one", string.Join(",", Array.ConvertAll(DryRunPreview.SourceIds(item), Convert.ToString)) == "801");
            item.GenSources = new GenSource[DryRunPreview.MaxDocs + 1];
            for (int i = 0; i < item.GenSources.Length; i++)
            {
                item.GenSources[i] = Source(801 + i, Row(1));
            }
            Expect("preview many", DryRunPreview.SourceIds(item).Length == DryRunPreview.MaxDocs + 1);
            item.Path = "/u8co/v1/vouchers/update";
            Expect("preview other route", DryRunPreview.SourceIds(item).Length == 0);
        }

        // U8 取价：取价的行缺单价不在生单字段阶段拒绝；取到的价替换带来的价，取不到（0）保留原值。
        static void Cost()
        {
            PuAppGenLine line = Priced("1");
            line.Lookup = true;
            PuAppGen.FillLine(line, Map("cexch_name", Home), Home, true);
            Dictionary<string, string> head = Map("cexch_name", Home);
            PuAppGen.TakeCost(line, head, Map("btaxcost", "False", "iunitprice", "0", "itaxprice", "0", "ipertaxrate", "0"));
            Expect("cost none", line.Fields["itaxprice"] == "11.3" && line.Fields["ipertaxrate"] == "13");
            PuAppGen.TakeCost(line, head, Map("btaxcost", "False", "iunitprice", "20.000000", "itaxprice", "22.6", "ipertaxrate", "9"));
            Expect("cost net", line.Fields["iunitprice"] == "20" && !line.Fields.ContainsKey("itaxprice")
                && line.Fields["ipertaxrate"] == "9");
            line.OwnTax = true;
            PuAppGen.TakeCost(line, head, Map("btaxcost", "True", "iunitprice", "20", "itaxprice", "22.6", "ipertaxrate", "3"));
            Expect("cost tax", line.Fields["itaxprice"] == "22.6" && !line.Fields.ContainsKey("iunitprice")
                && line.Fields["ipertaxrate"] == "9");
            PuAppGenLine bare = Line(1);
            bare.Lookup = true;
            PuAppGen.FillLine(bare, head, Home, false);
            Expect("cost ask", PuAppGen.AskFields(bare)["iunitprice"] == "0" && !bare.Fields.ContainsKey("iunitprice"));
            Expect("cost wanted", PuAppGen.AnyLookup(Plan(Line(1), bare)) && !PuAppGen.AnyLookup(Plan(Line(1))));
        }

        static void Prices()
        {
            Dictionary<string, string> head = Map("cexch_name", Home);
            Refused("option off", 400, "lines.iunitprice", delegate { PuAppGen.FillLine(Line(1), head, Home, false); });
            // 没有走 U8 取价时的提示不提取价。
            try
            {
                PuAppGen.FillLine(Line(1), head, Home, false);
            }
            catch (BridgeException ex)
            {
                Expect("option off text", ex.Message.IndexOf("U8 取价", StringComparison.Ordinal) < 0);
            }
            Refused("no price", 400, "lines.iunitprice", delegate { PuAppGen.FillLine(Line(1), head, Home, true); });
            PuAppGenLine line = Priced("1");
            PuAppGen.FillLine(line, head, Home, true);
            Expect("tax price", line.Fields["itaxprice"] == "11.3" && !line.Fields.ContainsKey("iunitprice"));
            line = Priced("0");
            PuAppGen.FillLine(line, head, Home, true);
            Expect("net price", line.Fields["iunitprice"] == "10" && !line.Fields.ContainsKey("itaxprice"));
            line = Priced("1");
            line.Fields["iunitprice"] = "9";
            PuAppGen.FillLine(line, head, Home, true);
            Expect("caller price", line.Fields["iunitprice"] == "9" && !line.Fields.ContainsKey("itaxprice"));
            Refused("other currency", 400, "lines.iunitprice",
                delegate { PuAppGen.FillLine(Priced("1"), Map("cexch_name", "美元"), Home, true); });
        }

        static PuAppGenLine Priced(string tax)
        {
            PuAppGenLine line = Line(1);
            line.Row["OriTaxCost"] = "11.3";
            line.Row["OriCost"] = "10";
            line.Row["TaxCost"] = tax;
            return line;
        }

        static PuAppGenLine Line(int id, params string[] fields)
        {
            PuAppGenLine line = new PuAppGenLine();
            line.AutoId = id;
            line.Code = "0000000001";
            line.Qty = 2m;
            line.Fields = Map(fields);
            line.Row = new Dictionary<string, object>();
            line.Row["cInvCode"] = "I0001";
            line.Row["cdefine22"] = "文本A";
            line.Row["cbmemo"] = "文本A";
            line.Row["Need"] = "2026-01-20";
            line.Row["Tax"] = "13";
            line.Row["GroupType"] = "0";
            line.Row["LineUfts"] = "123.45";
            return line;
        }

        static List<PuAppGenLine> Plan(params PuAppGenLine[] lines)
        {
            return new List<PuAppGenLine>(lines);
        }

        static Dictionary<string, object> App()
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["cVerifier"] = "李四";
            row["cBusType"] = "普通采购";
            row["cDepCode"] = "D901";
            row["cMemo"] = "文本B";
            row["FlowOk"] = "1";
            return row;
        }

        static GenSource Source(int id, params object[] lines)
        {
            GenSource one = new GenSource();
            one.Id = id;
            one.Lines = lines;
            return one;
        }

        static Dictionary<string, object> Row(int id)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["source_line_id"] = id;
            row["quantity"] = 1;
            return row;
        }

        static Dictionary<string, object> With(Dictionary<string, object> row, string name, object value)
        {
            Dictionary<string, object> copy = new Dictionary<string, object>(row);
            copy[name] = value;
            return copy;
        }

        static Dictionary<string, string> Map(params string[] pairs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void Refused(string label, int status, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(label + " " + ex.Status + " " + ex.Field, ex.Status == status && (field == null || ex.Field == field
                    || (ex.Field ?? "").StartsWith(field + ".", StringComparison.Ordinal)));
                return;
            }
            throw new Exception("采购订单参照请购单自检失败：" + label + " 没有拒绝");
        }

        static void Expect(string label, bool ok)
        {
            if (!ok)
            {
                throw new Exception("采购订单参照请购单自检失败：" + label);
            }
        }
    }
}

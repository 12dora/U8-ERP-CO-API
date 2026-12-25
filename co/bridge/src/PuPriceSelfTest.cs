using System;
using System.Collections.Generic;

namespace U8Co
{
    // 供应商存货调价单：字段校验、单价换算、覆盖判断、价格表结果的纯逻辑。
    internal static class PuPriceSelfTest
    {
        public static void Run()
        {
            CheckHead();
            CheckCreate();
            CheckOps();
            CheckOverwrite();
            CheckRows();
            CheckEffects();
            CheckPriceListRule();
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

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new Exception("PuPrice " + name);
            }
        }

        static void Refused(string name, int status, string text, Action run)
        {
            try
            {
                run();
            }
            catch (BridgeException ex)
            {
                Expect(name + " got " + ex.Status + " " + ex.Message, ex.Status == status && ex.Message.Contains(text));
                return;
            }
            throw new Exception("PuPrice " + name + " accepted");
        }

        static void Line(string name, string text, params object[] pairs)
        {
            Refused(name, 400, text, delegate { PuPriceReq.CreateLines(new object[] { Map(pairs) }); });
        }

        static void CheckHead()
        {
            Dictionary<string, string> head = PuPriceReq.Head(Map("dDate", "2026-01-05", "iSupplyType", 4, "bTaxCost", true, "cDefine16", "x"));
            Expect("head", head["isupplytype"] == "4" && head["btaxcost"] == "1" && head["cdefine16"] == "x");
            Refused("supply", 400, "1 到 4", delegate { PuPriceReq.Head(Map("isupplytype", 5)); });
            Refused("head field", 400, "不能设置字段", delegate { PuPriceReq.Head(Map("cverifier", "x")); });
            Refused("head line define", 400, "不能设置字段", delegate { PuPriceReq.Head(Map("cdefine22", "x")); });
        }

        static void CheckCreate()
        {
            List<Dictionary<string, string>> rows = PuPriceReq.CreateLines(new object[]
            {
                Map("cVenCode", "S900001", "cInvCode", "I900001", "iTaxUnitPrice", 11.3m, "cFree10", "a"),
                Map("operationtype", 1, "ipriceid", 7, "iunitprice", 9),
                Map("operationtype", 2, "ipriceid", "7", "cbodymemo", "m")
            });
            Expect("default op", rows[0]["operationtype"] == "0" && rows[2]["ipriceid"] == "7");
            Line("no vendor", "必须填写供应商编码", "cinvcode", "I900001", "iunitprice", 1);
            Line("no price", "必须填写单价或含税单价", "cvencode", "S900001", "cinvcode", "I900001");
            Line("two prices", "只能填一个", "cvencode", "S900001", "cinvcode", "I900001", "iunitprice", 1, "itaxunitprice", 1);
            Line("add with id", "不能带 ipriceid", "cvencode", "S900001", "cinvcode", "I900001", "iunitprice", 1, "ipriceid", 3);
            Line("change no id", "必须给 ipriceid", "operationtype", 1, "iunitprice", 1);
            Line("bool id", "必须是数字", "operationtype", 2, "ipriceid", true);
            Line("delete price", "删除价格的行不能带", "operationtype", 2, "ipriceid", 3, "iunitprice", 1);
            Line("op range", "0 到 2", "operationtype", 3);
            Line("bad date", "生效日期不正确", "dstartdate", "2026/01/05");
            Line("negative", "数量下限不正确", "fminquantity", -1);
            Refused("empty", 400, "", delegate { PuPriceReq.CreateLines(new object[0]); });
        }

        static void CheckOps()
        {
            List<PuOp> ops = PuPriceReq.Ops(new object[]
            {
                Map("op", "update", "line_id", 5, "denddate", ""),
                Map("op", "delete", "line_id", 6),
                Map("op", "add", "operationtype", 2, "ipriceid", 7)
            });
            Expect("ops", ops.Count == 3 && ops[0].Fields["denddate"] == "" && ops[2].Fields["operationtype"] == "2");
            Refused("retarget", 400, "请删除该行后新增", delegate
            {
                PuPriceReq.Ops(new object[] { Map("op", "update", "line_id", 5, "ipriceid", 8) });
            });
            Refused("delete fields", 400, "删除行只能有", delegate
            {
                PuPriceReq.Ops(new object[] { Map("op", "delete", "line_id", 5, "bsales", 1) });
            });
        }

        static void CheckOverwrite()
        {
            VoucherKind mine = Kinds.Find(PuPriceReq.KindName);
            VoucherKind other = Kinds.Find("purchase_order");
            Expect("absent", !PuPriceReq.Overwrite(Map(), other));
            Expect("true", PuPriceReq.Overwrite(Map("overwrite", true), mine));
            Refused("other type", 400, "只有供应商存货调价单", delegate { PuPriceReq.Overwrite(Map("overwrite", false), other); });
            Refused("not bool", 400, "必须是布尔", delegate { PuPriceReq.Overwrite(Map("overwrite", 1), mine); });
            Expect("no text", !PuPriceRow.Judge("", true, false) && PuPriceRow.Judge("已存在", false, true));
            Refused("blocked", 409, "重复", delegate { PuPriceRow.Judge("重复", true, true); });
            try
            {
                PuPriceRow.Judge("已存在", false, false);
                throw new Exception("PuPrice exists accepted");
            }
            catch (BridgeException ex)
            {
                Expect("exists", ex.Status == 409 && ex.Message == "已存在" && (string)ex.Detail["reason"] == "price_exists");
            }
        }

        static PriceRule Rule(bool taxed)
        {
            PriceRule rule = new PriceRule();
            rule.Calc = new CurrencyCalc(1m, 4);
            rule.TaxIncluded = taxed;
            rule.TaxRate = delegate { return "13"; };
            return rule;
        }

        static Dictionary<string, string> Text(params string[] pairs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pairs.Length; i += 2)
            {
                map[pairs[i]] = pairs[i + 1];
            }
            return map;
        }

        static void CheckRows()
        {
            Dictionary<string, string> fresh = PuPriceRow.Merge(PuPriceRow.Defaults("2026-01-05", "本位币", true),
                Text("itaxunitprice", "11.3"), Rule(false), true);
            Expect("tax to net", fresh["iunitprice"] == "10" && fresh["itaxrate"] == "13" && fresh["bendpricelist"] == "1");
            Dictionary<string, string> old = Text("iunitprice", "10", "itaxunitprice", "11.3", "itaxrate", "13", "cexch_name", "本位币");
            Dictionary<string, string> rate = PuPriceRow.Merge(old, Text("itaxrate", "0"), Rule(true), false);
            Expect("rate keeps taxed", rate["itaxunitprice"] == "11.3" && rate["iunitprice"] == "11.3" && !rate.ContainsKey("cexch_name"));
            rate = PuPriceRow.Merge(old, Text("itaxrate", "6"), Rule(false), false);
            Expect("rate keeps net", rate["iunitprice"] == "10" && rate["itaxunitprice"] == "10.6");
            Dictionary<string, string> copy = PuPriceRow.Merge(old, Text("denddate", "2026-02-01"), Rule(true), true);
            Expect("copy", copy["iunitprice"] == "10" && copy["cexch_name"] == "本位币" && copy["denddate"] == "2026-02-01");
            Expect("filled", PuPriceRow.Filled(Text("a", "", "b", "1")).Count == 1);
            PriceStart from = new PriceStart();
            from.FromPrice = true;
            from.Supply = "3";
            from.Taxed = "0";
            Dictionary<string, string> head = Text("btaxcost", "1");
            PuPriceEdit.HeadFromPrices(head, new List<PriceStart>(new PriceStart[] { new PriceStart(), from }));
            Expect("head from price", head["isupplytype"] == "3" && head["btaxcost"] == "1");
        }

        // 供应商价格表按采购管理的数据权限选项过滤供应商、存货。
        static void CheckPriceListRule()
        {
            string key = ReportsPrice.RuleKey("price_list", Map("kind", "vendor"));
            PermRule rule = PermRegistry.ForKey(key);
            Expect("vendor price rule", rule != null && rule.Module == PermModuleOptions.PU && rule.Objs.Length == 2
                && rule.Objs[0].Module == PermModuleOptions.PU);
            Expect("sale price rule", ReportsPrice.RuleKey("price_list", Map("kind", "customer")) == null
                && PermRegistry.ForKey(ReportsPrice.SaleRuleKey).Module == PermModuleOptions.SA);
        }

        static void CheckEffects()
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            rows.Add(Map("line_id", "1", "op", "0"));
            rows.Add(Map("line_id", "2", "op", "1", "price_id", "8", "kept", "8"));
            rows.Add(Map("line_id", "3", "op", "2", "price_id", "9"));
            List<Dictionary<string, object>> before = Links("1", "20");
            List<Dictionary<string, object>> after = Links("1", "20", "1", "21");
            List<object> lines = PuPriceEffect.Lines(rows, before, after);
            Expect("added", (string)((Dictionary<string, object>)lines[0])["effect"] == "added"
                && (int)((Dictionary<string, object>)lines[0])["price_id"] == 21);
            Expect("deleted", (string)((Dictionary<string, object>)lines[2])["effect"] == "deleted");
            List<object> ended = PuPriceEffect.Ended(new List<int>(new int[] { 5, 8 }), new List<int>(new int[] { 4, 5, 8 }), lines);
            Expect("ended", ended.Count == 1 && (int)ended[0] == 5);
            rows[2]["kept"] = "9";
            Refused("not deleted", 409, "不符", delegate { PuPriceEffect.Lines(rows, before, after); });
            rows[2].Remove("kept");
            Refused("only old price", 409, "不符", delegate { PuPriceEffect.Lines(rows, before, before); });
            Refused("two inserted", 409, "不符", delegate
            {
                PuPriceEffect.Lines(rows, before, Links("1", "20", "1", "21", "1", "22"));
            });
        }

        static List<Dictionary<string, object>> Links(params string[] pairs)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                list.Add(Map("line_id", pairs[i], "price_id", pairs[i + 1]));
            }
            return list;
        }
    }
}

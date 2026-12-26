using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的销售出库生单单号（StockGenSaleCode）：ccode 的来源限制、code_to_head 的形状、列类型与列宽、
    // 多张单据、meta 名单、请求解析。不连库、不建 COM。
    internal static partial class StockGen
    {
        internal static void SaleCodeSelfTest()
        {
            CodeSourceSelfTest();
            CodeNamesSelfTest();
            CodeColsSelfTest();
            CodeManySelfTest();
            CodeMetaSelfTest();
            CodeRequestSelfTest();
        }

        static WorkItem CodeItem(string kind, string source, Dictionary<string, object> head)
        {
            WorkItem item = new WorkItem();
            item.Type = Kinds.Find(kind);
            item.Source = Kinds.Find(source);
            item.Head = head;
            return item;
        }

        static void CodeSourceSelfTest()
        {
            WorkItem blue = CodeItem("sale_out", "dispatch", RedMap("cCode", "DEMO-001", "cmemo", "文本A"));
            ParseOutCode(new Dictionary<string, object>(), blue);
            CodeExpect("blue", blue.CodeToHead == null && blue.Head.Count == 2);
            ParseOutCode(RedMap("code_to_head", new object[] { "chdefine5" }), blue);
            CodeExpect("blue names", blue.CodeToHead.Length == 1 && blue.CodeToHead[0] == "chdefine5");
            WorkItem red = CodeItem("sale_out", SaleReturn.KindName, RedMap("ccode", "DEMO-001"));
            CodeRefused("red code", 400, "head.ccode", delegate { ParseOutCode(new Dictionary<string, object>(), red); });
            red.Head = RedMap("cmemo", "文本A");
            ParseOutCode(RedMap("code_to_head", new object[] { "chdefine5" }), red);
            CodeExpect("red names", red.CodeToHead.Length == 1);
            CodeRefused("bad code", 400, "head.ccode", delegate
            {
                ParseOutCode(new Dictionary<string, object>(), CodeItem("sale_out", "dispatch", RedMap("ccode", "DEMO|1")));
            });
            WorkItem other = CodeItem("dispatch", "sale_order", null);
            ParseOutCode(new Dictionary<string, object>(), other);
            CodeRefused("other type", 400, "code_to_head", delegate
            {
                ParseOutCode(RedMap("code_to_head", new object[] { "chdefine5" }), other);
            });
        }

        static void CodeNamesSelfTest()
        {
            string[] names = CodeToHeadOf(new object[] { "chdefine5", " CHDEFINE99 " }, null);
            CodeExpect("names", names.Length == 2 && names[0] == "chdefine5" && names[1] == "chdefine99");
            CodeNamesRefused("null", "code_to_head", null);
            CodeNamesRefused("text", "code_to_head", "chdefine5");
            CodeNamesRefused("empty", "code_to_head", new object[0]);
            CodeNamesRefused("base define", "code_to_head.0", new object[] { "cdefine1" });
            CodeNamesRefused("body define", "code_to_head.0", new object[] { "cbdefine1" });
            CodeNamesRefused("zero", "code_to_head.0", new object[] { "chdefine0" });
            CodeNamesRefused("over", "code_to_head.1", new object[] { "chdefine1", "chdefine100" });
            CodeNamesRefused("number", "code_to_head.0", new object[] { 5 });
            CodeNamesRefused("null item", "code_to_head.0", new object[] { null });
            CodeNamesRefused("duplicate", "code_to_head.1", new object[] { "chdefine5", "cHDefine5" });
            CodeNamesRefused("also in head", "code_to_head.0", new object[] { "chdefine7" });
        }

        static void CodeNamesRefused(string name, string field, object raw)
        {
            CodeRefused("names " + name, 400, field, delegate { CodeToHeadOf(raw, RedMap("cHDefine7", "文本A")); });
        }

        static void CodeColsSelfTest()
        {
            Dictionary<string, SaleCol> cols = new Dictionary<string, SaleCol>(StringComparer.OrdinalIgnoreCase);
            cols["chdefine1"] = CodeCol("nvarchar", 8);
            cols["chdefine2"] = CodeCol("decimal", 0);
            cols["chdefine3"] = CodeCol("datetime", 0);
            cols["chdefine4"] = CodeCol("nvarchar", -1);
            CheckCodeCols(new string[] { "chdefine1", "chdefine4" }, cols);
            CodeRefused("missing col", 400, "code_to_head.1", delegate { CheckCodeCols(new string[] { "chdefine1", "chdefine9" }, cols); });
            CodeRefused("number col", 400, "code_to_head.0", delegate { CheckCodeCols(new string[] { "chdefine2" }, cols); });
            CodeRefused("date col", 400, "code_to_head.0", delegate { CheckCodeCols(new string[] { "chdefine3" }, cols); });
            CheckCodeFits(new string[] { "chdefine1", "chdefine4" }, cols, "DEMO-001");
            CodeRefused("too long", 409, "code_to_head.1", delegate
            {
                CheckCodeFits(new string[] { "chdefine4", "chdefine1" }, cols, "DEMO-0001");
            });
        }

        static SaleCol CodeCol(string type, int len)
        {
            SaleCol col = new SaleCol();
            col.Type = type;
            col.Kind = SalePins.KindOf(type);
            col.Len = len;
            return col;
        }

        static void CodeManySelfTest()
        {
            Dictionary<string, object> rest;
            CodeKeepAsk keep = CodeKeep.Take(Kinds.Find("sale_out"), 0, RedMap("ccode", "DEMO-001"), out rest);
            RefuseManyCodes(null, 3);
            RefuseManyCodes(keep, 1);
            CodeRefused("many", 409, "head.ccode", delegate { RefuseManyCodes(keep, 2); });
            OutHeadAsk ask = new OutHeadAsk();
            CodeExpect("nothing asked", !ask.Any);
            ask.Keep = keep;
            CodeExpect("code asked", ask.Any);
            ask.Keep = null;
            ask.CodeTo = new string[] { "chdefine5" };
            CodeExpect("names asked", ask.Any);
        }

        static void CodeMetaSelfTest()
        {
            string[] blue = MetaFieldsDoc.Names(MetaGenerate.Of("sale_out", "dispatch")["head"], null);
            string[] red = MetaFieldsDoc.Names(MetaGenerate.Of("sale_out", SaleReturn.KindName)["head"], null);
            CodeExpect("meta blue", Array.IndexOf(blue, "ccode") >= 0 && Array.IndexOf(blue, "ddate") >= 0);
            CodeExpect("meta red", Array.IndexOf(red, "ccode") < 0 && red.Length == blue.Length - 1);
        }

        // 整个请求的登录前解析：ccode、code_to_head 放行并记到 WorkItem，别的类型照旧拒绝。
        static void CodeRequestSelfTest()
        {
            WorkItem item = CodeRequest("\"type\":\"sale_out\",\"id\":7,\"head\":{\"ccode\":\"DEMO-001\"},\"code_to_head\":[\"chdefine5\"]");
            CodeExpect("request", (string)item.Head["ccode"] == "DEMO-001" && item.CodeToHead.Length == 1);
            CodeExpect("request none", CodeRequest("\"type\":\"sale_out\",\"id\":7").CodeToHead == null);
            string line = ",\"lines\":[{\"source_line_id\":1,\"quantity\":1}],\"allow_over_dispatch\":";
            string blue = "\"type\":\"sale_out\",\"id\":7";
            CodeExpect("over", CodeRequest(blue + line + "true").AllowOverDispatch && !CodeRequest(blue + line + "false").AllowOverDispatch
                && !item.AllowOverDispatch);
            foreach (string bad in new string[] { blue + line + "1", blue + ",\"allow_over_dispatch\":true",
                blue + ",\"source_type\":\"sale_return\"" + line + "true", "\"type\":\"dispatch\",\"id\":7" + line + "true" })
            {
                CodeRefused("over refused", 400, "allow_over_dispatch", delegate { CodeRequest(bad); });
            }
            CodeRefused("request banned", 400, "head.cHandler", delegate
            {
                CodeRequest("\"type\":\"sale_out\",\"id\":7,\"head\":{\"cHandler\":\"op001\"}");
            });
            CodeRefused("request other", 400, "head.cdlcode", delegate
            {
                CodeRequest("\"type\":\"dispatch\",\"id\":7,\"head\":{\"cdlcode\":\"DEMO-001\"},\"lines\":[{\"source_line_id\":1,\"quantity\":1}]");
            });
        }

        static WorkItem CodeRequest(string fields)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = "/u8co/v1/vouchers/generate";
            return Requests.ForPath(ComposeSelfTestTran.TestCfg(false), draft.Path, ComposeSelfTestTran.BuildBytes("801", fields), draft);
        }

        static void CodeRefused(string name, int status, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                CodeExpect(name, ex.Status == status && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("sale_out code " + name + " not refused");
        }

        static void CodeExpect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("sale_out code " + name);
            }
        }
    }
}

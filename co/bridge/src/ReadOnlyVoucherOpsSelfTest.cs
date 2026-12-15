using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外单据登记表部分（ReadOnlyVoucherOps，由 ReadOnlyGateSelfTest 调用）：
    // type=vouchers 的 create / update / close / verify / generate / delete 一项一对 (op, voucher)。配置：缺 voucher、未登记的对、
    // 未登记的 op、archives 用在单据规则上、voucher 用在 archives 规则上都在加载时报错；head_fix、so_defines 可省 voucher。
    // 闸门：每一对只放行列出的操作员、账套、单据类型和自己的路径（含预演），verify 含弃审、不含应收审核，close 不含打开，
    // update 有销售订单、发货单，generate 发货单只认参照销售订单、销售发票只认参照发货单（含多来源 sources）、销售出库单只认
    // 参照发货单，delete 只有销售订单、发货单、销售出库单、销售发票（含预演）；
    // 其它单据类型（含采购订单的 vouchers/delete）、vouchers/lock、旧版审核路由仍 403。入队后同样判断。
    // 与 API tests/test_readonly_exceptions_voucher_ops.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyVoucherOpsSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Root = ReadOnlyVoucherOps.Root;
        const string So = "sale_order";
        const string Dl = "dispatch";
        const string Inv = "sale_invoice";
        const string Out = "sale_out";
        const string Po = "purchase_order";

        public static void Run()
        {
            CheckRegistry();
            CheckConfig();
            CheckPairs();
            CheckNarrow();
            CheckGenerate();
            CheckGenerateOut();
            CheckForged();
            CheckPost();
            CheckHealth();
            CheckOperatorCase();
            ReadOnlyVoucherOpsStockSelfTest.Run();
        }

        // 操作员只忽略 ASCII 大小写：opß 与 opss / OPSS、Kelvin 符号 K 与 k 都不相等（与 API ascii_fold 一致）。
        static void CheckOperatorCase()
        {
            Expect("rov ascii fold", AsciiIgnoreCase.Instance.Equals("OP009", "op009")
                && !AsciiIgnoreCase.Instance.Equals("op\u00df", "opss")
                && !AsciiIgnoreCase.Instance.Equals("op\u00df", "OPSS")
                && !AsciiIgnoreCase.Instance.Equals("op\u212a", "opk")
                && !AsciiIgnoreCase.Instance.Equals("op\u00e9", "op\u00c9")
                && AsciiIgnoreCase.Instance.GetHashCode("OpA") == AsciiIgnoreCase.Instance.GetHashCode("opa"));
            BridgeConfig cfg = Cfg("create", So);
            cfg.ReadOnlyExceptions[0].Operators = new string[] { "op\u00df" };
            string path = Root + "create";
            ExpectAdmit("rov sharp s exact", cfg, path, Body(path, Listed, "op\u00df", So, null, false));
            ExpectRefused("rov sharp s vs ss", cfg, path, Body(path, Listed, "opss", So, null, false));
            ExpectRefused("rov sharp s vs SS", cfg, path, Body(path, Listed, "OPSS", So, null, false));
            ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(
                WithOperators(Rule("create", So), "op\u00df", "opss"), new string[] { Listed });
            Expect("rov sharp s not dup", rules[0].Operators.Length == 2);
            ExpectError("rov ascii dup", WithOperators(Rule("create", So), "opA", "opa"), "重复");
        }

        static Dictionary<string, object> WithOperators(Dictionary<string, object> rule, string a, string b)
        {
            rule["operators"] = new object[] { a, b };
            return rule;
        }

        static void CheckRegistry()
        {
            Expect("rov rows", ReadOnlyVoucherOps.Rows.Length == 13
                && ReadOnlyVoucherOps.VoucherOf("verify", Dl) == Dl && ReadOnlyVoucherOps.VoucherOf("create", Dl) == null
                && ReadOnlyVoucherOps.VoucherOf(VoucherHeadFix.Op, null) == VoucherHeadFix.Kind
                && ReadOnlyVoucherOps.VoucherOf("create", null) == null && ReadOnlyVoucherOps.Find("lock") == null
                && ReadOnlyVoucherOps.VoucherOf("update", Dl) == Dl && ReadOnlyVoucherOps.VoucherOf("update", Inv) == null);
            CheckRegistryDelete();
            CheckRegistryDeleteKinds();
            CheckRegistrySources();
            CheckRegistryChange();
        }

        // 变更 change：发货单、销售订单、采购订单，不固定类型；放行 update 不连带放行（ClassOps 只有 change）。
        static void CheckRegistryChange()
        {
            ReadOnlyVoucherOps.Row chg = ReadOnlyVoucherOps.Find(VoucherChange.Op);
            Expect("rov change row", chg != null && !chg.Fixed && chg.Kinds.Length == 3 && chg.ClassOps.Length == 1
                && chg.ClassOps[0] == VoucherChange.Op && ReadOnlyVoucherOps.VoucherOf(VoucherChange.Op, "purchase_order") == "purchase_order"
                && ReadOnlyVoucherOps.VoucherOf(VoucherChange.Op, null) == null);
        }

        // delete 一行：销售订单、发货单、销售出库单、销售发票四种单据类型，不限生单来源与 action。
        static void CheckRegistryDelete()
        {
            ReadOnlyVoucherOps.Row del = ReadOnlyVoucherOps.Find("delete");
            Expect("rov delete row", del != null && !del.Fixed && del.Kinds.Length == 4 && del.ClassOps.Length == 1
                && del.ClassOps[0] == "delete" && del.Actions == null && del.Sources == null);
        }

        // delete 的单据类型：销售订单、发货单、销售出库单、销售发票可列，采购订单与省略不行。
        static void CheckRegistryDeleteKinds()
        {
            Expect("rov delete kinds", ReadOnlyVoucherOps.VoucherOf("delete", So) == So && ReadOnlyVoucherOps.VoucherOf("delete", Dl) == Dl
                && ReadOnlyVoucherOps.VoucherOf("delete", Out) == Out && ReadOnlyVoucherOps.VoucherOf("delete", Inv) == Inv
                && ReadOnlyVoucherOps.VoucherOf("delete", Po) == null && ReadOnlyVoucherOps.VoucherOf("delete", null) == null);
        }

        // 生单来源按单据类型（发货单 ← 销售订单、销售发票 ← 发货单），verify 只认 verify / unverify。
        static void CheckRegistrySources()
        {
            ReadOnlyVoucherOps.Row gen = ReadOnlyVoucherOps.Find("generate");
            Expect("rov generate source", ReadOnlyVoucherOps.SourceOf(gen, Dl) == So && ReadOnlyVoucherOps.SourceOf(gen, Inv) == Dl
                && ReadOnlyVoucherOps.SourceOf(gen, So) == null && ReadOnlyVoucherOps.SourceOf(ReadOnlyVoucherOps.Find("verify"), So) == null
                && ReadOnlyVoucherOps.SourceOf(gen, Out) == Dl && ReadOnlyVoucherOps.VoucherOf("generate", Out) == Out);
            Expect("rov verify actions", ReadOnlyVoucherOps.Find("verify").Actions.Length == 2
                && ReadOnlyVoucherOps.VoucherOf("verify", Inv) == Inv && ReadOnlyVoucherOps.Find("create").Actions == null);
        }

        static void CheckConfig()
        {
            string[] ro = new string[] { Listed };
            string[][] pairs = new string[][]
            {
                new string[] { "create", So }, new string[] { "update", So }, new string[] { "close", So },
                new string[] { "verify", So }, new string[] { "verify", Dl }, new string[] { "generate", Dl },
                new string[] { "verify", Inv }, new string[] { "generate", Inv },
                new string[] { "delete", So }, new string[] { "delete", Dl },
                new string[] { "update", Dl }, new string[] { "generate", Out },
                new string[] { "update", Out }, new string[] { "verify", Out }, new string[] { "delete", Out },
                new string[] { "delete", Inv }
            };
            for (int i = 0; i < pairs.Length; i++)
            {
                ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(Rule(pairs[i][0], pairs[i][1]), ro);
                Expect("rov parse " + pairs[i][0] + " " + pairs[i][1], rules.Length == 1 && rules[0].Type == "vouchers"
                    && rules[0].Op == pairs[i][0] && rules[0].Voucher == pairs[i][1] && rules[0].Archives == null);
                ReadOnlyExceptionSelfTest.ExpectError("rov missing " + pairs[i][0], Rule(pairs[i][0], null), ro, "必须给出");
            }
            ExpectError("rov create dispatch", Rule("create", Dl), "目前只允许");
            ExpectError("rov generate sale_order", Rule("generate", So), "目前只允许");
            ExpectError("rov create sale_invoice", Rule("create", Inv), "目前只允许");
            ExpectError("rov close sale_invoice", Rule("close", Inv), "目前只允许");
            ExpectError("rov update sale_invoice", Rule("update", Inv), "目前只允许");
            ExpectError("rov update sale_return", Rule("update", "sale_return"), "目前只允许");
            ExpectError("rov case", Rule("create", "Sale_Order"), "目前只允许");
            ExpectError("rov empty", Rule("create", ""), "目前只允许");
            Dictionary<string, object> number = Rule("create", null);
            number["voucher"] = 1;
            ExpectError("rov number", number, "目前只允许");
            ExpectError("rov head_fix other", Rule(VoucherHeadFix.Op, So), "目前只允许");
            ExpectError("rov delete purchase_order", Rule("delete", Po), "目前只允许");
            ExpectError("rov delete case", Rule("delete", "Dispatch"), "目前只允许");
            ExpectError("rov Delete op", Rule("Delete", So), VoucherHeadFix.Op);
            ExpectError("rov lock op", Rule("lock", So), VoucherHeadFix.Op);
            Dictionary<string, object> arc = Rule("create", So);
            arc["archives"] = new object[] { "customer" };
            ExpectError("rov archives key", arc, "只能用于");
            Dictionary<string, object> onArchives = ReadOnlyGateSelfTest.RuleDict();
            onArchives["voucher"] = So;
            ExpectError("rov voucher on archives", onArchives, "只能用于 type=vouchers");
            Expect("rov head_fix voucher", ReadOnlyExceptionSelfTest.Parse(Rule(VoucherHeadFix.Op, Dl), ro)[0].Voucher == Dl);
            Expect("rov so_defines fixed", ReadOnlyExceptionSelfTest.Parse(Rule(VoucherSoDefines.Op, null), ro)[0].Voucher == null);
        }

        // 每一对：放行列出的操作员（不分大小写）和预演；其它操作员、账套、单据类型、路径一律拒绝。
        static void CheckPairs()
        {
            CheckPair("create", So, null);
            CheckPair("update", So, null);
            CheckPair("close", So, "close");
            CheckPair("verify", So, "verify");
            CheckPair("verify", So, "unverify");
            CheckPair("verify", Dl, "verify");
            CheckPair("verify", Dl, "unverify");
            CheckPair("generate", Dl, null);
            CheckPair("verify", Inv, "verify");
            CheckPair("verify", Inv, "unverify");
            CheckPair("generate", Inv, null);
            CheckPair("delete", So, null);
            CheckPair("delete", Dl, null);
            CheckPair("update", Dl, null);
            CheckPair("generate", Out, null);
            CheckPair("update", Out, null);
            CheckPair("verify", Out, "verify");
            CheckPair("verify", Out, "unverify");
            CheckPair("delete", Out, null);
            CheckPair("delete", Inv, null);
        }

        static void CheckPair(string op, string kind, string action)
        {
            BridgeConfig cfg = Cfg(op, kind);
            string name = "rov " + op + " " + kind + " " + (action ?? "") + " ";
            string path = Root + op;
            ExpectAdmit(name + "admit", cfg, path, Body(path, Listed, "op009", kind, action, false));
            ExpectAdmit(name + "case", cfg, path, Body(path, Listed, "OP009", kind, action, false));
            ExpectAdmit(name + "dry", cfg, path, Body(path, Listed, "op009", kind, action, true));
            ExpectRefused(name + "operator", cfg, path, Body(path, Listed, "op001", kind, action, false));
            ExpectRefused(name + "account", cfg, path, Body(path, ReadOnlyGateSelfTest.ExtraAcc, "op009", kind, action, false));
            ExpectRefused(name + "type", cfg, path, Body(path, Listed, "op009", "purchase_order", action, false));
            ExpectRefused(name + "no type", cfg, path, Body(path, Listed, "op009", null, action, false));
            string[] others = new string[] { "create", "update", "close", "verify", "generate", "delete", "lock" };
            for (int i = 0; i < others.Length; i++)
            {
                if (others[i] != op)
                {
                    string other = Root + others[i];
                    ExpectRefused(name + others[i], cfg, other, Body(other, Listed, "op009", kind, ActionOf(others[i]), false));
                }
            }
        }

        // create + sale_order 不开放发货单新增及其预演；verify 只开放列出的单据类型；close 不开放打开；旧版审核路由仍拒绝。
        static void CheckNarrow()
        {
            string create = Root + "create";
            BridgeConfig so = Cfg("create", So);
            ExpectRefused("rov create dispatch", so, create, Body(create, Listed, "op009", Dl, null, false));
            ExpectRefused("rov create dispatch dry", so, create, Body(create, Listed, "op009", Dl, null, true));
            ExpectRefused("rov create case", so, create, Body(create, Listed, "op009", "Sale_Order", null, false));
            string verify = Root + "verify";
            ExpectRefused("rov verify so only", Cfg("verify", So), verify, Body(verify, Listed, "op009", Dl, "verify", false));
            ExpectRefused("rov verify dl only", Cfg("verify", Dl), verify, Body(verify, Listed, "op009", So, "verify", false));
            ExpectRefused("rov verify other action", Cfg("verify", So), verify, Body(verify, Listed, "op009", So, "close", false));
            string close = Root + "close";
            ExpectRefused("rov close open", Cfg("close", So), close, Body(close, Listed, "op009", So, "open", false));
            BridgeConfig all = Cfg("verify", So);
            ExpectRefused("rov legacy so", all, "/u8co/v1/sale-orders/verify", Legacy("verify"));
            ExpectRefused("rov legacy dl", Cfg("verify", Dl), "/u8co/v1/dispatches/verify", Legacy("verify"));
            // 销售发票：verify 只是复核，应收审核 / 弃审不放行；只开放发票时不连带放行发货单。
            BridgeConfig inv = Cfg("verify", Inv);
            ExpectRefused("rov verify inv arap", inv, verify, Body(verify, Listed, "op009", Inv, "arap_verify", false));
            ExpectRefused("rov verify inv arap undo", inv, verify, Body(verify, Listed, "op009", Inv, "arap_unverify", false));
            ExpectRefused("rov verify inv no dl", inv, verify, Body(verify, Listed, "op009", Dl, "verify", false));
            ExpectRefused("rov verify dl no inv", Cfg("verify", Dl), verify, Body(verify, Listed, "op009", Inv, "verify", false));
            // 销售出库单：审核与修改互不连带，发货单的审核不连带放行销售出库单。
            ExpectRefused("rov verify out no update", Cfg("verify", Out), Root + "update",
                Body(Root + "update", Listed, "op009", Out, null, false));
            ExpectRefused("rov update out no verify", Cfg("update", Out), verify, Body(verify, Listed, "op009", Out, "verify", false));
            ExpectRefused("rov verify dl no out", Cfg("verify", Dl), verify, Body(verify, Listed, "op009", Out, "verify", false));
            ExpectRefused("rov verify out arap", Cfg("verify", Out), verify, Body(verify, Listed, "op009", Out, "arap_verify", false));
            // 删除：只开放列出的单据类型；配了销售订单不连带放行发货单、销售发票（含预演），反之亦然；
            // 销售出库单与发货单的删除互不连带。
            string delete = Root + "delete";
            BridgeConfig delSo = Cfg("delete", So);
            ExpectRefused("rov delete so no dl", delSo, delete, Body(delete, Listed, "op009", Dl, null, false));
            ExpectRefused("rov delete so no dl dry", delSo, delete, Body(delete, Listed, "op009", Dl, null, true));
            ExpectRefused("rov delete so no inv", delSo, delete, Body(delete, Listed, "op009", Inv, null, false));
            ExpectRefused("rov delete so no inv dry", delSo, delete, Body(delete, Listed, "op009", Inv, null, true));
            ExpectRefused("rov delete dl no so", Cfg("delete", Dl), delete, Body(delete, Listed, "op009", So, null, false));
            ExpectRefused("rov delete case", delSo, delete, Body(delete, Listed, "op009", "Sale_Order", null, false));
            ExpectRefused("rov delete out no inv", Cfg("delete", Out), delete, Body(delete, Listed, "op009", Inv, null, false));
            ExpectRefused("rov delete dl no out", Cfg("delete", Dl), delete, Body(delete, Listed, "op009", Out, null, false));
            ExpectRefused("rov delete so no out", delSo, delete, Body(delete, Listed, "op009", Out, null, false));
            // 销售发票删除与出库单删除、发票的复核 / 生单互不连带（撤回发票的弃复另走 verify 规则）。
            ExpectRefused("rov delete inv no out", Cfg("delete", Inv), delete, Body(delete, Listed, "op009", Out, null, false));
            ExpectRefused("rov verify inv no delete", Cfg("verify", Inv), delete, Body(delete, Listed, "op009", Inv, null, false));
            ExpectRefused("rov gen inv no delete", Cfg("generate", Inv), delete, Body(delete, Listed, "op009", Inv, null, false));
            ExpectRefused("rov delete inv no unverify", Cfg("delete", Inv), verify,
                Body(verify, Listed, "op009", Inv, "unverify", false));
        }

        // generate：source_type 省略或为 sale_order 放行，其它来源（含大小写不同、null）拒绝。
        static void CheckGenerate()
        {
            BridgeConfig cfg = Cfg("generate", Dl);
            string path = Root + "generate";
            ExpectAdmit("rov gen source", cfg, path, GenBody(So));
            string[] bad = new string[] { "sale_return", "dispatch", "Sale_Order", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                ExpectRefused("rov gen source " + bad[i], cfg, path, GenBody(bad[i]));
            }
            ExpectRefused("rov gen source null", cfg, path, GenBody(null));
            // 销售发票参照发货单：source_type 省略或 dispatch、单张或 sources 放行；参照退货单、红冲蓝字、别的来源拒绝；
            // 开放发货单生单不连带放行发票，反之亦然。
            BridgeConfig inv = Cfg("generate", Inv);
            ExpectAdmit("rov gen inv omit", inv, path, GenBody(Inv, null, false));
            ExpectAdmit("rov gen inv dispatch", inv, path, GenBody(Inv, Dl, false));
            ExpectAdmit("rov gen inv sources", inv, path, GenBody(Inv, Dl, true));
            ExpectAdmit("rov gen inv sources omit", inv, path, GenBody(Inv, null, true));
            string[] invBad = new string[] { "sale_return", "sale_invoice", "sale_order", "Dispatch", "" };
            for (int i = 0; i < invBad.Length; i++)
            {
                ExpectRefused("rov gen inv source " + invBad[i], inv, path, GenBody(Inv, invBad[i], false));
            }
            ExpectRefused("rov gen inv not dl", inv, path, GenBody(Dl, null, false));
            ExpectRefused("rov gen dl not inv", cfg, path, GenBody(Inv, null, false));
            ExpectRefused("rov gen dl not inv sources", cfg, path, GenBody(Inv, Dl, true));
        }

        // 销售出库单：source_type 省略或 dispatch 放行，参照退货单（红字出库）与其它来源拒绝；与发货单、发票的生单互不连带。
        static void CheckGenerateOut()
        {
            BridgeConfig cfg = Cfg("generate", Out);
            string path = Root + "generate";
            ExpectAdmit("rov gen out omit", cfg, path, GenBody(Out, null, false));
            ExpectAdmit("rov gen out dispatch", cfg, path, GenBody(Out, Dl, false));
            string[] bad = new string[] { "sale_return", "sale_order", "Dispatch", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                ExpectRefused("rov gen out source " + bad[i], cfg, path, GenBody(Out, bad[i], false));
            }
            ExpectRefused("rov gen out source null", cfg, path, NullSource(Out));
            ExpectRefused("rov gen out not dl", cfg, path, GenBody(Dl, null, false));
            ExpectRefused("rov gen out not inv", cfg, path, GenBody(Inv, null, false));
            ExpectRefused("rov gen dl not out", Cfg("generate", Dl), path, GenBody(Out, null, false));
            ExpectRefused("rov gen inv not out", Cfg("generate", Inv), path, GenBody(Out, Dl, false));
            string update = Root + "update";
            ExpectRefused("rov update dl not so", Cfg("update", Dl), update, Body(update, Listed, "op009", So, null, false));
            ExpectRefused("rov update so not dl", Cfg("update", So), update, Body(update, Listed, "op009", Dl, null, false));
        }

        // 直接构造的规则：未登记的 op、缺 voucher、voucher 不在该行里、带 archives 一律不放行。
        static void CheckForged()
        {
            string create = Root + "create";
            byte[] body = Body(create, Listed, "op009", So, null, false);
            ExpectRefused("rov forged no voucher", Cfg("create", null), create, body);
            ExpectRefused("rov forged dispatch", Cfg("create", Dl), create, Body(create, Listed, "op009", Dl, null, false));
            string delete = Root + "delete";
            ExpectRefused("rov forged delete po", Cfg("delete", Po), delete, Body(delete, Listed, "op009", Po, null, false));
            ExpectRefused("rov forged delete no voucher", Cfg("delete", null), delete, Body(delete, Listed, "op009", So, null, false));
            string lockPath = Root + "lock";
            ExpectRefused("rov forged lock", Cfg("lock", So), lockPath, Body(lockPath, Listed, "op009", So, "lock", false));
            BridgeConfig arc = Cfg("create", So);
            arc.ReadOnlyExceptions[0].Archives = new string[] { "customer" };
            ExpectRefused("rov forged archives", arc, create, body);
        }

        static void CheckPost()
        {
            ExpectPost("rov post create", Cfg("create", So), Ask("create", So, null, null), true);
            ExpectPost("rov post create dispatch", Cfg("create", So), Ask("create", Dl, null, null), false);
            ExpectPost("rov post unverify", Cfg("verify", So), Ask("verify", So, "unverify", null), true);
            ExpectPost("rov post close open", Cfg("close", So), Ask("close", So, "open", null), false);
            ExpectPost("rov post gen", Cfg("generate", Dl), Ask("generate", Dl, null, So), true);
            ExpectPost("rov post gen other", Cfg("generate", Dl), Ask("generate", Dl, null, "sale_return"), false);
            ExpectPost("rov post gen inv", Cfg("generate", Inv), Ask("generate", Inv, null, Dl), true);
            ExpectPost("rov post gen inv red", Cfg("generate", Inv), Ask("generate", Inv, null, "sale_return"), false);
            ExpectPost("rov post verify inv", Cfg("verify", Inv), Ask("verify", Inv, "verify", null), true);
            ExpectPost("rov post verify inv arap", Cfg("verify", Inv), Ask("verify", Inv, "arap_verify", null), false);
            ExpectPost("rov post delete so", Cfg("delete", So), Ask("delete", So, null, null), true);
            ExpectPost("rov post delete dl", Cfg("delete", Dl), Ask("delete", Dl, null, null), true);
            ExpectPost("rov post delete so no dl", Cfg("delete", So), Ask("delete", Dl, null, null), false);
            ExpectPost("rov post delete inv", Cfg("delete", So), Ask("delete", Inv, null, null), false);
            ExpectPost("rov post delete inv own", Cfg("delete", Inv), Ask("delete", Inv, null, null), true);
            ExpectPost("rov post update dl", Cfg("update", Dl), Ask("update", Dl, null, null), true);
            ExpectPost("rov post gen out", Cfg("generate", Out), Ask("generate", Out, null, Dl), true);
            ExpectPost("rov post gen out red", Cfg("generate", Out), Ask("generate", Out, null, "sale_return"), false);
        }

        // 入队后自检的一次请求：路由的 op、请求体 type、action、source_type（后两者 null 表示不带）。
        sealed class PostAsk
        {
            public string Op;
            public string Kind;
            public string Action;
            public string Source;
        }

        static PostAsk Ask(string op, string kind, string action, string source)
        {
            PostAsk ask = new PostAsk();
            ask.Op = op;
            ask.Kind = kind;
            ask.Action = action;
            ask.Source = source;
            return ask;
        }

        static void ExpectPost(string name, BridgeConfig cfg, PostAsk ask, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Root + ask.Op, null);
            item.Body["type"] = ask.Kind;
            if (ask.Action != null)
            {
                item.Body["action"] = ask.Action;
            }
            if (ask.Source != null)
            {
                item.Body["source_type"] = ask.Source;
            }
            string code = null;
            try
            {
                WriteClassGate.Post(item);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            Expect(name, ok ? code == null && item.Policy == ReadOnlyGate.ExceptionCode
                : code == ReadOnlyGate.Code && item.Policy == ReadOnlyGate.Code);
        }

        static void CheckHealth()
        {
            try
            {
                ReadOnlyGate.Configure(Cfg("create", So));
                string json = ReadOnlyGate.HealthFragment();
                Expect("rov health", json.IndexOf("\"op\":\"create\",\"voucher\":\"sale_order\"", StringComparison.Ordinal) >= 0);
                Dictionary<string, object> map = (Dictionary<string, object>)ReadOnlyGate.ExceptionSummaries()[0];
                Expect("rov summary", (string)map["voucher"] == So);
                ReadOnlyGate.Configure(Cfg(VoucherHeadFix.Op, null));
                Expect("rov health fixed", ReadOnlyGate.HealthFragment().IndexOf("\"voucher\"", StringComparison.Ordinal) < 0);
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        static string ActionOf(string op)
        {
            if (op == "verify" || op == "close" || op == "lock")
            {
                return op;
            }
            return null;
        }

        internal static Dictionary<string, object> Rule(string op, string voucher)
        {
            Dictionary<string, object> rule = ReadOnlyGateSelfTest.RuleDict();
            rule["type"] = "vouchers";
            rule["op"] = op;
            if (voucher != null)
            {
                rule["voucher"] = voucher;
            }
            return rule;
        }

        internal static void ExpectError(string name, Dictionary<string, object> rule, string text)
        {
            ReadOnlyExceptionSelfTest.ExpectError(name, rule, new string[] { Listed }, text);
        }

        internal static BridgeConfig Cfg(string op, string voucher)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Operators = new string[] { "op009" };
            rule.Type = "vouchers";
            rule.Op = op;
            rule.Voucher = voucher;
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
            return cfg;
        }

        internal static void ExpectAdmit(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode);
        }

        internal static void ExpectRefused(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code);
        }

        // 只带该路由允许的键（Requests.RouteSpecs）；口令故意解不开：放行时在解密处 400，拒绝发生在解密之前。
        internal static byte[] Body(string path, string acc, string user, string type, string action, bool dry)
        {
            Dictionary<string, object> body = Login(acc, user);
            if (type != null)
            {
                body["type"] = type;
            }
            if (path != Root + "create")
            {
                body["id"] = 7;
            }
            if (action != null)
            {
                body["action"] = action;
            }
            if (dry)
            {
                body[DryRunReq.Field] = true;
            }
            return Encode(body);
        }

        static byte[] GenBody(string source)
        {
            Dictionary<string, object> body = Login(Listed, "op009");
            body["type"] = Dl;
            body["id"] = 7;
            body["source_type"] = source;
            return Encode(body);
        }

        // source 为 null 时不带 source_type；sources 为 true 时用多来源形状（不带 id）。
        internal static byte[] GenBody(string kind, string source, bool sources)
        {
            Dictionary<string, object> body = Login(Listed, "op009");
            body["type"] = kind;
            if (sources)
            {
                Dictionary<string, object> line = new Dictionary<string, object>();
                line["source_line_id"] = 11;
                line["quantity"] = 1;
                Dictionary<string, object> one = new Dictionary<string, object>();
                one["id"] = 7;
                one["lines"] = new object[] { line };
                body[SaleInvSources.Field] = new object[] { one };
            }
            else
            {
                body["id"] = 7;
            }
            if (source != null)
            {
                body["source_type"] = source;
            }
            return Encode(body);
        }

        // 显式 "source_type": null（不等于省略）。
        internal static byte[] NullSource(string kind)
        {
            Dictionary<string, object> body = Login(Listed, "op009");
            body["type"] = kind;
            body["id"] = 7;
            body["source_type"] = null;
            return Encode(body);
        }

        static byte[] Legacy(string action)
        {
            Dictionary<string, object> body = Login(Listed, "op009");
            body["id"] = 7;
            body["action"] = action;
            return Encode(body);
        }

        static Dictionary<string, object> Login(string acc, string user)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = acc;
            body["year"] = "2026";
            body["operator"] = user;
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            return body;
        }

        static byte[] Encode(Dictionary<string, object> body)
        {
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        }

        static void Expect(string name, bool ok)
        {
            ReadOnlyGateSelfTest.Expect(name, ok);
        }
    }
}

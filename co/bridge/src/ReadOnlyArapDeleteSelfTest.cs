using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外 type=arap op=voucher_delete 与取消制单写入策略（含 with_arap_unverify 连带弃审）。
    // 由 ReadOnlyExceptionArapSelfTest 调用。与 API tests/test_readonly_exceptions_arap_voucher_delete.py 同一组用例。
    internal static class ReadOnlyArapDeleteSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string DropOp = ReadOnlyArapOps.VoucherDelete;
        const string SaleInv = "sale_invoice";
        const string PurInv = "purchase_invoice";
        const string Ar = "ar_receipt";
        const string Ap = "ap_payment";
        const string App = "app-a";

        public static void Run()
        {
            CheckConfig();
            CheckGate();
            CheckWithUnverify();
            CheckRefused();
            CheckPolicy();
        }

        // 取消制单的配置：voucher 只收 sale_invoice / purchase_invoice，callers 与 operators 都可以写。
        static void CheckConfig()
        {
            CheckConfigParse();
            CheckConfigKinds();
        }

        static void CheckConfigParse()
        {
            string[] ro = new string[] { Listed };
            ReadOnlyExceptionRule[] arRules = ReadOnlyExceptionSelfTest.Parse(Rule(DropOp, SaleInv), ro);
            Expect("roap drop parse sale", arRules.Length == 1 && arRules[0].Op == DropOp && arRules[0].Voucher == SaleInv);
            Expect("roap drop parse sale caller", arRules[0].Callers[0] == App && arRules[0].Archives == null);
            ReadOnlyExceptionRule[] apRules = ReadOnlyExceptionSelfTest.Parse(Rule(DropOp, PurInv), ro);
            Expect("roap drop parse purchase", apRules.Length == 1 && apRules[0].Op == DropOp && apRules[0].Voucher == PurInv);
            Dictionary<string, object> byOperator = Rule(DropOp, SaleInv);
            byOperator.Remove("callers");
            byOperator["operators"] = new object[] { "op009" };
            Expect("roap drop parse operators", ReadOnlyExceptionSelfTest.Parse(byOperator, ro)[0].Operators[0] == "op009");
        }

        static void CheckConfigKinds()
        {
            string[] bad = new string[] { Ar, Ap, "SALE_INVOICE", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                ExpectError("roap drop voucher " + i.ToString(), Rule(DropOp, bad[i]), "voucher 在 type=arap 的 op=voucher_delete");
            }
            ExpectError("roap drop voucher missing", Rule(DropOp, null), "voucher 在 type=arap 时必须给出");
            Expect("roap drop kinds", ReadOnlyArapOps.IsKind(DropOp, SaleInv) && ReadOnlyArapOps.IsKind(DropOp, PurInv)
                && !ReadOnlyArapOps.IsKind(DropOp, Ar));
            Expect("roap drop wiring", ConfigRulesReadOnly.CallerAllowed("arap", DropOp)
                && ReadOnlyArapOps.PathOf(DropOp) == Requests.ArapVoucherDropPath);
        }

        // 取消制单放行：sale_invoice（AR）与 purchase_invoice（AP），callers 与 operators，预演与幂等键。
        static void CheckGate()
        {
            string path = Requests.ArapVoucherDropPath;
            BridgeConfig arCfg = Cfg(MakeDropRule(SaleInv, true));
            ExpectAdmit("roap drop sale caller", arCfg, Encode(DropMap("op001", "AR", SaleInv, App, null)), ReadOnlyGate.MatchCaller);
            ExpectAdmit("roap drop sale false", arCfg, Encode(DropMap("op001", "AR", SaleInv, App, false)), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> dry = DropMap("op001", "AR", SaleInv, App, null);
            dry["dry_run"] = true;
            ExpectAdmit("roap drop sale dry", arCfg, Encode(dry), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> idem = DropMap("op001", "AR", SaleInv, App, null);
            idem["idempotency_key"] = "replay-drop-1";
            ExpectAdmit("roap drop sale idem", arCfg, Encode(idem), ReadOnlyGate.MatchCaller);
            BridgeConfig apCfg = Cfg(MakeDropRule(PurInv, true));
            ExpectAdmit("roap drop pur caller", apCfg, Encode(DropMap("op001", "AP", PurInv, App, null)), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(MakeDropRule(SaleInv, false));
            ExpectAdmit("roap drop operator", ops, Encode(DropMap("OP009", "AR", SaleInv, null, null)), ReadOnlyGate.MatchOperator);
            ExpectRefused("roap drop operator other", ops, path, Encode(DropMap("op001", "AR", SaleInv, App, null)));
            ExpectPost("roap drop post sale", arCfg, App, DropMap("op001", "AR", SaleInv, App, null), true);
            ExpectPost("roap drop post pur", apCfg, App, DropMap("op001", "AP", PurInv, App, null), true);
        }

        // with_arap_unverify: true 须同时命中同类型的 vouchers/arap_unverify 例外（正式与预演均可，支持混配）。
        static void CheckWithUnverify()
        {
            string path = Requests.ArapVoucherDropPath;
            BridgeConfig bothAr = Cfg(MakeDropRule(SaleInv, true), MakeUnverifyRule(SaleInv, true));
            ExpectAdmit("roap drop unverify sale", bothAr, Encode(DropMap("op001", "AR", SaleInv, App, true)), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> dryBoth = DropMap("op001", "AR", SaleInv, App, true);
            dryBoth["dry_run"] = true;
            ExpectAdmit("roap drop unverify sale dry", bothAr, Encode(dryBoth), ReadOnlyGate.MatchCaller);
            ExpectPost("roap drop post unverify sale", bothAr, App, DropMap("op001", "AR", SaleInv, App, true), true);
            BridgeConfig bothAp = Cfg(MakeDropRule(PurInv, true), MakeUnverifyRule(PurInv, true));
            ExpectAdmit("roap drop unverify pur", bothAp, Encode(DropMap("op001", "AP", PurInv, App, true)), ReadOnlyGate.MatchCaller);
            ExpectPost("roap drop post unverify pur", bothAp, App, DropMap("op001", "AP", PurInv, App, true), true);
            BridgeConfig mixed = Cfg(MakeDropRule(SaleInv, false), MakeUnverifyRule(SaleInv, true));
            ExpectAdmit("roap drop unverify mixed", mixed, Encode(DropMap("op009", "AR", SaleInv, App, true)), ReadOnlyGate.MatchOperator);
            // 缺 arap_unverify 规则、错单据类型、或用 arap_verify / verify 顶替，都 403。
            BridgeConfig arCfg = Cfg(MakeDropRule(SaleInv, true));
            ExpectRefused("roap drop unverify missing", arCfg, path, Encode(DropMap("op001", "AR", SaleInv, App, true)));
            ExpectPost("roap drop post unverify missing", arCfg, App, DropMap("op001", "AR", SaleInv, App, true), false);
            ExpectRefused("roap drop unverify wrong kind", Cfg(MakeDropRule(SaleInv, true), MakeUnverifyRule(PurInv, true)),
                path, Encode(DropMap("op001", "AR", SaleInv, App, true)));
            ReadOnlyExceptionRule av = MakeUnverifyRule(SaleInv, true);
            av.Op = ReadOnlyVoucherOps.ArapVerify;
            ExpectRefused("roap drop unverify arap_verify", Cfg(MakeDropRule(SaleInv, true), av),
                path, Encode(DropMap("op001", "AR", SaleInv, App, true)));
            ReadOnlyExceptionRule plain = MakeUnverifyRule(SaleInv, true);
            plain.Op = "verify";
            ExpectRefused("roap drop unverify plain verify", Cfg(MakeDropRule(SaleInv, true), plain),
                path, Encode(DropMap("op001", "AR", SaleInv, App, true)));
            ExpectRefused("roap drop unverify only", Cfg(MakeUnverifyRule(SaleInv, true)),
                path, Encode(DropMap("op001", "AR", SaleInv, App, true)));
        }

        // 取消制单拒绝：缺 type、错 side / type、非布尔 with_arap_unverify、不连带放行制单 / 重做。
        static void CheckRefused()
        {
            string path = Requests.ArapVoucherDropPath;
            BridgeConfig arCfg = Cfg(MakeDropRule(SaleInv, true));
            ExpectRefused("roap drop no type", arCfg, path, Encode(DropMap("op001", "AR", null, App, null)));
            ExpectRefused("roap drop wrong flag", arCfg, path, Encode(DropMap("op001", "AP", SaleInv, App, null)));
            ExpectRefused("roap drop other kind", arCfg, path, Encode(DropMap("op001", "AP", PurInv, App, null)));
            ExpectRefused("roap drop ar_receipt", arCfg, path, Encode(DropMap("op001", "AR", Ar, App, null)));
            ExpectRefused("roap drop case", arCfg, path, Encode(DropMap("op001", "AR", "Sale_Invoice", App, null)));
            ExpectRefused("roap drop bad unverify str", arCfg, path, Encode(DropMap("op001", "AR", SaleInv, App, "true")));
            ExpectRefused("roap drop bad unverify int", arCfg, path, Encode(DropMap("op001", "AR", SaleInv, App, 1)));
            Dictionary<string, object> make = Common("op001", App);
            make["flag"] = "AR";
            make["type"] = SaleInv;
            make["id"] = 7;
            ExpectRefused("roap drop no voucher", arCfg, Requests.ArapVoucherPath, Encode(make));
            ExpectRefused("roap drop no redo", arCfg, Requests.ArapVoucherRedoPath, Encode(DropMap("op001", "AR", SaleInv, App, null)));
            Expect("roap drop trailing slash", !ReadOnlyArapOps.Covers(MakeDropRule(SaleInv, true), path + "/", "arap", DropOp,
                DropMap("op001", "AR", SaleInv, App, null)));
            ExpectRefused("roap drop forged kind", Cfg(MakeDropRule(Ar, true)), path, Encode(DropMap("op001", "AR", Ar, App, null)));
        }

        // 取消制单写入策略：独立 op voucher_delete；带 with_arap_unverify: true 时连带要求 (<type>, unverify)。
        static void CheckPolicy()
        {
            WritePolicy.ResetForTest();
            try
            {
                WritePolicy.Apply(PolicyJson("{\"type\":\"arap\",\"ops\":[\"other\"]}"), DateTime.UtcNow);
                Dictionary<string, object> plain = PolicyBody("AR", SaleInv, null);
                Expect("drop policy other denied", PreCode(plain) == "write_not_allowed");
                WritePolicy.Apply(PolicyJson("{\"type\":\"arap\",\"ops\":[\"voucher_delete\"]}"), DateTime.UtcNow);
                Expect("drop policy plain allow", PreCode(plain) == null);
                Dictionary<string, object> saleBoth = PolicyBody("AR", SaleInv, true);
                Expect("drop policy sale denied", PreCode(saleBoth) == "write_not_allowed");
                Expect("drop policy post sale denied", PostCode(saleBoth) == "write_not_allowed");
                WritePolicy.Apply(PolicyJson("{\"type\":\"arap\",\"ops\":[\"voucher_delete\"]},{\"type\":\"sale_invoice\",\"ops\":[\"unverify\"]}"),
                    DateTime.UtcNow);
                Expect("drop policy sale allow", PreCode(saleBoth) == null && PostCode(saleBoth) == null);
                Dictionary<string, object> purBoth = PolicyBody("AP", PurInv, true);
                Expect("drop policy pur denied under sale", PreCode(purBoth) == "write_not_allowed");
                WritePolicy.Apply(PolicyJson("{\"type\":\"arap\",\"ops\":[\"voucher_delete\"]},{\"type\":\"purchase_invoice\",\"ops\":[\"unverify\"]}"),
                    DateTime.UtcNow);
                Expect("drop policy pur allow", PreCode(purBoth) == null && PostCode(purBoth) == null);
            }
            finally
            {
                WritePolicy.ResetForTest();
            }
        }

        static string PolicyJson(string allow)
        {
            return "{\"version\":1,\"accounts\":{\"801\":{\"allow\":[" + allow + "]}}}";
        }

        static Dictionary<string, object> PolicyBody(string flag, string kind, object withUnverify)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["flag"] = flag;
            body["pz_id"] = flag + "0000000000001";
            body["type"] = kind;
            if (withUnverify != null)
            {
                body[ArapVoucherDrop.WithUnverifyField] = withUnverify;
            }
            return body;
        }

        static string PreCode(Dictionary<string, object> body)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = Requests.ArapVoucherDropPath;
            try
            {
                WriteClassGate.Pre(null, body, draft, "801", "op001");
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Code;
            }
        }

        static string PostCode(Dictionary<string, object> body)
        {
            WorkItem item = new WorkItem();
            item.Config = new BridgeConfig();
            item.Path = Requests.ArapVoucherDropPath;
            item.Body = body;
            item.Acc = "801";
            item.Operator = "op001";
            try
            {
                WriteClassGate.Post(item);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Code;
            }
        }

        static Dictionary<string, object> Rule(string op, string voucher)
        {
            Dictionary<string, object> rule = new Dictionary<string, object>();
            rule["accounts"] = new object[] { Listed };
            rule["callers"] = new object[] { App };
            rule["type"] = "arap";
            rule["op"] = op;
            if (voucher != null)
            {
                rule["voucher"] = voucher;
            }
            return rule;
        }

        static ReadOnlyExceptionRule MakeDropRule(string voucher, bool byCaller)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Callers = byCaller ? new string[] { App } : null;
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Type = "arap";
            rule.Op = DropOp;
            rule.Voucher = voucher;
            return rule;
        }

        static ReadOnlyExceptionRule MakeUnverifyRule(string voucher, bool byCaller)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Callers = byCaller ? new string[] { App } : null;
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Type = ConfigRulesReadOnly.TypeVouchers;
            rule.Op = ReadOnlyVoucherOps.ArapUnverify;
            rule.Voucher = voucher;
            return rule;
        }

        static BridgeConfig Cfg(params ReadOnlyExceptionRule[] rules)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            cfg.ReadOnlyExceptions = rules;
            return cfg;
        }

        static Dictionary<string, object> DropMap(string user, string flag, string kind, string trust, object withUnverify)
        {
            Dictionary<string, object> body = Common(user, trust);
            body["flag"] = flag;
            body["pz_id"] = (flag == "AP" ? "AP" : "AR") + "0000000000001";
            if (kind != null)
            {
                body["type"] = kind;
            }
            if (withUnverify != null)
            {
                body[ArapVoucherDrop.WithUnverifyField] = withUnverify;
            }
            return body;
        }

        static Dictionary<string, object> Common(string user, string trust)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = Listed;
            body["year"] = "2026";
            body["operator"] = user;
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            if (trust != null)
            {
                body[IdemReq.TrustField] = trust;
                body[IdemReq.CallerField] = trust + ":client-a";
            }
            return body;
        }

        static void ExpectAdmit(string name, BridgeConfig cfg, byte[] body, string kind)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Requests.ArapVoucherDropPath, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode && draft.ReadOnlyMatch == kind);
        }

        static void ExpectRefused(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code && string.IsNullOrEmpty(draft.ReadOnlyMatch));
        }

        static void ExpectPost(string name, BridgeConfig cfg, string trust, Dictionary<string, object> body, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Requests.ArapVoucherDropPath, null);
            item.Operator = "op001";
            item.Trust = trust;
            item.Body = body;
            string code = null;
            try
            {
                WriteClassGate.Post(item);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            Expect(name, ok ? code == null && item.Policy == ReadOnlyGate.ExceptionCode && item.ReadOnlyMatch == ReadOnlyGate.MatchCaller
                : code == ReadOnlyGate.Code && item.Policy == ReadOnlyGate.Code && item.ReadOnlyMatch == "");
        }

        static void ExpectError(string name, Dictionary<string, object> rule, string text)
        {
            ReadOnlyExceptionSelfTest.ExpectError(name, rule, new string[] { Listed }, text);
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

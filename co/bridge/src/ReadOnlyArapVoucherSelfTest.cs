using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外 type=arap、op=voucher（制单 arap/voucher，由 ReadOnlyGateSelfTest 调用）：
    // 配置：voucher 必须写且是 VoucherKinds 之一（sale_invoice、ar_receipt、purchase_invoice、ap_payment，区分大小写），
    // callers 与 operators 都可以写。闸门：单张（id）与合并制单（ids 每一项 type 相同）都放行，预演同样；别的单据类型、
    // ids 里混入别的类型、取消制单 arap/voucher/delete、处理制单、核销规则下的制单与制单规则下的核销都 403。入队后同样判断。
    // with_arap_verify: true 的制单预演还要是预演，且同一个请求单独发 vouchers/verify action=arap_verify 也会被规则放行
    // （CheckPreAudit、CheckPreAuditRefused、CheckPreAuditShape）；审计 read_only_match 记制单那条的种类。
    // 与 API tests/test_readonly_exceptions_arap_voucher.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyArapVoucherSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Path = Requests.ArapVoucherPath;
        const string Inv = "sale_invoice";
        const string Op = ReadOnlyArapOps.Voucher;
        const string App = "app-a";

        public static void Run()
        {
            CheckParse();
            CheckAdmit();
            CheckRefused();
            CheckOtherRoutes();
            CheckPost();
            CheckPreAudit();
            CheckPreAuditRefused();
            CheckPreAuditShape();
        }

        static void CheckParse()
        {
            string[] ro = new string[] { Listed };
            for (int i = 0; i < ReadOnlyArapOps.VoucherKinds.Length; i++)
            {
                string kind = ReadOnlyArapOps.VoucherKinds[i];
                ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(Rule(kind), ro);
                Expect("roav parse " + kind, rules.Length == 1 && rules[0].Type == "arap" && rules[0].Op == Op
                    && rules[0].Voucher == kind && rules[0].Callers[0] == App);
            }
            string[] bad = new string[] { "ar_bill", "Sale_Invoice", "sale_order", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                ExpectError("roav voucher " + i.ToString(), Rule(bad[i]), "voucher 在 type=arap 的 op=voucher");
            }
            Dictionary<string, object> missing = Rule(Inv);
            missing.Remove("voucher");
            ExpectError("roav voucher missing", missing, "voucher 在 type=arap 时必须给出");
            Dictionary<string, object> byOperator = Rule(Inv);
            byOperator.Remove("callers");
            byOperator["operators"] = new object[] { "op009" };
            Expect("roav parse operators", ReadOnlyExceptionSelfTest.Parse(byOperator, ro)[0].Operators[0] == "op009");
            Expect("roav kinds", ReadOnlyArapOps.IsKind(Op, Inv) && !ReadOnlyArapOps.IsKind("writeoff", Inv));
            Expect("roav kinds closed", !ReadOnlyArapOps.IsKind(Op, "ar_bill") && ReadOnlyArapOps.KindsOf("voucher/delete").Length == 0);
        }

        // 单张、合并制单、预演、按操作员的规则都放行。
        static void CheckAdmit()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true));
            ExpectAdmit("roav admit single", cfg, Encode(Single("op001", Inv, App)), ReadOnlyGate.MatchCaller);
            ExpectAdmit("roav admit merge", cfg, Encode(Merge("op002", Inv, Inv)), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> dry = Single("op001", Inv, App);
            dry["dry_run"] = true;
            ExpectAdmit("roav admit dry", cfg, Encode(dry), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(MakeRule(Inv, false));
            ExpectAdmit("roav admit operator", ops, Encode(Single("OP009", Inv, null)), ReadOnlyGate.MatchOperator);
        }

        static void CheckRefused()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true));
            ExpectRefused("roav other kind", cfg, Path, Encode(Single("op001", "ar_receipt", App)));
            ExpectRefused("roav kind case", cfg, Path, Encode(Single("op001", "Sale_Invoice", App)));
            ExpectRefused("roav merge mixed", cfg, Path, Encode(Merge("op001", Inv, "purchase_invoice")));
            Dictionary<string, object> notList = Single("op001", Inv, App);
            notList.Remove("id");
            notList["ids"] = "7,8";
            ExpectRefused("roav ids not list", cfg, Path, Encode(notList));
            ExpectRefused("roav other trust", cfg, Path, Encode(Single("op001", Inv, "tool")));
            ExpectRefused("roav no trust", cfg, Path, Encode(Single("op001", Inv, null)));
            Dictionary<string, object> other = Single("op001", Inv, App);
            other["acc"] = ReadOnlyGateSelfTest.ExtraAcc;
            ExpectRefused("roav other account", cfg, Path, Encode(other));
            ExpectRefused("roav operator other", Cfg(MakeRule(Inv, false)), Path, Encode(Single("op001", Inv, App)));
        }

        // 取消制单、处理制单不开放；核销规则不开放制单，制单规则不开放核销。
        static void CheckOtherRoutes()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true));
            Dictionary<string, object> drop = Common("op001", App);
            drop["flag"] = "AR";
            drop["pz_id"] = "AR0000000000001";
            ExpectRefused("roav drop", cfg, Requests.ArapVoucherDropPath, Encode(drop));
            ReadOnlyExceptionRule wo = MakeRule("ar_receipt", true);
            wo.Op = ReadOnlyArapOps.Writeoff;
            ExpectRefused("roav writeoff rule", Cfg(wo), Path, Encode(Single("op001", "ar_receipt", App)));
            Dictionary<string, object> body = Single("op001", Inv, App);
            Expect("roav exact path", ReadOnlyArapOps.Covers(MakeRule(Inv, true), Path, "arap", Op, body)
                && !ReadOnlyArapOps.Covers(MakeRule(Inv, true), Path + "/", "arap", Op, body)
                && !ReadOnlyArapOps.Covers(MakeRule(Inv, true), ArapProcVoucherReq.Path, "arap", Op, body)
                && !ReadOnlyArapOps.Covers(MakeRule(Inv, true), Path, "arap", "other", body));
            Dictionary<string, object> verifying = Single("op001", Inv, App);
            verifying[ArapVoucherPreAudit.Field] = true;
            // Covers 只看制单本身；with_arap_verify 另由 ReadOnlyGate 要 arap_verify 规则（PreAuditKind）。
            Expect("roav with_arap_verify covers", ReadOnlyArapOps.Covers(MakeRule(Inv, true), Path, "arap", Op, verifying)
                && ReadOnlyArapOps.PreAuditKind(Path, verifying) == Inv);
            verifying[ArapVoucherPreAudit.Field] = false;
            Expect("roav with_arap_verify false", ReadOnlyArapOps.Covers(MakeRule(Inv, true), Path, "arap", Op, verifying)
                && ReadOnlyArapOps.PreAuditKind(Path, verifying) == null);
            verifying[ArapVoucherPreAudit.Field] = true;
            verifying.Remove("type");
            Expect("roav pre audit no type", ReadOnlyArapOps.PreAuditKind(Path, verifying) == "");
            ReadOnlyExceptionRule forged = MakeRule("ar_bill", true);
            Expect("roav forged kind", !ReadOnlyArapOps.Covers(forged, Path, "arap", Op, Single("op001", "ar_bill", App)));
        }

        static void CheckPost()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true));
            ExpectPost("roav post admit", cfg, Single("op001", Inv, App), ReadOnlyGate.MatchCaller);
            ExpectPost("roav post merge", cfg, Merge("op001", Inv, Inv), ReadOnlyGate.MatchCaller);
            ExpectPost("roav post other kind", cfg, Single("op001", "purchase_invoice", App), null);
            ExpectPost("roav post mixed", cfg, Merge("op001", Inv, "ar_receipt"), null);
        }

        // with_arap_verify: true 的预演：制单规则在、且同一个请求单独发 arap_verify 也会放行时放行（callers 规则、
        // operators 规则、两条一个按调用系统一个按操作员；合并制单）；审计记制单那条的种类；入队后同样。
        static void CheckPreAudit()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true), VerifyRule(true, Listed, App));
            ExpectAdmit("roav pre caller", cfg, Encode(VerifyFirst(Single("op001", Inv, App))), ReadOnlyGate.MatchCaller);
            ExpectAdmit("roav pre merge", cfg, Encode(VerifyFirst(Merge("op001", Inv, Inv))), ReadOnlyGate.MatchCaller);
            ExpectPost("roav post pre", cfg, VerifyFirst(Single("op001", Inv, App)), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(MakeRule(Inv, false), VerifyRule(false, Listed, null));
            ExpectAdmit("roav pre operator", ops, Encode(VerifyFirst(Single("OP009", Inv, null))), ReadOnlyGate.MatchOperator);
            ExpectRefused("roav pre operator other", ops, Path, Encode(VerifyFirst(Single("op001", Inv, App))));
            BridgeConfig mixed = Cfg(MakeRule(Inv, true), VerifyRule(false, Listed, null));
            ExpectAdmit("roav pre mixed", mixed, Encode(VerifyFirst(Single("op009", Inv, App))), ReadOnlyGate.MatchCaller);
            ExpectRefused("roav pre mixed other", mixed, Path, Encode(VerifyFirst(Single("op001", Inv, App))));
            BridgeConfig reverse = Cfg(MakeRule(Inv, false), VerifyRule(true, Listed, App));
            ExpectAdmit("roav pre reverse", reverse, Encode(VerifyFirst(Single("op009", Inv, App))), ReadOnlyGate.MatchOperator);
            ExpectRefused("roav pre reverse other trust", reverse, Path,
                Encode(VerifyFirst(Single("op009", Inv, "tool"))));
            ExpectRefused("roav pre reverse no trust", reverse, Path, Encode(VerifyFirst(Single("op009", Inv, null))));
        }

        // 不是预演（不带或 false）、with_arap_verify 不是布尔、复核规则 verify 代替不了 arap_verify、两条的操作员不同都 403。
        static void CheckPreAuditShape()
        {
            BridgeConfig both = Cfg(MakeRule(Inv, true), VerifyRule(true, Listed, App));
            Dictionary<string, object> wet = VerifyFirst(Single("op001", Inv, App));
            wet.Remove(DryRunReq.Field);
            ExpectRefused("roav pre not dry", both, Path, Encode(wet));
            ExpectPost("roav post pre not dry", both, wet, null);
            wet[DryRunReq.Field] = false;
            ExpectRefused("roav pre dry false", both, Path, Encode(wet));
            Dictionary<string, object> text = VerifyFirst(Single("op001", Inv, App));
            text[ArapVoucherPreAudit.Field] = "true";
            ExpectRefused("roav pre flag text", both, Path, Encode(text));
            text[ArapVoucherPreAudit.Field] = 1;
            ExpectRefused("roav pre flag number", both, Path, Encode(text));
            ReadOnlyExceptionRule plain = VerifyRule(true, Listed, App);
            plain.Op = "verify";
            ExpectRefused("roav pre plain verify", Cfg(MakeRule(Inv, true), plain), Path,
                Encode(VerifyFirst(Single("op001", Inv, App))));
            ReadOnlyExceptionRule other = VerifyRule(false, Listed, null);
            other.Operators = new string[] { "op001" };
            BridgeConfig split = Cfg(MakeRule(Inv, false), other);
            ExpectRefused("roav pre split op009", split, Path, Encode(VerifyFirst(Single("op009", Inv, null))));
            ExpectRefused("roav pre split op001", split, Path, Encode(VerifyFirst(Single("op001", Inv, null))));
        }

        // 缺 arap_verify 规则、arap_verify 规则是别的账套或别的调用系统、单据类型不同、合并制单混入别的类型都 403。
        static void CheckPreAuditRefused()
        {
            byte[] body = Encode(VerifyFirst(Single("op001", Inv, App)));
            ExpectRefused("roav pre missing", Cfg(MakeRule(Inv, true)), Path, body);
            ExpectPost("roav post pre missing", Cfg(MakeRule(Inv, true)), VerifyFirst(Single("op001", Inv, App)), null);
            ExpectRefused("roav pre verify only", Cfg(VerifyRule(true, Listed, App)), Path, body);
            ExpectRefused("roav pre other acc", Cfg(MakeRule(Inv, true), VerifyRule(true, ReadOnlyGateSelfTest.ExtraAcc, App)),
                Path, body);
            ExpectRefused("roav pre other caller", Cfg(MakeRule(Inv, true), VerifyRule(true, Listed, "tool")), Path, body);
            BridgeConfig purchase = Cfg(MakeRule("purchase_invoice", true), VerifyRule(true, Listed, App));
            ExpectAdmit("roav pre purchase plain", purchase, Encode(Single("op001", "purchase_invoice", App)),
                ReadOnlyGate.MatchCaller);
            ExpectRefused("roav pre purchase", purchase, Path, Encode(VerifyFirst(Single("op001", "purchase_invoice", App))));
            ReadOnlyExceptionRule puVerify = VerifyRule(true, Listed, App);
            puVerify.Voucher = "purchase_invoice";
            BridgeConfig purchaseBoth = Cfg(MakeRule("purchase_invoice", true), puVerify);
            ExpectAdmit("roav pre purchase with rule", purchaseBoth, Encode(VerifyFirst(Single("op001", "purchase_invoice", App))),
                ReadOnlyGate.MatchCaller);
            BridgeConfig both = Cfg(MakeRule(Inv, true), VerifyRule(true, Listed, App));
            ExpectRefused("roav pre merge mixed", both, Path, Encode(VerifyFirst(Merge("op001", Inv, "purchase_invoice"))));
        }

        static Dictionary<string, object> VerifyFirst(Dictionary<string, object> body)
        {
            body[DryRunReq.Field] = true;
            body[ArapVoucherPreAudit.Field] = true;
            return body;
        }

        // vouchers/arap_verify 规则（销售发票）：按调用系统 caller 或按操作员 op009。
        static ReadOnlyExceptionRule VerifyRule(bool byCaller, string acc, string caller)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { acc };
            rule.Callers = byCaller ? new string[] { caller } : null;
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Type = ConfigRulesReadOnly.TypeVouchers;
            rule.Op = ReadOnlyVoucherOps.ArapVerify;
            rule.Voucher = Inv;
            return rule;
        }

        // kind 为 null 时应被拒（ReadOnlyMatch 为空），否则放行且 ReadOnlyMatch 等于它。请求体 dry_run=true 时按预演入队。
        static void ExpectPost(string name, BridgeConfig cfg, Dictionary<string, object> body, string kind)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Path, null);
            item.Operator = "op001";
            item.Trust = App;
            item.Body = body;
            object dry = Requests.Field(body, DryRunReq.Field);
            item.DryRun = dry is bool && (bool)dry;
            string code = null;
            try
            {
                WriteClassGate.Post(item);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            Expect(name, kind != null
                ? code == null && item.Policy == ReadOnlyGate.ExceptionCode && item.ReadOnlyMatch == kind
                : code == ReadOnlyGate.Code && item.Policy == ReadOnlyGate.Code && string.IsNullOrEmpty(item.ReadOnlyMatch));
        }

        // 放行后在解密口令处 400，审计 policy 记 read_only_exception、read_only_match 记 kind。
        static void ExpectAdmit(string name, BridgeConfig cfg, byte[] body, string kind)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Path, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode && draft.ReadOnlyMatch == kind);
        }

        static void ExpectRefused(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code
                && string.IsNullOrEmpty(draft.ReadOnlyMatch));
        }

        static void ExpectError(string name, Dictionary<string, object> rule, string text)
        {
            ReadOnlyExceptionSelfTest.ExpectError(name, rule, new string[] { Listed }, text);
        }

        static Dictionary<string, object> Rule(string voucher)
        {
            Dictionary<string, object> rule = new Dictionary<string, object>();
            rule["accounts"] = new object[] { Listed };
            rule["callers"] = new object[] { App };
            rule["type"] = "arap";
            rule["op"] = Op;
            rule["voucher"] = voucher;
            return rule;
        }

        static ReadOnlyExceptionRule MakeRule(string voucher, bool byCaller)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Callers = byCaller ? new string[] { App } : null;
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Type = "arap";
            rule.Op = Op;
            rule.Voucher = voucher;
            return rule;
        }

        static BridgeConfig Cfg(params ReadOnlyExceptionRule[] rules)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            cfg.ReadOnlyExceptions = rules;
            return cfg;
        }

        // 单张制单：flag、type、id。
        static Dictionary<string, object> Single(string user, string kind, string trust)
        {
            Dictionary<string, object> body = Common(user, trust);
            body["flag"] = "AR";
            body["type"] = kind;
            body["id"] = 7;
            return body;
        }

        // 合并制单：顶层 type 是 first，ids 两项的 type 分别是 first、second。
        static Dictionary<string, object> Merge(string user, string first, string second)
        {
            Dictionary<string, object> body = Common(user, App);
            body["flag"] = "AR";
            body["type"] = first;
            body["ids"] = new object[] { Ref(first, 7), Ref(second, 8) };
            return body;
        }

        static Dictionary<string, object> Ref(string kind, int id)
        {
            Dictionary<string, object> one = new Dictionary<string, object>();
            one["type"] = kind;
            one["id"] = id;
            return one;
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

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
            ExpectAdmit("roav admit single", cfg, Encode(Single("op001", Inv, App)));
            ExpectAdmit("roav admit merge", cfg, Encode(Merge("op002", Inv, Inv)));
            Dictionary<string, object> dry = Single("op001", Inv, App);
            dry["dry_run"] = true;
            ExpectAdmit("roav admit dry", cfg, Encode(dry));
            BridgeConfig ops = Cfg(MakeRule(Inv, false));
            ExpectAdmit("roav admit operator", ops, Encode(Single("OP009", Inv, null)));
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
            ReadOnlyExceptionRule forged = MakeRule("ar_bill", true);
            Expect("roav forged kind", !ReadOnlyArapOps.Covers(forged, Path, "arap", Op, Single("op001", "ar_bill", App)));
        }

        static void CheckPost()
        {
            BridgeConfig cfg = Cfg(MakeRule(Inv, true));
            ExpectPost("roav post admit", cfg, Single("op001", Inv, App), true);
            ExpectPost("roav post merge", cfg, Merge("op001", Inv, Inv), true);
            ExpectPost("roav post other kind", cfg, Single("op001", "purchase_invoice", App), false);
            ExpectPost("roav post mixed", cfg, Merge("op001", Inv, "ar_receipt"), false);
        }

        static void ExpectPost(string name, BridgeConfig cfg, Dictionary<string, object> body, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Path, null);
            item.Operator = "op001";
            item.Trust = App;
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
            Expect(name, ok ? code == null && item.Policy == ReadOnlyGate.ExceptionCode
                : code == ReadOnlyGate.Code && item.Policy == ReadOnlyGate.Code);
        }

        static void ExpectAdmit(string name, BridgeConfig cfg, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Path, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode);
        }

        static void ExpectRefused(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code);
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

        static BridgeConfig Cfg(ReadOnlyExceptionRule rule)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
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

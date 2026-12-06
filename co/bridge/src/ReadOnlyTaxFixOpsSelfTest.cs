using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外 type=vouchers 的 tax_fix 与 arap_verify（由 ReadOnlyGateSelfTest 调用）：
    // tax_fix：单据类型固定 sale_invoice（voucher 可省，写了须一致），只能写 operators；只放行 vouchers/tax_fix，
    // 不连带放行 vouchers/update、verify。arap_verify：voucher 必须写且只能是 sale_invoice，callers 与 operators 都可以写；
    // 路径是 vouchers/verify，只认 action=arap_verify（arap_unverify、verify、unverify 都拒绝）；verify 规则仍不放行应收审核。
    // 与 API tests/test_readonly_exceptions_tax_fix.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyTaxFixOpsSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Root = ReadOnlyVoucherOps.Root;
        const string Inv = "sale_invoice";
        const string Fix = VoucherTaxFix.Op;
        const string ArapVerify = ReadOnlyVoucherOps.ArapVerify;
        const string App = "app-a";

        public static void Run()
        {
            CheckConfig();
            CheckTaxFix();
            CheckArapVerify();
            CheckPost();
        }

        static void CheckConfig()
        {
            string[] ro = new string[] { Listed };
            Expect("rotf registry", ReadOnlyVoucherOps.VoucherOf(Fix, null) == Inv
                && ReadOnlyVoucherOps.VoucherOf(ArapVerify, Inv) == Inv && ReadOnlyVoucherOps.VoucherOf(ArapVerify, null) == null
                && ReadOnlyVoucherOps.RouteOf(ReadOnlyVoucherOps.Find(ArapVerify)) == "verify"
                && ReadOnlyVoucherOps.RouteOf(ReadOnlyVoucherOps.Find(Fix)) == Fix);
            Expect("rotf fixed", ReadOnlyExceptionSelfTest.Parse(Rule(Fix, null, false), ro)[0].Voucher == null
                && ReadOnlyExceptionSelfTest.Parse(Rule(Fix, Inv, false), ro)[0].Voucher == Inv);
            ExpectError("rotf fix other kind", Rule(Fix, "dispatch", false), "目前只允许");
            ExpectError("rotf fix callers", Rule(Fix, null, true), "callers");
            Expect("rotf arap parse", ReadOnlyExceptionSelfTest.Parse(Rule(ArapVerify, Inv, true), ro)[0].Callers[0] == App
                && ReadOnlyExceptionSelfTest.Parse(Rule(ArapVerify, Inv, false), ro)[0].Operators[0] == "op009");
            ExpectError("rotf arap missing", Rule(ArapVerify, null, true), "必须给出");
            ExpectError("rotf arap dispatch", Rule(ArapVerify, "dispatch", true), "目前只允许");
            ExpectError("rotf arap purchase", Rule(ArapVerify, "purchase_invoice", true), "目前只允许");
            ExpectError("rotf arap_unverify op", Rule("arap_unverify", Inv, true), "op 在 type=vouchers 下目前只允许");
            Expect("rotf caller allowed", ConfigRulesReadOnly.CallerAllowed("vouchers", ArapVerify)
                && !ConfigRulesReadOnly.CallerAllowed("vouchers", Fix));
        }

        // tax_fix：列出的操作员（含预演）放行；别的操作员、账套、单据类型拒绝；update、verify 路径不放行。
        static void CheckTaxFix()
        {
            BridgeConfig cfg = Cfg(Fix, null, false);
            string path = Root + Fix;
            ExpectAdmit("rotf fix admit", cfg, path, FixBody("op009", Inv, false));
            ExpectAdmit("rotf fix case", cfg, path, FixBody("OP009", Inv, false));
            ExpectAdmit("rotf fix dry", cfg, path, FixBody("op009", Inv, true));
            ExpectRefused("rotf fix operator", cfg, path, FixBody("op001", Inv, false));
            ExpectRefused("rotf fix kind", cfg, path, FixBody("op009", "dispatch", false));
            Dictionary<string, object> other = Login("op009", null);
            other["acc"] = ReadOnlyGateSelfTest.ExtraAcc;
            other["type"] = Inv;
            other["id"] = 7;
            ExpectRefused("rotf fix account", cfg, path, Encode(other));
            ExpectRefused("rotf fix update", cfg, Root + "update", Encode(VerifyMap("op009", null)));
            ExpectRefused("rotf fix verify", cfg, Root + "verify", Encode(VerifyMap("op009", "verify")));
            ExpectRefused("rotf update rule", Cfg("update", "dispatch", false), path, FixBody("op009", Inv, false));
        }

        // arap_verify：callers 规则任何操作员都放行 action=arap_verify；arap_unverify、verify 拒绝；verify 规则不放行应收审核。
        static void CheckArapVerify()
        {
            BridgeConfig cfg = Cfg(ArapVerify, Inv, true);
            string verify = Root + "verify";
            ExpectAdmit("rotf arap admit", cfg, verify, Encode(Trusted(VerifyMap("op001", ArapVerify))));
            Dictionary<string, object> dry = Trusted(VerifyMap("op002", ArapVerify));
            dry[DryRunReq.Field] = true;
            ExpectAdmit("rotf arap dry", cfg, verify, Encode(dry));
            ExpectRefused("rotf arap unverify", cfg, verify, Encode(Trusted(VerifyMap("op001", "arap_unverify"))));
            ExpectRefused("rotf arap plain verify", cfg, verify, Encode(Trusted(VerifyMap("op001", "verify"))));
            ExpectRefused("rotf arap no trust", cfg, verify, Encode(VerifyMap("op001", ArapVerify)));
            Dictionary<string, object> purchase = Trusted(VerifyMap("op001", ArapVerify));
            purchase["type"] = "purchase_invoice";
            ExpectRefused("rotf arap purchase", cfg, verify, Encode(purchase));
            Dictionary<string, object> body = VerifyMap("op001", ArapVerify);
            ReadOnlyExceptionRule rule = cfg.ReadOnlyExceptions[0];
            Expect("rotf arap exact path", ReadOnlyVoucherOps.Covers(rule, verify, Inv, "verify", body)
                && !ReadOnlyVoucherOps.Covers(rule, Root + ArapVerify, Inv, "verify", body)
                && !ReadOnlyVoucherOps.Covers(rule, verify, Inv, "unverify", body));
            BridgeConfig plain = Cfg("verify", Inv, true);
            ExpectRefused("rotf verify rule arap", plain, verify, Encode(Trusted(VerifyMap("op001", ArapVerify))));
            ExpectAdmit("rotf operators arap", Cfg(ArapVerify, Inv, false), verify, Encode(VerifyMap("op009", ArapVerify)));
        }

        static void CheckPost()
        {
            ExpectPost("rotf post fix", Cfg(Fix, null, false), Fix, Inv, null, true);
            ExpectPost("rotf post fix dispatch", Cfg(Fix, null, false), Fix, "dispatch", null, false);
            ExpectPost("rotf post fix as update", Cfg(Fix, null, false), "update", Inv, null, false);
            ExpectPost("rotf post arap", Cfg(ArapVerify, Inv, false), "verify", Inv, ArapVerify, true);
            ExpectPost("rotf post arap undo", Cfg(ArapVerify, Inv, false), "verify", Inv, "arap_unverify", false);
            ExpectPost("rotf post arap verify", Cfg(ArapVerify, Inv, false), "verify", Inv, "verify", false);
        }

        static void ExpectPost(string name, BridgeConfig cfg, string route, string kind, string action, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Root + route, null);
            item.Body["type"] = kind;
            if (action != null)
            {
                item.Body["action"] = action;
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

        static void ExpectAdmit(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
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

        static Dictionary<string, object> Rule(string op, string voucher, bool byCaller)
        {
            Dictionary<string, object> rule = ReadOnlyGateSelfTest.RuleDict();
            rule["type"] = "vouchers";
            rule["op"] = op;
            if (byCaller)
            {
                rule.Remove("operators");
                rule["callers"] = new object[] { App };
            }
            if (voucher != null)
            {
                rule["voucher"] = voucher;
            }
            return rule;
        }

        static BridgeConfig Cfg(string op, string voucher, bool byCaller)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Callers = byCaller ? new string[] { App } : null;
            rule.Type = "vouchers";
            rule.Op = op;
            rule.Voucher = voucher;
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
            return cfg;
        }

        // 税额拆分修正的请求体：type、id、一行 lines。
        static byte[] FixBody(string user, string kind, bool dry)
        {
            Dictionary<string, object> body = Login(user, null);
            body["type"] = kind;
            body["id"] = 7;
            Dictionary<string, object> expect = new Dictionary<string, object>();
            expect["imoney"] = 100.01m;
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["id"] = 11;
            line["imoney"] = 100.02m;
            line["expect"] = expect;
            body["lines"] = new object[] { line };
            if (dry)
            {
                body[DryRunReq.Field] = true;
            }
            return Encode(body);
        }

        // 销售发票的 verify / update 请求体（type、id）；action 为 null 时不带。
        static Dictionary<string, object> VerifyMap(string user, string action)
        {
            Dictionary<string, object> body = Login(user, null);
            body["type"] = Inv;
            body["id"] = 7;
            if (action != null)
            {
                body["action"] = action;
            }
            return body;
        }

        static Dictionary<string, object> Trusted(Dictionary<string, object> body)
        {
            body[IdemReq.TrustField] = App;
            body[IdemReq.CallerField] = App + ":client-a";
            return body;
        }

        static Dictionary<string, object> Login(string user, string acc)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = acc ?? Listed;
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

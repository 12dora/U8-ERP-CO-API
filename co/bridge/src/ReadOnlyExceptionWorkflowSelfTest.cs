using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外 type=workflow（由 ReadOnlyGateSelfTest 调用）：
    // 配置：op 只能是 approve、disagree（submit、withdraw、return、abandon、resubmit、tasks 报错），voucher 必须写且是四张
    // 质量单据之一（区分大小写），不能写 archives，operators 与 callers 都可以写（CallerAllowed）。
    // 闸门：callers 规则任何操作员都放行该对、operators 规则只放行列出的操作员；别的审批流路由、别的单据类型、别的账套、
    // 别的信任项、不带 caller_trust、单据路由都 403。入队后同样判断。健康检查列出规则。
    // 与 API tests/test_readonly_exceptions_workflow.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyExceptionWorkflowSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Root = ReadOnlyWorkflowOps.Root;
        const string Qi = "qm_incoming_check";
        const string Qp = "qm_product_reject";
        const string App = "approval-app";
        static readonly string[] Closed = new string[] { "submit", "withdraw", "return", "abandon", "resubmit" };

        public static void Run()
        {
            CheckParse();
            CheckErrors();
            CheckAdmit();
            CheckRefused();
            CheckForged();
            CheckPost();
            CheckHealth();
        }

        static void CheckParse()
        {
            string[] ro = new string[] { Listed };
            for (int i = 0; i < ReadOnlyWorkflowOps.Ops.Length; i++)
            {
                for (int j = 0; j < ReadOnlyWorkflowOps.Kinds.Length; j++)
                {
                    CheckParseOne(ro, ReadOnlyWorkflowOps.Ops[i], ReadOnlyWorkflowOps.Kinds[j]);
                }
            }
            CheckParseOperators(ro);
            Expect("rowf caller allowed", CallerAllowedAsExpected());
        }

        static void CheckParseOne(string[] ro, string op, string kind)
        {
            ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(Rule(op, kind), ro);
            bool shape = rules.Length == 1 && rules[0].Type == "workflow" && rules[0].Op == op && rules[0].Voucher == kind;
            bool who = rules.Length == 1 && rules[0].Operators == null && rules[0].Callers[0] == App && rules[0].Archives == null;
            Expect("rowf parse " + op + " " + kind, shape && who);
        }

        static void CheckParseOperators(string[] ro)
        {
            Dictionary<string, object> byOperator = Rule("approve", Qi);
            byOperator.Remove("callers");
            byOperator["operators"] = new object[] { "op009" };
            ReadOnlyExceptionRule[] ops = ReadOnlyExceptionSelfTest.Parse(byOperator, ro);
            Expect("rowf parse operators", ops[0].Callers == null && ops[0].Operators[0] == "op009");
        }

        static bool CallerAllowedAsExpected()
        {
            return ConfigRulesReadOnly.CallerAllowed("workflow", "approve")
                && ConfigRulesReadOnly.CallerAllowed("workflow", "disagree")
                && !ConfigRulesReadOnly.CallerAllowed("workflow", "submit")
                && !ConfigRulesReadOnly.CallerAllowed("archives", "approve");
        }

        static void CheckErrors()
        {
            string[] badOps = new string[] { "submit", "withdraw", "return", "abandon", "resubmit", "tasks", "Approve", "verify" };
            for (int i = 0; i < badOps.Length; i++)
            {
                ExpectError("rowf op " + badOps[i], Rule(badOps[i], Qi), "op 在 type=workflow 下目前只允许");
            }
            string[] badKinds = new string[] { "sale_order", "qm_other_check", "QM_INCOMING_CHECK", "" };
            for (int i = 0; i < badKinds.Length; i++)
            {
                ExpectError("rowf voucher " + i.ToString(), Rule("approve", badKinds[i]), "voucher 在 type=workflow 的 op=approve");
            }
            Dictionary<string, object> number = Rule("approve", Qi);
            number["voucher"] = 1;
            ExpectError("rowf voucher number", number, "voucher 在 type=workflow 的 op=approve");
            ExpectError("rowf voucher missing", Rule("disagree", null), "voucher 在 type=workflow 时必须给出");
            Dictionary<string, object> arc = Rule("approve", Qi);
            arc["archives"] = new object[] { "customer" };
            ExpectError("rowf archives", arc, "archives 只能用于 type=archives");
            Dictionary<string, object> extra = Rule("approve", Qi);
            extra["opinion"] = "x";
            ExpectError("rowf unknown key", extra, "未知字段");
            Dictionary<string, object> both = Rule("approve", Qi);
            both["operators"] = new object[] { "op009" };
            ExpectError("rowf both", both, "恰好写 operators 或 callers 之一");
            Dictionary<string, object> stray = Rule("approve", Qi);
            stray["accounts"] = new object[] { "802" };
            ExpectError("rowf read only", stray, "readOnlyAccounts");
            Dictionary<string, object> digest = Rule("approve", Qi);
            digest["callers"] = new object[] { "sha256" };
            ExpectError("rowf digest", digest, "信任项的 name");
        }

        // callers 规则：任何操作员都放行该对，审计 read_only_match 记 caller；operators 规则记 operator。
        static void CheckAdmit()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule("approve", Qi, true), MakeRule("disagree", Qi, true)));
            ExpectAdmit("rowf admit approve", cfg, "approve", Body("op001", Qi, App, "同意"), ReadOnlyGate.MatchCaller);
            ExpectAdmit("rowf admit approve op002", cfg, "approve", Body("op002", Qi, App, null), ReadOnlyGate.MatchCaller);
            ExpectAdmit("rowf admit disagree", cfg, "disagree", Body("op003", Qi, App, "不同意"), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(Rules(MakeRule("approve", Qp, false)));
            ExpectAdmit("rowf admit operator", ops, "approve", Body("OP009", Qp, null, null), ReadOnlyGate.MatchOperator);
        }

        static void CheckRefused()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule("approve", Qi, true), MakeRule("disagree", Qi, true)));
            for (int i = 0; i < Closed.Length; i++)
            {
                ExpectRefused("rowf closed " + Closed[i], cfg, Root + Closed[i], Body("op001", Qi, App, null));
            }
            ExpectRefused("rowf other kind", cfg, Root + "approve", Body("op001", "qm_product_check", App, null));
            ExpectRefused("rowf kind case", cfg, Root + "approve", Body("op001", "Qm_incoming_check", App, null));
            ExpectRefused("rowf other trust", cfg, Root + "approve", Body("op001", Qi, "tool", null));
            ExpectRefused("rowf trust case", cfg, Root + "approve", Body("op001", Qi, "Approval-App", null));
            ExpectRefused("rowf no trust", cfg, Root + "approve", Body("op001", Qi, null, null));
            Dictionary<string, object> other = BodyMap("op001", Qi, App, null);
            other["acc"] = ReadOnlyGateSelfTest.ExtraAcc;
            ExpectRefused("rowf other account", cfg, Root + "approve", Encode(other));
            BridgeConfig only = Cfg(Rules(MakeRule("approve", Qi, true)));
            ExpectRefused("rowf disagree not listed", only, Root + "disagree", Body("op001", Qi, App, "不同意"));
            BridgeConfig ops = Cfg(Rules(MakeRule("approve", Qi, false)));
            ExpectRefused("rowf operator other", ops, Root + "approve", Body("op001", Qi, App, null));
            Dictionary<string, object> verify = BodyMap("op001", "sale_order", App, null);
            verify["action"] = "verify";
            ExpectRefused("rowf voucher route", cfg, ReadOnlyVoucherOps.Root + "verify", Encode(verify));
        }

        // 直接构造的规则：op、单据类型不在可开放集合里，带 archives，或 callers 同时带 operators，一律不放行。
        static void CheckForged()
        {
            ReadOnlyExceptionRule submit = MakeRule("submit", Qi, true);
            ExpectRefused("rowf forged submit", Cfg(Rules(submit)), Root + "submit", Body("op001", Qi, App, null));
            ReadOnlyExceptionRule so = MakeRule("approve", "sale_order", true);
            ExpectRefused("rowf forged kind", Cfg(Rules(so)), Root + "approve", Body("op001", "sale_order", App, null));
            ReadOnlyExceptionRule arc = MakeRule("approve", Qi, true);
            arc.Archives = new string[] { "customer" };
            ExpectRefused("rowf forged archives", Cfg(Rules(arc)), Root + "approve", Body("op001", Qi, App, null));
            ReadOnlyExceptionRule both = MakeRule("approve", Qi, true);
            both.Operators = new string[] { "op001" };
            ExpectRefused("rowf forged both", Cfg(Rules(both)), Root + "approve", Body("op001", Qi, App, null));
        }

        static void CheckPost()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule("approve", Qi, true)));
            ExpectPost("rowf post admit", cfg, "approve", Qi, App, true);
            ExpectPost("rowf post other trust", cfg, "approve", Qi, "tool", false);
            ExpectPost("rowf post no trust", cfg, "approve", Qi, null, false);
            ExpectPost("rowf post other kind", cfg, "approve", Qp, App, false);
            ExpectPost("rowf post submit", cfg, "submit", Qi, App, false);
        }

        static void CheckHealth()
        {
            try
            {
                ReadOnlyGate.Configure(Cfg(Rules(MakeRule("approve", Qi, true))));
                string json = ReadOnlyGate.HealthFragment();
                Expect("rowf health", json.IndexOf("\"callers\":[\"approval-app\"],\"type\":\"workflow\",\"op\":\"approve\",\"voucher\":\"qm_incoming_check\"",
                    StringComparison.Ordinal) >= 0);
                Dictionary<string, object> map = (Dictionary<string, object>)ReadOnlyGate.ExceptionSummaries()[0];
                Expect("rowf summary", (string)map["type"] == "workflow" && (string)map["voucher"] == Qi && map.ContainsKey("callers"));
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        static void ExpectPost(string name, BridgeConfig cfg, string op, string kind, string trust, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, Root + op, null);
            item.Operator = "op001";
            item.Trust = trust;
            item.Body = new Dictionary<string, object>();
            item.Body["type"] = kind;
            item.Body["id"] = 7;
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

        // 放行时在解密处 400（口令故意解不开），审计 policy 记 read_only_exception。
        static void ExpectAdmit(string name, BridgeConfig cfg, string op, byte[] body, string kind)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Root + op, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode && draft.ReadOnlyMatch == kind);
        }

        static void ExpectRefused(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code && string.IsNullOrEmpty(draft.ReadOnlyMatch));
        }

        static void ExpectError(string name, Dictionary<string, object> rule, string text)
        {
            ReadOnlyExceptionSelfTest.ExpectError(name, rule, new string[] { Listed }, text);
        }

        static Dictionary<string, object> Rule(string op, string voucher)
        {
            Dictionary<string, object> rule = new Dictionary<string, object>();
            rule["accounts"] = new object[] { Listed };
            rule["callers"] = new object[] { App };
            rule["type"] = "workflow";
            rule["op"] = op;
            if (voucher != null)
            {
                rule["voucher"] = voucher;
            }
            return rule;
        }

        static ReadOnlyExceptionRule MakeRule(string op, string voucher, bool byCaller)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Callers = byCaller ? new string[] { App } : null;
            rule.Operators = byCaller ? null : new string[] { "op009" };
            rule.Type = "workflow";
            rule.Op = op;
            rule.Voucher = voucher;
            return rule;
        }

        static ReadOnlyExceptionRule[] Rules(params ReadOnlyExceptionRule[] rules)
        {
            return rules;
        }

        static BridgeConfig Cfg(ReadOnlyExceptionRule[] rules)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            cfg.ReadOnlyExceptions = rules;
            return cfg;
        }

        static byte[] Body(string user, string type, string trust, string opinion)
        {
            return Encode(BodyMap(user, type, trust, opinion));
        }

        // 审批流写路由的请求体：type、id、可选 opinion；trust 不为 null 时同 API 一样带 caller_trust 和 caller。
        static Dictionary<string, object> BodyMap(string user, string type, string trust, string opinion)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = Listed;
            body["year"] = "2026";
            body["operator"] = user;
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            body["type"] = type;
            body["id"] = 7;
            if (opinion != null)
            {
                body["opinion"] = opinion;
            }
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

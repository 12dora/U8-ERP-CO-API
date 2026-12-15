using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外 type=arap（由 ReadOnlyGateSelfTest 调用）：
    // 配置：op 只能是 writeoff、voucher 或 writeoff_cancel（writeoff/auto、writeoff/cancel、voucher/delete 等报错；voucher 制单见
    // ReadOnlyArapVoucherSelfTest），writeoff 的 voucher 必须写且是 ar_receipt 或 ap_payment
    // （区分大小写），不能写 archives，operators 与 callers 都可以写（CallerAllowed）。
    // 取消核销 op=writeoff_cancel（CheckCancel*）：voucher 只能是 ar_receipt，按请求体 flag 比较、只认 AR；AP、缺 flag、
    // 别的路由（取消制单、取消处理、自动核销）与 writeoff 规则都不放行它，它也不放行核销。
    // 闸门：callers 规则任何操作员都放行该单据类型的手工核销、operators 规则只放行列出的操作员；预演同样放行；
    // 应收规则下的付款单核销、自动核销、取消核销、别的账套、别的信任项、不带 caller_trust、单据路由都 403。入队后同样判断。
    // 健康检查列出规则。与 API tests/test_readonly_exceptions_arap.py 同一组用例。不连库、不建 COM、不登录。
    internal static class ReadOnlyExceptionArapSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string Root = ReadOnlyArapOps.Root;
        const string Ar = "ar_receipt";
        const string Ap = "ap_payment";
        const string Op = "writeoff";
        const string Cancel = ReadOnlyArapOps.WriteoffCancel;
        const string App = "app-a";

        public static void Run()
        {
            CheckParse();
            CheckErrors();
            CheckAdmit();
            CheckRefused();
            CheckShapes();
            CheckClosed();
            CheckOtherRoutes();
            CheckForged();
            CheckPost();
            CheckHealth();
            CheckCancelConfig();
            CheckCancelGate();
            CheckCancelRefused();
            ReadOnlyArapDeleteSelfTest.Run();
        }

        static void CheckParse()
        {
            string[] ro = new string[] { Listed };
            for (int j = 0; j < ReadOnlyArapOps.WriteoffKinds.Length; j++)
            {
                CheckParseOne(ro, ReadOnlyArapOps.WriteoffKinds[j]);
            }
            Dictionary<string, object> byOperator = Rule(Op, Ap);
            byOperator.Remove("callers");
            byOperator["operators"] = new object[] { "op009" };
            ReadOnlyExceptionRule[] ops = ReadOnlyExceptionSelfTest.Parse(byOperator, ro);
            Expect("roap parse operators", ops[0].Callers == null && ops[0].Operators[0] == "op009" && ops[0].Voucher == Ap);
            Expect("roap caller allowed", ConfigRulesReadOnly.CallerAllowed("arap", Op)
                && ConfigRulesReadOnly.CallerAllowed("arap", "voucher")
                && ConfigRulesReadOnly.CallerAllowed("arap", ReadOnlyArapOps.VoucherDelete)
                && !ConfigRulesReadOnly.CallerAllowed("arap", "voucher/delete")
                && !ConfigRulesReadOnly.CallerAllowed("archives", Op));
        }

        static void CheckParseOne(string[] ro, string kind)
        {
            ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(Rule(Op, kind), ro);
            bool shape = rules.Length == 1 && rules[0].Type == "arap" && rules[0].Op == Op && rules[0].Voucher == kind;
            bool who = rules.Length == 1 && rules[0].Operators == null && rules[0].Callers[0] == App && rules[0].Archives == null;
            Expect("roap parse " + kind, shape && who);
        }

        static void CheckErrors()
        {
            string[] badOps = new string[] { "writeoff/auto", "writeoff/cancel", "auto", "cancel", "voucher/delete", "process", "Writeoff", "Voucher" };
            for (int i = 0; i < badOps.Length; i++)
            {
                ExpectError("roap op " + badOps[i], Rule(badOps[i], Ar), "op 在 type=arap 下目前只允许");
            }
            string[] badKinds = new string[] { "sale_invoice", "ar_bill", "AR_RECEIPT", "AR", "" };
            for (int i = 0; i < badKinds.Length; i++)
            {
                ExpectError("roap voucher " + i.ToString(), Rule(Op, badKinds[i]), "voucher 在 type=arap 的 op=writeoff");
            }
            Dictionary<string, object> number = Rule(Op, Ar);
            number["voucher"] = 1;
            ExpectError("roap voucher number", number, "voucher 在 type=arap 的 op=writeoff");
            ExpectError("roap voucher missing", Rule(Op, null), "voucher 在 type=arap 时必须给出");
            Dictionary<string, object> nullKind = Rule(Op, Ar);
            nullKind["voucher"] = null;
            ExpectError("roap voucher null", nullKind, "voucher 在 type=arap 的 op=writeoff");
            Dictionary<string, object> noCallers = Rule(Op, Ar);
            noCallers["callers"] = new object[0];
            ExpectError("roap callers empty", noCallers, "callers 不能为空");
            Dictionary<string, object> arc = Rule(Op, Ar);
            arc["archives"] = new object[] { "customer" };
            ExpectError("roap archives", arc, "archives 只能用于 type=archives");
            Dictionary<string, object> extra = Rule(Op, Ar);
            extra["amount"] = 1;
            ExpectError("roap unknown key", extra, "未知字段");
            Dictionary<string, object> both = Rule(Op, Ar);
            both["operators"] = new object[] { "op009" };
            ExpectError("roap both", both, "恰好写 operators 或 callers 之一");
            Dictionary<string, object> stray = Rule(Op, Ar);
            stray["accounts"] = new object[] { "802" };
            ExpectError("roap read only", stray, "readOnlyAccounts");
            Dictionary<string, object> digest = Rule(Op, Ar);
            digest["callers"] = new object[] { "sha256" };
            ExpectError("roap digest", digest, "信任项的 name");
        }

        // callers 规则：任何操作员都放行，审计 read_only_match 记 caller；operators 规则记 operator；预演同样。
        static void CheckAdmit()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true)));
            ExpectAdmit("roap admit op001", cfg, Body("op001", Ar, App), ReadOnlyGate.MatchCaller);
            ExpectAdmit("roap admit op002", cfg, Body("op002", Ar, App), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> dry = BodyMap("op001", Ar, App);
            dry["dry_run"] = true;
            ExpectAdmit("roap admit dry run", cfg, Encode(dry), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(Rules(MakeRule(Ap, false)));
            ExpectAdmit("roap admit operator", ops, Body("OP009", Ap, null), ReadOnlyGate.MatchOperator);
        }

        static void CheckRefused()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true)));
            ExpectRefused("roap ap under ar", cfg, Root + Op, Body("op001", Ap, App));
            ExpectRefused("roap kind case", cfg, Root + Op, Body("op001", "Ar_receipt", App));
            Dictionary<string, object> noReceipt = BodyMap("op001", Ar, App);
            noReceipt["receipt"] = Ar;
            ExpectRefused("roap receipt not object", cfg, Root + Op, Encode(noReceipt));
            Dictionary<string, object> dry = BodyMap("op001", Ap, App);
            dry["dry_run"] = true;
            ExpectRefused("roap dry run ap", cfg, Root + Op, Encode(dry));
            ExpectRefused("roap other trust", cfg, Root + Op, Body("op001", Ar, "tool"));
            ExpectRefused("roap trust case", cfg, Root + Op, Body("op001", Ar, "App-A"));
            ExpectRefused("roap no trust", cfg, Root + Op, Body("op001", Ar, null));
            Dictionary<string, object> other = BodyMap("op001", Ar, App);
            other["acc"] = ReadOnlyGateSelfTest.ExtraAcc;
            ExpectRefused("roap other account", cfg, Root + Op, Encode(other));
            BridgeConfig ops = Cfg(Rules(MakeRule(Ar, false)));
            ExpectRefused("roap operator other", ops, Root + Op, Body("op001", Ar, App));
            Dictionary<string, object> verify = Common("op001", App);
            verify["type"] = "sale_order";
            verify["id"] = 7;
            verify["action"] = "verify";
            ExpectRefused("roap voucher route", cfg, ReadOnlyVoucherOps.Root + "verify", Encode(verify));
        }

        // receipt 缺省、为 null 或数组都不命中；带幂等键的请求同样判定（应收放行、应付拒绝）；应付规则下的收款单核销也拒绝。
        static void CheckShapes()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true)));
            Dictionary<string, object> missing = BodyMap("op001", Ar, App);
            missing.Remove("receipt");
            ExpectRefused("roap receipt missing", cfg, Root + Op, Encode(missing));
            Dictionary<string, object> none = BodyMap("op001", Ar, App);
            none["receipt"] = null;
            ExpectRefused("roap receipt null", cfg, Root + Op, Encode(none));
            Dictionary<string, object> list = BodyMap("op001", Ar, App);
            list["receipt"] = new object[] { Receipt(Ar) };
            ExpectRefused("roap receipt array", cfg, Root + Op, Encode(list));
            Dictionary<string, object> idemAr = BodyMap("op001", Ar, App);
            idemAr["idempotency_key"] = "replay-ar-1";
            ExpectAdmit("roap idem ar", cfg, Encode(idemAr), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> idemAp = BodyMap("op001", Ap, App);
            idemAp["idempotency_key"] = "replay-ap-1";
            ExpectRefused("roap idem ap", cfg, Root + Op, Encode(idemAp));
            BridgeConfig apOnly = Cfg(Rules(MakeRule(Ap, true)));
            ExpectRefused("roap ar under ap", apOnly, Root + Op, Body("op001", Ar, App));
        }

        // 其它 arap 写路由（写入分类各不相同）与带尾斜杠的路径：规则开了应收与应付也不命中。
        static void CheckOtherRoutes()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true), MakeRule(Ap, true)));
            string[] paths = new string[]
            {
                Requests.ArapVoucherPath, ArapMergeReq.Path, Requests.TransferPath, ArapRedReq.Path, ArapBadReq.Path
            };
            for (int i = 0; i < paths.Length; i++)
            {
                ExpectPost("roap post route " + i.ToString(), cfg, paths[i], Ar, App, false);
            }
            Dictionary<string, object> body = BodyMap("op001", Ar, App);
            Expect("roap trailing slash", !ReadOnlyArapOps.Covers(MakeRule(Ar, true), Root + Op + "/", "arap", Op, body));
            Expect("roap exact path", ReadOnlyArapOps.Covers(MakeRule(Ar, true), Root + Op, "arap", Op, body));
        }

        // 自动核销（请求体同样带 receipt.type）与取消核销：核销规则（op=writeoff）开了应收与应付也拒绝。
        static void CheckClosed()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true), MakeRule(Ap, true)));
            Dictionary<string, object> auto = Common("op001", App);
            auto["flag"] = "AR";
            auto["partner"] = "C900001";
            auto["receipt"] = Receipt(Ar);
            ExpectRefused("roap auto", cfg, Requests.WriteoffAutoPath, Encode(auto));
            Dictionary<string, object> cancel = Common("op001", App);
            cancel["flag"] = "AR";
            cancel["cancel_no"] = "HXAR0000000000001";
            ExpectRefused("roap cancel", cfg, Requests.WriteoffCancelPath, Encode(cancel));
        }

        // 直接构造的规则：op、单据类型不在可开放集合里，带 archives，或 callers 同时带 operators，一律不放行。
        static void CheckForged()
        {
            ReadOnlyExceptionRule cancel = MakeRule(Ar, true);
            cancel.Op = "writeoff/cancel";
            Dictionary<string, object> body = Common("op001", App);
            body["flag"] = "AR";
            body["cancel_no"] = "HXAR0000000000001";
            ExpectRefused("roap forged cancel", Cfg(Rules(cancel)), Requests.WriteoffCancelPath, Encode(body));
            ReadOnlyExceptionRule inv = MakeRule("sale_invoice", true);
            ExpectRefused("roap forged kind", Cfg(Rules(inv)), Root + Op, Body("op001", "sale_invoice", App));
            ReadOnlyExceptionRule arc = MakeRule(Ar, true);
            arc.Archives = new string[] { "customer" };
            ExpectRefused("roap forged archives", Cfg(Rules(arc)), Root + Op, Body("op001", Ar, App));
            ReadOnlyExceptionRule both = MakeRule(Ar, true);
            both.Operators = new string[] { "op001" };
            ExpectRefused("roap forged both", Cfg(Rules(both)), Root + Op, Body("op001", Ar, App));
        }

        static void CheckPost()
        {
            BridgeConfig cfg = Cfg(Rules(MakeRule(Ar, true)));
            ExpectPost("roap post admit", cfg, Root + Op, Ar, App, true);
            ExpectPost("roap post other trust", cfg, Root + Op, Ar, "tool", false);
            ExpectPost("roap post no trust", cfg, Root + Op, Ar, null, false);
            ExpectPost("roap post ap", cfg, Root + Op, Ap, App, false);
            ExpectPost("roap post auto", cfg, Requests.WriteoffAutoPath, Ar, App, false);
            ExpectPostBody("roap post top-level type", cfg, TopLevelType(), false);
        }

        // 顶层 type 等于规则的 voucher、receipt 不带 type：不命中（只看 receipt.type）。
        static Dictionary<string, object> TopLevelType()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = Ar;
            Dictionary<string, object> receipt = new Dictionary<string, object>();
            receipt["id"] = 5;
            body["receipt"] = receipt;
            return body;
        }

        // 取消核销的配置：voucher 只能是 ar_receipt，callers 与 operators 都可以写。
        static void CheckCancelConfig()
        {
            string[] ro = new string[] { Listed };
            ReadOnlyExceptionRule[] rules = ReadOnlyExceptionSelfTest.Parse(Rule(Cancel, Ar), ro);
            Expect("roap cancel parse", rules.Length == 1 && rules[0].Op == Cancel && rules[0].Voucher == Ar
                && rules[0].Callers[0] == App && rules[0].Archives == null);
            Dictionary<string, object> byOperator = Rule(Cancel, Ar);
            byOperator.Remove("callers");
            byOperator["operators"] = new object[] { "op009" };
            Expect("roap cancel parse operators", ReadOnlyExceptionSelfTest.Parse(byOperator, ro)[0].Operators[0] == "op009");
            string[] bad = new string[] { Ap, "sale_invoice", "AR_RECEIPT", "" };
            for (int i = 0; i < bad.Length; i++)
            {
                ExpectError("roap cancel voucher " + i.ToString(), Rule(Cancel, bad[i]), "voucher 在 type=arap 的 op=writeoff_cancel");
            }
            ExpectError("roap cancel voucher missing", Rule(Cancel, null), "voucher 在 type=arap 时必须给出");
            Expect("roap cancel kinds", ReadOnlyArapOps.IsKind(Cancel, Ar) && !ReadOnlyArapOps.IsKind(Cancel, Ap)
                && ConfigRulesReadOnly.CallerAllowed("arap", Cancel)
                && ReadOnlyArapOps.PathOf(Cancel) == Requests.WriteoffCancelPath
                && ReadOnlyArapOps.PathOf(Op) == Requests.WriteoffPath);
        }

        // 应收侧取消核销放行：callers 规则任何操作员，operators 规则只列出的操作员，预演与带幂等键的重发同样判定。
        static void CheckCancelGate()
        {
            BridgeConfig cfg = Cfg(Rules(MakeCancelRule(true)));
            ExpectCancelAdmit("roap cancel admit", cfg, CancelBody("op001", "AR", App), ReadOnlyGate.MatchCaller);
            ExpectCancelAdmit("roap cancel admit op002", cfg, CancelBody("op002", "AR", App), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> dry = CancelMap("op001", "AR", App);
            dry["dry_run"] = true;
            ExpectCancelAdmit("roap cancel dry run", cfg, Encode(dry), ReadOnlyGate.MatchCaller);
            Dictionary<string, object> idem = CancelMap("op001", "AR", App);
            idem["idempotency_key"] = "replay-cancel-1";
            ExpectCancelAdmit("roap cancel idem", cfg, Encode(idem), ReadOnlyGate.MatchCaller);
            BridgeConfig ops = Cfg(Rules(MakeCancelRule(false)));
            ExpectCancelAdmit("roap cancel operator", ops, CancelBody("OP009", "AR", null), ReadOnlyGate.MatchOperator);
            ExpectRefused("roap cancel operator other", ops, Requests.WriteoffCancelPath, CancelBody("op001", "AR", App));
            ExpectPostAt("roap cancel post admit", cfg, Requests.WriteoffCancelPath, App, CancelMap("op001", "AR", App), true);
        }

        // 取消核销拒绝：AP 侧、缺 flag 或 flag 写法不对、别的信任项或账套；同调用系统的取消制单、取消处理、自动核销与核销都拒绝。
        static void CheckCancelRefused()
        {
            BridgeConfig cfg = Cfg(Rules(MakeCancelRule(true)));
            string path = Requests.WriteoffCancelPath;
            ExpectRefused("roap cancel ap", cfg, path, CancelBody("op001", "AP", App));
            Dictionary<string, object> apDry = CancelMap("op001", "AP", App);
            apDry["dry_run"] = true;
            ExpectRefused("roap cancel ap dry run", cfg, path, Encode(apDry));
            Dictionary<string, object> noFlag = CancelMap("op001", "AR", App);
            noFlag.Remove("flag");
            ExpectRefused("roap cancel flag missing", cfg, path, Encode(noFlag));
            string[] flags = new string[] { "ar", "Ar", "", "AR " };
            for (int i = 0; i < flags.Length; i++)
            {
                ExpectRefused("roap cancel flag " + i.ToString(), cfg, path, CancelBody("op001", flags[i], App));
            }
            Dictionary<string, object> numeric = CancelMap("op001", "AR", App);
            numeric["flag"] = 1;
            ExpectRefused("roap cancel flag number", cfg, path, Encode(numeric));
            ExpectRefused("roap cancel other trust", cfg, path, CancelBody("op001", "AR", "tool"));
            ExpectRefused("roap cancel no trust", cfg, path, CancelBody("op001", "AR", null));
            Dictionary<string, object> other = CancelMap("op001", "AR", App);
            other["acc"] = ReadOnlyGateSelfTest.ExtraAcc;
            ExpectRefused("roap cancel other account", cfg, path, Encode(other));
            ExpectPostAt("roap cancel post ap", cfg, path, App, CancelMap("op001", "AP", App), false);
            ExpectPostAt("roap cancel post other trust", cfg, path, "tool", CancelMap("op001", "AR", "tool"), false);
            Dictionary<string, object> drop = Common("op001", App);
            drop["flag"] = "AR";
            drop["pz_id"] = "AR0000000000001";
            ExpectRefused("roap cancel voucher drop", cfg, Requests.ArapVoucherDropPath, Encode(drop));
            ExpectPostAt("roap cancel process cancel", cfg, ArapProcCancelReq.Path, App, CancelMap("op001", "AR", App), false);
            ExpectPostAt("roap cancel auto", cfg, Requests.WriteoffAutoPath, App, CancelMap("op001", "AR", App), false);
            ExpectRefused("roap cancel as writeoff", cfg, Root + Op, Body("op001", Ar, App));
            Expect("roap cancel trailing slash", !ReadOnlyArapOps.Covers(MakeCancelRule(true), path + "/", "arap", Cancel, CancelMap("op001", "AR", App))
                && ReadOnlyArapOps.Covers(MakeCancelRule(true), path, "arap", Cancel, CancelMap("op001", "AR", App)));
            Expect("roap cancel under writeoff rule", !ReadOnlyArapOps.Covers(MakeRule(Ar, true), path, "arap", Cancel, CancelMap("op001", "AR", App)));
            ReadOnlyExceptionRule ap = MakeCancelRule(true);
            ap.Voucher = Ap;
            ExpectRefused("roap cancel forged ap kind", Cfg(Rules(ap)), path, CancelBody("op001", "AR", App));
            ReadOnlyExceptionRule both = MakeCancelRule(true);
            both.Operators = new string[] { "op001" };
            ExpectRefused("roap cancel forged both", Cfg(Rules(both)), path, CancelBody("op001", "AR", App));
            ReadOnlyExceptionRule arc = MakeCancelRule(true);
            arc.Archives = new string[] { "customer" };
            ExpectRefused("roap cancel forged archives", Cfg(Rules(arc)), path, CancelBody("op001", "AR", App));
        }

        static ReadOnlyExceptionRule MakeCancelRule(bool byCaller)
        {
            ReadOnlyExceptionRule rule = MakeRule(Ar, byCaller);
            rule.Op = Cancel;
            return rule;
        }

        // 取消核销的请求体：flag（AR / AP）与前缀一致的 cancel_no。
        static Dictionary<string, object> CancelMap(string user, string flag, string trust)
        {
            Dictionary<string, object> body = Common(user, trust);
            body["flag"] = flag;
            body["cancel_no"] = flag == "AP" ? "HXAP0000000000001" : "HXAR0000000000001";
            return body;
        }

        static byte[] CancelBody(string user, string flag, string trust)
        {
            return Encode(CancelMap(user, flag, trust));
        }

        static void ExpectCancelAdmit(string name, BridgeConfig cfg, byte[] body, string kind)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Requests.WriteoffCancelPath, body, draft);
            Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode && draft.ReadOnlyMatch == kind);
        }

        static void CheckHealth()
        {
            try
            {
                ReadOnlyGate.Configure(Cfg(Rules(MakeRule(Ap, true))));
                string json = ReadOnlyGate.HealthFragment();
                Expect("roap health", json.IndexOf("\"callers\":[\"app-a\"],\"type\":\"arap\",\"op\":\"writeoff\",\"voucher\":\"ap_payment\"",
                    StringComparison.Ordinal) >= 0);
                Dictionary<string, object> map = (Dictionary<string, object>)ReadOnlyGate.ExceptionSummaries()[0];
                Expect("roap summary", (string)map["type"] == "arap" && (string)map["voucher"] == Ap && map.ContainsKey("callers"));
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        static void ExpectPost(string name, BridgeConfig cfg, string path, string kind, string trust, bool ok)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["receipt"] = Receipt(kind);
            ExpectPostAt(name, cfg, path, trust, body, ok);
        }

        static void ExpectPostBody(string name, BridgeConfig cfg, Dictionary<string, object> body, bool ok)
        {
            ExpectPostAt(name, cfg, Root + Op, App, body, ok);
        }

        static void ExpectPostAt(string name, BridgeConfig cfg, string path, string trust, Dictionary<string, object> body, bool ok)
        {
            WorkItem item = ReadOnlyExceptionSelfTest.Item(cfg, path, null);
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

        // 放行时在解密处 400（口令故意解不开），审计 policy 记 read_only_exception。
        static void ExpectAdmit(string name, BridgeConfig cfg, byte[] body, string kind)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, Root + Op, body, draft);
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
            rule["type"] = "arap";
            rule["op"] = op;
            if (voucher != null)
            {
                rule["voucher"] = voucher;
            }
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

        static byte[] Body(string user, string kind, string trust)
        {
            return Encode(BodyMap(user, kind, trust));
        }

        // 手工核销的请求体：receipt（type、id、line_id）与 items。
        static Dictionary<string, object> BodyMap(string user, string kind, string trust)
        {
            Dictionary<string, object> body = Common(user, trust);
            body["receipt"] = Receipt(kind);
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = kind == Ap ? "purchase_invoice" : "sale_invoice";
            item["id"] = 9;
            item["amount"] = 1.25m;
            body["items"] = new object[] { item };
            return body;
        }

        static Dictionary<string, object> Receipt(string kind)
        {
            Dictionary<string, object> receipt = new Dictionary<string, object>();
            receipt["type"] = kind;
            receipt["id"] = 5;
            receipt["line_id"] = 7;
            return receipt;
        }

        // 公共字段；trust 不为 null 时同 API 一样带 caller_trust 和 caller。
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

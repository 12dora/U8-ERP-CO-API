using System;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;

namespace U8Co
{
    // --selftest 的只读例外泛化部分（ReadOnlyGate 的另一半，由 ReadOnlyGateSelfTest 调用）：
    // 客户专用路由（ArcCustomerOps.Ops：customer_person / customer_fields / customer_address / customer_address_add /
    // customer_address_delete / customer_invoice_company_add / customer_invoice_company_delete / customer_invoice_company）各自只放行自己的路径；type=vouchers 的 op=head_fix（路径恰为 vouchers/head_fix、
    // 请求体 type=dispatch）和 op=so_defines（路径恰为 vouchers/so_defines、请求体 type=sale_order）互不放行
    // （登记表 ReadOnlyVoucherOps 的其余 op 见 ReadOnlyVoucherOpsSelfTest），
    // archives 键不能用在它们和客户专用路由上；
    // op=create / delete（ConfigRulesReadOnly.ArchiveOps）必须带 archives（每项须在该 op 的可开放集合里），
    // 只放行 archives/<op> 且请求体 archive 在规则里；archives 用在其它 op、未知档案类型启动即报错。
    // update、其它档案的 create / delete 在只读账套上仍 403。客户新增（create + customer）见 ReadOnlyExceptionCustomerSelfTest。
    // 不连库、不建 COM、不登录。
    internal static class ReadOnlyExceptionSelfTest
    {
        const string Listed = ReadOnlyGateSelfTest.Listed;
        const string CreatePath = Requests.ArcRoot + "create";
        const string DeletePath = Requests.ArcRoot + "delete";

        public static void Run()
        {
            CheckConfig();
            CheckGate();
            CheckEmptyArchives();
            CheckPost();
            CheckHealth();
            CheckVoucherConfig();
            CheckVoucherGate();
            CheckVoucherPost();
            CheckSoDefines();
            ReadOnlyExceptionCustomerSelfTest.Run();
        }

        static void CheckConfig()
        {
            string[] ro = new string[] { Listed };
            for (int i = 0; i < ArcCustomerOps.Ops.Length; i++)
            {
                ReadOnlyExceptionRule[] rules = Parse(RuleOf(ArcCustomerOps.Ops[i], null), ro);
                ReadOnlyGateSelfTest.Expect("roex2 parse " + ArcCustomerOps.Ops[i],
                    rules.Length == 1 && rules[0].Op == ArcCustomerOps.Ops[i] && rules[0].Archives == null);
                ExpectError("roex2 archives on " + ArcCustomerOps.Ops[i],
                    RuleOf(ArcCustomerOps.Ops[i], new object[] { ArcKindRwMore.District }), ro, "只能用于");
            }
            for (int i = 0; i < ConfigRulesReadOnly.ArchiveOps.Length; i++)
            {
                CheckArchiveOp(ConfigRulesReadOnly.ArchiveOps[i], ro);
            }
            ExpectError("roex2 op update", RuleOf("update", null), ro, "customer_fields");
            ExpectError("roex2 op get", RuleOf("get", null), ro, "delete");
        }

        // create / delete 规则：archives 必填、非空、唯一；两者都收 district_class，都不收 vendor。
        static void CheckArchiveOp(string op, string[] ro)
        {
            ReadOnlyExceptionRule[] rules = Parse(RuleOf(op, new object[] { ArcKindRwMore.District }), ro);
            ReadOnlyGateSelfTest.Expect("roex2 parse " + op, rules[0].Op == op && rules[0].Archives.Length == 1
                && rules[0].Archives[0] == ArcKindRwMore.District);
            ExpectError("roex2 no archives " + op, RuleOf(op, null), ro, "缺少 archives");
            ExpectError("roex2 empty " + op, RuleOf(op, new object[0]), ro, "不能为空");
            ExpectError("roex2 other kind " + op, RuleOf(op, new object[] { "vendor" }), ro, ArcKindRwMore.District);
            ExpectError("roex2 dup " + op,
                RuleOf(op, new object[] { ArcKindRwMore.District, ArcKindRwMore.District }), ro, "重复");
            ExpectError("roex2 not list " + op, RuleOf(op, "district_class"), ro, "字符串数组");
        }

        static void CheckGate()
        {
            BridgeConfig cfg = Cfg();
            for (int i = 0; i < ArcCustomerOps.Ops.Length; i++)
            {
                string path = Requests.ArcRoot + ArcCustomerOps.Ops[i];
                ExpectAdmit("roex2 admit " + ArcCustomerOps.Ops[i], cfg, path, "op009", null);
                // 只有自己那条规则放行：只配这一条的配置里，另外两条路径仍拒绝。
                BridgeConfig only = Cfg(ArcCustomerOps.Ops[i]);
                for (int j = 0; j < ArcCustomerOps.Ops.Length; j++)
                {
                    string other = Requests.ArcRoot + ArcCustomerOps.Ops[j];
                    if (j == i)
                    {
                        ExpectAdmit("roex2 own " + other, only, other, "op009", null);
                    }
                    else
                    {
                        ExpectRefused("roex2 foreign " + other, only, other, "op009", null);
                    }
                }
            }
            ExpectAdmit("roex2 create district", cfg, CreatePath, "op009", ArcKindRwMore.District);
            ExpectAdmit("roex2 delete district", cfg, DeletePath, "op009", ArcKindRwMore.District);
            ExpectRefused("roex2 create customer", cfg, CreatePath, "op009", "customer");
            ExpectRefused("roex2 delete customer", cfg, DeletePath, "op009", "customer");
            ExpectRefused("roex2 delete no archive", cfg, DeletePath, "op009", null);
            ExpectRefused("roex2 delete case", cfg, DeletePath, "op009", "District_Class");
            // create 与 delete 各自独立：只配 create 的规则不放行 delete，反之亦然。
            ExpectRefused("roex2 delete needs rule", Cfg("create"), DeletePath, "op009", ArcKindRwMore.District);
            ExpectRefused("roex2 create needs delete rule", Cfg("delete"), CreatePath, "op009", ArcKindRwMore.District);
            ExpectRefused("roex2 create no archive", cfg, CreatePath, "op009", null);
            ExpectRefused("roex2 create fa_card", cfg, CreatePath, "op009", ArcFa.Name);
            ExpectRefused("roex2 create case", cfg, CreatePath, "op009", "District_Class");
            ExpectRefused("roex2 update district", cfg, Requests.ArcRoot + "update", "op009", ArcKindRwMore.District);
            ExpectRefused("roex2 other operator", cfg, CreatePath, "op001", ArcKindRwMore.District);
            ExpectRefused("roex2 other operator delete", cfg, DeletePath, "op001", ArcKindRwMore.District);
            ExpectRefused("roex2 other account", cfg, CreatePath, "op009", ArcKindRwMore.District, ReadOnlyGateSelfTest.ExtraAcc);
            // 规则只写 customer_* 时 create / delete + district_class 仍拒绝（须有自己的规则）。
            ExpectRefused("roex2 create needs rule", Cfg("customer_fields"), CreatePath, "op009", ArcKindRwMore.District);
        }

        // create / delete 规则的 archives 缺省或为空时不匹配任何请求（配置加载会拒绝，这里直接构造防御）。
        static void CheckEmptyArchives()
        {
            for (int i = 0; i < ConfigRulesReadOnly.ArchiveOps.Length; i++)
            {
                string op = ConfigRulesReadOnly.ArchiveOps[i];
                string path = Requests.ArcRoot + op;
                string[][] variants = new string[][] { null, new string[0] };
                for (int j = 0; j < variants.Length; j++)
                {
                    BridgeConfig cfg = Cfg();
                    ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
                    rule.Accounts = new string[] { Listed };
                    rule.Operators = new string[] { "op009" };
                    rule.Type = "archives";
                    rule.Op = op;
                    rule.Archives = variants[j];
                    cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
                    ExpectRefused("roex2 no archives " + op + j, cfg, path, "op009", ArcKindRwMore.District);
                    ExpectRefused("roex2 no archives any " + op + j, cfg, path, "op009", "customer");
                    ExpectRefused("roex2 no archives none " + op + j, cfg, path, "op009", null);
                }
            }
        }

        static void CheckPost()
        {
            BridgeConfig cfg = Cfg();
            WorkItem ok = Item(cfg, CreatePath, ArcKindRwMore.District);
            WriteClassGate.Post(ok);
            ReadOnlyGateSelfTest.Expect("roex2 post create district", ok.Policy == ReadOnlyGate.ExceptionCode);
            WorkItem bad = Item(cfg, CreatePath, "customer");
            string code = null;
            try
            {
                WriteClassGate.Post(bad);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            ReadOnlyGateSelfTest.Expect("roex2 post create customer",
                code == ReadOnlyGate.Code && bad.Policy == ReadOnlyGate.Code);
            WorkItem del = Item(cfg, DeletePath, ArcKindRwMore.District);
            WriteClassGate.Post(del);
            ReadOnlyGateSelfTest.Expect("roex2 post delete district", del.Policy == ReadOnlyGate.ExceptionCode);
            WorkItem delBad = Item(cfg, DeletePath, "customer");
            code = null;
            try
            {
                WriteClassGate.Post(delBad);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            ReadOnlyGateSelfTest.Expect("roex2 post delete customer",
                code == ReadOnlyGate.Code && delBad.Policy == ReadOnlyGate.Code);
            for (int i = 0; i < ArcCustomerOps.Ops.Length; i++)
            {
                WorkItem item = Item(cfg, Requests.ArcRoot + ArcCustomerOps.Ops[i], null);
                WriteClassGate.Post(item);
                ReadOnlyGateSelfTest.Expect("roex2 post " + ArcCustomerOps.Ops[i],
                    item.Policy == ReadOnlyGate.ExceptionCode);
            }
        }

        static void CheckHealth()
        {
            try
            {
                ReadOnlyGate.Configure(Cfg());
                string json = ReadOnlyGate.HealthFragment();
                ReadOnlyGateSelfTest.Expect("roex2 health archives",
                    json.IndexOf("\"archives\":[\"" + ArcKindRwMore.District + "\"]", StringComparison.Ordinal) >= 0
                    && json.IndexOf("\"" + ArcCusFields.Op + "\"", StringComparison.Ordinal) >= 0
                    && json.IndexOf("\"" + ArcCusAddr.Op + "\"", StringComparison.Ordinal) >= 0);
                ReadOnlyGateSelfTest.Expect("roex2 health json",
                    new JavaScriptSerializer().DeserializeObject("{" + json.Substring(1) + "}") != null);
                object[] list = ReadOnlyGate.ExceptionSummaries();
                int withArchives = 0;
                for (int i = 0; i < list.Length; i++)
                {
                    if (((Dictionary<string, object>)list[i]).ContainsKey("archives"))
                    {
                        withArchives++;
                    }
                }
                ReadOnlyGateSelfTest.Expect("roex2 summaries",
                    list.Length == ArcCustomerOps.Ops.Length + 2 && withArchives == 2);
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        // type=vouchers：op 只能是登记表里的（create 等须写 voucher），不能带 archives；type 只能是 archives 或 vouchers；
        // archives 的 op 不能是 head_fix。
        static void CheckVoucherConfig()
        {
            string[] ro = new string[] { Listed };
            ReadOnlyExceptionRule[] rules = Parse(VoucherRule(VoucherHeadFix.Op, null), ro);
            ReadOnlyGateSelfTest.Expect("roex3 parse head_fix", rules.Length == 1 && rules[0].Type == "vouchers"
                && rules[0].Op == VoucherHeadFix.Op && rules[0].Archives == null);
            ExpectError("roex3 archives on head_fix", VoucherRule(VoucherHeadFix.Op, new object[] { ArcKindRwMore.District }),
                ro, "只能用于");
            ExpectError("roex3 op update no voucher", VoucherRule("update", null), ro, "必须给出");
            ExpectError("roex3 op delete no voucher", VoucherRule("delete", null), ro, "必须给出");
            Dictionary<string, object> delPo = VoucherRule("delete", null);
            delPo["voucher"] = "purchase_order";
            ExpectError("roex3 op delete purchase_order", delPo, ro, "目前只允许");
            ExpectError("roex3 op lock", VoucherRule("lock", null), ro, VoucherHeadFix.Op);
            ExpectError("roex3 op archives op", VoucherRule(ArcCusAddr.Op, null), ro, VoucherHeadFix.Op);
            ExpectError("roex3 op create no voucher", VoucherRule("create", null), ro, "必须给出");
            Dictionary<string, object> badType = VoucherRule(VoucherHeadFix.Op, null);
            badType["type"] = "voucher";
            ExpectError("roex3 unknown type", badType, ro, "目前只允许");
            ExpectError("roex3 archives type head_fix", RuleOf(VoucherHeadFix.Op, null), ro, "customer_fields");
            for (int i = 0; i < ArcCustomerOps.Ops.Length; i++)
            {
                ExpectError("roex3 archives on " + ArcCustomerOps.Ops[i],
                    RuleOf(ArcCustomerOps.Ops[i], new object[] { ArcKindRwMore.District }), ro, "只能用于");
            }
        }

        static void CheckVoucherGate()
        {
            BridgeConfig cfg = VoucherCfg();
            ExpectAdmitBody("roex3 admit head_fix", cfg, VoucherHeadFix.Path, VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex3 sale_return", cfg, VoucherHeadFix.Path, VBody(Listed, "op009", "sale_return"));
            ExpectRefusedBody("roex3 no type", cfg, VoucherHeadFix.Path, VBody(Listed, "op009", null));
            ExpectRefusedBody("roex3 update stays", cfg, "/u8co/v1/vouchers/update", VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex3 delete stays", cfg, "/u8co/v1/vouchers/delete", VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex3 other operator", cfg, VoucherHeadFix.Path, VBody(Listed, "op001", "dispatch"));
            ExpectRefusedBody("roex3 other account", cfg, VoucherHeadFix.Path, VBody(ReadOnlyGateSelfTest.ExtraAcc, "op009", "dispatch"));
            // 只有 archives 规则时 head_fix 仍拒绝；只有 vouchers 规则时客户专用路由和 archives/create 仍拒绝。
            ExpectRefusedBody("roex3 needs own rule", Cfg(), VoucherHeadFix.Path, VBody(Listed, "op009", "dispatch"));
            ExpectRefused("roex3 archives not opened", cfg, Requests.ArcRoot + ArcCusFields.Op, "op009", null);
            ExpectRefused("roex3 create not opened", cfg, CreatePath, "op009", ArcKindRwMore.District);
            CheckVoucherDelete();
        }

        // vouchers/delete：配了 (delete, sale_order) 与 (delete, dispatch) 时两者都放行；没配的单据类型（含销售发票）、
        // 档案删除、别的操作员仍拒绝。
        static void CheckVoucherDelete()
        {
            const string path = "/u8co/v1/vouchers/delete";
            BridgeConfig both = VoucherDeleteCfg("sale_order", "dispatch");
            ExpectAdmitBody("roex3 delete sale_order", both, path, VBody(Listed, "op009", "sale_order"));
            ExpectAdmitBody("roex3 delete dispatch", both, path, VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex3 delete sale_invoice", both, path, VBody(Listed, "op009", "sale_invoice"));
            ExpectRefusedBody("roex3 delete other operator", both, path, VBody(Listed, "op001", "dispatch"));
            BridgeConfig so = VoucherDeleteCfg("sale_order");
            ExpectRefusedBody("roex3 delete dispatch not listed", so, path, VBody(Listed, "op009", "dispatch"));
            ExpectRefused("roex3 delete no archives", both, DeletePath, "op009", ArcKindRwMore.District);
        }

        static BridgeConfig VoucherDeleteCfg(params string[] kinds)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            ReadOnlyExceptionRule[] rules = new ReadOnlyExceptionRule[kinds.Length];
            for (int i = 0; i < kinds.Length; i++)
            {
                rules[i] = new ReadOnlyExceptionRule();
                rules[i].Accounts = new string[] { Listed };
                rules[i].Operators = new string[] { "op009" };
                rules[i].Type = "vouchers";
                rules[i].Op = "delete";
                rules[i].Voucher = kinds[i];
            }
            cfg.ReadOnlyExceptions = rules;
            return cfg;
        }

        static void CheckVoucherPost()
        {
            BridgeConfig cfg = VoucherCfg();
            WorkItem ok = VItem(cfg, VoucherHeadFix.Path, "dispatch");
            WriteClassGate.Post(ok);
            ReadOnlyGateSelfTest.Expect("roex3 post head_fix", ok.Policy == ReadOnlyGate.ExceptionCode);
            string[] bad = new string[] { "sale_return", "sale_order" };
            for (int i = 0; i < bad.Length; i++)
            {
                WorkItem item = VItem(cfg, VoucherHeadFix.Path, bad[i]);
                string code = null;
                try
                {
                    WriteClassGate.Post(item);
                }
                catch (BridgeException ex)
                {
                    code = ex.Code;
                }
                ReadOnlyGateSelfTest.Expect("roex3 post " + bad[i], code == ReadOnlyGate.Code && item.Policy == ReadOnlyGate.Code);
            }
            WorkItem update = VItem(cfg, "/u8co/v1/vouchers/update", "dispatch");
            string refused = null;
            try
            {
                WriteClassGate.Post(update);
            }
            catch (BridgeException ex)
            {
                refused = ex.Code;
            }
            ReadOnlyGateSelfTest.Expect("roex3 post update", refused == ReadOnlyGate.Code);
            try
            {
                ReadOnlyGate.Configure(cfg);
                string json = ReadOnlyGate.HealthFragment();
                ReadOnlyGateSelfTest.Expect("roex3 health", json.IndexOf("\"type\":\"vouchers\"", StringComparison.Ordinal) >= 0
                    && json.IndexOf("\"op\":\"head_fix\"", StringComparison.Ordinal) >= 0);
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        // so_defines：配置可解析；只放行 vouchers/so_defines + sale_order；与 head_fix 互不放行；入队后同样判断。
        static void CheckSoDefines()
        {
            string[] ro = new string[] { Listed };
            ReadOnlyExceptionRule[] rules = Parse(VoucherRule(VoucherSoDefines.Op, null), ro);
            ReadOnlyGateSelfTest.Expect("roex4 parse so_defines", rules.Length == 1 && rules[0].Op == VoucherSoDefines.Op);
            ExpectError("roex4 archives on so_defines",
                VoucherRule(VoucherSoDefines.Op, new object[] { ArcKindRwMore.District }), ro, "只能用于");
            ExpectError("roex4 archives type so_defines", RuleOf(VoucherSoDefines.Op, null), ro, "customer_fields");
            BridgeConfig cfg = VoucherCfg(VoucherSoDefines.Op);
            string path = VoucherSoDefines.Path;
            ExpectAdmitBody("roex4 admit so_defines", cfg, path, VBody(Listed, "op009", "sale_order"));
            ExpectRefusedBody("roex4 dispatch", cfg, path, VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex4 no type", cfg, path, VBody(Listed, "op009", null));
            ExpectRefusedBody("roex4 update stays", cfg, "/u8co/v1/vouchers/update", VBody(Listed, "op009", "sale_order"));
            ExpectRefusedBody("roex4 head_fix not opened", cfg, VoucherHeadFix.Path, VBody(Listed, "op009", "dispatch"));
            ExpectRefusedBody("roex4 other operator", cfg, path, VBody(Listed, "op001", "sale_order"));
            ExpectRefusedBody("roex4 head_fix rule only", VoucherCfg(VoucherHeadFix.Op), path, VBody(Listed, "op009", "sale_order"));
            WorkItem ok = VItem(cfg, path, "sale_order");
            WriteClassGate.Post(ok);
            ReadOnlyGateSelfTest.Expect("roex4 post so_defines", ok.Policy == ReadOnlyGate.ExceptionCode);
            WorkItem bad = VItem(cfg, path, "dispatch");
            string code = null;
            try
            {
                WriteClassGate.Post(bad);
            }
            catch (BridgeException ex)
            {
                code = ex.Code;
            }
            ReadOnlyGateSelfTest.Expect("roex4 post dispatch", code == ReadOnlyGate.Code);
        }

        static Dictionary<string, object> VoucherRule(string op, object archives)
        {
            Dictionary<string, object> rule = RuleOf(op, archives);
            rule["type"] = "vouchers";
            return rule;
        }

        static BridgeConfig VoucherCfg()
        {
            return VoucherCfg(VoucherHeadFix.Op);
        }

        static BridgeConfig VoucherCfg(string op)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Listed };
            rule.Operators = new string[] { "op009" };
            rule.Type = "vouchers";
            rule.Op = op;
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[] { rule };
            return cfg;
        }

        static void ExpectAdmitBody(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            ReadOnlyGateSelfTest.Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode);
        }

        static void ExpectRefusedBody(string name, BridgeConfig cfg, string path, byte[] body)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, body, draft);
            ReadOnlyGateSelfTest.Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code);
        }

        // 单据路由的请求体（只有该路由允许的键）；口令同样故意解不开。
        static byte[] VBody(string acc, string user, string type)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = acc;
            body["year"] = "2026";
            body["operator"] = user;
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            body["id"] = 7;
            if (type != null)
            {
                body["type"] = type;
            }
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        }

        static WorkItem VItem(BridgeConfig cfg, string path, string type)
        {
            WorkItem item = Item(cfg, path, null);
            item.Body["type"] = type;
            item.Body["id"] = 7;
            return item;
        }

        // 配置：客户专用路由各一条，加 create / delete 各限 district_class，都是 801 + op009。
        static BridgeConfig Cfg()
        {
            List<string> ops = new List<string>(ArcCustomerOps.Ops);
            ops.AddRange(ConfigRulesReadOnly.ArchiveOps);
            return Cfg(ops.ToArray());
        }

        static BridgeConfig Cfg(params string[] ops)
        {
            BridgeConfig cfg = ReadOnlyGateSelfTest.CfgEx();
            cfg.ReadOnlyExceptions = new ReadOnlyExceptionRule[ops.Length];
            for (int i = 0; i < ops.Length; i++)
            {
                ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
                rule.Accounts = new string[] { Listed };
                rule.Operators = new string[] { "op009" };
                rule.Type = "archives";
                rule.Op = ops[i];
                rule.Archives = Array.IndexOf(ConfigRulesReadOnly.ArchiveOps, ops[i]) >= 0
                    ? new string[] { ArcKindRwMore.District } : null;
                cfg.ReadOnlyExceptions[i] = rule;
            }
            return cfg;
        }

        internal static Dictionary<string, object> RuleOf(string op, object archives)
        {
            Dictionary<string, object> rule = ReadOnlyGateSelfTest.RuleDict();
            rule["op"] = op;
            if (archives != null)
            {
                rule["archives"] = archives;
            }
            return rule;
        }

        internal static ReadOnlyExceptionRule[] Parse(Dictionary<string, object> rule, string[] ro)
        {
            return ConfigRulesReadOnly.ReadOnlyExceptions(ReadOnlyGateSelfTest.ExMap(new object[] { rule }), ro);
        }

        internal static void ExpectError(string name, Dictionary<string, object> rule, string[] ro, string text)
        {
            ReadOnlyGateSelfTest.ExpectConfigError(name, ReadOnlyGateSelfTest.ExMap(new object[] { rule }), ro, text);
        }

        internal static void ExpectAdmit(string name, BridgeConfig cfg, string path, string user, string archive)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, Body(Listed, user, archive), draft);
            ReadOnlyGateSelfTest.Expect(name, code == "bad_request" && draft.Policy == ReadOnlyGate.ExceptionCode);
        }

        internal static void ExpectRefused(string name, BridgeConfig cfg, string path, string user, string archive)
        {
            ExpectRefused(name, cfg, path, user, archive, Listed);
        }

        static void ExpectRefused(string name, BridgeConfig cfg, string path, string user, string archive, string acc)
        {
            AuditDraft draft = new AuditDraft();
            string code = ReadOnlyGateSelfTest.CodeWith(cfg, path, Body(acc, user, archive), draft);
            ReadOnlyGateSelfTest.Expect(name, code == ReadOnlyGate.Code && draft.Policy == ReadOnlyGate.Code);
        }

        // 口令故意写成解不开的值：放行时在解密处 400，拒绝发生在解密之前。
        static byte[] Body(string acc, string user, string archive)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["acc"] = acc;
            body["year"] = "2026";
            body["operator"] = user;
            body["date"] = "2026-01-15";
            body["password_enc"] = "not-a-ciphertext";
            body["code"] = "C900001";
            if (archive != null)
            {
                body["archive"] = archive;
            }
            return Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
        }

        internal static WorkItem Item(BridgeConfig cfg, string path, string archive)
        {
            WorkItem item = new WorkItem();
            item.Config = cfg;
            item.Path = path;
            item.Acc = Listed;
            item.Operator = "op009";
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["code"] = "C900001";
            if (archive != null)
            {
                body["archive"] = archive;
            }
            item.Body = body;
            return item;
        }
    }
}

using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的只读例外规则（ConfigRulesReadOnly、ReadOnlyOldForms、ReadOnlyGate.Judge，由 ReadOnlyGateSelfTest 调用），按表核对：
    // 每种旧写法展开成的 id，以及它对每个请求的判定与改用操作 id 之前相同（冻结的判定表 res/write-operation-decisions.json）；
    // 一份混合账套、操作员、调用系统的配置同样核对；旧写法与 open 写法的配置错误；open 的判定。不连库、不建 COM。
    internal static class ReadOnlyRulesSelfTest
    {
        const string Acc = "801";
        const string App = "app-a";
        static readonly string[] Accounts = new string[] { "801", "802", "803" };
        static List<Dictionary<string, object>> _requests;

        public static void Run()
        {
            _requests = WriteOperationsSelfTest.FrozenRequests();
            Dictionary<string, object> decisions = WriteOperationsSelfTest.DecisionFile();
            CheckOldForms(decisions);
            CheckConfiguration((Dictionary<string, object>)decisions["configuration"]);
            CheckOldErrors();
            CheckOpenErrors();
            CheckOpenSwitch();
            CheckOpen();
            CheckOpenHealth();
            CheckOperatorCase();
        }

        static void CheckOldForms(Dictionary<string, object> decisions)
        {
            object[] forms = (object[])WriteOperationsSelfTest.VectorFile()["legacy_rules"];
            object[] old = (object[])decisions["legacy_rules"];
            Expect("form count", forms.Length == old.Length);
            List<ReadOnlyExceptionRule> all = new List<ReadOnlyExceptionRule>();
            for (int i = 0; i < forms.Length; i++)
            {
                Dictionary<string, object> form = (Dictionary<string, object>)forms[i];
                Dictionary<string, object> item = (Dictionary<string, object>)form["rule"];
                string[] ids = Array.ConvertAll((object[])form["ids"], delegate(object id) { return (string)id; });
                foreach (bool byCaller in new bool[] { false, true })
                {
                    ReadOnlyExceptionRule rule = Parse(Who(item, byCaller));
                    Expect("form ids " + i.ToString(), new HashSet<string>(ids).SetEquals(rule.Ids) && ids.Length == rule.Ids.Length && rule.Open == null);
                    string kind = byCaller ? ReadOnlyGate.MatchCaller : ReadOnlyGate.MatchOperator;
                    Compare("form " + i.ToString(), new ReadOnlyExceptionRule[] { rule }, new ReadOnlyGate.Caller(Acc, "op001", App), Marks((object[])old[i], kind));
                    if (!byCaller)
                    {
                        all.Add(rule);
                    }
                }
                Expect("form openable " + i.ToString(), Array.TrueForAll(ids, WriteOperations.Openable));
            }
            Compare("all forms", all.ToArray(), new ReadOnlyGate.Caller(Acc, "op001", null),
                Marks((object[])decisions["all_rules"], ReadOnlyGate.MatchOperator));
        }

        static void CheckConfiguration(Dictionary<string, object> config)
        {
            ReadOnlyExceptionRule[] rules = ConfigRulesReadOnly.ReadOnlyExceptions(ReadOnlyGateSelfTest.ExMap(config["rules"]), Accounts);
            foreach (object raw in (object[])config["asks"])
            {
                Dictionary<string, object> ask = (Dictionary<string, object>)raw;
                Dictionary<int, string> marks = Marks((object[])ask["by_operator"], ReadOnlyGate.MatchOperator);
                foreach (KeyValuePair<int, string> one in Marks((object[])ask["by_caller"], ReadOnlyGate.MatchCaller))
                {
                    marks.Add(one.Key, one.Value);
                }
                ReadOnlyGate.Caller who = new ReadOnlyGate.Caller((string)ask["acc"], (string)ask["operator"], ask["caller"] as string);
                Compare("configuration " + who.Acc + " " + who.User + " " + who.Trust, rules, who, marks);
            }
        }

        static Dictionary<int, string> Marks(object[] indexes, string kind)
        {
            Dictionary<int, string> marks = new Dictionary<int, string>();
            foreach (object index in indexes)
            {
                marks.Add((int)index, kind);
            }
            return marks;
        }

        static void Compare(string name, ReadOnlyExceptionRule[] rules, ReadOnlyGate.Caller who, Dictionary<int, string> old)
        {
            for (int i = 0; i < _requests.Count; i++)
            {
                string route = (string)_requests[i]["route"];
                Dictionary<string, object> body = (Dictionary<string, object>)_requests[i]["body"];
                string before;
                old.TryGetValue(i, out before);
                if (Changed(route, body))
                {
                    Expect(name + " refused before " + i.ToString(), before == null);
                    continue;
                }
                string now = Judge(rules, who, route, body);
                Expect(name + " request " + i.ToString() + " " + route + " " + (now ?? "refused"), now == before);
            }
        }

        // 判定有意改变的请求：执行同一操作的旧版审核路由和 API 的 intercompany/generate_buyer；制单、取消制单带 ids 而省略顶层 type。
        static bool Changed(string route, Dictionary<string, object> body)
        {
            if (route == "sale-orders/verify" || route == "dispatches/verify" || route == "intercompany/generate_buyer")
            {
                return true;
            }
            object[] ids = Requests.Field(body, "ids") as object[];
            return (route == "arap/voucher" || route == "arap/voucher/delete") && ids != null && ids.Length > 0 && !body.ContainsKey("type");
        }

        static string Judge(ReadOnlyExceptionRule[] rules, ReadOnlyGate.Caller who, string route, Dictionary<string, object> body)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ReadOnlyExceptions = rules;
            WriteRequestInfo info = new WriteRequestInfo();
            info.DryRun = true.Equals(Requests.Field(body, DryRunReq.Field));
            return ReadOnlyGate.Judge(cfg, who, "/u8co/v1/" + route, body, info);
        }

        // type | op | voucher 或 archives 的值（- 不写，空为空串）| 报错里的文字。
        static readonly string[] OldErrors = new string[]
        {
            "gl|create|-|type 目前只允许 archives, vouchers, workflow, arap：gl",
            "archives|update|-|op 目前只允许 customer_person",
            "archives|delete|customer|archives 在 op=delete 下目前只允许 district_class：customer",
            "archives|create|vendor|archives 在 op=create 下目前只允许 district_class, customer, inventory：vendor",
            "archives|create|-|缺少 archives",
            "archives|customer_fields|customer|archives 只能用于 op=create / delete",
            "vouchers|lock|sale_order|op 在 type=vouchers 下目前只允许 head_fix, so_defines, tax_fix, create",
            "vouchers|create|-|voucher 在 op=create 时必须给出",
            "vouchers|create|arrival|voucher 在 op=create 下目前只允许 sale_order, other_out, purchase_order, ar_bill：arrival",
            "vouchers|create|Sale_Order|voucher 在 op=create 下目前只允许",
            "vouchers|head_fix|sale_order|voucher 在 op=head_fix 下目前只允许 dispatch：sale_order",
            "vouchers|arap_verify|ar_bill|voucher 在 op=arap_verify 下目前只允许 sale_invoice, purchase_invoice",
            "vouchers|generate|dispatch<-sale_order|voucher 在 op=generate 下目前只允许 dispatch, sale_invoice",
            "workflow|submit|qm_incoming_check|op 在 type=workflow 下目前只允许 approve, disagree：submit",
            "workflow|approve|-|voucher 在 type=workflow 时必须给出",
            "workflow|approve|sale_order|voucher 在 type=workflow 的 op=approve 下目前只允许 qm_incoming_check",
            "arap|writeoff/auto|ar_receipt|op 在 type=arap 下目前只允许 writeoff, voucher, writeoff_cancel, voucher_redo, voucher_delete",
            "arap|writeoff|-|voucher 在 type=arap 时必须给出",
            "arap|writeoff|sale_invoice|voucher 在 type=arap 的 op=writeoff 下目前只允许 ar_receipt, ap_payment：sale_invoice",
            "arap|writeoff_cancel|ap_payment|voucher 在 type=arap 的 op=writeoff_cancel 下目前只允许 ar_receipt",
            "arap|voucher|ap_bill|voucher 在 type=arap 的 op=voucher 下目前只允许 sale_invoice",
            "arap|voucher_delete||voucher 在 type=arap 的 op=voucher_delete 下目前只允许 sale_invoice, purchase_invoice, ar_bill"
        };

        static void CheckOldErrors()
        {
            foreach (string row in OldErrors)
            {
                string[] cell = row.Split('|');
                Dictionary<string, object> item = new Dictionary<string, object>();
                item["type"] = cell[0];
                item["op"] = cell[1];
                if (cell[2] != "-")
                {
                    item[cell[0] == "archives" ? "archives" : "voucher"] = cell[0] == "archives" ? (object)new object[] { cell[2] } : cell[2];
                }
                Fails("old " + row, Who(item, true), cell[3]);
            }
            Dictionary<string, object> stray = Who(Item("type", "arap"), false);
            stray["op"] = "voucher";
            stray["voucher"] = "sale_invoice";
            stray["archives"] = new object[] { "customer" };
            Fails("old archives elsewhere", stray, "archives 只能用于 type=archives 的 op=create / delete");
            Dictionary<string, object> arc = Who(Item("type", "archives"), false);
            arc["op"] = ArcPerson.Op;
            arc["voucher"] = "dispatch";
            Fails("old voucher on archives", arc, "voucher 只能用于 type=vouchers、workflow 或 arap");
        }

        static void CheckOpenErrors()
        {
            const string ok = "gl/vouchers/create";
            Fails("open empty", Open(), "open 不能为空");
            Fails("open text", Who(Item("open", ok), true), "open 必须是字符串数组");
            Fails("open dup", Open(ok, ok), "重复");
            Fails("open unknown", Open("vouchers/create"), "open 不能开放 vouchers/create：写入操作目录里没有这个编号");
            Fails("open wildcard", Open("vouchers/*"), "没有这个编号");
            Fails("open question mark", Open("vouchers/create:?"), "没有这个编号");
            Fails("open sql", Open(ok, "gl/vouchers/unpost"), "open 不能开放 gl/vouchers/unpost：由受控 SQL 写入");
            Fails("open no case", Open("vouchers/position_clear:sale_out"), "没有真实执行过的回归用例");
            foreach (string key in new string[] { "type", "op", "voucher", "archives" })
            {
                Dictionary<string, object> mixed = Open(ok);
                mixed[key] = "x";
                Fails("open with " + key, mixed, "写了 open，不能再写 " + key);
            }
            Dictionary<string, object> both = Open(ok);
            both["operators"] = new object[] { "op001" };
            Fails("open identity", both, "恰好写 operators 或 callers 之一");
            Dictionary<string, object> stray = Open(ok);
            stray["accounts"] = new object[] { "804" };
            Fails("open account", stray, "readOnlyAccounts");
        }

        // 开关为 false 时改由受控 SQL 写入的操作不能用 open 开放；缺省与 true 可以。
        static void CheckOpenSwitch()
        {
            Dictionary<string, object> map = ReadOnlyGateSelfTest.ExMap(new object[] { Open("periods/close#close:gl") });
            string[] accounts = new string[] { "801" };
            Expect("open switch default", ConfigRulesReadOnly.ReadOnlyExceptions(map, accounts).Length == 1);
            map["glCloseViaService"] = true;
            Expect("open switch on", ConfigRulesReadOnly.ReadOnlyExceptions(map, accounts).Length == 1);
            map["glCloseViaService"] = false;
            ReadOnlyGateSelfTest.ExpectConfigError("open switch off", map, accounts, "glCloseViaService 为 false 时由受控 SQL 写入");
        }

        // 一个请求的每个操作都要写明；各操作可以由不同的规则命中，种类记主操作那条；全部由 open 命中才算逐个写明。
        static void CheckOpen()
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_out";
            body["reverify"] = true;
            string[] ids = WriteOperationIds.Of(SaleOutJointImplied.Update, body);
            Expect("open joint ids", ids.Length == 3 && ids[0] == "vouchers/update:sale_out");
            ReadOnlyGate.Caller who = new ReadOnlyGate.Caller(Acc, "op001", App);
            bool named;
            Expect("open joint", ReadOnlyGate.MatchOf(Rules(Open(ids)), who, ids, out named) == ReadOnlyGate.MatchCaller && named);
            foreach (string gone in ids)
            {
                string[] left = Array.FindAll(ids, delegate(string id) { return id != gone; });
                Expect("open without " + gone, ReadOnlyGate.MatchOf(Rules(Open(left)), who, ids, out named) == null && !named);
            }
            Dictionary<string, object> main = Who(Item("open", new object[] { ids[0] }), false);
            Dictionary<string, object> verify = Who(Item("type", "vouchers"), true);
            verify["op"] = "verify";
            verify["voucher"] = "sale_out";
            Expect("open and old", ReadOnlyGate.MatchOf(Rules(main, verify), who, ids, out named) == ReadOnlyGate.MatchOperator && !named);
        }

        static void CheckOpenHealth()
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ReadOnlyAccounts = new string[] { Acc };
            cfg.ReadOnlyExceptions = Rules(Open("vouchers/create:sale_order"));
            try
            {
                ReadOnlyGate.Configure(cfg);
                Expect("open health", ReadOnlyGate.HealthFragment() == ",\"read_only_accounts\":[\"801\"],\"read_only_exceptions\":["
                    + "{\"accounts\":[\"801\"],\"callers\":[\"app-a\"],\"open\":[\"vouchers/create:sale_order\"]}]");
                Dictionary<string, object> summary = (Dictionary<string, object>)ReadOnlyGate.ExceptionSummaries()[0];
                Expect("open summary", summary.Count == 3 && ((string[])summary["open"]).Length == 1);
            }
            finally
            {
                ReadOnlyGate.Configure(null);
            }
        }

        // 操作员只忽略 ASCII 大小写：opß 与 opss、Kelvin 符号 K 与 k 都不相等（与 API ascii_fold 一致）。
        static void CheckOperatorCase()
        {
            Expect("ascii fold", AsciiIgnoreCase.Instance.Equals("OP009", "op009") && !AsciiIgnoreCase.Instance.Equals("op\u00df", "opss")
                && !AsciiIgnoreCase.Instance.Equals("op\u212a", "opk"));
        }

        static Dictionary<string, object> Item(string key, object value)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item[key] = value;
            return item;
        }

        static Dictionary<string, object> Open(params string[] ids)
        {
            return Who(Item("open", Array.ConvertAll(ids, delegate(string id) { return (object)id; })), true);
        }

        // 补上账套 801 与身份：调用系统 app-a 或操作员 op001。
        static Dictionary<string, object> Who(Dictionary<string, object> item, bool byCaller)
        {
            Dictionary<string, object> rule = new Dictionary<string, object>(item);
            rule["accounts"] = new object[] { Acc };
            rule[byCaller ? "callers" : "operators"] = new object[] { byCaller ? App : "op001" };
            return rule;
        }

        static ReadOnlyExceptionRule[] Rules(params Dictionary<string, object>[] items)
        {
            return ConfigRulesReadOnly.ReadOnlyExceptions(ReadOnlyGateSelfTest.ExMap(items), Accounts);
        }

        static ReadOnlyExceptionRule Parse(Dictionary<string, object> item)
        {
            return Rules(item)[0];
        }

        static void Fails(string name, Dictionary<string, object> item, string text)
        {
            ReadOnlyGateSelfTest.ExpectConfigError("ro rules " + name, ReadOnlyGateSelfTest.ExMap(new object[] { item }), Accounts, text);
        }

        static void Expect(string name, bool ok)
        {
            ReadOnlyGateSelfTest.Expect("ro rules " + name, ok);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的发票 + 应收单合并制单：
    // (1) 只读例外：放行的单据类型组合（KindSetCases），ids 里每种单据类型都要有规则命中，制单与取消制单同一口径，
    //     应收单的新增 / 审核 / 弃审 / 删除各自开放；
    // (2) 取消制单的 ids：经真实路由解析，以及凭证来源与请求的单据一一对应（ArapVoucherDropSet.CheckSame）；
    // (3) 预演组合「应收审核 → 新增应收单 → 审核 → 合并制单」：只读账套上逐步放行，正式组合里制单仍 not_composable，步骤结果形状；
    //     制单步骤按预演解析（with_arap_verify）；退回组合的正式解析。
    // 与 API tests/test_readonly_exceptions_arap_mixed.py、test_co_compose_arap_voucher.py 同一组用例。不连库、不建 COM。
    internal static class ArapMixedVoucherSelfTest
    {
        const string Acc = "801";
        const string App = "app-a";
        const string Inv = "sale_invoice";
        const string Bill = "ar_bill";
        const string Make = "voucher";
        const string Drop = "voucher_delete";
        const string Root = "/u8co/v1/vouchers/";
        const string Ids = "\"ids\":[{\"type\":\"sale_invoice\",\"id\":7},{\"type\":\"ar_bill\",\"id\":7}]";
        const string MakeBody = "\"flag\":\"AR\",\"type\":\"sale_invoice\"," + Ids;
        const string DropBody = "\"flag\":\"AR\",\"pz_id\":\"AR0000000000001\",\"type\":\"sale_invoice\"," + Ids;

        // 只读账套上放行的单据类型组合，各类型的规则都有：「1 放行 / 0 拒绝|op|顶层 type|ids 各项的 type」，单张时最后一段为空。
        // API 测试 test_kind_sets_match_the_bridge 读这张表，用同一组规则核对 match_of。
        static readonly string[] KindSetCases = new string[]
        {
            "1|voucher|sale_invoice|",
            "1|voucher|sale_invoice|sale_invoice,sale_invoice",
            "1|voucher|ar_receipt|",
            "1|voucher|ar_receipt|ar_receipt,ar_receipt",
            "1|voucher|purchase_invoice|purchase_invoice,purchase_invoice",
            "1|voucher|ap_payment|",
            "1|voucher|sale_invoice|sale_invoice,ar_bill",
            "1|voucher|ar_bill|ar_bill,sale_invoice",
            "1|voucher|sale_invoice|sale_invoice,ar_bill,sale_invoice,ar_bill",
            "0|voucher|ar_bill|",
            "0|voucher|ar_bill|ar_bill,ar_bill",
            "0|voucher|sale_invoice|ar_bill,ar_bill",
            "0|voucher|ar_bill|sale_invoice,sale_invoice",
            "0|voucher|sale_invoice|sale_invoice,ar_receipt",
            "0|voucher|ar_receipt|sale_invoice,ar_receipt",
            "0|voucher|ar_receipt|ar_receipt,ar_bill",
            "0|voucher|sale_invoice|sale_invoice,ar_bill,ar_receipt",
            "0|voucher|ar_receipt|sale_invoice,ar_bill",
            "0|voucher|purchase_invoice|purchase_invoice,ap_payment",
            "1|voucher_delete|sale_invoice|",
            "1|voucher_delete|purchase_invoice|",
            "1|voucher_delete|sale_invoice|sale_invoice,sale_invoice",
            "1|voucher_delete|sale_invoice|sale_invoice,ar_bill",
            "1|voucher_delete|ar_bill|sale_invoice,ar_bill",
            "0|voucher_delete|ar_bill|",
            "0|voucher_delete|ar_bill|ar_bill,ar_bill",
            "0|voucher_delete|sale_invoice|ar_bill,ar_bill",
            "0|voucher_delete|sale_invoice|sale_invoice,ar_receipt"
        };

        public static void Run()
        {
            CheckKindSets();
            CheckMixed("make", Requests.ArapVoucherPath, Make, MakeBody);
            CheckMixed("drop", Requests.ArapVoucherDropPath, Drop, DropBody);
            CheckShapes();
            CheckBill();
            CheckDropParse();
            CheckDropRoute();
            CheckDropSet();
            CheckDropKind();
            CheckRegistry();
            CheckComposeGate();
            CheckStepBody();
            CheckPreAuditStep();
            CheckEngineMix();
        }

        static void CheckKindSets()
        {
            foreach (string row in KindSetCases)
            {
                string[] cell = row.Split('|');
                List<ReadOnlyExceptionRule> rules = new List<ReadOnlyExceptionRule>();
                foreach (string kind in ReadOnlyOldForms.KindsOf("arap", cell[1]))
                {
                    rules.Add(Rule("arap", cell[1], kind));
                }
                string flag = ArapVoucherReq.FlagOf(cell[2]);
                string body = "\"flag\":\"" + flag + "\",\"type\":\"" + cell[2] + "\"";
                if (cell[3].Length > 0)
                {
                    List<string> ids = new List<string>();
                    foreach (string kind in cell[3].Split(','))
                    {
                        ids.Add("{\"type\":\"" + kind + "\",\"id\":" + (ids.Count + 1).ToString() + "}");
                    }
                    body += ",\"ids\":[" + string.Join(",", ids.ToArray()) + "]";
                }
                bool open = Gate(cell[1] == Drop ? Requests.ArapVoucherDropPath : Requests.ArapVoucherPath, body, App, rules.ToArray()) != null;
                Expect("kind set " + row, open == (cell[0] == "1"));
            }
        }

        // 两种类型都有规则才放行：各条可以是 callers 或 operators；少一条、换调用系统、混进没有规则的类型都 403。
        static void CheckMixed(string tag, string path, string op, string body)
        {
            ReadOnlyExceptionRule inv = Rule("arap", op, Inv);
            ReadOnlyExceptionRule bill = Rule("arap", op, Bill);
            Expect(tag + " both", Gate(path, body, App, inv, bill) == ReadOnlyGate.MatchCaller);
            Expect(tag + " only invoice", Gate(path, body, App, inv) == null);
            Expect(tag + " only bill", Gate(path, body, App, bill) == null);
            Expect(tag + " other caller", Gate(path, body, "tool", inv, bill) == null);
            ReadOnlyExceptionRule byUser = Rule("arap", op, Bill);
            byUser.Callers = null;
            byUser.Operators = new string[] { "op001" };
            Expect(tag + " bill by operator", Gate(path, body, App, inv, byUser) == ReadOnlyGate.MatchCaller);
            byUser.Operators = new string[] { "op002" };
            Expect(tag + " bill other operator", Gate(path, body, App, inv, byUser) == null);
            string receipt = body.Replace("{\"type\":\"ar_bill\"", "{\"type\":\"ar_receipt\"");
            Expect(tag + " uncovered kind", Gate(path, receipt, App, inv, bill) == null);
            // 制单规则不连带取消制单，反过来也一样。
            string other = op == Make ? Drop : Make;
            Expect(tag + " other op", Gate(path, body, App, inv, Rule("arap", other, Bill)) == null);
        }

        static void CheckShapes()
        {
            ReadOnlyExceptionRule[] both = new ReadOnlyExceptionRule[]
            {
                Rule("arap", Make, Inv), Rule("arap", Make, Bill),
                Rule("arap", Drop, Inv), Rule("arap", Drop, Bill),
                Rule("vouchers", "arap_verify", Inv)
            };
            foreach (string path in new string[] { Requests.ArapVoucherPath, Requests.ArapVoucherDropPath })
            {
                string body = path == Requests.ArapVoucherPath ? MakeBody : DropBody;
                Expect("shape ids text " + path, Gate(path, body.Replace(Ids, "\"ids\":\"7,8\""), App, both) == null);
                Expect("shape ids item " + path, Gate(path, body.Replace(Ids, "\"ids\":[7,8]"), App, both) == null);
                Expect("shape ids type " + path, Gate(path, body.Replace("{\"type\":\"ar_bill\"", "{\"type\":1"), App, both) == null);
            }
            // with_arap_verify 只用于同一类发票：混合 ids 不放行（两条审核、制单规则都在也一样）。
            Expect("shape pre audit", Gate(Requests.ArapVoucherPath, MakeBody + ",\"dry_run\":true,\"with_arap_verify\":true", App, both) == null);
        }

        // 应收单的新增、审核、弃审、删除：各自开放，不连带修改和应付单。
        static void CheckBill()
        {
            string bill = "\"type\":\"ar_bill\",\"id\":7";
            Expect("bill create", Gate(Root + "create", "\"type\":\"ar_bill\"", App, Rule("vouchers", "create", Bill)) != null);
            ReadOnlyExceptionRule verify = Rule("vouchers", "verify", Bill);
            Expect("bill verify", Gate(Root + "verify", bill + ",\"action\":\"verify\"", App, verify) != null
                && Gate(Root + "verify", bill + ",\"action\":\"unverify\"", App, verify) != null
                && Gate(Root + "delete", bill, App, verify) == null);
            Expect("bill delete", Gate(Root + "delete", bill, App, Rule("vouchers", "delete", Bill)) != null);
            Expect("bill closed", Array.IndexOf(ReadOnlyOldForms.KindsOf("vouchers", "update"), Bill) < 0
                && Array.IndexOf(ReadOnlyOldForms.KindsOf("vouchers", "arap_verify"), Bill) < 0
                && Array.IndexOf(ReadOnlyOldForms.KindsOf("vouchers", "create"), "ap_bill") < 0
                && Array.IndexOf(ReadOnlyOldForms.KindsOf("vouchers", "delete"), "ap_bill") < 0);
        }

        static void CheckDropParse()
        {
            VoucherDropAsk ask = ArapVoucherReq.ParseDrop(Raw("{" + DropBody + "}"));
            Expect("drop ids", ask.Kind == Inv && ask.Refs.Count == 2 && ask.Refs[1].Kind == Bill && ask.Refs[1].Id == 7 && !ask.WithUnverify);
            VoucherDropAsk noType = ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AR\",\"pz_id\":\"AR1\"," + Ids + "}"));
            Expect("drop ids no type", noType.Kind == Inv && noType.Refs.Count == 2);
            foreach (string bad in new string[] { "1", "true", "[\"sale_invoice\"]", "{}" })
            {
                BadDrop("drop type " + bad, "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":" + bad + "," + Ids + "}", "type");
                BadDrop("drop type alone " + bad, "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":" + bad + "}", "type");
            }
            Expect("drop without ids", ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AR\",\"pz_id\":\"AR1\"}")).Refs.Count == 0);
            BadDrop("drop ids unverify", "{" + DropBody + ",\"with_arap_unverify\":true}", ArapVoucherDrop.WithUnverifyField);
            BadDrop("drop ids top type", "{" + DropBody.Replace("\"type\":\"sale_invoice\",\"ids\"", "\"type\":\"ar_receipt\",\"ids\"") + "}", "type");
            BadDrop("drop ids side", "{" + DropBody.Replace("\"type\":\"ar_bill\"", "\"type\":\"ap_bill\"") + "}", "ids.1.type");
            BadDrop("drop ids one", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"ids\":[{\"type\":\"ar_bill\",\"id\":7}]}", "ids");
        }

        // 取消制单带 ids 经真实路由（字段表、公共校验、ParseDrop）与正式退回组合解析。
        static void CheckDropRoute()
        {
            WorkItem item = ParseLive(Requests.ArapVoucherDropPath, DropBody);
            Expect("drop route", item.SubId == "AR" && item.Path == Requests.ArapVoucherDropPath
                && ArapVoucherReq.ParseDrop(item.Body).Refs.Count == 2);
            Expect("make route", ParseLive(Requests.ArapVoucherPath, MakeBody).SubId == "AR");
            foreach (string bad in new string[] { "true", "\"7\"", "7.0", "0" })
            {
                ExpectStatus("make id " + bad, 400, delegate
                {
                    ParseLive(Requests.ArapVoucherPath, "\"flag\":\"AR\",\"type\":\"sale_invoice\",\"id\":" + bad);
                });
            }
            ReadOnlyExceptionRule[] rules = new ReadOnlyExceptionRule[]
            {
                Rule("arap", Drop, Inv), Rule("arap", Drop, Bill),
                Rule("vouchers", "verify", Bill), Rule("vouchers", "delete", Bill), Rule("vouchers", "arap_unverify", Inv)
            };
            WorkItem back = ParseCompose(rules, false, BackSteps);
            WriteClassGate.Post(back);
            Expect("way back", back.Compose.Steps.Count == 4 && back.Policy == ReadOnlyGate.ExceptionCode);
        }

        // 同一张表里别类单据的 id 冒充请求的类型：退款单当收款单 400，应付侧单据当应收单 404。
        static void CheckDropKind()
        {
            ArapVoucherDoc.CheckKind("ar_receipt", "AR", Head("48", "AR"));
            ArapVoucherDoc.CheckKind(Bill, "AR", Head("R0", "AR"));
            ArapVoucherDoc.CheckKind(Inv, "AR", Head("27", ""));
            ExpectStatus("drop kind refund", 400, delegate { ArapVoucherDoc.CheckKind("ar_receipt", "AR", Head("49", "AR")); });
            ExpectStatus("drop kind side", 404, delegate { ArapVoucherDoc.CheckKind("ar_receipt", "AR", Head("48", "AP")); });
            ExpectStatus("drop kind bill", 400, delegate { ArapVoucherDoc.CheckKind(Bill, "AR", Head("P0", "AP")); });
        }

        static void CheckDropSet()
        {
            List<InvoiceSource> asked = new List<InvoiceSource> { Source(Inv, "27", "S001"), Source(Bill, "R0", "Y001") };
            ArapVoucherDropSet.CheckSame(asked, Found("27", "S001", "R0", "Y001"));
            ExpectRefuse("drop set missing", "Y001", delegate { ArapVoucherDropSet.CheckSame(asked, Found("27", "S001")); });
            ExpectRefuse("drop set extra", "ids 之外", delegate { ArapVoucherDropSet.CheckSame(asked, Found("27", "S001", "R0", "Y001", "48", "K001")); });
            // 单号相同、单据类型不同不算同一张。
            ExpectRefuse("drop set type", "Y001", delegate { ArapVoucherDropSet.CheckSame(asked, Found("27", "S001", "P0", "Y001")); });
        }

        static void CheckRegistry()
        {
            Dictionary<string, object> body = Raw("{" + MakeBody + "}");
            Expect("compose voucher dry only", ComposeRegistry.Check("arap/voucher", "arap", "voucher", body, true) == null
                && ComposeRegistry.Check("arap/voucher", "arap", "voucher", body, false) != null
                && ComposeRegistry.Check("arap/voucher/redo", "arap", "voucher_redo", body, true) != null
                && ComposeRegistry.Check("arap/process/voucher", "arap", "other", body, true) != null);
            foreach (object raw in (List<object>)ComposeRegistry.MetaView(10, 20000)["routes"])
            {
                Dictionary<string, object> entry = (Dictionary<string, object>)raw;
                if ((string)entry["route"] == "arap/voucher")
                {
                    Expect("compose voucher meta", (bool)entry["admitted"] && (string)entry["when"] == "dry_run" && !(bool)entry["active"]);
                }
            }
        }

        // 整个预演组合在只读账套上逐步过闸门；少一条规则就整笔 403，不带 dry_run 时制单这一步 400。
        static void CheckComposeGate()
        {
            List<ReadOnlyExceptionRule> rules = new List<ReadOnlyExceptionRule>
            {
                Rule("vouchers", "arap_verify", Inv), Rule("vouchers", "create", Bill), Rule("vouchers", "verify", Bill),
                Rule("arap", Make, Inv), Rule("arap", Make, Bill)
            };
            WorkItem item = ParseCompose(rules.ToArray(), true, Steps);
            WriteClassGate.Post(item);
            Expect("compose dry gate", item.DryRun && item.Policy == ReadOnlyGate.ExceptionCode && item.Compose.Steps.Count == 4);
            string[] locks = item.Compose.UnionLocks;
            Expect("compose dry locks", Array.IndexOf(locks, "sale_invoice:7") >= 0 && Array.IndexOf(locks, "arap:voucher:AR") >= 0);
            BridgeException wet = CatchCompose(rules.ToArray(), false, Steps);
            Expect("compose wet refused", wet != null && wet.Code == ComposeRegistry.NotComposableCode && wet.ComposeStep == 3);
            rules.RemoveAt(4);
            BridgeException missing = CatchCompose(rules.ToArray(), true, Steps);
            Expect("compose dry missing rule", missing != null && missing.Code == ReadOnlyGate.Code && missing.ComposeStep == 3);
        }

        static void CheckStepBody()
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ctx.Item.Path = Requests.ArapVoucherPath;
            ctx.Item.Action = ArapVoucherReq.Action;
            try
            {
                ArapVoucherDry.StepResult(ctx);
                throw new InvalidOperationException("compose voucher needs dry run");
            }
            catch (BridgeException ex)
            {
                Expect("compose voucher needs dry run", ex.Status == 500);
            }
            DryRun.Begin(ctx);
            try
            {
                DryRun.Set("other", 1);
                DryRun.Set("voucher", "plan");
                Dictionary<string, object> body = ArapVoucherDry.StepResult(ctx).Body;
                Dictionary<string, object> detail = (Dictionary<string, object>)body["detail"];
                Expect("compose step body", (bool)body["dry_run"] && (string)body["mode"] == DryRunModes.Validate
                    && (string)body["route"] == "arap/voucher" && detail.Count == 1 && (string)detail["voucher"] == "plan");
            }
            finally
            {
                DryRun.End();
            }
        }

        // 预演组合里的制单步骤按预演解析：with_arap_verify 照收、闸门按预演判断；正式组合仍不准入。
        static void CheckPreAuditStep()
        {
            ReadOnlyExceptionRule[] rules = new ReadOnlyExceptionRule[]
            {
                Rule("vouchers", "arap_verify", Inv), Rule("arap", Make, Inv)
            };
            WorkItem item = ParseCompose(rules, true, PreAuditSteps);
            WriteClassGate.Post(item);
            WorkItem step = item.Compose.Steps[0].Item;
            Expect("compose pre audit", step.DryRun && step.DryRunMode == DryRunModes.Validate && !step.Body.ContainsKey(DryRunReq.Field));
            BridgeException wet = CatchCompose(rules, false, PreAuditSteps);
            Expect("compose pre audit wet", wet != null && wet.Code == ComposeRegistry.NotComposableCode);
            Expect("compose dry only", ComposeRegistry.DryOnly(Requests.ArapVoucherPath) && !ComposeRegistry.DryOnly(Requests.ArapVoucherDropPath)
                && !ComposeRegistry.DryOnly(Root + "create"));
        }

        // 交给 U8 制单引擎的发票 + 应收单一律拒绝，其余组合照旧。
        static void CheckEngineMix()
        {
            ExpectRefuse("engine mix", "不能经 U8 制单引擎", delegate { ArapVoucher.RefuseEngineMix(ArapVoucherReq.Parse(Raw("{" + MakeBody + "}"))); });
            ArapVoucher.RefuseEngineMix(ArapVoucherReq.Parse(Raw("{" + MakeBody.Replace("{\"type\":\"ar_bill\"", "{\"type\":\"ar_receipt\"") + "}")));
            ArapVoucher.RefuseEngineMix(ArapVoucherReq.Parse(Raw("{\"flag\":\"AR\",\"type\":\"ar_bill\",\"id\":7}")));
        }

        const string PreAuditSteps = "\"steps\":[{\"path\":\"arap/voucher\",\"body\":{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"id\":7,"
            + "\"with_arap_verify\":true}}]";

        const string BackSteps = "\"steps\":[{\"path\":\"arap/voucher/delete\",\"body\":{" + DropBody + "}},"
            + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"ar_bill\",\"id\":7,\"action\":\"unverify\"}},"
            + "{\"path\":\"vouchers/delete\",\"body\":{\"type\":\"ar_bill\",\"id\":7}},"
            + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_invoice\",\"id\":7,\"action\":\"arap_unverify\"}}]";

        const string Steps = "\"steps\":["
            + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"sale_invoice\",\"id\":7,\"action\":\"arap_verify\"}},"
            + "{\"path\":\"vouchers/create\",\"as\":\"note\",\"body\":{\"type\":\"ar_bill\",\"head\":{\"cDwCode\":\"C900001\",\"cCode\":\"1122\","
            + "\"cexch_name\":\"美元\",\"iExchRate\":7.1},\"lines\":[{\"cCode\":\"6601\",\"iAmount_f\":1000},{\"cCode\":\"6602\",\"iAmount_f\":50}]}},"
            + "{\"path\":\"vouchers/verify\",\"body\":{\"type\":\"ar_bill\",\"id\":{\"$ref\":\"note.id\"},\"action\":\"verify\"}},"
            + "{\"path\":\"arap/voucher\",\"body\":{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"digest\":\"文本A\","
            + "\"ids\":[{\"type\":\"sale_invoice\",\"id\":7},{\"type\":\"ar_bill\",\"id\":{\"$ref\":\"note.id\"}}]}}]";

        // 单路由的真实解析（字段表与各校验），账套可写。
        static WorkItem ParseLive(string path, string body)
        {
            AuditDraft draft = new AuditDraft();
            draft.Path = path;
            return Requests.ForPath(ComposeSelfTestTran.TestCfg(false), path, ComposeSelfTestTran.BuildBytes(Acc, body), draft);
        }

        static WorkItem ParseCompose(ReadOnlyExceptionRule[] rules, bool dry, string steps)
        {
            BridgeConfig cfg = ComposeSelfTestTran.TestCfg(false);
            cfg.ReadOnlyAccounts = new string[] { Acc };
            cfg.ReadOnlyExceptions = rules;
            AuditDraft draft = new AuditDraft();
            draft.Path = ComposeReq.Path;
            string who = "\"caller\":\"app-a:client-a\",\"caller_trust\":\"app-a\"," + (dry ? "\"dry_run\":true," : "");
            return Requests.ForPath(cfg, ComposeReq.Path, ComposeSelfTestTran.BuildBytes(Acc, who + steps), draft);
        }

        static BridgeException CatchCompose(ReadOnlyExceptionRule[] rules, bool dry, string steps)
        {
            try
            {
                ParseCompose(rules, dry, steps);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex;
            }
        }

        // 只读闸门放行时的命中种类，403 时为 null（op001，信任项 trust）。
        static string Gate(string path, string body, string trust, params ReadOnlyExceptionRule[] rules)
        {
            BridgeConfig cfg = new BridgeConfig();
            cfg.ReadOnlyAccounts = new string[] { Acc };
            cfg.ReadOnlyExceptions = rules;
            WorkItem item = new WorkItem();
            item.Config = cfg;
            item.Acc = Acc;
            item.Operator = "op001";
            item.Path = path;
            item.Trust = trust;
            item.Body = Raw("{" + body + "}");
            item.DryRun = item.Body.ContainsKey(DryRunReq.Field);
            try
            {
                ReadOnlyGate.Post(item);
                return item.ReadOnlyMatch;
            }
            catch (BridgeException ex)
            {
                Expect("gate code " + ex.Code, ex.Code == ReadOnlyGate.Code);
                return null;
            }
        }

        static ReadOnlyExceptionRule Rule(string type, string op, string voucher)
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Accounts = new string[] { Acc };
            rule.Callers = new string[] { App };
            rule.Type = type;
            rule.Op = op;
            rule.Voucher = voucher;
            return rule;
        }

        static InvoiceSource Source(string kind, string type, string code)
        {
            InvoiceSource one = new InvoiceSource();
            one.Kind = kind;
            one.VType = type;
            one.Code = code;
            return one;
        }

        // 往来明细上的（单据类型、单号）对。
        static List<Dictionary<string, object>> Found(params string[] pairs)
        {
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["t"] = pairs[i];
                row["c"] = pairs[i + 1];
                rows.Add(row);
            }
            return rows;
        }

        static Dictionary<string, object> Raw(string json)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(json));
        }

        static void BadDrop(string name, string json, string field)
        {
            try
            {
                ArapVoucherReq.ParseDrop(Raw(json));
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void ExpectRefuse(string name, string text, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Message.Contains(text));
                return;
            }
            throw new InvalidOperationException(name);
        }

        static Dictionary<string, object> Head(string type, string flag)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["vtype"] = type;
            head["flag"] = flag;
            return head;
        }

        static void ExpectStatus(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("arap mixed " + name);
            }
        }
    }
}

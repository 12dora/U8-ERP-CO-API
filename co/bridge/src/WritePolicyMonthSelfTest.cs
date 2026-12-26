using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的写入策略 sameMonth（跨月检查）：解析与拒绝、最具体一行生效、只写 sameMonth 的最小文件不另加限制、
    // 规范 JSON 摘要（与 API 测试同一个夹具和结果）、健康检查、单据日期元数据、head 日期、409 detail 形状、
    // 经 WritePolicy 快照的登录后闸门（block / warn / 同月 / 关闭）、409 cross_month 不占幂等键也放掉台账 claimed。不连库、不建 COM。
    internal static class WritePolicyMonthSelfTest
    {
        // 与 api/tests/test_write_policy_month.py 的 FIXTURE、FIXTURE_HASH 相同。
        const string Fixture = "{'version':1,'unlisted':'allow','sameMonth':{'comment':'c','rules':["
            + "{'acc':'*','type':'dispatch','op':'*','mode':'block','comment':'c'},"
            + "{'acc':'801','type':'sale_invoice','op':'verify','mode':'warn'}]}}";
        const string FixtureHash = "d9c9a5f3f1a6ec483564484ada70b9281cf16a6ee5c6f61fa191cce92699275e";
        const string Login = "2026-12-08";

        public static void Run()
        {
            try
            {
                CheckParse();
                CheckRejects();
                CheckPrecedence();
                CheckMinimal();
                CheckHealth();
                CheckMeta();
                CheckHead();
                CheckRefuse();
                CheckDocs();
                CheckAsk();
                CheckRedoSql();
                CheckGate();
                CheckIdem();
            }
            finally
            {
                WritePolicy.ResetForTest();
            }
        }

        static string Q(string text)
        {
            return text.Replace('\'', '"');
        }

        static WritePolicySnapshot Parse(string text)
        {
            return WritePolicySnapshot.Parse(Q(text), DateTime.UtcNow);
        }

        static string Policy(string rules)
        {
            return "{'version':1,'unlisted':'allow','sameMonth':{'rules':[" + rules + "]}}";
        }

        static string Row(string acc, string type, string op, string mode)
        {
            return "{'acc':'" + acc + "','type':'" + type + "','op':'" + op + "','mode':'" + mode + "'}";
        }

        static void CheckParse()
        {
            WritePolicySnapshot s = Parse(Fixture);
            Expect("parse rows", s.SameMonth != null && s.SameMonth.Rules.Length == 2 && s.SameMonth.Rules[1].Acc == "801");
            Expect("no section", Parse("{'version':1}").SameMonth == null);
            Expect("empty rules", Parse("{'version':1,'sameMonth':{'rules':[]}}").SameMonth.Rules.Length == 0);
        }

        static void CheckRejects()
        {
            string[] bad = new string[]
            {
                "{'version':1,'sameMonth':[]}", "{'version':1,'sameMonth':{}}", "{'version':1,'sameMonth':{'rules':{}}}",
                "{'version':1,'sameMonth':{'rules':[],'x':1}}",
                Policy("{'acc':'*','type':'dispatch','op':'*','mode':'block','x':1}"),
                Policy("{'acc':'*','type':'dispatch','op':'*'}"), Policy(Row("*", "dispatch", "*", "deny")),
                Policy(Row("80", "dispatch", "*", "block")), Policy(Row("*", "dispatch", "sell", "block")),
                Policy(Row("*", "*", "*", "block")), Policy(Row("*", "gl", "*", "block")),
                Policy(Row("*", "dispatch", "*", "block") + "," + Row("*", "dispatch", "*", "warn"))
            };
            for (int i = 0; i < bad.Length; i++)
            {
                bool threw = false;
                try
                {
                    Parse(bad[i]);
                }
                catch (InvalidOperationException ex)
                {
                    threw = ex.Message.StartsWith("写入策略 ", StringComparison.Ordinal);
                }
                Expect("reject " + bad[i], threw);
            }
        }

        // 具体账套优先于 "*"，其次具体操作优先于 "*"；没有匹配的行为 off。
        static void CheckPrecedence()
        {
            SameMonthPolicy p = Parse(Policy(Row("*", "dispatch", "*", "block") + "," + Row("801", "dispatch", "*", "warn") + ","
                + Row("*", "dispatch", "verify", "off") + "," + Row("801", "dispatch", "verify", "block"))).SameMonth;
            Expect("acc+op", p.Mode("801", "dispatch", "verify") == "block");
            Expect("acc beats op", p.Mode("801", "dispatch", "update") == "warn");
            Expect("op beats star", p.Mode("802", "dispatch", "verify") == "off");
            Expect("star", p.Mode("802", "dispatch", "update") == "block");
            Expect("no row off", p.Mode("802", "sale_invoice", "verify") == "off");
        }

        // 只写 sameMonth 的最小文件：第 1 到 6 步、限额、许可保护都不另加限制。
        static void CheckMinimal()
        {
            WritePolicySnapshot s = Parse(Fixture);
            WriteRequestInfo info = new WriteRequestInfo();
            info.Acc = "801";
            info.Type = "dispatch";
            info.Op = "verify";
            info.Lines = 100000;
            Expect("minimal allows", WritePolicyEval.Check(s, info, new DateTime(2026, 12, 6, 3, 0, 0)) == null);
            WriteQuotaLimits q = s.Quota("801");
            Expect("minimal no quota", q.PerMinute == 0 && q.PerDay == 0 && q.MaxLines == 0 && q.MaxAmount == 0m);
            Expect("minimal no hold", s.License.MaxConcurrentLogins == 0 && !s.License.Holds("full") && !s.License.Holds("unknown"));
            Expect("minimal no window", s.Windows == null && s.DenyDates.Length == 0 && !s.IsFrozen("801"));
        }

        static void CheckHealth()
        {
            WritePolicySnapshot s = Parse(Fixture);
            Expect("canonical", s.SameMonth.Canonical() == "{\"rules\":[{\"acc\":\"*\",\"mode\":\"block\",\"op\":\"*\",\"type\":\"dispatch\"},"
                + "{\"acc\":\"801\",\"mode\":\"warn\",\"op\":\"verify\",\"type\":\"sale_invoice\"}]}");
            Expect("hash", s.SameMonth.Hash() == FixtureHash);
            Dictionary<string, object> body = WritePolicy.HealthOf("ok", s, DateTime.Now);
            Dictionary<string, object> same = body["same_month"] as Dictionary<string, object>;
            List<object> rows = same == null ? null : same["rules"] as List<object>;
            Expect("health same_month", same != null && (string)same["hash"] == FixtureHash && rows != null && rows.Count == 2);
            Dictionary<string, object> row = (Dictionary<string, object>)rows[1];
            Expect("health row", row.Count == 4 && (string)row["op"] == "verify" && (string)row["mode"] == "warn");
            Expect("health omitted", !WritePolicy.HealthOf("ok", Parse("{'version':1}"), DateTime.Now).ContainsKey("same_month"));
        }

        // 每个类型都能从 ListKinds 取到表、日期列、主键列。
        static void CheckMeta()
        {
            for (int i = 0; i < DocMonthDates.Names.Length; i++)
            {
                Expect("meta " + DocMonthDates.Names[i], DocMonthDates.Meta(DocMonthDates.Names[i]) != null);
            }
            Expect("meta transfer", string.Join("|", DocMonthDates.Meta("transfer")) == "TransVouch|dTVDate|ID");
            Expect("meta receipt", string.Join("|", DocMonthDates.Meta("ar_receipt")) == "Ap_CloseBill|dVouchDate|iID");
            Expect("meta dispatch", string.Join("|", DocMonthDates.Meta("dispatch")) == "DispatchList|dDate|DLID");
            Expect("meta invoice", string.Join("|", DocMonthDates.Meta("purchase_invoice")) == "PurBillVouch|dPBVDate|PBVID");
            Expect("meta none", DocMonthDates.Meta("gl") == null && DocMonthDates.Meta("bom") == null);
        }

        static Dictionary<string, object> Body(string key, object value)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            head[key] = value;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["head"] = head;
            return body;
        }

        static string HeadOf(Dictionary<string, object> body, string type)
        {
            try
            {
                return DocMonthDates.HeadDate(body, type);
            }
            catch (BridgeException ex)
            {
                return ex.Status.ToString() + " " + ex.Field;
            }
        }

        static void CheckHead()
        {
            Expect("head case", HeadOf(Body("ddate", " 2026-11-30 00:00:00"), "dispatch") == "2026-11-30");
            Expect("head ar", HeadOf(Body("dVouchDate", "2026-11-30"), "ar_receipt") == "2026-11-30");
            Expect("head missing", HeadOf(Body("cMemo", "x"), "dispatch") == null && HeadOf(Body("dDate", " "), "dispatch") == null
                && HeadOf(Body("dDate", null), "dispatch") == null);
            Expect("head bad", HeadOf(Body("dDate", "2026/11/30"), "dispatch") == "400 head.dDate"
                && HeadOf(Body("dDate", 20261130), "dispatch") == "400 head.dDate");
            Expect("same month", DocMonthDates.SameMonth("2026-12-01", Login) && !DocMonthDates.SameMonth("2026-11-30", Login));
        }

        // 409 的形状：detail {type, op, doc_date, login_date}。
        static void CheckRefuse()
        {
            DocMonthAsk ask = new DocMonthAsk();
            ask.Type = "dispatch";
            ask.Op = "create";
            List<KeyValuePair<int, string>> none = new List<KeyValuePair<int, string>>();
            Expect("head same", DocMonthGate.FirstOutside(ask, none, "2026-12-31", Login) == null);
            Dictionary<string, object> hit = DocMonthGate.FirstOutside(ask, none, "2026-11-30", Login);
            ApiResult r = ApiResult.From(DocMonthGate.Refuse(hit));
            Dictionary<string, object> detail = r.Body["detail"] as Dictionary<string, object>;
            Expect("409 shape", r.Status == 409 && (string)r.Body["code"] == "cross_month"
                && (string)r.Body["message"] == "登录日期与单据日期不在同一个月");
            Expect("409 detail", detail != null && detail.Count == 4 && (string)detail["type"] == "dispatch"
                && (string)detail["op"] == "create" && (string)detail["doc_date"] == "2026-11-30" && (string)detail["login_date"] == Login);
        }

        static List<KeyValuePair<int, string>> Docs(params object[] pairs)
        {
            List<KeyValuePair<int, string>> docs = new List<KeyValuePair<int, string>>();
            for (int i = 0; i < pairs.Length; i += 2)
            {
                docs.Add(new KeyValuePair<int, string>((int)pairs[i], (string)pairs[i + 1]));
            }
            return docs;
        }

        // 已有单据：存的日期先判，再判 head 的新日期；多张单据时 detail 带第一张不同月的 id，单张不带。
        static void CheckDocs()
        {
            DocMonthAsk ask = new DocMonthAsk();
            ask.Type = "sale_invoice";
            ask.Op = "voucher";
            Dictionary<string, object> many = DocMonthGate.FirstOutside(ask, Docs(11, "2026-12-02", 12, "2026-11-30", 13, "2026-10-01"), null, Login);
            Expect("multi id", many != null && many.Count == 5 && (int)many["id"] == 12 && (string)many["doc_date"] == "2026-11-30");
            Dictionary<string, object> one = DocMonthGate.FirstOutside(ask, Docs(12, "2026-11-30"), null, Login);
            Expect("single no id", one != null && !one.ContainsKey("id"));
            Expect("all same month", DocMonthGate.FirstOutside(ask, Docs(11, "2026-12-02", 12, null), null, Login) == null);
            ask.Op = "update";
            Dictionary<string, object> moved = DocMonthGate.FirstOutside(ask, Docs(12, "2026-12-02"), "2026-11-30", Login);
            Expect("update new date", moved != null && (string)moved["doc_date"] == "2026-11-30");
            Dictionary<string, object> stored = DocMonthGate.FirstOutside(ask, Docs(12, "2026-11-02"), "2026-12-01", Login);
            Expect("update stored date", stored != null && (string)stored["doc_date"] == "2026-11-02");
        }

        static WorkItem Item(string path, string op, string type, Dictionary<string, object> body)
        {
            WorkItem item = new WorkItem();
            item.Path = path;
            item.Body = body;
            item.WriteInfo = new WriteRequestInfo();
            item.WriteInfo.Path = path;
            item.WriteInfo.Type = type;
            item.WriteInfo.Op = op;
            return item;
        }

        // AskOf（不连库）：制单的来源类型与 ids、凭证重做的凭证号、新增 / 生单不读 id、没有日期的类型不判断。
        static void CheckAsk()
        {
            WorkItem voucher = Item(Requests.ArapVoucherPath, "voucher", "arap",
                ParseJson("{'flag':'AR','type':'ar_receipt','ids':[{'type':'ar_receipt','id':5},{'type':'ar_receipt','id':9}]}"));
            DocMonthAsk ask = DocMonthGate.AskOf(voucher.WriteInfo, voucher);
            Expect("ask voucher", ask.Type == "ar_receipt" && ask.Op == "voucher" && ask.Ids.Count == 2 && ask.Ids[1] == 9 && ask.PzId == null);
            CheckAskMixedVoucher();
            CheckAskRedo();
            WorkItem verify = Item("/u8co/v1/vouchers/verify", "verify", "sale_invoice", null);
            verify.HasId = true;
            verify.Id = 42;
            ask = DocMonthGate.AskOf(verify.WriteInfo, verify);
            Expect("ask verify", ask.Type == "sale_invoice" && ask.Ids.Count == 1 && ask.Ids[0] == 42);
            WorkItem gen = Item("/u8co/v1/vouchers/generate", "generate", "dispatch", null);
            gen.HasId = true;
            gen.Id = 7;
            Expect("ask generate", DocMonthGate.AskOf(gen.WriteInfo, gen).Ids.Count == 0);
            WorkItem bom = Item("/u8co/v1/vouchers/verify", "verify", "bom", null);
            Expect("ask other type", DocMonthGate.AskOf(bom.WriteInfo, bom) == null);
            CheckDropImplied();
            CheckLimitImplied();
        }

        static Dictionary<string, object> ParseJson(string json)
        {
            return (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(Q(json));
        }

        static void CheckAskMixedVoucher()
        {
            WorkItem mixedVoucher = Item(Requests.ArapVoucherPath, "voucher", "arap",
                ParseJson("{'flag':'AR','ids':[{'type':'sale_invoice','id':11},{'type':'ar_bill','id':22},{'type':'sale_invoice','id':12}]}"));
            List<DocMonthAsk> mixedAsks = DocMonthGate.AsksOf(mixedVoucher.WriteInfo, mixedVoucher);
            Expect("ask voucher mixed count", mixedAsks.Count == 2 && mixedAsks[0].Type == "sale_invoice" && mixedAsks[1].Type == "ar_bill");
            Expect("ask voucher mixed ids", mixedAsks[0].Ids.Count == 2 && mixedAsks[0].Ids[0] == 11
                && mixedAsks[0].Ids[1] == 12 && mixedAsks[1].Ids.Count == 1 && mixedAsks[1].Ids[0] == 22);
        }

        static void CheckAskRedo()
        {
            AssertRedoAsk("ar", "{'flag':'AR','type':'sale_invoice','pz_id':'AR0000000004727'}", "sale_invoice", "AR0000000004727");
            AssertRedoAsk("ap", "{'flag':'AP','type':'purchase_invoice','pz_id':'AP0000000004728'}", "purchase_invoice", "AP0000000004728");
            AssertRedoAsk("bill", "{'flag':'AR','type':'ar_bill','pz_id':'AR0000000004729'}", "ar_bill", "AR0000000004729");
        }

        static void AssertRedoAsk(string label, string json, string wantType, string wantPz)
        {
            WorkItem redo = Item(Requests.ArapVoucherRedoPath, "voucher_redo", "arap", ParseJson(json));
            DocMonthAsk ask = DocMonthGate.AskOf(redo.WriteInfo, redo);
            Expect("ask redo " + label, ask != null && ask.Type == wantType && ask.Op == "voucher_redo" && ask.PzId == wantPz && ask.Ids.Count == 0);
        }

        // 取消制单带 with_arap_unverify: true 的连带弃审走 WriteImplied → DocMonthGate.ImpliedAsk，按凭证来源发票判跨月（AR / AP 对称）。
        static void CheckDropImplied()
        {
            AssertDropImplied("ar", "{'flag':'AR','type':'sale_invoice','pz_id':'AR0000000004727','with_arap_unverify':true}",
                "sale_invoice", "AR0000000004727");
            AssertDropImplied("ap", "{'flag':'AP','type':'purchase_invoice','pz_id':'AP0000000004728','with_arap_unverify':true}",
                "purchase_invoice", "AP0000000004728");
            Dictionary<string, object> plain = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer()
                .DeserializeObject(Q("{'flag':'AR','type':'sale_invoice','pz_id':'AR0000000004727','with_arap_unverify':false}"));
            WorkItem item = Item(Requests.ArapVoucherDropPath, "voucher_delete", "arap", plain);
            Expect("drop plain no implied", WriteImplied.Of(item.WriteInfo, plain).Count == 0);
        }

        // 限额领料单的连带写入：删除带上材料出库单的删除（按限额领料单主键查库），生成带上审核（限额领料单没有跨月检查）。其他来源、其他类型没有。
        static void CheckLimitImplied()
        {
            AssertLimitImplied("vouchers/delete", "delete", "limit_issue", "material_out", "delete");
            AssertLimitImplied("vouchers/generate", "generate", "material_out", "limit_issue", "verify");
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["id"] = 7;
            body["source_type"] = "material_app";
            Expect("other source no implied", WriteImplied.Of(Item("/u8co/v1/vouchers/generate", "generate", "material_out", body).WriteInfo, body).Count == 0);
            Expect("other kind no implied", WriteImplied.Of(Item("/u8co/v1/vouchers/delete", "delete", "material_out", body).WriteInfo, body).Count == 0);
        }

        static void AssertLimitImplied(string route, string op, string type, string wantType, string wantOp)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["id"] = 7;
            body["source_type"] = "limit_issue";
            WorkItem item = Item("/u8co/v1/" + route, op, type, body);
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> imp = WriteImplied.Of(item.WriteInfo, body);
            Expect("limit implied count " + route, imp.Count == 1 && imp[0].Key.Path == "/u8co/v1/vouchers/" + wantOp);
            Expect("limit implied " + route, imp[0].Key.Type == wantType && imp[0].Key.Op == wantOp);
            DocMonthAsk ask = DocMonthGate.ImpliedAsk(imp[0].Key, imp[0].Value);
            Expect("limit month " + route, wantType == "material_out" ? ask.Ids.Count == 0 && ask.PzId == null : ask == null);
        }

        static void AssertDropImplied(string label, string json, string kind, string pzId)
        {
            Dictionary<string, object> body = (Dictionary<string, object>)new System.Web.Script.Serialization.JavaScriptSerializer()
                .DeserializeObject(Q(json));
            WorkItem item = Item(Requests.ArapVoucherDropPath, "voucher_delete", "arap", body);
            List<KeyValuePair<WriteRequestInfo, Dictionary<string, object>>> imp = WriteImplied.Of(item.WriteInfo, body);
            Expect("drop implied count " + label, imp.Count == 1);
            DocMonthAsk ask = DocMonthGate.ImpliedAsk(imp[0].Key, imp[0].Value);
            Expect("drop implied " + label, ask != null && ask.Type == kind && ask.Op == "unverify" && ask.Joint && ask.PzId == pzId);
        }

        // 凭证重做与连带弃审读来源发票的条件与 ArapVoucherRedoCheck.InvoiceRowsSql 同一口径（销售 26/27 AR、采购 01/02 AP）。
        static void CheckRedoSql()
        {
            string saleRows = ArapVoucherRedoCheck.InvoiceRowsSql("sale_invoice");
            string purRows = ArapVoucherRedoCheck.InvoiceRowsSql("purchase_invoice");
            Expect("redo sale sql", saleRows.Contains("h.cSBVCode=d.cVouchID and h.cVouchType=d.cVouchType")
                && DocMonthDates.VoucherSourcesSql("sale_invoice") == DocMonthDates.RedoSql
                && DocMonthDates.RedoSql.Contains(" where " + DocMonthDates.RedoWhere + " and d.cVouchType in (N'26',N'27')"));
            Expect("drop pur sql", purRows.Contains("h.cPBVCode=d.cVouchID and h.cPBVBillType=d.cVouchType")
                && DocMonthDates.VoucherSourcesSql("purchase_invoice") == DocMonthDates.PurSql
                && DocMonthDates.PurSql.Contains(" where " + DocMonthDates.PurWhere + " and d.cVouchType in (" + PuBillType.SqlIn + ")"));
            Expect("voucher sources bill", DocMonthDates.VoucherSourcesSql("ar_bill") == DocMonthDates.ArBillSql
                && DocMonthDates.VoucherSourcesSql("ap_bill") == DocMonthDates.ApBillSql);
            Expect("voucher sources receipt", DocMonthDates.VoucherSourcesSql("ar_receipt") == DocMonthDates.ArReceiptSql
                && DocMonthDates.VoucherSourcesSql("ap_payment") == DocMonthDates.ApPaymentSql
                && DocMonthDates.VoucherSourcesSql("ar_refund") == DocMonthDates.ArRefundSql
                && DocMonthDates.VoucherSourcesSql("ap_refund") == DocMonthDates.ApRefundSql);
            // 来源单据的先后与重做同一个取法：没有分录的行（ino_id 0）不参与。
            foreach (string type in new string[] { "sale_invoice", "purchase_invoice", "ar_bill", "ap_bill", "ar_receipt", "ar_refund", "ap_payment", "ap_refund" })
            {
                Expect("voucher sources order " + type, DocMonthDates.VoucherSourcesSql(type).Contains(" order by " + ArapVoucherRedoCheck.FirstEntry + ", ")
                    && ArapVoucherRedoCheck.SourceRowsSql(type).Contains(ArapVoucherRedoCheck.FirstEntry));
            }
            Expect("voucher sources unknown", DocMonthDates.VoucherSourcesSql("sale_order") == null);
        }

        static WorkContext Ctx(string op, string headDate)
        {
            WorkItem item = new WorkItem();
            item.Acc = "801";
            item.Date = Login;
            item.Path = "/u8co/v1/vouchers/create";
            item.Body = Body("dDate", headDate);
            item.WriteInfo = new WriteRequestInfo();
            item.WriteInfo.Path = item.Path;
            item.WriteInfo.Type = "dispatch";
            item.WriteInfo.Op = op;
            WorkContext ctx = new WorkContext();
            ctx.Item = item;
            return ctx;
        }

        static string Gate(WorkContext ctx)
        {
            try
            {
                DocMonthGate.Check(ctx);
                return null;
            }
            catch (BridgeException ex)
            {
                return ex.Status.ToString() + " " + ex.Code;
            }
        }

        // 经 WritePolicy 当前快照（与第 1 到 6 步同一份，热重载）。新增按 head 日期判断，不连库。
        static void CheckGate()
        {
            WritePolicy.ResetForTest();
            WorkContext off = Ctx("create", "2026-11-30");
            Expect("gate off", Gate(off) == null && off.Item.Policy == null);
            WritePolicy.Apply(Q(Policy(Row("*", "dispatch", "create", "block") + "," + Row("801", "dispatch", "generate", "warn"))),
                DateTime.UtcNow);
            WorkContext block = Ctx("create", "2026-11-30");
            Expect("gate block", Gate(block) == "409 cross_month" && block.Item.Policy == "cross_month");
            WorkContext same = Ctx("create", "2026-12-01");
            Expect("gate same month", Gate(same) == null && same.Item.Policy == null);
            WorkContext none = Ctx("create", null);
            Expect("gate no head date", Gate(none) == null);
            WorkContext warn = Ctx("generate", "2026-11-30");
            Expect("gate warn", Gate(warn) == null && warn.Item.Policy == "cross_month_warn");
            WorkContext other = Ctx("update", "2026-11-30");
            Expect("gate unmatched op", Gate(other) == null && other.Item.Policy == null);
            WorkContext bad = Ctx("create", "2026/11/30");
            Expect("gate bad date", Gate(bad) == "400 bad_request");
            WorkContext read = Ctx("create", "2026-11-30");
            read.Item.WriteInfo = null;
            read.Item.Path = "/u8co/v1/vouchers/load";
            Expect("gate read", Gate(read) == null);
            CheckLocked();
        }

        // 连带删除的单据按主键查日期：规则适用时才读库（自检没有连接，读库即抛出），没有单据、规则不适用时不读。
        static void CheckLocked()
        {
            WorkContext ctx = Ctx("create", null);
            List<int> none = new List<int>();
            List<int> one = new List<int>(new int[] { 7 });
            DocMonthGate.Locked(ctx, "dispatch", "create", none);
            DocMonthGate.Locked(ctx, "dispatch", "delete", one);
            bool read = false;
            try
            {
                DocMonthGate.Locked(ctx, "dispatch", "create", one);
            }
            catch (Exception)
            {
                read = true;
            }
            Expect("locked reads documents", read && ctx.Item.Policy == null);
        }

        // 409 cross_month 是 4xx：幂等文件记录删掉（不占键），登录后台账占的 claimed 放掉。
        static void CheckIdem()
        {
            Expect("idem free", IdemFlow.StateOf(409, DocMonthGate.Code) == null);
            IdemMarkState s = new IdemMarkState();
            s.Claimed = true;
            Expect("ledger release", IdemMark.Releasable(s, 409, DocMonthGate.Code));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("same month " + name);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的应收 / 应付制单部分（合并制单）：请求校验（id / ids 互斥、ids 的形状和个数、类型一致、不重复）、锁键，
    // 以及分录的排列与回写对应（只在本单内合并、借方在前、每行记来源单据、票据登记行跟本单同科目的结算行）。不连库、不建 COM。
    internal static class ArapVoucherSelfTest
    {
        const string Head = "{\"flag\":\"AR\",\"type\":\"ar_receipt\"";

        public static void Run()
        {
            CheckParse();
            CheckBad();
            CheckDrop();
            CheckLines();
            CheckFixedNo();
        }

        static void CheckParse()
        {
            VoucherAsk one = ArapVoucherReq.Parse(Body(",\"id\":5}"));
            Expect("av single", !one.Merge && one.Id == 5 && one.Ids.Count == 1 && one.Ids[0] == 5);
            Dictionary<string, object> body = Body(",\"ids\":[{\"type\":\"ar_receipt\",\"id\":7},{\"type\":\"ar_receipt\",\"id\":3}]}");
            VoucherAsk two = ArapVoucherReq.Parse(body);
            Expect("av merge", two.Merge && two.Id == 7 && two.Ids.Count == 2 && two.Ids[1] == 3);
            CheckParseMixed(body);
            CheckKeys(body);
        }

        static void CheckParseMixed(Dictionary<string, object> body)
        {
            Expect("av merging", ArapVoucherReq.Merging(body) && !ArapVoucherReq.Merging(Body(",\"id\":5}"))
                && !ArapVoucherReq.Merging(Body(",\"id\":5,\"ids\":null}")));
            VoucherAsk mixed = ArapVoucherReq.Parse(Body(",\"ids\":[{\"type\":\"ar_receipt\",\"id\":7},{\"type\":\"ar_bill\",\"id\":3}]}"));
            Expect("av mixed ok", mixed.Merge && mixed.Refs.Count == 2 && mixed.Refs[1].Kind == "ar_bill");
            Bad("av top missing", ",\"ids\":[{\"type\":\"sale_invoice\",\"id\":1},{\"type\":\"ar_bill\",\"id\":2}]}", "type");
            BadRaw("av mixed income", "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"ids\":[{\"type\":\"sale_invoice\",\"id\":1},{\"type\":\"ar_bill\",\"id\":2}],\"income_accounts\":{\"1\":\"6001\"}}", "income_accounts");
            BadRaw("av mixed line digest", "{\"flag\":\"AR\",\"type\":\"sale_invoice\",\"ids\":[{\"type\":\"sale_invoice\",\"id\":1},{\"type\":\"ar_bill\",\"id\":2}],\"line_digests\":{\"1\":\"x\"}}", "line_digests");
            CheckFcReadback();
        }

        static void CheckFcReadback()
        {
            VoucherPlan plan = new VoucherPlan();
            GlLine fx = new GlLine();
            fx.Account = "1122";
            fx.Debit = 700m;
            fx.Currency = "美元";
            fx.Rate = 7m;
            fx.Fc = 100m;
            GlLine local = new GlLine();
            local.Account = "6001";
            local.Credit = 700m;
            plan.Draft.Lines.Add(fx);
            plan.Draft.Lines.Add(local);
            List<Dictionary<string, object>> rows = new List<Dictionary<string, object>>();
            Dictionary<string, object> r1 = new Dictionary<string, object>();
            r1["cur"] = "美元";
            r1["rate"] = "7";
            r1["md_f"] = "100.00";
            r1["mc_f"] = "0.00";
            Dictionary<string, object> r2 = new Dictionary<string, object>();
            r2["cur"] = "";
            r2["rate"] = "0";
            r2["md_f"] = "0.00";
            r2["mc_f"] = "0.00";
            rows.Add(r1);
            rows.Add(r2);
            Expect("av fc ok", ArapVoucherBack.FcMismatch(plan, rows, null) == null);
            r1["md_f"] = "99.00";
            Expect("av fc mismatch", ArapVoucherBack.FcMismatch(plan, rows, null) != null);
            r1["md_f"] = "100.00";
            r2["cur"] = "美元";
            Expect("av fc stray", ArapVoucherBack.FcMismatch(plan, rows, null) != null);
        }

        static void CheckKeys(Dictionary<string, object> body)
        {
            string keys = string.Join("|", ArapVoucherReq.LockKeys(body, false));
            Expect("av merge keys", keys.StartsWith("ar_receipt:7|ar_receipt:3|new:gl:", StringComparison.Ordinal)
                && keys.EndsWith("|arap:voucher:AR", StringComparison.Ordinal));
            Expect("av fields", Array.IndexOf(ArapVoucherReq.Fields(false), "ids") >= 0
                && Array.IndexOf(ArapVoucherReq.Fields(false), "no") >= 0
                && Array.IndexOf(Requests.RouteFields(Requests.ArapVoucherPath), "no") >= 0
                && Array.IndexOf(ArapVoucherReq.Fields(true), "ids") < 0
                && Array.IndexOf(ArapVoucherReq.Fields(true), "type") >= 0
                && Array.IndexOf(ArapVoucherReq.Fields(true), ArapVoucherDrop.WithUnverifyField) >= 0);
        }

        static void CheckBad()
        {
            string pair = "{\"type\":\"ar_receipt\",\"id\":1},{\"type\":\"ar_receipt\",\"id\":2}";
            Bad("av both", ",\"id\":1,\"ids\":[" + pair + "]}", "ids");
            Bad("av one", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":1}]}", "ids");
            Bad("av not list", ",\"ids\":{\"type\":\"ar_receipt\",\"id\":1}}", "ids");
            Bad("av bare id", ",\"ids\":[1,2]}", "ids.0");
            Bad("av extra key", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":1,\"x\":1},{\"type\":\"ar_receipt\",\"id\":2}]}", "ids.0");
            Bad("av cross side", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":1},{\"type\":\"ap_bill\",\"id\":2}]}", "ids.1.type");
            Bad("av dup", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":1},{\"type\":\"ar_receipt\",\"id\":1}]}", "ids.1");
            Bad("av bad id", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":0},{\"type\":\"ar_receipt\",\"id\":2}]}", "ids.0.id");
            Bad("av str id", ",\"ids\":[{\"type\":\"ar_receipt\",\"id\":\"1\"},{\"type\":\"ar_receipt\",\"id\":2}]}", "ids.0.id");
            StringBuilder many = new StringBuilder();
            for (int i = 1; i <= ArapVoucherReq.MergeMax + 1; i++)
            {
                many.Append(i == 1 ? "" : ",").Append("{\"type\":\"ar_receipt\",\"id\":").Append(i).Append("}");
            }
            Bad("av too many", ",\"ids\":[" + many + "]}", "ids");
            Bad("av no zero", ",\"id\":1,\"no\":0}", "no");
            Bad("av no big", ",\"id\":1,\"no\":32768}", "no");
            Bad("av no str", ",\"id\":1,\"no\":\"5\"}", "no");
            Bad("av no bool", ",\"id\":1,\"no\":true}", "no");
            Expect("av bad keys", ArapVoucherReq.LockKeys(Body(",\"ids\":[1,2]}"), false).Length == 0);
        }

        // 取消制单的请求校验（type、with_arap_unverify）、共享发票来源判定（销售与采购）和组件自行提交检测。
        static void CheckDrop()
        {
            VoucherDropAsk plain = ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AR\",\"pz_id\":\"AR1\"}"));
            Expect("avd plain", plain.Flag == "AR" && plain.PzId == "AR1" && plain.Kind == "" && !plain.WithUnverify);
            VoucherDropAsk sale = ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":\"sale_invoice\",\"with_arap_unverify\":true}"));
            Expect("avd sale", sale.Kind == "sale_invoice" && sale.WithUnverify);
            VoucherDropAsk pur = ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AP\",\"pz_id\":\"AP2\",\"type\":\"purchase_invoice\",\"with_arap_unverify\":true}"));
            Expect("avd pur", pur.Kind == "purchase_invoice" && pur.WithUnverify);
            VoucherDropAsk off = ArapVoucherReq.ParseDrop(Raw("{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"with_arap_unverify\":false}"));
            Expect("avd unverify false", off.Kind == "" && !off.WithUnverify);
            BadDrop("avd bad type", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":\"ar_receipt\"}", "type");
            BadDrop("avd num type", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":1}", "type");
            BadDrop("avd ar pur", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":\"purchase_invoice\"}", "type");
            BadDrop("avd ap sale", "{\"flag\":\"AP\",\"pz_id\":\"AP1\",\"type\":\"sale_invoice\"}", "type");
            BadDrop("avd unverify no type", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"with_arap_unverify\":true}", ArapVoucherDrop.WithUnverifyField);
            BadDrop("avd unverify str", "{\"flag\":\"AR\",\"pz_id\":\"AR1\",\"type\":\"sale_invoice\",\"with_arap_unverify\":\"yes\"}", ArapVoucherDrop.WithUnverifyField);
            CheckDropSources();
            CheckDropSelfCommit();
        }

        static void CheckDropSources()
        {
            List<Dictionary<string, object>> merged = new List<Dictionary<string, object>>
            {
                SrcRow("AR", "26", "INV002", "302", "4"),
                SrcRow("AR", "27", "INV001", "301", "1"),
            };
            List<InvoiceSource> got = ArapVoucherRedoCheck.CheckInvoiceRows("sale_invoice", merged, false);
            Expect("avd sources order", got.Count == 2 && got[0].Id == 301 && got[0].Code == "INV001" && got[1].Id == 302);
            CheckDropSourceMaps(got);
            List<InvoiceSource> purGot = ArapVoucherRedoCheck.CheckInvoiceRows("purchase_invoice",
                new List<Dictionary<string, object>> { SrcRow("AP", "01", "PBV001", "401", "1") }, false);
            Expect("avd pur source", purGot.Count == 1 && purGot[0].Kind == "purchase_invoice" && purGot[0].Id == 401);
            CheckDropRefusals();
            CheckRedoSourceCompat();
        }

        static void CheckDropSourceMaps(List<InvoiceSource> got)
        {
            List<object> plainMaps = ArapVoucherDrop.SourceMaps(got, false);
            Dictionary<string, object> firstPlain = (Dictionary<string, object>)plainMaps[0];
            Expect("avd source plain shape", (string)firstPlain["type"] == "sale_invoice" && (int)firstPlain["id"] == 301
                && (string)firstPlain["code"] == "INV001" && !firstPlain.ContainsKey("arap_verified"));
            List<object> unverifyMaps = ArapVoucherDrop.SourceMaps(got, true);
            Dictionary<string, object> firstUnv = (Dictionary<string, object>)unverifyMaps[0];
            Expect("avd source unverify shape", firstUnv.ContainsKey("arap_verified") && !(bool)firstUnv["arap_verified"]);
        }

        static void CheckDropRefusals()
        {
            ExpectDropRefuse("avd empty", "sale_invoice", new List<Dictionary<string, object>>(), 409);
            ExpectDropRefuse("avd receipt", "sale_invoice", new List<Dictionary<string, object>> { SrcRow("AR", "48", "R1", "0", "1") }, 409);
            ExpectDropRefuse("avd proc", "sale_invoice",
                new List<Dictionary<string, object>> { With(SrcRow("AR", "26", "INV1", "10", "1"), "ps", "9P") }, 409);
            ExpectDropRefuse("avd other side", "sale_invoice", new List<Dictionary<string, object>>
            {
                SrcRow("AR", "26", "INV1", "10", "1"),
                With(SrcRow("AP", "01", "", "0", "0"), "src", "other"),
            }, 409);
            // 混合凭证的拒绝原因与行序无关：单据类型原因（带类型号）总在标志原因之前。
            ExpectDropMessage("avd mixed order a", new List<Dictionary<string, object>>
            {
                With(SrcRow("AR", "26", "INV1", "10", "1"), "ps", "9P"), SrcRow("AR", "48", "R1", "0", "2"),
            }, "48");
            ExpectDropMessage("avd mixed order b", new List<Dictionary<string, object>>
            {
                SrcRow("AR", "48", "R1", "0", "2"), With(SrcRow("AR", "26", "INV1", "10", "1"), "ps", "9P"),
            }, "48");
            ExpectDropRefuse("avd missing head", "sale_invoice", new List<Dictionary<string, object>> { SrcRow("AR", "26", "INV1", "0", "1") }, 404);
            ExpectDropRefuse("avd pur receipt", "purchase_invoice", new List<Dictionary<string, object>> { SrcRow("AP", "49", "P1", "0", "1") }, 409);
        }

        // 重做复用共享来源核对：零行留待 IdsFromSources 报「没有发票引用该凭证」，表头缺失留待凭证闸门后再报 404。
        static void CheckRedoSourceCompat()
        {
            List<InvoiceSource> empty = ArapVoucherRedoCheck.CheckInvoiceRows("sale_invoice", new List<Dictionary<string, object>>(), true);
            Expect("avd redo empty deferred", empty.Count == 0);
            string emptyMsg = CatchIds(empty, 409);
            Expect("avd redo empty msg", emptyMsg != null && emptyMsg.Contains("没有发票引用该凭证"));
            List<InvoiceSource> missing = ArapVoucherRedoCheck.CheckInvoiceRows("sale_invoice",
                new List<Dictionary<string, object>> { SrcRow("AR", "26", "INV1", "0", "1") }, true);
            Expect("avd redo missing deferred", missing.Count == 1 && missing[0].Id == 0);
            Expect("avd redo missing 404", CatchIds(missing, 404) != null);
        }

        static string CatchIds(List<InvoiceSource> sources, int status)
        {
            try
            {
                ArapVoucherRedoCheck.IdsFromSources(sources);
            }
            catch (BridgeException ex)
            {
                return ex.Status == status ? ex.Message : null;
            }
            return null;
        }

        // 取消制单连带弃审的正式多步事务：组件成功却自行提交、或拒绝时事务丢失且凭证已清（left <= 0）均须报 504 outcome_unknown。
        static void CheckDropSelfCommit()
        {
            WorkContext ctx = new WorkContext();
            ctx.Item = new WorkItem();
            ArapAuditSpec spec = ArapAuditSpec.Of(Kinds.Find("sale_invoice"));
            ctx.Item.TranAfter = "1";
            ArapAudit.CheckTran(ctx, spec, "CancelSign_SaleBill", true, true);
            ctx.Item.TranAfter = "0";
            ArapAudit.CheckTran(ctx, spec, "CancelSign_SaleBill", true, false);
            Expect("avd self commit 504", CatchUnknown(delegate { ArapAudit.CheckTran(ctx, spec, "CancelSign_SaleBill", true, true); }));
            ArapAudit.CheckRefusedLeft(ctx, spec, "CancelSign_SaleBill", 2);
            Expect("avd refused lost 504", CatchUnknown(delegate { ArapAudit.CheckRefusedLeft(ctx, spec, "CancelSign_SaleBill", 0); }));
            Expect("avd refused err 504", CatchUnknown(delegate { ArapAudit.CheckRefusedLeft(ctx, spec, "CancelSign_SaleBill", -1); }));
        }

        delegate void Action0();

        static bool CatchUnknown(Action0 call)
        {
            try
            {
                call();
                return false;
            }
            catch (BridgeException ex)
            {
                return ex.Status == 504 && ex.Code == "outcome_unknown";
            }
        }

        static Dictionary<string, object> SrcRow(string flag, string vtype, string code, string id, string entry)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["src"] = "own";
            row["f"] = flag;
            row["ps"] = vtype;
            row["t"] = vtype;
            row["c"] = code;
            row["id"] = id;
            row["e"] = entry;
            return row;
        }

        static Dictionary<string, object> With(Dictionary<string, object> row, string key, string value)
        {
            row[key] = value;
            return row;
        }

        static void ExpectDropRefuse(string name, string kind, List<Dictionary<string, object>> rows, int status)
        {
            try
            {
                ArapVoucherRedoCheck.CheckInvoiceRows(kind, rows, false);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == status);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void ExpectDropMessage(string name, List<Dictionary<string, object>> rows, string contains)
        {
            try
            {
                ArapVoucherRedoCheck.CheckInvoiceRows("sale_invoice", rows, false);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Message.Contains(contains));
                return;
            }
            throw new InvalidOperationException(name);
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
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        // 两张收款单：各自 银行（借）+ 应收（贷），同客户同科目。合并后 4 行（不跨单据合并），借方在前，来源单据 0,1,0,1。
        static void CheckLines()
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.AddRange(ArapVoucherPlan.Merge(Bill(0, "1", 100m)));
            rows.AddRange(ArapVoucherPlan.Merge(Bill(1, "3", 50m)));
            rows = ArapVoucherPlan.Order(rows);
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.Add(new VoucherDoc());
            plan.Docs.Add(new VoucherDoc());
            ArapVoucherPlan.Fill(plan, rows);
            Expect("av bills", string.Join(",", plan.Bills.ConvertAll<string>(Text).ToArray()) == "0,1,0,1");
            Expect("av order", plan.Draft.Lines[0].Debit == 100m && plan.Draft.Lines[1].Debit == 50m
                && plan.Draft.Lines[2].Credit == 100m && plan.Draft.Lines[3].Credit == 50m);
            Expect("av attachments", plan.Draft.Attachments == 2);
            Expect("av entries", plan.EntryOf(0, Row("2", "0", "1122")) == 3 && plan.EntryOf(1, Row("4", "0", "1122")) == 4);
            // 票据登记行（iFlag 3）跟本单同科目的第一行：第二张单据的登记行回写分录 2，不是第一张的分录 1。
            Expect("av note row", plan.EntryOf(1, Row("9", "3", "1002")) == 2 && plan.EntryOf(0, Row("8", "3", "1002")) == 1);
            Expect("av cash row", plan.EntryOf(0, Row("7", "6", "1001")) == 0);
            List<VoucherRow> same = new List<VoucherRow>();
            same.AddRange(Bill(0, "1", 100m));
            same.AddRange(Bill(0, "5", 20m));
            same = ArapVoucherPlan.Merge(same);
            Expect("av merge one bill", same.Count == 2 && same[0].Line.Debit == 120m && same[1].Aids.Count == 2);
        }

        // 指定凭证号 no：解析、GlFxCheck.NumberRefusal 闸门（自动编号、已存在、> max+1、空号 / max+1 通过）及 GlXml 报文形态。
        static void CheckFixedNo()
        {
            VoucherAsk plain = ArapVoucherReq.Parse(Body(",\"id\":5}"));
            VoucherAsk fixedNo = ArapVoucherReq.Parse(Body(",\"id\":5,\"no\":21}"));
            Expect("av no parse", plain.No == 0 && fixedNo.No == 21);
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 12;
            key.Sign = "转";
            key.No = 21;
            Expect("av no auto", GlFxCheck.NumberRefusal(false, key, 23, false, true).Contains("自动编号"));
            Expect("av no used", GlFxCheck.NumberRefusal(true, key, 23, true, true).Contains("已存在"));
            Expect("av no gap ok", GlFxCheck.NumberRefusal(true, key, 23, false, true) == null);
            key.No = 24;
            Expect("av no next ok", GlFxCheck.NumberRefusal(true, key, 23, false, true) == null);
            key.No = 25;
            Expect("av no over max", GlFxCheck.NumberRefusal(true, key, 23, false, true).Contains("超过当前最大号 + 1"));
            Expect("av no fx loose", GlFxCheck.NumberRefusal(true, key, 23, false, false) == null);
            Expect("av no order before", GlCheck.OrderRefusal("转", "2026-12-09", "2026-12-10", "2026-12-12").Contains("前一张"));
            Expect("av no order after", GlCheck.OrderRefusal("转", "2026-12-13", "2026-12-10", "2026-12-12").Contains("后一张"));
            Expect("av no order ok", GlCheck.OrderRefusal("转", "2026-12-12", "2026-12-10", "2026-12-12") == null);
            Expect("av no latest bad", GlCheck.LatestRefusal("转", "2026-12-11", "2026-12-12").Contains("已制单的最新日期"));
            Expect("av no latest ok", GlCheck.LatestRefusal("转", "2026-12-12", "2026-12-12") == null);
            CheckFixedNoGuards();
            CheckFixedNoXml();
        }

        static void CheckFixedNoGuards()
        {
            string pz = "AR0000000000001";
            GlHead own = GlHeadOf(pz, "2026-12-12", "op001");
            Expect("av drop own", ArapVoucherSave.CanDropMisplaced(own, "AR", pz, "2026-12-12", "op001"));
            Expect("av drop gl", !ArapVoucherSave.CanDropMisplaced(own, "GL", pz, "2026-12-12", "op001"));
            Expect("av drop other outno", !ArapVoucherSave.CanDropMisplaced(GlHeadOf("AR0000000000002", "2026-12-12", "op001"), "AR", pz, "2026-12-12", "op001"));
            Expect("av drop empty outno", !ArapVoucherSave.CanDropMisplaced(GlHeadOf("", "2026-12-12", "op001"), "AR", pz, "2026-12-12", "op001"));
            Expect("av drop bad date", !ArapVoucherSave.CanDropMisplaced(GlHeadOf(pz, "2026-12-11", "op001"), "AR", pz, "2026-12-12", "op001"));
            Expect("av drop bad maker", !ArapVoucherSave.CanDropMisplaced(GlHeadOf(pz, "2026-12-12", "op002"), "AR", pz, "2026-12-12", "op001"));
            own.Posted = true;
            Expect("av drop posted", !ArapVoucherSave.CanDropMisplaced(own, "AR", pz, "2026-12-12", "op001"));
            own = GlHeadOf(pz, "2026-12-12", "op001");
            own.Checker = "op002";
            Expect("av drop checked", !ArapVoucherSave.CanDropMisplaced(own, "AR", pz, "2026-12-12", "op001"));
            Expect("av drop null", !ArapVoucherSave.CanDropMisplaced(null, "AR", pz, "2026-12-12", "op001"));
            Expect("av fixed state none", ArapVoucherSave.FixedNoState(null, pz) == 0);
            Expect("av fixed state ours", ArapVoucherSave.FixedNoState(GlHeadOf(pz, "2026-12-12", "op001"), pz) == 1);
            Expect("av fixed state other", ArapVoucherSave.FixedNoState(GlHeadOf("GL0000000000099", "2026-12-12", "op002"), pz) == 2);
        }

        static GlHead GlHeadOf(string outNo, string date, string maker)
        {
            GlHead h = new GlHead();
            h.OutNo = outNo;
            h.Date = date;
            h.Maker = maker;
            h.Checker = "";
            h.Cashier = "";
            return h;
        }

        static void CheckFixedNoXml()
        {
            GlKey key = new GlKey();
            key.Year = 2026;
            key.Period = 12;
            key.Sign = "转";
            key.No = 21;
            GlDraft draft = new GlDraft();
            draft.Attachments = 1;
            GlSource src = new GlSource();
            src.MakingSystem = "AR";
            src.OutSign = "AR";
            src.OutNo = "AR0000000000001";
            string autoXml = GlXml.Envelope(true, key, draft, new string[] { "2026-12-12", "op001" }, null, src);
            Expect("av xml default", autoXml.Contains("renewproofno=\"y\"") && autoXml.Contains("<voucher_id/>"));
            src.KeepNo = true;
            string fixedXml = GlXml.Envelope(true, key, draft, new string[] { "2026-12-12", "op001" }, null, src);
            Expect("av xml fixed", fixedXml.Contains("proc=\"add\"") && fixedXml.Contains("renewproofno=\"n\"")
                && fixedXml.Contains("<voucher_id>21</voucher_id>"));
        }

        // 一张收款单的两行：结算行（非现金的银行科目、回写）和往来行（回写）；aid 是结算行的 Auto_ID，往来行 +1。
        static List<VoucherRow> Bill(int bill, string aid, decimal amount)
        {
            List<VoucherRow> rows = new List<VoucherRow>();
            rows.Add(Line(bill, aid, "1002", amount, true));
            rows.Add(Line(bill, (int.Parse(aid) + 1).ToString(), "1122", amount, false));
            return rows;
        }

        static VoucherRow Line(int bill, string aid, string account, decimal amount, bool debit)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Debit = debit ? amount : 0;
            line.Credit = debit ? 0 : amount;
            line.Dept = "";
            line.Person = "";
            line.Customer = debit ? "" : "C001";
            line.Supplier = "";
            line.ItemClass = "";
            line.Item = "";
            line.Settle = "";
            line.DocNo = "";
            line.DocDate = "";
            VoucherRow row = new VoucherRow();
            row.Line = line;
            row.Bill = bill;
            row.Marked = true;
            row.Aids.Add(aid);
            return row;
        }

        static Dictionary<string, object> Row(string aid, string flag, string account)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["aid"] = aid;
            row["iflag"] = flag;
            row["cCode"] = account;
            return row;
        }

        static Dictionary<string, object> Body(string tail)
        {
            return Json.Parse(Encoding.UTF8.GetBytes(Head + tail));
        }

        static void Bad(string name, string tail, string field)
        {
            BadRaw(name, Head + tail, field);
        }

        static void BadRaw(string name, string json, string field)
        {
            try
            {
                ArapVoucherReq.Parse(Raw(json));
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static string Text(int value)
        {
            return value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException(name);
            }
        }
    }
}

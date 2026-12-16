using System;
using System.Collections.Generic;
using System.Text;

namespace U8Co
{
    // --selftest 的凭证重做（arap/voucher/redo）：请求校验与锁键（含 repair）、路由登记（写入分类、预演模式、策略词表、权限、只读例外）、
    // 预演不调用导入、补回时的分录归属（单张也核对金额）与往来明细对应、补回 / 中断识别的语句、不变量（往来分录变了、发票合计不符）、
    // 「改过」的判断与行摘要。沿用现在的科目 / 摘要、中断状态的识别、往来分录核对、导入前能否补回见 ArapVoucherRedoKeepSelfTest。
    // 不连库、不建 COM。
    internal static class ArapVoucherRedoSelfTest
    {
        const string Pz = "AR0000000000012";
        static readonly string HashA = new string('a', 64);
        static readonly string HashB = new string('b', 64);

        public static void Run()
        {
            CheckParse();
            CheckBad();
            CheckWiring();
            CheckReadOnly();
            CheckDryRun();
            CheckPartition();
            CheckEntries();
            CheckSql();
            CheckInvariant();
            CheckRebuild();
            CheckEdited();
        }

        static void CheckParse()
        {
            VoucherRedoAsk ask = ArapVoucherRedoReq.Parse(Body("\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"" + Pz
                + "\",\"digest\":\" 改摘要 \",\"income_accounts\":{\"101\":\"600101\"},\"expect\":{\"rows_hash\":\"" + HashA + "\"}"));
            string account;
            ask.Income.TryGetValue(101, out account);
            Expect("rd parse", All(ask.Flag == "AR", ask.Kind == "sale_invoice", ask.PzId == Pz, ask.Digest == "改摘要",
                account == "600101", ask.ExpectHash == HashA));
            string plainBody = "\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"" + Pz + "\"";
            VoucherRedoAsk bare = ArapVoucherRedoReq.Parse(Body(plainBody));
            Expect("rd bare", All(bare.Digest == "", bare.Income.Count == 0, bare.ExpectHash == null, !bare.Repair));
            VoucherRedoAsk fix = ArapVoucherRedoReq.Parse(Body(plainBody + ",\"repair\":true"));
            Expect("rd repair", All(fix.Repair, fix.Digest == "", fix.Income.Count == 0, fix.ExpectHash == null));
            VoucherRedoAsk apPur = ArapVoucherRedoReq.Parse(Body("\"flag\":\"AP\",\"type\":\"purchase_invoice\",\"pz_id\":\"AP0000000000012\",\"income_accounts\":{\"10\":\"140201\"},\"line_digests\":{\"10\":\"采购摘要\"}"));
            Expect("rd parse ap", All(apPur.Flag == "AP", apPur.Kind == "purchase_invoice", apPur.Income[10] == "140201", apPur.LineDigests[10] == "采购摘要"));
            VoucherRedoAsk arRec = ArapVoucherRedoReq.Parse(Body("\"flag\":\"AR\",\"type\":\"ar_receipt\",\"pz_id\":\"" + Pz + "\",\"line_digests\":{\"20\":\"收款摘要\"}"));
            Expect("rd parse receipt", All(arRec.Flag == "AR", arRec.Kind == "ar_receipt", arRec.LineDigests[20] == "收款摘要"));
            Expect("rd keys", All(string.Join("|", ArapVoucherRedoReq.LockKeys(Body(plainBody))) == "arap:voucher:AR",
                string.Join("|", ArapVoucherRedoReq.LockKeys(Body("\"flag\":\"AP\",\"type\":\"purchase_invoice\",\"pz_id\":\"AP0000000000012\""))) == "arap:voucher:AP",
                ArapVoucherRedoReq.LockKeys(Body("\"flag\":\"AP\"")).Length == 0));
            VoucherAsk given = ArapVoucherRedoReq.ToAsk(ask, new List<int> { 7, 3 }, "转", "2026-09-30");
            Expect("rd ask", All(given.Merge, given.Id == 7, given.Redo == Pz, given.Digest == "改摘要", given.Income.Count == 1,
                given.Sign == "转", given.Date == "2026-09-30", given.Kind == "sale_invoice"));
            // 收入科目表是副本（沿用的科目加在副本上，不改请求）；WithDigest 只换摘要。
            given.Income[102] = "600102";
            VoucherAsk other = given.WithDigest("销售客户乙");
            Expect("rd ask copy", All(ask.Income.Count == 1, other.Digest == "销售客户乙", given.Digest == "改摘要", other.Income == given.Income,
                other.Redo == Pz));
        }

        static void CheckBad()
        {
            string head = "\"type\":\"sale_invoice\",\"pz_id\":\"" + Pz + "\"";
            Bad("rd ap sale", "\"flag\":\"AP\",\"type\":\"sale_invoice\",\"pz_id\":\"AP0000000000012\"", "type");
            Bad("rd ap bad pz", "\"flag\":\"AP\",\"type\":\"sale_invoice\",\"pz_id\":\"x\"", "pz_id");
            Bad("rd junk type", "\"flag\":\"AR\",\"type\":\"zzz\",\"pz_id\":\"" + Pz + "\"", "type");
            Bad("rd flag mismatch", "\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"AP0000000000012\"", "pz_id");
            Bad("rd no type", "\"flag\":\"AR\",\"pz_id\":\"" + Pz + "\"", "type");
            Bad("rd purchase ar", "\"flag\":\"AR\",\"type\":\"purchase_invoice\",\"pz_id\":\"" + Pz + "\"", "type");
            Bad("rd receipt income", "\"flag\":\"AR\",\"type\":\"ar_receipt\",\"pz_id\":\"" + Pz + "\",\"income_accounts\":{\"1\":\"6001\"}", "income_accounts");
            Bad("rd hash case", "\"flag\":\"AR\"," + head + ",\"expect\":{\"rows_hash\":\"" + new string('A', 64) + "\"}", "expect.rows_hash");
            Bad("rd hash short", "\"flag\":\"AR\"," + head + ",\"expect\":{\"rows_hash\":\"abc\"}", "expect.rows_hash");
            Bad("rd expect extra", "\"flag\":\"AR\"," + head + ",\"expect\":{\"rows_hash\":\"" + HashA + "\",\"x\":1}", "expect");
            Bad("rd expect type", "\"flag\":\"AR\"," + head + ",\"expect\":\"" + HashA + "\"", "expect");
            Bad("rd digest", "\"flag\":\"AR\"," + head + ",\"digest\":\"a\\u0001b\"", "digest");
            Bad("rd income key", "\"flag\":\"AR\"," + head + ",\"income_accounts\":{\"01\":\"6001\"}", "income_accounts.01");
            Bad("rd repair type", "\"flag\":\"AR\"," + head + ",\"repair\":\"yes\"", "repair");
            string legacy = "repair 只补完上次中断的重做，不能同时给 digest、income_accounts、line_digests、expect";
            BadMsg("rd repair digest", "\"flag\":\"AR\"," + head + ",\"repair\":true,\"digest\":\"x\"", "repair", legacy);
            BadMsg("rd repair income", "\"flag\":\"AR\"," + head + ",\"repair\":true,\"income_accounts\":{\"1\":\"6001\"}", "repair", legacy);
            BadMsg("rd repair expect", "\"flag\":\"AR\"," + head + ",\"repair\":true,\"expect\":{\"rows_hash\":\"" + HashA + "\"}", "repair", legacy);
            Bad("rd rebuild type", "\"flag\":\"AR\"," + head + ",\"rebuild\":\"yes\"", "rebuild");
            BadMsg("rd repair rebuild", "\"flag\":\"AR\"," + head + ",\"repair\":true,\"rebuild\":true", "repair", "repair 不能与 rebuild 同给");
            BadMsg("rd plain after_hash", "\"flag\":\"AR\"," + head + ",\"expect\":{\"rows_hash\":\"" + HashA + "\",\"after_hash\":\"" + HashB + "\"}",
                "expect", "expect 只能是 {rows_hash}（预览返回的 rows_hash）");
            Bad("rd rebuild bad after_hash", "\"flag\":\"AR\"," + head + ",\"rebuild\":true,\"expect\":{\"rows_hash\":\"" + HashA + "\",\"after_hash\":\"abc\"}",
                "expect.after_hash");
        }

        static void CheckWiring()
        {
            WriteRequestInfo info = WriteClass.Of(Requests.ArapVoucherRedoPath, Body("\"flag\":\"AR\""));
            Expect("rd class", info != null && info.Type == "arap" && info.Op == "voucher_redo");
            Expect("rd dry mode", DryRunModes.Lookup("arap/voucher/redo", "", "", "") == DryRunModes.Validate);
            Expect("rd policy op", Array.IndexOf(WritePolicySnapshot.OpNames, "voucher_redo") >= 0);
            Expect("rd perm", PermRegistry.ForKey(PermRegistry.ArapVoucherRedoKey) != null
                && PermRegistry.ForKey(PermRegistry.ArapVoucherRedoApKey) != null);
            Expect("rd action", ArapVoucherRedoReq.Action == "arap_voucher_redo");
            string[] fields = Requests.RouteFields(Requests.ArapVoucherRedoPath);
            Expect("rd fields", fields != null && Array.IndexOf(fields, ArapVoucherRedoReq.RepairField) >= 0
                && Array.IndexOf(fields, ArapVoucherRedoReq.RebuildField) >= 0
                && Array.IndexOf(fields, ArapVoucherRedoReq.ExpectField) >= 0 && Array.IndexOf(fields, ArapVoucherIncome.Field) >= 0);
        }

        static void CheckReadOnly()
        {
            ReadOnlyExceptionRule rule = new ReadOnlyExceptionRule();
            rule.Type = "arap";
            rule.Op = ReadOnlyArapOps.VoucherRedo;
            rule.Voucher = "sale_invoice";
            string path = Requests.ArapVoucherRedoPath;
            Expect("rd ro op", ReadOnlyArapOps.IsOp("voucher_redo") && ReadOnlyArapOps.PathOf("voucher_redo") == path
                && ReadOnlyArapOps.KindsOf("voucher_redo").Length == 1 && ReadOnlyArapOps.IsKind("voucher_redo", "sale_invoice"));
            Dictionary<string, object> ok = Body("\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"" + Pz + "\"");
            Expect("rd ro covers", ReadOnlyArapOps.Covers(rule, path, "arap", "voucher_redo", ok));
            Expect("rd ro ap", !ReadOnlyArapOps.Covers(rule, path, "arap", "voucher_redo", Body("\"flag\":\"AP\",\"type\":\"sale_invoice\"")));
            Expect("rd ro type", !ReadOnlyArapOps.Covers(rule, path, "arap", "voucher_redo", Body("\"flag\":\"AR\"")));
            Expect("rd ro path", !ReadOnlyArapOps.Covers(rule, Requests.ArapVoucherPath, "arap", "voucher_redo", ok)
                && !ReadOnlyArapOps.Covers(rule, Requests.ArapVoucherDropPath, "arap", "voucher_redo", ok));
            Expect("rd ro class", !ReadOnlyArapOps.Covers(rule, path, "arap", "voucher", ok));
            rule.Op = ReadOnlyArapOps.Voucher;
            Expect("rd ro voucher rule", !ReadOnlyArapOps.Covers(rule, path, "arap", "voucher_redo", ok));
            rule.Op = ReadOnlyArapOps.VoucherRedo;
            rule.Voucher = "ar_receipt";
            Expect("rd ro kind", !ReadOnlyArapOps.Covers(rule, path, "arap", "voucher_redo", ok));
        }

        // 预演时原号修改的导入停在 DryRun.Stop（不建 COM、不连库）。
        static void CheckDryRun()
        {
            VoucherPlan plan = new VoucherPlan();
            plan.Doc = new VoucherDoc();
            plan.Doc.VType = "26";
            plan.Doc.Code = "SV001";
            plan.Docs.Add(plan.Doc);
            plan.Key.Year = 2026;
            plan.Key.Period = 9;
            plan.Key.Sign = "转";
            plan.Key.No = 12;
            plan.Date = "2026-09-30";
            plan.PzId = Pz;
            plan.Draft.Lines.Add(Line("1122", 113m, 0m));
            plan.Draft.Lines.Add(Line("6001", 0m, 113m));
            bool stopped = false;
            DryRun.Begin(null);
            try
            {
                ArapVoucherSave.Transact(null, plan, "AR", "maker", false);
            }
            catch (DryRunDone done)
            {
                object what;
                stopped = done.Body.ContainsKey("detail") && ((Dictionary<string, object>)done.Body["detail"]).TryGetValue("stopped_before", out what)
                    && (string)what == "U8PzInsert.Transact";
            }
            finally
            {
                DryRun.End();
            }
            Expect("rd dry stops before transact", stopped);
        }

        // 借方行、贷方行各按发票的往来金额切分（单张也要正好凑满）；只改摘要（行数不变）、收入科目拆成两行都切得开；金额对不上切不开。
        static void CheckPartition()
        {
            List<decimal> one = new List<decimal> { 113m };
            Expect("rd part single", Join(ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, -100, -13 }), one)) == "0,0,0");
            // 单张发票也核对金额：总账自己的凭证（往来行 50）不会被认成这张发票的凭证。
            Expect("rd part single off", ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 50, -50 }), one) == null
                && ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, -100, -12 }), one) == null
                && ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, -100, -13, 5, -5 }), one) == null);
            List<decimal> two = new List<decimal> { 113m, 226m };
            Expect("rd part merged", Join(ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, 226, -100, -13, -200, -26 }), two))
                == "0,1,0,0,1,1");
            Expect("rd part split", Join(ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, 226, -60, -40, -13, -150, -50, -26 }), two))
                == "0,1,0,0,0,1,1,1");
            Expect("rd part off", ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 100, 239, -100, -13, -200, -26 }), two) == null
                && ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, 226, -100, -13, -200 }), two) == null
                && ArapVoucherRedoNorm.Partition(Rows(new decimal[] { 113, 226, -114, -199, -26 }), two) == null);
        }

        // 往来明细 → 本发票往来行的分录号：一行往来时全部指向它。
        static void CheckEntries()
        {
            VoucherPlan shell = new VoucherPlan();
            shell.Docs.Add(Doc(1, "SV001", new string[] { "11", "12" }, 113m));
            shell.Docs.Add(Doc(2, "SV002", new string[] { "21" }, 226m));
            shell.Bills = new List<int> { 0, 1, 0, 0, 1, 1 };
            shell.Controlled.Add(1);
            shell.Controlled.Add(2);
            ArapVoucherRedoNorm.Entries(shell);
            Expect("rd entries", shell.Entries.Count == 3 && shell.Entries["11"] == 1 && shell.Entries["12"] == 1 && shell.Entries["21"] == 2);
            List<decimal> totals = ArapVoucherRedoNorm.Totals(shell.Docs);
            Expect("rd totals", totals.Count == 2 && totals[0] == 113m && totals[1] == 226m);
        }

        // 补回与中断识别的语句：来源列按制单写、受控系统按 Role；中断状态按往来明细的凭证键找、来源列被导入器改掉。
        static void CheckSql()
        {
            string source = ArapVoucherRedoNorm.SourceSql;
            Expect("rd source sql", All(source.Contains("coutsysname,N'')<>N'AR'"), source.Contains("ccodecontrol is null"),
                source.Contains("bvouchmoneyhold,1)<>0"), source.Contains("ctext1 is not null"), source.Contains("doutdate is null"),
                Marks(source) == 7));
            Expect("rd aim sql", All(ArapVoucherRedoNorm.AimSql.Contains("g.inid=d.ino_id and g.ccode=d.cCode"),
                Marks(ArapVoucherRedoNorm.AimSql) == 5, Marks(ArapVoucherRedoNorm.RemarkGapSql) == 8));
            string stripped = ArapVoucherRedoFind.StrippedSql;
            Expect("rd stripped sql", All(stripped.Contains("bvouchAddordele"), stripped.Contains("ioutperiod"), stripped.Contains("doutbilldate"),
                stripped.Contains("dbill_date="), stripped.Contains("UPDLOCK"), Marks(stripped) == 4));
            Expect("rd signseq sql", All(ArapVoucherRedoNorm.SignSeqSql.Contains("isignseq=?"), Marks(ArapVoucherRedoNorm.SignSeqSql) == 3,
                ArapVoucherRedoNorm.SignSeqSql.Contains("cProcStyle=cVouchType"), ArapVoucherRedoNorm.SignSeqLeftSql.Contains("cProcStyle=cVouchType"),
                Marks(ArapVoucherRedoNorm.SignSeqLeftSql) == 2,
                ArapVoucherRedoNorm.SignSeqSql.Contains("isignseq is null or"), ArapVoucherRedoNorm.SignSeqLeftSql.Contains("isignseq is null or"),
                !(ArapVoucherRedoNorm.SignSeqSql + ArapVoucherRedoNorm.SignSeqLeftSql).Contains("isnull(isignseq")));
            string keys = ArapVoucherRedoFind.KeySql;
            Expect("rd key sql", All(keys.Contains("cGLSign"), keys.Contains("Ap_Detail"), Marks(keys) == 2,
                ArapVoucherRedoFind.PendingText.Length > 0));
            string saleSql = ArapVoucherRedoCheck.InvoiceRowsSql("sale_invoice");
            string purSql = ArapVoucherRedoCheck.InvoiceRowsSql("purchase_invoice");
            Expect("rd sale only sql", All(saleSql.Contains("Ar_Detail"), saleSql.Contains("Ap_Detail"),
                saleSql.Contains("SaleBillVouch"), Marks(saleSql) == 2,
                purSql.Contains("Ap_Detail"), purSql.Contains("Ar_Detail"), purSql.Contains("PurBillVouch"), Marks(purSql) == 2));
            object[] ar = ArapVoucherParity.Role("AR");
            object[] none = ArapVoucherParity.Role("");
            Expect("rd roles", All((int)ar[0] == 0, (string)ar[1] == "AR", (int)ar[2] == 0, (int)ar[3] == 0, (int)none[0] == 1,
                (string)none[1] == ArapVoucherParity.Uncontrolled, (int)none[3] == 1));
        }

        // 往来行（第 1 行）、收入拆成两行（第 2、3 行）、税额（第 4 行）；发票无税 100、税 13。
        static void CheckInvariant()
        {
            RedoWork work = Work();
            List<decimal[]> sums = new List<decimal[]> { new decimal[] { 100m, 13m } };
            Expect("rd invariant ok", ArapVoucherRedoCheck.Check(work, sums) == null);
            Expect("rd invariant totals", Has(ArapVoucherRedoCheck.Check(work, new List<decimal[]> { new decimal[] { 99m, 14m } }), "收入合计"));
            work.After[0].Customer = "C900002";
            Expect("rd invariant control", Has(ArapVoucherRedoCheck.Check(work, sums), "往来分录"));
            work = Work();
            work.After[0].Account = "112202";
            Expect("rd invariant control account", Has(ArapVoucherRedoCheck.Check(work, sums), "往来分录"));
            work = Work();
            work.Plan.Controls.Clear();
            Expect("rd invariant control count", Has(ArapVoucherRedoCheck.Check(work, sums), "往来分录 0 行"));
        }

        // rebuild 模式：解析与 expect.rows_hash / after_hash 门控（dry_run 可省，正式提交必填 400，after_hash 不符 409 stale）。
        static void CheckRebuild()
        {
            string head = "\"flag\":\"AR\",\"type\":\"sale_invoice\",\"pz_id\":\"" + Pz + "\"";
            VoucherRedoAsk dryAsk = ArapVoucherRedoReq.Parse(Body(head + ",\"rebuild\":true"));
            Expect("rd rebuild parse", dryAsk.Rebuild && !dryAsk.Repair && dryAsk.ExpectHash == null && dryAsk.ExpectAfterHash == null);
            ArapVoucherRedoReq.CheckDry(dryAsk, true);
            Expect("rd rebuild needs expect", BadDryField(dryAsk) == ArapVoucherRedoReq.ExpectField);
            VoucherRedoAsk noAfter = ArapVoucherRedoReq.Parse(Body(head + ",\"rebuild\":true,\"expect\":{\"rows_hash\":\"" + HashA + "\"}"));
            ArapVoucherRedoReq.CheckDry(noAfter, true);
            Expect("rd rebuild needs after_hash", BadDryField(noAfter) == ArapVoucherRedoReq.ExpectField + "." + ArapVoucherRedoReq.AfterHashField);
            VoucherRedoAsk applyAsk = ArapVoucherRedoReq.Parse(Body(head + ",\"rebuild\":true,\"expect\":{\"rows_hash\":\"" + HashA
                + "\",\"after_hash\":\"" + HashB + "\"}"));
            Expect("rd rebuild parse after", applyAsk.ExpectHash == HashA && applyAsk.ExpectAfterHash == HashB);
            ArapVoucherRedoReq.CheckDry(applyAsk, false);
            CheckRebuildAfterStale(applyAsk);
            CheckRebuildInvariant(applyAsk);
        }

        static string BadDryField(VoucherRedoAsk ask)
        {
            try { ArapVoucherRedoReq.CheckDry(ask, false); return null; }
            catch (BridgeException ex) { return ex.Status == 400 && ex.Code == "bad_request" ? ex.Field : null; }
        }

        static void CheckRebuildAfterStale(VoucherRedoAsk applyAsk)
        {
            RedoWork work = new RedoWork();
            work.Ask = applyAsk;
            work.Hash = HashA;
            work.AfterHash = HashB;
            ArapVoucherRedo.CheckAfterHash(work);
            work.AfterHash = new string('c', 64);
            bool stale = false;
            try { ArapVoucherRedo.CheckAfterHash(work); }
            catch (BridgeException ex)
            {
                stale = ex.Status == 409 && ex.Code == "state_mismatch" && ex.Detail != null
                    && (string)ex.Detail["reason"] == "stale" && (string)ex.Detail["after_hash"] == work.AfterHash;
            }
            Expect("rd rebuild stale after_hash", stale);
        }

        static void CheckRebuildInvariant(VoucherRedoAsk rebuildAsk)
        {
            RedoWork work = UnmergedWork();
            List<decimal[]> sums = new List<decimal[]> { new decimal[] { 100m, 13m } };
            Expect("rd plain refuses unmerged", Has(ArapVoucherRedoCheck.Check(work, sums), "往来分录 1 行，原凭证 2 行"));
            work.Ask = rebuildAsk;
            Expect("rd rebuild ok unmerged", ArapVoucherRedoCheck.Check(work, sums) == null);
            work.Before[0].Customer = "C900002";
            Expect("rd rebuild bad before cus", Has(ArapVoucherRedoCheck.Check(work, sums), "原凭证往来分录不符"));
            work = UnmergedWork();
            work.Ask = rebuildAsk;
            work.After[0].Customer = "C900002";
            string badAfter = ArapVoucherRedoCheck.Check(work, sums);
            Expect("rd rebuild bad after cus", badAfter != null && badAfter.StartsWith("往来分录不符（发票", StringComparison.Ordinal));
            work = UnmergedWork();
            work.Ask = rebuildAsk;
            work.Before[0].Debit = 60m;
            work.Before[1].Debit = 53m;
            Expect("rd rebuild ok reordered", ArapVoucherRedoCheck.Check(work, sums) == null);
        }

        static RedoWork UnmergedWork()
        {
            RedoWork work = new RedoWork();
            work.Before.AddRange(new RedoRow[] { Row(1, "1122", 70m, 0m, "AR", "C900001"), Row(2, "1122", 43m, 0m, "AR", "C900001"),
                Row(3, "6001", 0m, 62m, "", ""), Row(4, "6001", 0m, 38m, "", ""), Row(5, "2221", 0m, 8m, "", ""), Row(6, "2221", 0m, 5m, "", "") });
            work.After.AddRange(new RedoRow[] { Row(1, "1122", 113m, 0m, "", "C900001"), Row(2, "6001", 0m, 100m, "", ""), Row(3, "2221", 0m, 13m, "", "") });
            VoucherPlan plan = new VoucherPlan();
            VoucherDoc doc = new VoucherDoc { Id = 1, Code = "SV001", VType = "26" };
            doc.Rows.Add(DetailRow("11", 70m));
            doc.Rows.Add(DetailRow("12", 43m));
            plan.Docs.Add(doc);
            plan.Doc = doc;
            plan.Bills = new List<int> { 0, 0, 0 };
            plan.Controlled.Add(1);
            plan.Controls[1] = "AR";
            plan.Income.Add(Income(2));
            work.Plan = plan;
            return work;
        }

        static Dictionary<string, object> DetailRow(string aid, decimal dm)
        {
            return new Dictionary<string, object> { { "aid", aid }, { "dm", dm.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                { "cCode", "1122" }, { "cDwCode", "C900001" } };
        }

        static void CheckEdited()
        {
            RedoWork work = Work();
            List<RedoRow> before = work.Before;
            Expect("rd marked plain", !ArapVoucherRedoRows.Marked(before, Pz) && ArapVoucherRedoRows.Owned(before, Pz));
            before[1].BillCode = "SV001 2";
            Expect("rd marked code n", ArapVoucherRedoRows.Marked(before, Pz));
            before[1].BillCode = "";
            Expect("rd marked inserted", ArapVoucherRedoRows.Marked(before, Pz));
            before[1].BillCode = "SV001";
            before[1].OutSys = "";
            Expect("rd marked stripped", ArapVoucherRedoRows.Marked(before, Pz) && !ArapVoucherRedoRows.Owned(before, Pz));
            before[1].OutSys = "AR";
            List<RedoRow> after = Copy(before);
            Expect("rd same", ArapVoucherRedoRows.Diff(after, before, 2) == null && ArapVoucherRedoRows.Hash(after, 2) == ArapVoucherRedoRows.Hash(before, 2)
                && ArapVoucherRedoRows.Hash(before, 2).Length == 64);
            after[0].Digest = "改摘要";
            Expect("rd diff digest", Has(ArapVoucherRedoRows.Diff(after, before, 2), "摘要") && ArapVoucherRedoRows.Hash(after, 2) != ArapVoucherRedoRows.Hash(before, 2));
            Expect("rd diff split", Has(ArapVoucherRedoRows.Diff(work.After, before, 2), "行"));
            after = Copy(before);
            after[1].Qty = before[1].Qty + 0.004m;
            Expect("rd qty tolerance", ArapVoucherRedoRows.Diff(after, before, 2) == null);
            // 数量按账套数量小数位进行摘要：回读通过 Diff 的分录与拼好的分录行摘要相同。
            Expect("rd qty hash", ArapVoucherRedoRows.Hash(after, 2) == ArapVoucherRedoRows.Hash(before, 2)
                && ArapVoucherRedoRows.Hash(after, 6) != ArapVoucherRedoRows.Hash(before, 6));
            after[1].Qty = before[1].Qty + 1m;
            Expect("rd qty diff", Has(ArapVoucherRedoRows.Diff(after, before, 2), "数量"));
        }

        // 原凭证 3 行（往来、收入、税），重拼 4 行（收入拆成 60 + 40）。
        static RedoWork Work()
        {
            RedoWork work = new RedoWork();
            work.Before.Add(Row(1, "1122", 113m, 0m, "AR", "C900001"));
            work.Before.Add(Row(2, "6001", 0m, 100m, "", ""));
            work.Before.Add(Row(3, "2221", 0m, 13m, "", ""));
            work.Before[1].Qty = 10m;
            work.After.Add(Row(1, "1122", 113m, 0m, "", "C900001"));
            work.After.Add(Row(2, "600101", 0m, 60m, "", ""));
            work.After.Add(Row(3, "600102", 0m, 40m, "", ""));
            work.After.Add(Row(4, "2221", 0m, 13m, "", ""));
            VoucherPlan plan = new VoucherPlan();
            plan.Docs.Add(Doc(1, "SV001", new string[] { "11" }, 113m));
            plan.Doc = plan.Docs[0];
            plan.Bills = new List<int> { 0, 0, 0, 0 };
            plan.Controls[1] = "AR";
            plan.Income.Add(Income(2));
            plan.Income.Add(Income(3));
            work.Plan = plan;
            return work;
        }

        static IncomeLine Income(int entry)
        {
            IncomeLine line = new IncomeLine();
            line.Bill = 0;
            line.Entry = entry;
            return line;
        }

        static RedoRow Row(int entry, string account, decimal debit, decimal credit, string other, string customer)
        {
            RedoRow row = new RedoRow();
            row.Entry = entry;
            row.Account = account;
            row.Debit = debit;
            row.Credit = credit;
            row.Other = other;
            row.Customer = customer;
            row.BillCode = "SV001";
            row.Digest = "销售客户甲";
            row.OutSys = "AR";
            row.OutNo = Pz;
            return row;
        }

        static List<RedoRow> Copy(List<RedoRow> rows)
        {
            List<RedoRow> copy = new List<RedoRow>();
            foreach (RedoRow row in rows)
            {
                RedoRow one = Row(row.Entry, row.Account, row.Debit, row.Credit, row.Other, row.Customer);
                one.BillCode = row.BillCode;
                one.Digest = row.Digest;
                one.Qty = row.Qty;
                one.Item = row.Item;
                copy.Add(one);
            }
            return copy;
        }

        // 正数借方、负数贷方。
        static List<RedoRow> Rows(decimal[] amounts)
        {
            List<RedoRow> rows = new List<RedoRow>();
            for (int i = 0; i < amounts.Length; i++)
            {
                decimal a = amounts[i];
                RedoRow row = Row(i + 1, a > 0 ? "1122" : "6001", a > 0 ? a : 0m, a < 0 ? -a : 0m, "", "");
                row.BillCode = "";
                rows.Add(row);
            }
            return rows;
        }

        static VoucherDoc Doc(int id, string code, string[] aids, decimal total)
        {
            VoucherDoc doc = new VoucherDoc();
            doc.Id = id;
            doc.Code = code;
            doc.VType = "26";
            for (int i = 0; i < aids.Length; i++)
            {
                Dictionary<string, object> row = new Dictionary<string, object>();
                row["aid"] = aids[i];
                row["dm"] = (i == 0 ? total : 0m).ToString(System.Globalization.CultureInfo.InvariantCulture);
                doc.Rows.Add(row);
            }
            return doc;
        }

        static GlLine Line(string account, decimal debit, decimal credit)
        {
            GlLine line = new GlLine();
            line.Account = account;
            line.Debit = debit;
            line.Credit = credit;
            line.Digest = "销售客户甲";
            return line;
        }

        static string Join(List<int> bills)
        {
            if (bills == null)
            {
                return "null";
            }
            return string.Join(",", bills.ConvertAll<string>(delegate(int b) { return b.ToString(System.Globalization.CultureInfo.InvariantCulture); }).ToArray());
        }

        static Dictionary<string, object> Body(string fields)
        {
            return Json.Parse(Encoding.UTF8.GetBytes("{" + fields + "}"));
        }

        static void Bad(string name, string fields, string field)
        {
            BadMsg(name, fields, field, null);
        }

        static void BadMsg(string name, string fields, string field, string exact)
        {
            try
            {
                ArapVoucherRedoReq.Parse(Body(fields));
            }
            catch (BridgeException ex)
            {
                Expect(name + " (" + ex.Field + ")", ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field
                    && (exact == null || ex.Message == exact));
                return;
            }
            throw new InvalidOperationException(name);
        }

        static bool All(params bool[] checks)
        {
            foreach (bool ok in checks)
            {
                if (!ok)
                {
                    return false;
                }
            }
            return true;
        }

        static bool Has(string text, string part)
        {
            return text != null && text.Contains(part);
        }

        static int Marks(string sql)
        {
            int n = 0;
            foreach (char c in sql)
            {
                n += c == '?' ? 1 : 0;
            }
            return n;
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

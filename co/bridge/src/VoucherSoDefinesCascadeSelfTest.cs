using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的下游连带部分（vouchers/so_defines，cascade=true）：下游判断（unchanged / updated / 一列不同的 mixed_sources /
    // 无来源 / locked 及其顺序）、下游列缺失或非文本的 400、cascade 列表形状、下游 SQL 片段和张数上限。不连库。
    // 由 VoucherSoDefinesSelfTest.Run 调用；来源解析、列宽 400 见 VoucherSoDefinesLinksSelfTest。
    internal static class VoucherSoDefinesCascadeSelfTest
    {
        public static void Run()
        {
            CheckDown();
            CheckDownOrder();
            CheckColumns();
            CheckEntries();
            CheckSql();
            CheckModeParse();
            CheckAllOrNothingOk();
            CheckAllOrNothingBlocked();
            CheckAllOrNothingMismatch();
            CheckWriteKeys();
            CheckValidateOrder();
            VoucherSoDefinesSnapshotSelfTest.Run();
            VoucherSoDefinesRelatedSelfTest.Run();
            VoucherSoDefinesLinksSelfTest.Run();
        }

        static void CheckDown()
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            Down("down self only", ask, Doc(null, null, "", Src(7, null, null)), "updated", null);
            Down("down unchanged", ask, Doc(" 文本A", "DEMO-001 ", "", Src(7, null, null)), "unchanged", null);
            Down("down other agrees", ask, Doc("文本B", null, "", Src(7, null, null), Src(8, "文本A", "DEMO-001")), "updated", null);
            Down("down one column differs", ask, Doc("文本B", null, "", Src(7, null, null), Src(8, "文本A", "DEMO-002")),
                "skipped", "mixed_sources");
            Down("down other case", ask, Doc("文本B", null, "", Src(7, null, null), Src(8, "文本A", "demo-001")),
                "skipped", "mixed_sources");
            Down("down no source line", ask, Doc("文本B", null, "", Src(7, null, null), Src(0, null, null)), "skipped", "mixed_sources");
            Down("down no sources", ask, Doc("文本B", null, ""), "skipped", "mixed_sources");
            Down("down locked", ask, Doc("文本B", null, "李四", Src(7, null, null)), "skipped", "locked");
            Down("down own lock", ask, Doc("文本B", null, " 张三 ", Src(7, null, null)), "updated", null);
        }

        // 顺序：已是目标时不看来源和锁（unchanged）；来源不一致先于锁定。
        static void CheckDownOrder()
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            Down("order unchanged mixed", ask, Doc("文本A", "DEMO-001", "李四", Src(8, "X", "Y")), "unchanged", null);
            Down("order mixed before lock", ask, Doc("文本B", null, "李四", Src(8, "X", "Y")), "skipped", "mixed_sources");
        }

        // 下游表缺请求列或不是文本列：400，field 为 fields.cdefineN；都在时放行。
        static void CheckColumns()
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            Dictionary<string, SoDefinesColumn> cols = new Dictionary<string, SoDefinesColumn>(StringComparer.OrdinalIgnoreCase);
            cols["DispatchList.cDefine1"] = VoucherSoDefinesSelfTest.Col("cDefine1", true, 20);
            cols["DispatchList.cDefine2"] = VoucherSoDefinesSelfTest.Col("cDefine2", true, 20);
            List<SoDownDoc> docs = new List<SoDownDoc>(new SoDownDoc[] { Doc(null, null, "") });
            VoucherSoDefinesCascade.CheckColumns(ask, docs, cols);
            VoucherSoDefinesCascade.CheckColumns(ask, new List<SoDownDoc>(), new Dictionary<string, SoDefinesColumn>());
            cols["DispatchList.cDefine2"].Text = false;
            BadColumns("down not text", ask, docs, cols, "fields.cdefine2");
            cols.Remove("DispatchList.cDefine2");
            BadColumns("down missing", ask, docs, cols, "fields.cdefine2");
        }

        static void CheckEntries()
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            SoDownDoc a = Doc(null, "文本B", "", Src(7, null, null));
            SoDownDoc b = Doc("文本B", null, "", Src(8, "X", "Y"));
            b.Kind = VoucherSoDefinesDown.Kinds[2];
            VoucherSoDefinesCascade.DecideDown(ask, a, "张三");
            VoucherSoDefinesCascade.DecideDown(ask, b, "张三");
            Dictionary<string, object> body = VoucherSoDefinesCascade.WithCascade(new Dictionary<string, object>(), ask,
                new List<SoDownDoc>(new SoDownDoc[] { a, b }));
            List<object> list = (List<object>)body[VoucherSoDefines.CascadeKey];
            Dictionary<string, object> first = (Dictionary<string, object>)list[0];
            Dictionary<string, object> second = (Dictionary<string, object>)list[1];
            Dictionary<string, object> before = (Dictionary<string, object>)first["before"];
            Expect("entry first", (string)first["type"] == "dispatch" && (int)first["id"] == 11 && (string)first["code"] == "FH0001"
                && (string)first["result"] == "updated" && !first.ContainsKey("reason"));
            Expect("entry before", before["cdefine1"] == null && (string)before["cdefine2"] == "文本B" && before.Count == 2);
            Expect("entry second", (string)second["type"] == "sale_invoice" && (string)second["result"] == "skipped"
                && (string)second["reason"] == "mixed_sources");
            Expect("entry none", !VoucherSoDefinesCascade.WithCascade(new Dictionary<string, object>(), ask, null)
                .ContainsKey(VoucherSoDefines.CascadeKey));
        }

        static void CheckSql()
        {
            SoDownKind[] kinds = VoucherSoDefinesDown.Kinds;
            List<string> keys = new List<string>(new string[] { "cdefine1", "cdefine12" });
            Expect("kinds", kinds.Length == 3 && kinds[0].Table == "DispatchList" && kinds[1].Table == "rdrecord32"
                && kinds[2].Table == "SaleBillVouch" && kinds[1].Type == "sale_out");
            Expect("kinds links", kinds[0].From.Contains("s1.iSOsID=NULLIF(l.iSOsID,0)")
                && kinds[1].From.Contains("l.iDLsID=NULLIF(r.iDLsID,0)") && !kinds[2].From.Contains("ISNULL("));
            Eq("head full", VoucherSoDefinesDown.HeadSql(kinds[0], keys, true, true),
                "SELECT LTRIM(RTRIM(ISNULL(cDLCode,''))) AS code, cDefine1 AS cdefine1, cDefine12 AS cdefine12,"
                + " LTRIM(RTRIM(ISNULL(cLocker,''))) AS locker, CONVERT(varchar(20), CONVERT(bigint, ufts)) AS ts"
                + " FROM DispatchList WITH (UPDLOCK, ROWLOCK) WHERE DLID=?");
            Eq("head bare", VoucherSoDefinesDown.HeadSql(kinds[1], keys, false, false),
                "SELECT LTRIM(RTRIM(ISNULL(cCode,''))) AS code, cDefine1 AS cdefine1, cDefine12 AS cdefine12, '' AS locker, '' AS ts"
                + " FROM rdrecord32 WITH (UPDLOCK, ROWLOCK) WHERE ID=?");
            Eq("order sql", VoucherSoDefinesDown.OrderSql(keys),
                "SELECT cDefine1 AS cdefine1, cDefine12 AS cdefine12 FROM SO_SOMain WITH (UPDLOCK, ROWLOCK) WHERE ID=?");
            Eq("update ts", VoucherSoDefinesDown.UpdateSql(kinds[2], keys, true),
                "UPDATE SaleBillVouch SET cDefine1=?, cDefine12=? WHERE SBVID=? AND ufts=CONVERT(binary(8), CONVERT(bigint, ?))");
            Eq("update bare", VoucherSoDefinesDown.UpdateSql(kinds[1], new List<string>(new string[] { "cdefine3" }), false),
                "UPDATE rdrecord32 SET cDefine3=? WHERE ID=?");
            VoucherSoDefinesDown.CheckCap(VoucherSoDefinesDown.Cap, "x");
            try
            {
                VoucherSoDefinesDown.CheckCap(VoucherSoDefinesDown.Cap + 1, "x");
            }
            catch (BridgeException ex)
            {
                Expect("cap", ex.Status == 409 && ex.Code == "too_many_downstream");
                return;
            }
            throw new InvalidOperationException("so_defines cascade cap not refused");
        }

        // cascade_mode：缺省 best_effort；仅在 cascade=true 时允许传入，非法取值或 cascade!=true 均 400（field=cascade_mode）。
        static void CheckModeParse()
        {
            SoDefinesAsk a = VoucherSoDefines.Parse(ModeBody(true, "all_or_nothing"));
            Expect("mode all", a.Cascade && a.AllOrNothing && a.CascadeMode == "all_or_nothing");
            SoDefinesAsk b = VoucherSoDefines.Parse(ModeBody(true, "best_effort"));
            Expect("mode best", b.Cascade && !b.AllOrNothing && b.CascadeMode == "best_effort");
            BadMode("mode without cascade", ModeBody(false, "all_or_nothing"));
            BadMode("mode best without cascade", ModeBody(false, "best_effort"));
            BadMode("mode omitted cascade", OmitCascade(ModeBody(false, "all_or_nothing")));
            BadMode("mode unknown", ModeBody(true, "strict"));
            BadMode("mode null", ModeBody(true, null));
            BadMode("mode int", ModeBody(true, 1));
        }

        // all_or_nothing 放行场景：全更新（含空值等价）、已目标 unchanged、部分列已目标 + 其余等于 expect、单列不查未请求列、
        // 空下游、预演同形响应，以及 best_effort 完全不受影响。
        static void CheckAllOrNothingOk()
        {
            SoDefinesAsk ask = AllAsk("文本A", "DEMO-001", "", "文本B", new string[] { "N/A" });
            SoDownDoc upd = Planned(ask, Doc(" N/A ", "文本B", "", Src(7, null, null)), "张三");
            SoDownDoc same = Planned(ask, Doc("文本A", "DEMO-001", "", Src(7, null, null)), "张三");
            SoDownDoc partial = Planned(ask, Doc("文本A", "文本B", "", Src(7, null, null)), "张三");
            List<SoDownDoc> docs = new List<SoDownDoc>(new SoDownDoc[] { upd, same, partial });
            VoucherSoDefinesCascade.CheckAllOrNothing(ask, docs);
            Expect("aon ok results", upd.Result == "updated" && same.Result == "unchanged" && partial.Result == "updated");
            VoucherSoDefinesCascade.CheckAllOrNothing(ask, new List<SoDownDoc>());
            Dictionary<string, object> dry = VoucherSoDefinesCascade.WithCascade(
                VoucherSoDefines.DryBody(ask, VoucherSoDefinesSelfTest.Snap("", "文本B"), true), ask, docs);
            Expect("aon dry body", (bool)dry["dry_run"] && (string)dry["mode"] == DryRunModes.Validate
                && ((List<object>)dry[VoucherSoDefines.CascadeKey]).Count == 3);
            CheckAllOrNothingSingleAndBest();
        }

        static void CheckAllOrNothingSingleAndBest()
        {
            SoDefinesAsk single = VoucherSoDefinesSelfTest.Ask1("cdefine1", "文本A");
            single.Cascade = true;
            single.CascadeMode = VoucherSoDefines.CascadeAllOrNothing;
            SoDownDoc doc = Planned(single, Doc(null, "独立值", "", Src(7, null, null)), "张三");
            VoucherSoDefinesCascade.CheckAllOrNothing(single, new List<SoDownDoc>(new SoDownDoc[] { doc }));
            Expect("aon single ok", doc.Result == "updated");
            SoDefinesAsk best = VoucherSoDefinesSelfTest.Ask2("文本A", "DEMO-001", "", "");
            best.Cascade = true;
            SoDownDoc locked = Planned(best, Doc("其他", "异值", "李四", Src(7, null, null)), "张三");
            SoDownDoc mixed = Planned(best, Doc("其他", "异值", "", Src(8, "X", "Y")), "张三");
            SoDownDoc diff = Planned(best, Doc("独立值", "异值", "", Src(7, null, null)), "张三");
            VoucherSoDefinesCascade.CheckAllOrNothing(best, new List<SoDownDoc>(new SoDownDoc[] { locked, mixed, diff }));
            Expect("best unchanged", locked.Reason == "locked" && mixed.Reason == "mixed_sources" && diff.Result == "updated");
        }

        // all_or_nothing 遇 skipped（locked / mixed_sources）：409 cascade_incomplete，detail.blocked 列出全部阻塞单据；
        // 同时有 blocked 和列值不符时先报 cascade_incomplete。
        static void CheckAllOrNothingBlocked()
        {
            SoDefinesAsk ask = AllAsk("文本A", "DEMO-001", "", "", new string[0]);
            SoDownDoc locked = Planned(ask, Doc(null, null, "李四", Src(7, null, null)), "张三");
            SoDownDoc mixed = Planned(ask, Doc(null, null, "", Src(7, null, null), Src(8, "X", "Y")), "张三");
            mixed.Kind = VoucherSoDefinesDown.Kinds[2];
            mixed.Id = 22;
            mixed.Code = "FP0002";
            SoDownDoc bad = Planned(ask, Doc("异值", null, "", Src(7, null, null)), "张三");
            List<object> one = ExpectIncomplete("locked", ask, new SoDownDoc[] { locked });
            ExpectBlockedItem("locked item", one[0], "dispatch", 11, "FH0001", "locked");
            List<object> two = ExpectIncomplete("mixed", ask, new SoDownDoc[] { mixed });
            ExpectBlockedItem("mixed item", two[0], "sale_invoice", 22, "FP0002", "mixed_sources");
            List<object> both = ExpectIncomplete("both before mismatch", ask, new SoDownDoc[] { locked, mixed, bad });
            Expect("both count", both.Count == 2);
        }

        // all_or_nothing 下游列值既不等于 expect 也不等于目标值：409 cascade_mismatch，detail.mismatches 含完整定位；
        // 超过 20 处时截断并给 mismatches_total。
        static void CheckAllOrNothingMismatch()
        {
            SoDefinesAsk ask = AllAsk("文本A", "DEMO-001", "", "文本B", new string[0]);
            SoDownDoc diff = Planned(ask, Doc("独立值", null, "", Src(7, null, null)), "张三");
            List<object> items = ExpectMismatch("two cols", ask, new SoDownDoc[] { diff }, 0);
            Expect("two cols count", items.Count == 2);
            ExpectMismatchItem("diff col1", items[0], "cdefine1", "独立值", "");
            ExpectMismatchItem("diff col2", items[1], "cdefine2", null, "文本B");
            SoDefinesAsk single = VoucherSoDefinesSelfTest.Ask1("cdefine1", "DEMO-001");
            single.Cascade = true;
            single.CascadeMode = VoucherSoDefines.CascadeAllOrNothing;
            SoDownDoc kase = Planned(single, Doc("demo-001", "任意", "", Src(7, null, null)), "张三");
            List<object> one = ExpectMismatch("case mismatch", single, new SoDownDoc[] { kase }, 0);
            Expect("case count", one.Count == 1);
            ExpectMismatchItem("case item", one[0], "cdefine1", "demo-001", "");
            CheckMismatchCap(single);
        }

        static void CheckMismatchCap(SoDefinesAsk single)
        {
            SoDownDoc[] many = new SoDownDoc[25];
            for (int i = 0; i < many.Length; i++)
            {
                SoDownDoc d = Doc("异值", null, "", Src(7, null, null));
                d.Id = 100 + i;
                d.Code = "FH" + d.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                many[i] = Planned(single, d, "张三");
            }
            List<object> capped = ExpectMismatch("cap", single, many, 25);
            Expect("cap 20", capped.Count == VoucherSoDefinesCascade.MismatchDetailCap);
        }

        // all_or_nothing 部分列已匹配（含首尾空白）：只写有变化的列，保留原列空白；best_effort 沿用既有行为写全部请求列。
        static void CheckWriteKeys()
        {
            SoDefinesAsk atomic = AllAsk("A", "C", "X", "B", new string[0]);
            SoDownDoc doc = Planned(atomic, Doc(" A ", "B", "", Src(7, null, null)), "张三");
            VoucherSoDefinesCascade.Validate(atomic, new List<SoDownDoc>(new SoDownDoc[] { doc }));
            List<string> keys = VoucherSoDefinesDown.WriteKeys(atomic, doc);
            Eq("aon write keys", string.Join(",", keys.ToArray()), "cdefine2");
            Eq("aon update sql", VoucherSoDefinesDown.UpdateSql(doc.Kind, keys, true),
                "UPDATE DispatchList SET cDefine2=? WHERE DLID=? AND ufts=CONVERT(binary(8), CONVERT(bigint, ?))");
            object[] args = VoucherSoDefinesDown.UpdateArgs(atomic, doc, keys, true);
            Eq("aon args len", args.Length, 3);
            Eq("aon args val", args[0], "C");
            Eq("aon args id", args[1], 11);
            Eq("aon args ts", args[2], "200");
            foreach (string key in keys)
            {
                doc.Values[key] = atomic.Values[key];
            }
            Eq("aon raw col1 survives", doc.Values["cdefine1"], " A ");
            Eq("aon col2 updated", doc.Values["cdefine2"], "C");
            CheckBestEffortWriteKeys();
        }

        static void CheckBestEffortWriteKeys()
        {
            SoDefinesAsk best = VoucherSoDefinesSelfTest.Ask2("A", "C", "X", "B");
            best.Cascade = true;
            SoDownDoc doc = Planned(best, Doc(" A ", "B", "", Src(7, null, null)), "张三");
            List<string> keys = VoucherSoDefinesDown.WriteKeys(best, doc);
            Eq("best write keys", string.Join(",", keys.ToArray()), "cdefine1,cdefine2");
            object[] args = VoucherSoDefinesDown.UpdateArgs(best, doc, keys, true);
            Eq("best args len", args.Length, 4);
            Eq("best args val1", args[0], "A");
            Eq("best args val2", args[1], "C");
        }

        // all_or_nothing 先查阻塞 409 再查列宽 400（预演与真写路径一致）；无阻塞时仍报列宽 400；best_effort 沿用列宽 400。
        static void CheckValidateOrder()
        {
            SoDefinesAsk ask = AllAsk("DEMO-001", "文本B", "", "", new string[0]);
            SoDownDoc locked = Planned(ask, Doc(null, null, "李四", Src(7, null, null)), "张三");
            SoDownDoc wide = Planned(ask, Doc(null, null, "", Src(7, null, null)), "张三");
            wide.Id = 12;
            wide.Code = "FH0002";
            wide.Limits["cdefine1"] = 4;
            List<SoDownDoc> both = new List<SoDownDoc>(new SoDownDoc[] { locked, wide });
            ExpectValidateIncomplete("validate write", ask, both);
            DryRun.Begin(null);
            try
            {
                ExpectValidateIncomplete("validate dry", ask, both);
            }
            finally
            {
                DryRun.End();
            }
            ExpectValidateWide("validate wide only", ask, new List<SoDownDoc>(new SoDownDoc[] { wide }), "fields.cdefine1");
            SoDefinesAsk best = VoucherSoDefinesSelfTest.Ask2("DEMO-001", "文本B", "", "");
            best.Cascade = true;
            ExpectValidateWide("validate best wide", best, both, "fields.cdefine1");
        }

        static void ExpectValidateIncomplete(string name, SoDefinesAsk ask, List<SoDownDoc> docs)
        {
            try
            {
                VoucherSoDefinesCascade.Validate(ask, docs);
                if (DryRun.Active)
                {
                    DryRun.StopWith(null, new Dictionary<string, object>());
                }
            }
            catch (BridgeException ex)
            {
                List<object> blocked = ex.Detail == null ? null : ex.Detail["blocked"] as List<object>;
                Expect(name, ex.Status == 409 && ex.Code == VoucherSoDefinesCascade.IncompleteCode && blocked != null && blocked.Count == 1);
                ExpectBlockedItem(name + " item", blocked[0], "dispatch", 11, "FH0001", "locked");
                return;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static void ExpectValidateWide(string name, SoDefinesAsk ask, List<SoDownDoc> docs, string field)
        {
            try
            {
                VoucherSoDefinesCascade.Validate(ask, docs);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static SoDefinesAsk AllAsk(string v1, string v2, string e1, string e2, string[] empty)
        {
            SoDefinesAsk ask = VoucherSoDefinesSelfTest.Ask2(v1, v2, e1, e2);
            ask.Empty = empty;
            ask.Cascade = true;
            ask.CascadeMode = VoucherSoDefines.CascadeAllOrNothing;
            return ask;
        }

        static SoDownDoc Planned(SoDefinesAsk ask, SoDownDoc doc, string user)
        {
            VoucherSoDefinesCascade.DecideDown(ask, doc, user);
            return doc;
        }

        static Dictionary<string, object> ModeBody(bool cascade, object mode)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["type"] = "sale_order";
            body["id"] = 7;
            body[VoucherSoDefines.FieldsKey] = VoucherHeadFixSelfTest.Map("cdefine1", "文本A");
            body[VoucherSoDefines.ExpectKey] = VoucherHeadFixSelfTest.Map("cdefine1", "");
            body[VoucherSoDefines.CascadeKey] = cascade;
            body[VoucherSoDefines.CascadeModeKey] = mode;
            return body;
        }

        static Dictionary<string, object> OmitCascade(Dictionary<string, object> body)
        {
            body.Remove(VoucherSoDefines.CascadeKey);
            return body;
        }

        static void BadMode(string name, Dictionary<string, object> body)
        {
            try
            {
                VoucherSoDefines.Parse(body);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == VoucherSoDefines.CascadeModeKey);
                return;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static List<object> ExpectIncomplete(string name, SoDefinesAsk ask, SoDownDoc[] docs)
        {
            try
            {
                VoucherSoDefinesCascade.CheckAllOrNothing(ask, new List<SoDownDoc>(docs));
            }
            catch (BridgeException ex)
            {
                List<object> blocked = ex.Detail == null ? null : ex.Detail["blocked"] as List<object>;
                Expect(name, ex.Status == 409 && ex.Code == VoucherSoDefinesCascade.IncompleteCode && blocked != null);
                return blocked;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static List<object> ExpectMismatch(string name, SoDefinesAsk ask, SoDownDoc[] docs, int wantTotal)
        {
            try
            {
                VoucherSoDefinesCascade.CheckAllOrNothing(ask, new List<SoDownDoc>(docs));
            }
            catch (BridgeException ex)
            {
                List<object> list = ex.Detail == null ? null : ex.Detail["mismatches"] as List<object>;
                bool totalOk = ex.Detail != null && (wantTotal == 0 ? !ex.Detail.ContainsKey("mismatches_total")
                    : (int)ex.Detail["mismatches_total"] == wantTotal);
                Expect(name, ex.Status == 409 && ex.Code == VoucherSoDefinesCascade.MismatchCode && list != null && totalOk);
                return list;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static void ExpectBlockedItem(string name, object raw, string type, int id, string code, string reason)
        {
            Dictionary<string, object> item = (Dictionary<string, object>)raw;
            Expect(name, (string)item["type"] == type && (int)item["id"] == id
                && (string)item["code"] == code && (string)item["reason"] == reason);
        }

        static void ExpectMismatchItem(string name, object raw, string col, string current, string expected)
        {
            Dictionary<string, object> item = (Dictionary<string, object>)raw;
            Expect(name, (string)item["type"] == "dispatch" && (int)item["id"] == 11 && (string)item["code"] == "FH0001"
                && (string)item["column"] == col && object.Equals(item["current"], current)
                && object.Equals(item["expected"], expected));
        }

        static void Down(string name, SoDefinesAsk ask, SoDownDoc doc, string result, string reason)
        {
            VoucherSoDefinesCascade.DecideDown(ask, doc, "张三");
            Expect(name + " (" + doc.Result + "/" + doc.Reason + ")", doc.Result == result && doc.Reason == reason);
        }

        static void BadColumns(string name, SoDefinesAsk ask, List<SoDownDoc> docs, Dictionary<string, SoDefinesColumn> cols,
            string field)
        {
            try
            {
                VoucherSoDefinesCascade.CheckColumns(ask, docs, cols);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400 && ex.Code == "bad_request" && ex.Field == field);
                return;
            }
            throw new InvalidOperationException("so_defines cascade " + name + " not refused");
        }

        static SoDownDoc Doc(string v1, string v2, string locker, params SoDownSource[] sources)
        {
            SoDownDoc doc = new SoDownDoc();
            doc.Kind = VoucherSoDefinesDown.Kinds[0];
            doc.Id = 11;
            doc.Code = "FH0001";
            doc.Values["cdefine1"] = v1;
            doc.Values["cdefine2"] = v2;
            doc.Locker = locker;
            doc.Ts = "200";
            doc.Sources.AddRange(sources);
            return doc;
        }

        static SoDownSource Src(int id, string v1, string v2)
        {
            SoDownSource s = new SoDownSource();
            s.Id = id;
            s.Values["cdefine1"] = v1;
            s.Values["cdefine2"] = v2;
            return s;
        }

        static void Eq(string name, object got, object want)
        {
            Expect(name + " (" + got + " != " + want + ")", object.Equals(got, want));
        }

        static void Expect(string name, bool ok)
        {
            if (!ok)
            {
                throw new InvalidOperationException("so_defines cascade " + name);
            }
        }
    }
}

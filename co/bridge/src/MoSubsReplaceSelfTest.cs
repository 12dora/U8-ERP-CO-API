using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // --selftest 的生产订单修改替换 / 清空替代料部分（MoUpdateSubsReq、SubstituteReq、MoUpdateSubs.Step 的给定目标、
    // MoUpdatePlan 的 SubsChanged、回读核对）。只测纯逻辑，不连库。由 MoSubsSelfTest.Run 调用。
    internal static class MoSubsReplaceSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckParseBad();
            CheckRows();
            CheckDataSet();
            CheckDataSetRefuse();
            CheckPlan();
            CheckFind();
        }

        // 只带 allocations 的行也是修改；defines 按列类型转成写库文本。
        static void CheckParse()
        {
            Dictionary<string, object> defines = new Dictionary<string, object>();
            defines["define22"] = "文本A";
            defines["define26"] = 1.5;
            defines["define36"] = "2026-01-02";
            Dictionary<string, object> sub = SubItem("DEMO-002");
            sub["factor"] = 1.5;
            sub["replace_flag"] = true;
            sub["defines"] = defines;
            MoUpdateAsk ask = MoUpdateReq.Parse(null, new object[] { Line(Alloc(10, "C001", sub)) });
            MoAllocEdit a = ask.Edits[0].Allocs[0];
            Expect("mo subs parse only allocs", ask.HasAllocs && a.SortSeq == 10 && a.InvCode == "C001" && a.Subs.Count == 1);
            BomSub s = a.Subs[0];
            Expect("mo subs parse fields", s.Seq == 1 && s.Factor == 1.5m && s.Replace == 1 && s.EffBeg.Length == 0);
            Expect("mo subs parse defines", s.Defines["22"] == "文本A" && s.Defines["26"] == "1.5"
                && s.Defines["36"] == "2026-01-02 00:00:00.000" && !s.Defines.ContainsKey("23"));
            CheckVariants();
            MoUpdateAsk clear = MoUpdateReq.Parse(null, new object[] { Line(Alloc(10, "C001")) });
            Expect("mo subs parse clear", clear.Edits[0].Allocs[0].Subs.Count == 0);
            Expect("mo subs parse keep", !MoUpdateReq.Parse(null, new object[] { Edit("qty", 2) }).HasAllocs);
            Expect("bom subs no defines", Bad(delegate { SubstituteReq.Parse(new ArrayList { WithDefines() }, "substitutes", false); }));
        }

        // 同一存货不同自由项是两条替代料，读取时带回自由项。
        static void CheckVariants()
        {
            Dictionary<string, object> variant = SubItem("DEMO-002");
            variant["free1"] = "A";
            List<BomSub> two = MoUpdateReq.Parse(null, new object[] { Line(Alloc(10, "C001", SubItem("DEMO-002"), variant)) }).Edits[0].Allocs[0].Subs;
            Dictionary<string, object> shown = MoSubs.Output(MoUpdateSubsReq.Rows(900, two, new List<int> { 1, 2 })[1]);
            Expect("mo subs free", two.Count == 2 && two[1].Free[0] == "A" && (string)shown["free1"] == "A" && !shown.ContainsKey("free2"));
        }

        static void CheckParseBad()
        {
            Dictionary<string, object> dup = Alloc(10, "C001", SubItem("S1"), SubItem("s1"));
            Expect("mo subs dup sub", BadLine(Line(dup)));
            Expect("mo subs dup alloc", BadLine(Line(Alloc(10, "C001"), Alloc(10, "c001"))));
            Expect("mo subs empty allocs", BadLine(Line()));
            Dictionary<string, object> noSubs = Alloc(10, "C001");
            noSubs.Remove("substitutes");
            Expect("mo subs missing subs", BadLine(Line(noSubs)));
            Expect("mo subs range", BadLine(Line(Alloc(10, "C001", With(SubItem("S1"), "eff_begin", "2026-02-01", "eff_end", "2026-01-01")))));
            Expect("mo subs seq", BadLine(Line(Alloc(10, "C001", With(SubItem("S1"), "sequence", 0, null, null)))));
            Expect("mo subs factor", BadLine(Line(Alloc(10, "C001", With(SubItem("S1"), "factor", 0.0000001, null, null)))));
            Expect("mo subs alloc key", BadLine(Line(With(Alloc(10, "C001"), "allocate_id", 7, null, null))));
            Dictionary<string, object> badDefine = WithDefines();
            ((Dictionary<string, object>)badDefine["defines"])["define34"] = "x";
            Expect("mo subs define int", BadLine(Line(Alloc(10, "C001", badDefine))));
            Dictionary<string, object> unknown = WithDefines();
            ((Dictionary<string, object>)unknown["defines"])["define21"] = "x";
            Expect("mo subs define name", BadLine(Line(Alloc(10, "C001", unknown))));
            Expect("mo subs date min", BadLine(Line(Alloc(10, "C001", With(SubItem("S1"), "eff_begin", "1752-12-31", null, null)))));
            Dictionary<string, object> minDay = With(SubItem("S1"), "eff_begin", "1753-01-01", null, null);
            Expect("mo subs date min ok", !BadLine(Line(Alloc(10, "C001", minDay))));
            Dictionary<string, object> oldDefine = WithDefines();
            ((Dictionary<string, object>)oldDefine["defines"])["define36"] = "1700-01-01 00:00:00";
            Expect("mo subs define date min", BadLine(Line(Alloc(10, "C001", oldDefine))));
            object[] many = new object[51];
            for (int i = 0; i < many.Length; i++)
            {
                many[i] = SubItem("S" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            Expect("mo subs max", BadLine(Line(Alloc(10, "C001", many))));
        }

        // 请求行的各列与库里读出的同形：系数 6 位小数、日期 style 121、float 按值比。
        static void CheckRows()
        {
            BomSub sub = new BomSub();
            sub.InvCode = "DEMO-002";
            sub.Factor = 1.5m;
            sub.EffBeg = "2026-01-01";
            sub.Defines = new Dictionary<string, string>();
            sub.Defines["26"] = "1.5";
            List<MoSubRow> rows = MoUpdateSubsReq.Rows(900, new List<BomSub> { sub }, new List<int> { 503 });
            MoSubRow r = rows[0];
            Expect("mo subs rows cells", r.AllocateId == 900 && r.PartId == 503 && r.Cell("Factor") == "1.500000"
                && r.Cell("EffBegDate") == "2026-01-01 00:00:00.000" && r.Cell("EffEndDate") == MoUpdateCols.NullMark
                && r.Cell("ReplaceFlag") == "0" && r.Cell("Define22") == MoUpdateCols.NullMark);
            MoSubRow read = MoSubsSelfTest.Sub(900, 1, 503, "1.500000", MoUpdateCols.NullMark);
            read.InvCode = "DEMO-002";
            read.Cells["EffEndDate"] = MoUpdateCols.NullMark;
            read.Cells["Define26"] = "1.5000000000000000e+000";
            foreach (string col in MoSubs.Names())
            {
                if (!read.Cells.ContainsKey(col))
                {
                    read.Cells[col] = MoUpdateCols.NullMark;
                }
            }
            Expect("mo subs rows same", MoSubs.SameSet(rows, new List<MoSubRow> { read }));
            read.Cells["Define26"] = "1.5000000000000002e+000";
            Expect("mo subs rows float", !MoSubs.SameSet(rows, new List<MoSubRow> { read }));
            Expect("mo subs canon", MoSubs.Canon("2.000000", "n") == "2" && MoSubs.Canon("<null>", "n") == "<null>");
        }

        // 换替代料在数据集上做：留下的在原行上改（主键不变），多余的删、新的增，别的子件不动；NULL 写 DBNull，值按列类型转换。
        static void CheckDataSet()
        {
            DataSet ds = SubsData();
            DataTable t = ds.Tables[MoCompDs.Subs];
            object kept = t.Rows[0]["MoallocateSubId"];
            List<MoSubRow> now = new List<MoSubRow> { Sub(110, 1, 501, "1"), Sub(110, 2, 502, "1") };
            MoSubsDs.Replace(ds, Target(110, "C001", now, Sub(110, 2, 501, "3"), Sub(110, 1, 503, "2.000000")));
            int[] n = MoCompDs.States(t);
            Expect("mo subs ds states", n[0] == 1 && n[1] == 1 && n[2] == 1 && n[3] == 1);
            Expect("mo subs ds kept", kept.Equals(t.Rows[0]["MoallocateSubId"]) && (int)t.Rows[0]["Sequence"] == 2
                && (decimal)t.Rows[0]["Factor"] == 3m);
            CheckMade(t.Rows[3]);
            MoSubsDs.Replace(ds, Target(120, "C002", new List<MoSubRow> { Sub(120, 1, 501, "1") }));
            Expect("mo subs ds clear", MoCompDs.States(t)[3] == 2);
        }

        static void CheckMade(DataRow made)
        {
            Expect("mo subs ds row", (int)made["PartId"] == 503 && (decimal)made["Factor"] == 2m && !(bool)made["ReplaceFlag"]
                && (DateTime)made["EffBegDate"] == new DateTime(2026, 1, 1) && made.IsNull("EffEndDate") && made.IsNull("Define22"));
        }

        // 装载到的与快照不同、要删的替代料被子件引用：409，不改数据集。
        static void CheckDataSetRefuse()
        {
            DataSet ds = SubsData();
            Expect("mo subs ds stale", Refused(ds, Target(110, "C001", new List<MoSubRow> { Sub(110, 1, 501, "1") })));
            List<MoSubRow> now = new List<MoSubRow> { Sub(120, 1, 501, "1") };
            Expect("mo subs ds other comp", Refused(ds, Target(120, "C009", now)));
            ds.Tables[MoCompDs.Allocs].Rows[0]["MoallocateSubId"] = ds.Tables[MoCompDs.Subs].Rows[2]["MoallocateSubId"].ToString().ToUpperInvariant();
            Expect("mo subs ds used", Refused(ds, Target(120, "C002", now)));
            Expect("mo subs ds refuse clean", ds.Tables[MoCompDs.Subs].GetChanges() == null);
            MoSubsDs.Replace(ds, Target(120, "C002", now, Sub(120, 1, 501, "2")));
            Expect("mo subs ds used update", MoCompDs.States(ds.Tables[MoCompDs.Subs])[1] == 1);
        }

        static bool Refused(DataSet ds, MoAllocTarget target)
        {
            try
            {
                MoSubsDs.Replace(ds, target);
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 && ex.Code == "state_mismatch";
            }
            return false;
        }

        static MoSubRow Sub(int allocateId, int seq, int partId, string factor)
        {
            return MoSubsSelfTest.Sub(allocateId, seq, partId, factor, MoUpdateCols.NullMark);
        }

        static MoAllocTarget Target(int allocateId, string inv, List<MoSubRow> now, params MoSubRow[] want)
        {
            MoAllocTarget t = new MoAllocTarget();
            t.Row = new MoAllocRow();
            t.Row.AllocateId = allocateId;
            t.Row.SortSeq = 10;
            t.Row.InvCode = inv;
            t.Row.SubRows = now;
            t.Given = true;
            t.Want = new List<MoSubRow>(want);
            return t;
        }

        // 子件 110 有替代料 501、502，子件 120 有 501。
        static DataSet SubsData()
        {
            DataSet ds = new DataSet();
            DataTable allocs = ds.Tables.Add(MoCompDs.Allocs);
            allocs.Columns.Add("AllocateId", typeof(int));
            allocs.Columns.Add("SortSeq", typeof(int));
            allocs.Columns.Add("InvCode", typeof(string));
            allocs.Columns.Add("MoallocateSubId", typeof(string));
            allocs.Rows.Add(new object[] { 110, 10, "C001" });
            allocs.Rows.Add(new object[] { 120, 10, "C002" });
            DataTable t = ds.Tables.Add(MoCompDs.Subs);
            t.Columns.Add("MoallocateSubId", typeof(string));
            t.Columns.Add("AllocateId", typeof(int));
            t.Columns.Add("Sequence", typeof(int));
            t.Columns.Add("PartId", typeof(int));
            foreach (string col in MoSubs.Names())
            {
                t.Columns.Add(col, col == "Factor" ? typeof(decimal) : col.StartsWith("Eff") ? typeof(DateTime)
                    : col == "ReplaceFlag" ? typeof(bool) : typeof(string));
            }
            DateTime begin = new DateTime(2026, 1, 1);
            t.Rows.Add(new object[] { Guid.NewGuid(), 110, 1, 501, 1m, begin, null, false });
            t.Rows.Add(new object[] { Guid.NewGuid(), 110, 2, 502, 1m, begin, null, false });
            t.Rows.Add(new object[] { Guid.NewGuid(), 120, 1, 501, 1m, begin, null, false });
            ds.AcceptChanges();
            return ds;
        }

        // 只换替代料：行字段没有改动，SubsChanged；给的与现有相同时不算改动；回读核对比替代料内容。
        static void CheckPlan()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            snap.Allocs[0].SubRows = new List<MoSubRow> { MoSubsSelfTest.Sub(110, 1, 501, "1.000000", MoUpdateCols.NullMark) };
            MoUpdateAsk ask = MoUpdateReq.Parse(null, new object[] { Line(Alloc(10, "C001")) });
            ask.Subs[110] = new List<MoSubRow>();
            MoPlan plan = MoUpdatePlan.Build(ask, snap);
            MoAllocTarget t = plan.Allocs[11][0];
            Expect("mo subs plan", !plan.Changed && plan.SubsChanged && t.Given && t.SubsChanged && !plan.Allocs[11][1].Given);
            Expect("mo subs plan pairs", MoUpdateSubs.Pairs(plan).Count == 1 && MoUpdateSubs.Pairs(plan).ContainsKey(110));
            ask.Subs[110] = snap.Allocs[0].SubRows;
            Expect("mo subs plan same", !MoUpdatePlan.Build(ask, snap).SubsChanged);
            ask.Subs[110] = new List<MoSubRow>();
            MoSnap after = MoUpdateSelfTest.Snap();
            after.Allocs[0].SubRows = new List<MoSubRow>();
            Expect("mo subs diff cleared", MoUpdateCheck.Diff(plan, after).Count == 0);
            after.Allocs[0].SubRows = snap.Allocs[0].SubRows;
            Expect("mo subs diff kept old", MoUpdateCheck.Diff(plan, after).Count == 1);
            // 没请求替代料时也比内容：条数相同、内容不同算有变化。
            after.Allocs[0].SubRows = new List<MoSubRow> { MoSubsSelfTest.Sub(110, 1, 503, "1.000000", MoUpdateCols.NullMark) };
            Expect("mo subs diff unasked", MoUpdateCheck.Diff(MoUpdatePlan.Build(new MoUpdateAsk(), snap), after).Count == 1);
            Expect("mo subs comp same", !MoCompCheck.Same(snap, after) && MoCompCheck.Same(snap, snap));
            ApiResult done = MoUpdateCheck.Result(Kinds.Find("production_order"), 1, MoUpdateSelfTest.Snap(), plan);
            Expect("mo subs result", done.Body.ContainsKey("allocations") && (int)done.Body["changed"] == 1);
        }

        static void CheckFind()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            MoAllocEdit a = new MoAllocEdit();
            a.SortSeq = 20;
            a.InvCode = "c002";
            Expect("mo subs find", MoUpdateSubsReq.Find(snap, snap.Lines[0], a).AllocateId == 120);
            a.SortSeq = 30;
            Expect("mo subs find none", Conflict(snap, a));
            a.SortSeq = 20;
            snap.Allocs.Add(snap.Allocs[1]);
            Expect("mo subs find twice", Conflict(snap, a));
        }

        static bool Conflict(MoSnap snap, MoAllocEdit a)
        {
            try
            {
                MoUpdateSubsReq.Find(snap, snap.Lines[0], a);
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409;
            }
            return false;
        }

        static Dictionary<string, object> SubItem(string inv)
        {
            Dictionary<string, object> sub = new Dictionary<string, object>();
            sub["inv_code"] = inv;
            return sub;
        }

        static Dictionary<string, object> WithDefines()
        {
            Dictionary<string, object> sub = SubItem("S1");
            sub["defines"] = new Dictionary<string, object>();
            return sub;
        }

        static Dictionary<string, object> With(Dictionary<string, object> map, string k1, object v1, string k2, object v2)
        {
            map[k1] = v1;
            if (k2 != null)
            {
                map[k2] = v2;
            }
            return map;
        }

        static Dictionary<string, object> Alloc(int seq, string inv, params object[] subs)
        {
            Dictionary<string, object> alloc = new Dictionary<string, object>();
            alloc["sort_seq"] = seq;
            alloc["inv_code"] = inv;
            alloc["substitutes"] = new ArrayList(subs);
            return alloc;
        }

        static Dictionary<string, object> Line(params object[] allocs)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["op"] = "update";
            row["line_id"] = 11;
            row["allocations"] = new ArrayList(allocs);
            return row;
        }

        static Dictionary<string, object> Edit(string key, object value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["op"] = "update";
            row["line_id"] = 11;
            row[key] = value;
            return row;
        }

        static bool BadLine(Dictionary<string, object> line)
        {
            return Bad(delegate { MoUpdateReq.Parse(null, new object[] { line }); });
        }

        static bool Bad(Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                return ex.Status == 400;
            }
            return false;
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

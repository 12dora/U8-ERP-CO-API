using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // --selftest 的生产订单子件增删改部分：请求校验、计划与闸门（原文）、数据集行状态（用本地 DataSet 模拟 U8 装载结果）、
    // 回读核对。不连库、不建 COM、不调 BF。
    internal static class MoCompSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckMix();
            CheckPlan();
            CheckGates();
            CheckDs();
            CheckDiff();
            Expect("mo comp nested", NestedFields.Allowed(Kinds.Find("production_order"), false, "Components", new List<object>()));
            Expect("mo comp names", Array.IndexOf(MoUpdateReq.LineNames(), MoCompReq.Key) >= 0
                && Array.IndexOf(MoCompReq.ItemNames(), "allocate_id") >= 0);
            Expect("mo comp refs sql", MoUpdateRefs.ProbeIdSql(new List<string[]> { new string[] { "T1", "C1" } })
                == "select top 1 x.t from (select 'T1' as t where exists (select 1 from T1 r where r.C1=?)) x");
        }

        static void CheckParse()
        {
            MoUpdateAsk ask = Parse(Comp("add", 0, "inv_code", "C009", "qty", 5));
            MoCompEdit add = ask.Edits[0].Comps[0];
            Expect("mo comp parse add", ask.HasComps && add.Op == "add" && add.InvCode == "C009" && add.Qty == 5m && add.SortSeq == 0);
            MoCompEdit upd = Parse(Comp("update", 110, "qty", 2.5, "remark", "")).Edits[0].Comps[0];
            Expect("mo comp parse update", upd.AllocateId == 110 && upd.HasQty && upd.Remark == "" && upd.Wh == null);
            Expect("mo comp parse delete", Parse(Comp("delete", 120, "inv_code", "C002")).Edits[0].Comps[0].InvCode == "C002");
            Bad("mo comp no qty", Comp("add", 0, "inv_code", "C009"));
            Bad("mo comp half base", Comp("add", 0, "inv_code", "C009", "qty", 1, "base_qty_n", 1));
            Bad("mo comp update empty", Comp("update", 110, "inv_code", "C001"));
            Bad("mo comp update no id", Comp("update", 0, "qty", 1));
            Bad("mo comp delete extra", Comp("delete", 110, "qty", 1));
            Bad("mo comp op", Comp("replace", 110, "qty", 1));
            Bad("mo comp qty zero", Comp("update", 110, "qty", 0));
            Bad("mo comp scrap", Comp("update", 110, "comp_scrap", 100));
            Bad("mo comp wip", Comp("update", 110, "wip_type", 9));
            Bad("mo comp wip collective", Comp("add", 0, "inv_code", "C009", "qty", 1, "wip_type", 5));
            Bad("mo comp dates", Comp("update", 110, "start_dem_date", "2026-10-02", "end_dem_date", "2026-10-01"));
            Bad("mo comp start_date key", Comp("add", 0, "inv_code", "C009", "qty", 1, "start_dem_date", "2026-10-01"));
        }

        static void CheckMix()
        {
            Dictionary<string, object> line = Comp("update", 110, "qty", 1);
            line["qty"] = 3;
            ExpectStatus("mo comp mix line", 400, delegate { MoUpdateReq.Parse(new Dictionary<string, object>(), new object[] { line }); });
            Dictionary<string, object> other = new Dictionary<string, object>();
            other["op"] = "update";
            other["line_id"] = 12;
            other["qty"] = 3;
            ExpectStatus("mo comp mix rows", 400, delegate
            {
                MoUpdateReq.Parse(new Dictionary<string, object>(), new object[] { Comp("update", 110, "qty", 1), other });
            });
            Dictionary<string, object> head = new Dictionary<string, object>();
            head["remark"] = "x";
            ExpectStatus("mo comp mix head", 400, delegate { MoUpdateReq.Parse(head, new object[] { Comp("delete", 110) }); });
            Dictionary<string, object> dup = Comp("delete", 110);
            ((List<object>)dup[MoCompReq.Key]).Add(Item("update", 110, new object[] { "qty", 1 }));
            ExpectStatus("mo comp dup id", 400, delegate { MoUpdateReq.Parse(new Dictionary<string, object>(), new object[] { dup }); });
        }

        static void CheckPlan()
        {
            MoSnap snap = Snap("1");
            MoCompRun run = MoCompPlan.Build(Parse(Comp("add", 0, "inv_code", "C009", "qty", 5)), snap);
            MoCompOp add = run.Ops[0];
            Expect("mo comp plan add", !run.Audited && add.SortSeq == 30 && add.BaseN == 5m && add.BaseD == 1125m);
            Expect("mo comp plan add defaults", add.Wip == 3 && add.StartDem == "2026-09-28" && add.EndDem == "2026-09-28");
            MoCompOp upd = MoCompPlan.Build(Parse(Comp("update", 110, "qty", 260)), snap).Ops[0];
            Expect("mo comp plan aux", upd.Qty == 260m && upd.AuxQty == 10.4m);
            Expect("mo comp plan aux keep", upd.BaseN == 115m && upd.Wh == "01");
            Expect("mo comp plan audited", MoCompPlan.Build(Parse(Comp("delete", 120)), Snap("3")).Audited);
            CheckPlanRefused(snap);
        }

        // 只改仓库时其余保留；计划阶段的拒绝：行号存货撞车 409、小数位 400、子件不存在 404、存货不符 409（CheckPlan 拆出）。
        static void CheckPlanRefused(MoSnap snap)
        {
            MoCompOp plain = MoCompPlan.Build(Parse(Comp("update", 120, "wh_code", "02")), snap).Ops[0];
            Expect("mo comp plan keep", plain.Qty == 1125m && plain.AuxQty == -1m && plain.Wh == "02");
            ExpectStatus("mo comp plan clash", 409, delegate
            {
                MoCompPlan.Build(Parse(Comp("add", 0, "inv_code", "C002", "qty", 1, "sort_seq", 20)), snap);
            });
            ExpectStatus("mo comp plan digits", 400, delegate { MoCompPlan.Build(Parse(Comp("update", 110, "qty", 1.125)), snap); });
            ExpectStatus("mo comp plan missing", 404, delegate { MoCompPlan.Build(Parse(Comp("update", 999, "qty", 1)), snap); });
            ExpectStatus("mo comp plan inv", 409, delegate
            {
                MoCompPlan.Build(Parse(Comp("update", 110, "inv_code", "C002", "qty", 1)), snap);
            });
        }

        static void CheckGates()
        {
            MoSnap issued = Snap("3");
            issued.Allocs[0].IssQty = 200m;
            ExpectText("mo comp gate issued", MoCompPlan.Issued, delegate { MoCompPlan.Build(Parse(Comp("delete", 110)), issued); });
            ExpectStatus("mo comp gate below issued", 409, delegate
            {
                MoCompPlan.Build(Parse(Comp("update", 110, "qty", 10)), issued);
            });
            // 超领的子件只改备注不查已领；供应类型 5 的子件不能改、删。
            Expect("mo comp gate remark over-issued", MoCompPlan.Build(Parse(Comp("update", 110, "remark", "x")), issued).Ops.Count == 1);
            MoSnap wip5 = Snap("1");
            wip5.Allocs[1].Keep["WIPType"] = "5";
            ExpectText("mo comp gate wip5", MoCompPlan.Collective, delegate { MoCompPlan.Build(Parse(Comp("delete", 120)), wip5); });
            MoSnap qm = Snap("1");
            qm.Allocs[1].Keep["QmFlag"] = "1";
            ExpectText("mo comp gate qm", MoCompPlan.QmMarked, delegate { MoCompPlan.Build(Parse(Comp("delete", 120)), qm); });
            ExpectStatus("mo comp gate closed", 409, delegate { MoCompPlan.Build(Parse(Comp("delete", 120)), Snap("4")); });
            MoSnap mixed = Snap("1");
            MoLineRow second = Line(12, "3");
            mixed.Lines.Add(second);
            Dictionary<string, object> a = Comp("delete", 110);
            Dictionary<string, object> b = new Dictionary<string, object>();
            b["op"] = "update";
            b["line_id"] = 12;
            b[MoCompReq.Key] = new List<object> { Item("add", 0, new object[] { "inv_code", "C009", "qty", 1 }) };
            ExpectText("mo comp gate mixed", MoCompPlan.Mixed, delegate
            {
                MoCompPlan.Build(MoUpdateReq.Parse(new Dictionary<string, object>(), new object[] { a, b }), mixed);
            });
        }

        // 本地 DataSet：一项修改、一项删除（带一行替代料）、一项新增；没动的行保持 Unchanged。
        static void CheckDs()
        {
            MoSnap snap = Snap("1");
            snap.Allocs.Add(Alloc(130, 30, "C003", 7m, 1m, 1m));
            Dictionary<string, object> line = Comp("update", 110, "qty", 260);
            List<object> items = (List<object>)line[MoCompReq.Key];
            items.Add(Item("delete", 120, new object[0]));
            items.Add(Item("add", 0, new object[] { "inv_code", "C009", "qty", 5 }));
            MoCompRun run = MoCompPlan.Build(Parse(line), snap);
            run.Ops[2].PartId = 9;
            DataSet ds = Ds(snap);
            MoCompDs.Settle(ds, null);
            MoCompDs.Apply(ds, run, null, delegate { });
            int[] s = MoCompDs.States(ds.Tables[MoCompDs.Allocs]);
            Expect("mo comp ds states", s[0] == 1 && s[1] == 1 && s[2] == 1 && s[3] == 1);
            Expect("mo comp ds subs", MoCompDs.States(ds.Tables[MoCompDs.Subs])[3] == 1);
            DataRow added = ds.Tables[MoCompDs.Allocs].Rows[3];
            Expect("mo comp ds added", (int)added["AllocateId"] < 0 && (int)added["ComponentId"] == 9 && (decimal)added["BaseQtyD"] == 1125m
                && (string)added["OpSeq"] == "0000" && added.IsNull("WhCode"));
            CheckFlags(added);
            Expect("mo comp ds updated", (decimal)ds.Tables[MoCompDs.Allocs].Rows[0]["Qty"] == 260m
                && (decimal)ds.Tables[MoCompDs.Allocs].Rows[0]["AuxQty"] == 10.4m);
            ExpectStatus("mo comp ds extra change", 500, delegate
            {
                ds.Tables[MoCompDs.Allocs].Rows[2]["Remark"] = "x";
                MoCompDs.Expect(ds, run, 1);
            });
        }

        // 新增行的标志列按数据集列名填了缺省 false。
        static void CheckFlags(DataRow added)
        {
            Expect("mo comp ds flags", !(bool)added["IsByproduct"] && !(bool)added["IsQc"] && !(bool)added["CostWIPRelFlag"]);
        }

        static void CheckDiff()
        {
            MoSnap before = Snap("1");
            Dictionary<string, object> line = Comp("update", 110, "qty", 260);
            ((List<object>)line[MoCompReq.Key]).Add(Item("add", 0, new object[] { "inv_code", "C009", "qty", 5 }));
            MoCompRun run = MoCompPlan.Build(Parse(line), before);
            MoSnap after = Snap("1");
            after.Allocs[0].Qty = 260m;
            after.Allocs[0].AuxQty = "10.4";
            MoAllocRow fresh = Alloc(555, 30, "C009", 5m, 5m, 1125m);
            fresh.Wh = "";
            fresh.Keep["WIPType"] = "3";
            fresh.Keep["StartDemDate"] = "2026-09-28 00:00:00.000";
            fresh.Keep["EndDemDate"] = "2026-09-28 00:00:00.000";
            after.Allocs.Add(fresh);
            Expect("mo comp diff ok", MoCompCheck.Diff(run, before, after).Count == 0 && run.Ops[1].NewId == 555);
            run.Ops[1].NewId = 0;
            fresh.Wh = "09";
            Expect("mo comp diff add wh", MoCompCheck.Diff(run, before, after).Count == 1);
            fresh.Wh = "";
            run.Ops[1].NewId = 0;
            after.Allocs[1].Remark = "x";
            after.Allocs[1].Keep["Remark"] = "x";
            Expect("mo comp diff untouched", MoCompCheck.Diff(run, before, after).Count == 1);
            run.Ops[1].NewId = 0;
            after.Allocs.Remove(fresh);
            Expect("mo comp diff missing add", MoCompCheck.Diff(run, before, after).Count == 2);
            Expect("mo comp same", MoCompCheck.Same(Snap("1"), Snap("1")) && !MoCompCheck.Same(before, after));
        }

        static DataSet Ds(MoSnap snap)
        {
            DataSet ds = new DataSet();
            ds.Tables.Add(MoCompDs.Order).Columns.Add("MoId", typeof(int));
            ds.Tables.Add(MoCompDs.Lines).Columns.Add("MoDId", typeof(int));
            DataTable a = ds.Tables.Add(MoCompDs.Allocs);
            string[] ints = new string[] { "AllocateId", "MoDId", "SortSeq", "ComponentId", "OpComponentId" };
            for (int i = 0; i < ints.Length; i++)
            {
                a.Columns.Add(ints[i], typeof(int));
            }
            string[] decs = new string[] { "Qty", "AuxQty", "BaseQtyN", "BaseQtyD", "CompScrap", "IssQty", "ParentScrap" };
            for (int i = 0; i < decs.Length; i++)
            {
                a.Columns.Add(decs[i], typeof(decimal));
            }
            a.Columns.Add("InvCode", typeof(string));
            a.Columns.Add("WhCode", typeof(string));
            a.Columns.Add("Remark", typeof(string));
            a.Columns.Add("OpSeq", typeof(string));
            a.Columns.Add("WIPType", typeof(byte));
            a.Columns.Add("FVFlag", typeof(byte));
            a.Columns.Add("QmFlag", typeof(bool));
            // 数据集里的标志列名（MoCompRow.Defaults）：产出品、质检、成本在制关联。
            a.Columns.Add("IsByproduct", typeof(bool));
            a.Columns.Add("IsQc", typeof(bool));
            a.Columns.Add("CostWIPRelFlag", typeof(bool));
            a.Columns.Add("StartDemDate", typeof(DateTime));
            a.Columns.Add("EndDemDate", typeof(DateTime));
            for (int i = 0; i < snap.Allocs.Count; i++)
            {
                MoAllocRow r = snap.Allocs[i];
                a.Rows.Add(new object[] { r.AllocateId, r.MoDId, r.SortSeq, 1, 0, r.Qty, DBNull.Value, r.BaseN, r.BaseD, 0m, 0m, 0m,
                    r.InvCode, r.Wh, "", "0000", (byte)3, (byte)1, false, false, false, false, DBNull.Value, DBNull.Value });
            }
            DataTable subs = ds.Tables.Add(MoCompDs.Subs);
            subs.Columns.Add("AllocateId", typeof(int));
            subs.Rows.Add(new object[] { 120 });
            ds.AcceptChanges();
            return ds;
        }

        static MoSnap Snap(string status)
        {
            MoSnap snap = new MoSnap();
            snap.Code = "MO-T1";
            snap.QtyDigits = 2;
            snap.AuxDigits = 4;
            snap.Lines.Add(Line(11, status));
            MoAllocRow aux = Alloc(110, 10, "C001", 129.38m, 115m, 1000m);
            aux.AuxUnit = "0202";
            aux.ChangeRate = 25m;
            snap.Allocs.Add(aux);
            snap.Allocs.Add(Alloc(120, 20, "C002", 1125m, 1m, 1m));
            return snap;
        }

        static MoLineRow Line(int id, string status)
        {
            MoLineRow line = new MoLineRow();
            line.MoDId = id;
            line.SortSeq = 1;
            line.InvCode = "P001";
            line.Qty = 1125m;
            line.Status = status;
            line.Wf = "0";
            line.Cf = "0";
            line.Remark = "";
            line.Start = "2026-09-28";
            line.Due = "2026-09-30";
            line.Row = new Dictionary<string, object>();
            return line;
        }

        static MoAllocRow Alloc(int id, int seq, string inv, decimal qty, decimal n, decimal d)
        {
            MoAllocRow a = new MoAllocRow();
            a.AllocateId = id;
            a.MoDId = 11;
            a.SortSeq = seq;
            a.InvCode = inv;
            a.Qty = qty;
            a.BaseN = n;
            a.BaseD = d;
            a.Wh = "01";
            return a;
        }

        static MoUpdateAsk Parse(Dictionary<string, object> line)
        {
            return MoUpdateReq.Parse(new Dictionary<string, object>(), new object[] { line });
        }

        // 一行（line_id 11）带一项子件改动；kv 是字段名、值交替。
        static Dictionary<string, object> Comp(string op, int allocateId, params object[] kv)
        {
            Dictionary<string, object> line = new Dictionary<string, object>();
            line["op"] = "update";
            line["line_id"] = 11;
            line[MoCompReq.Key] = new List<object> { Item(op, allocateId, kv) };
            return line;
        }

        static Dictionary<string, object> Item(string op, int allocateId, object[] kv)
        {
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["op"] = op;
            if (allocateId > 0)
            {
                item["allocate_id"] = allocateId;
            }
            for (int i = 0; i + 1 < kv.Length; i += 2)
            {
                item[(string)kv[i]] = kv[i + 1];
            }
            return item;
        }

        static void Bad(string name, Dictionary<string, object> line)
        {
            ExpectStatus(name, 400, delegate { Parse(line); });
        }

        static void ExpectStatus(string name, int status, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name + " " + ex.Status, ex.Status == status);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void ExpectText(string name, string text, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 409 && ex.Message.IndexOf(text, StringComparison.Ordinal) >= 0);
                return;
            }
            throw new InvalidOperationException(name);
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

using System;
using System.Collections.Generic;
using System.Data;

namespace U8Co
{
    // --selftest：生产订单新增的计划字段，修改时的表头 / 行自定义项，子件的批号、自由项、辅计量。只测纯逻辑。
    internal static class MoFieldsSelfTest
    {
        public static void Run()
        {
            CheckCreate();
            CheckDefines();
            CheckHeadScope();
            CheckLines();
            CheckLineGates();
            CheckCompParse();
            CheckAux();
            CheckCompDs();
        }

        static void CheckCreate()
        {
            Dictionary<string, object> row = Map("inv_code", "P001", "qty", 10, "start_date", "2026-01-15", "due_date", "2026-01-20",
                "dept_code", "D901", "mrp_qty", 12.5m, "lead_time", 0, "wip_type", 5, "factory_code", "F1");
            MoCells cells = MoCreateReq.Parse(null, new object[] { row }).Lines[0].Cells;
            True("mo plan cells", (decimal)cells.Get("mrp_qty") == 12.5m && 0.Equals(cells.Get("lead_time"))
                && 5.Equals(cells.Get("wip_type")) && cells.Text("factory_code") == "F1");
            row["wip_type"] = 4;
            Bad("mo line wip 4", "lines.0.wip_type", delegate { MoCreateReq.Parse(null, new object[] { row }); });
        }

        static MoPlan Plan(MoSnap snap, Dictionary<string, object> head, params object[] lines)
        {
            return MoUpdatePlan.Build(MoUpdateReq.Parse(head, lines), snap);
        }

        static void CheckDefines()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            snap.HeadDefines["define4"] = "2026-01-15 00:00:00.000";
            snap.HeadDefines["define7"] = "1.5000000000000000e+000";
            True("mo head same", !Plan(snap, Map("define4", "2026-01-15", "define7", 1.5)).Changed);
            MoPlan plan = Plan(snap, Map("define4", "", "define5", 3, "define7", 2));
            True("mo head changed", plan.Changed && plan.HeadChanges.Count == 3 && !plan.Lines[0].Touched && plan.HeadDefines["define4"] == "");
            True("mo head diff", MoUpdateCheck.Diff(plan, snap).Count == 3);
            True("mo head typed", 3.Equals(plan.HeadChanges[1].Typed("3")) && 2d.Equals(plan.HeadChanges[2].Typed("2"))
                && new DateTime(2026, 1, 15).Equals(plan.HeadChanges[0].Typed("2026-01-15 00:00:00.000")));
            int id = snap.Lines[0].MoDId;
            MoPlan line = Plan(snap, null, Map("op", "update", "line_id", id, "define26", 1.5, "define34", 2, "define36", "2026-01-15"));
            True("mo line typed defines", line.Lines[0].Touched && line.Lines[0].DefineChanges.Count == 3);
            Bad("mo line define int", "lines.0.define34", delegate { Plan(snap, null, Map("op", "update", "line_id", id, "define34", "x")); });
        }

        // 只改表头自定义项：未审核的行优先，其次已审核；都没有时取全部，由闸门拒绝。
        static void CheckHeadScope()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            snap.Lines.ForEach(delegate(MoLineRow l) { l.Status = "3"; });
            True("mo head audited", MoUpdatePlan.Gate(Plan(snap, Map("define1", "a"))));
            snap.Lines[0].Status = "4";
            snap.Lines.Add(MoUpdateSelfTest.Snap().Lines[0]);
            snap.Lines[snap.Lines.Count - 1].MoDId = 999;
            True("mo head open first", !MoUpdatePlan.Gate(Plan(snap, Map("define1", "a"))));
            snap.Lines.ForEach(delegate(MoLineRow l) { l.Status = "4"; });
            Bad("mo head closed", null, delegate { MoUpdatePlan.Gate(Plan(snap, Map("define1", "a"))); });
        }

        static Dictionary<string, object> Added()
        {
            return Map("op", "add", "inv_code", "P001", "qty", 10, "start_date", "2026-01-15", "due_date", "2026-01-20", "dept_code", "D901");
        }

        // 增删行：行号接在最大行号后；已审核的行不删；不能删光；已审核的订单不能加行。
        static void CheckLines()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            MoLineRow first = snap.Lines[0];
            Dictionary<string, object> drop = Map("op", "delete", "line_id", first.MoDId);
            MoPlan plan = Plan(snap, Map("remark", "备注"), Added(), drop);
            True("mo lines plan", plan.Changed && plan.Added.Count == 1 && plan.Added[0].Seq == first.SortSeq + 1
                && plan.Added[0].Remark == "备注" && plan.Lines[0].Deleted && !MoUpdatePlan.Gate(plan));
            True("mo lines diff", MoUpdateCheck.Diff(plan, snap).Count == 3);
            MoSnap after = MoUpdateSelfTest.Snap();
            MoLineRow row = after.Lines[0];
            row.MoDId = 999;
            row.SortSeq = first.SortSeq + 1;
            row.Row = Map("SortSeq", BomReq.Num(row.SortSeq), "MoClass", "1", "InvCode", "P001", "MDeptCode", "D901", "MotypeCode", "",
                "WhCode", "", "Qty", "10.000000", "Remark", "备注", "StartDate", "2026-01-15", "DueDate", "2026-01-20");
            after.HeadDefines = snap.HeadDefines;
            True("mo lines same", MoUpdateCheck.Diff(plan, after).Count == 0);
            Bad("mo lines all gone", null, delegate { Plan(snap, null, drop); });
            Dictionary<string, object> comps = Added();
            comps["components"] = new object[] { Map("inv_code", "C1", "qty", 1) };
            Bad("mo lines comps", "lines.0.components", delegate { Plan(snap, null, comps); });
            first.Status = "3";
            Bad("mo lines audited add", null, delegate { Plan(snap, null, Added()); });
            Bad("mo lines audited delete", null, delegate { Plan(snap, null, Added(), drop); });
        }

        // 只新增行也要过集合、审批流闸门，与点到哪些行无关；其他行已审核、已关闭不影响；合计行数有上限。
        static void CheckLineGates()
        {
            MoSnap snap = MoUpdateSelfTest.Snap();
            foreach (string status in new string[] { "3", "4" })
            {
                MoLineRow other = MoUpdateSelfTest.Snap().Lines[0];
                other.MoDId = 900 + int.Parse(status);
                other.Status = status;
                snap.Lines.Add(other);
            }
            True("mo lines add mixed", !MoUpdatePlan.Gate(Plan(snap, null, Added())));
            snap.Lines[1].Wf = "1";
            Bad("mo lines add flow", null, delegate { MoUpdatePlan.Gate(Plan(snap, null, Added())); });
            snap.Lines[1].Wf = "0";
            snap.Lines[0].Cf = "1";
            Bad("mo lines add collective", null, delegate { MoUpdatePlan.Gate(Plan(snap, null, Added())); });
            snap.Lines[0].Cf = "0";
            for (int i = snap.Lines.Count; i < LineCap.Max; i++)
            {
                MoLineRow more = MoUpdateSelfTest.Snap().Lines[0];
                more.MoDId = 10000 + i;
                snap.Lines.Add(more);
            }
            Bad("mo lines cap", "lines", delegate { Plan(snap, null, Added()); });
            Dictionary<string, object> drop = Map("op", "delete", "line_id", snap.Lines[0].MoDId);
            True("mo lines cap swap", Plan(snap, null, Added(), drop).Added.Count == 1);
            MoAllocRow comp = new MoAllocRow();
            MoCompPlan.DeleteGate(comp);
            comp.Keep["WIPType"] = "5";
            Bad("mo lines supply 5", null, delegate { MoCompPlan.DeleteGate(comp); });
            True("mo lines meta", Array.IndexOf(MoUpdateReq.MetaLineNames(), "bom_ident") >= 0
                && Array.IndexOf(MoUpdateReq.MetaLineNames(), "allocations") >= 0 && Array.IndexOf(MoUpdateReq.LineNames(), "bom_ident") < 0);
        }

        static MoCompEdit Item(params object[] kv)
        {
            return MoCompReq.Parse(new List<object> { Map(kv) })[0];
        }

        static void CheckCompParse()
        {
            MoCompEdit e = Item("op", "update", "allocate_id", 1, "lot_no", "", "free1", "A");
            True("mo comp cells", e.Cells.Has("lot_no") && e.Cells.Text("lot_no") == "" && e.Cells.Text("free1") == "A");
            True("mo comp add empty", !Item("op", "add", "inv_code", "C1", "qty", 1, "lot_no", "").Cells.Has("lot_no"));
            Bad("mo comp add aux", "components.0.aux_qty", delegate { Item("op", "add", "inv_code", "C1", "qty", 1, "aux_qty", 1); });
            Bad("mo comp clear aux", "components.0.aux_qty", delegate { Item("op", "update", "allocate_id", 1, "aux_unit_code", "", "aux_qty", 1); });
            Bad("mo comp clear rate", "components.0.change_rate", delegate { Item("op", "update", "allocate_id", 1, "change_rate", ""); });
        }

        static MoCompOp Op(params object[] kv)
        {
            MoAllocRow a = new MoAllocRow();
            a.AllocateId = 1;
            a.InvCode = "C1";
            a.Qty = 10m;
            a.BaseN = 1m;
            a.BaseD = 1m;
            a.AuxUnit = "02";
            a.ChangeRate = 4m;
            a.Keep["Free1"] = "A";
            List<object> all = new List<object>(new object[] { "op", "update", "allocate_id", 1 });
            all.AddRange(kv);
            MoCompEdit e = Item(all.ToArray());
            MoCompOp op = MoCompOp.From(e, new MoLineRow(), a);
            op.Qty = e.HasQty ? e.Qty : a.Qty;
            op.BaseN = 1m;
            MoCompExtra.Plan(op);
            return op;
        }

        static MoCompOp Aux(bool floating, decimal rate, params object[] kv)
        {
            MoCompOp op = Op(kv);
            MoSnap snap = new MoSnap();
            snap.QtyDigits = 2;
            snap.AuxDigits = 2;
            MoCompExtra.Aux(op, "02", floating, rate, snap);
            return op;
        }

        static void CheckAux()
        {
            MoCompOp op = Aux(false, 5m, "aux_qty", 3);
            True("mo aux to qty", op.Qty == 15m && op.QtySet && op.Rate == 5m && op.AuxBaseN == 0.2m);
            op = Aux(true, 0m, "aux_qty", 3);
            True("mo aux keeps rate", op.Rate == 4m && op.Qty == 12m);
            op = Aux(true, 0m, "aux_qty", 4, "qty", 10);
            True("mo aux derives rate", op.Rate == 2.5m && op.Qty == 10m && op.AuxQty == 4m);
            op = Aux(true, 0m, "change_rate", 3);
            True("mo aux from rate", op.AuxQty == 3.33m && op.Qty == 10m && !op.QtySet);
            Bad("mo aux fixed", "change_rate", delegate { Aux(false, 5m, "change_rate", 4); });
            Bad("mo aux qty zero", "aux_qty", delegate { Aux(true, 0m, "aux_qty", 0.01, "change_rate", 0.01); });
            Bad("mo aux qty max", "aux_qty", delegate { Aux(true, 0m, "aux_qty", 1000000000000m, "change_rate", 2); });
            Bad("mo aux mismatch", "aux_qty", delegate { Aux(false, 5m, "aux_qty", 3, "qty", 10); });
        }

        static void CheckCompDs()
        {
            MoCompOp op = Op("free1", "B", "lot_no", "L1");
            True("mo free changed", op.FreeChanged && !Op("free1", "A").FreeChanged);
            DataTable t = new DataTable();
            foreach (string name in new string[] { "LotNo", "Free1", "AuxUnitCode" })
            {
                t.Columns.Add(name, typeof(string));
            }
            foreach (string name in new string[] { "ChangeRate", "AuxBaseQtyN", "AuxQty" })
            {
                t.Columns.Add(name, typeof(decimal));
            }
            DataRow row = t.Rows.Add("", "A", "02", 4m, 1m, 2m);
            MoCompExtra.Write(row, op);
            True("mo comp write", (string)row["LotNo"] == "L1" && (string)row["Free1"] == "B" && (decimal)row["AuxQty"] == 2m);
            op.AuxSet = true;
            MoCompExtra.Write(row, op);
            True("mo aux cleared", row.IsNull("AuxUnitCode") && row.IsNull("ChangeRate") && row.IsNull("AuxQty"));
            op.PartId = 7;
            MoAllocRow after = new MoAllocRow();
            after.Keep["LotNo"] = "L1";
            after.Keep["Free1"] = "B";
            after.Keep["ComponentId"] = "7";
            True("mo extra same", MoCompExtra.Diff(op, after).Count == 0);
            after.Keep["ComponentId"] = "8";
            after.Keep["LotNo"] = "";
            True("mo extra diff", MoCompExtra.Diff(op, after).Count == 2);
        }

        static Dictionary<string, object> Map(params object[] kv)
        {
            Dictionary<string, object> map = new Dictionary<string, object>();
            for (int i = 0; i < kv.Length; i += 2)
            {
                map[(string)kv[i]] = kv[i + 1];
            }
            return map;
        }

        static void Bad(string name, string field, Action act)
        {
            try
            {
                act();
            }
            catch (BridgeException ex)
            {
                True(name + " field " + ex.Field, field == null || ex.Field == field);
                return;
            }
            throw new Exception(name);
        }

        static void True(string name, bool ok)
        {
            if (!ok)
            {
                throw new Exception(name);
            }
        }
    }
}

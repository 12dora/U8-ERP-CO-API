using System;
using System.Collections.Generic;

namespace U8Co
{
    // --selftest 的生产订单修改部分：只测纯逻辑（请求校验、子件按新数量重算、回读核对），不连库、不建 COM。
    internal static class MoUpdateSelfTest
    {
        public static void Run()
        {
            CheckParse();
            CheckTargets();
            CheckGate();
            CheckRefuse();
            CheckDiff();
            CheckDiffAllocs();
            CheckDiffKept();
            MoSubsSelfTest.Run();
        }

        static void CheckParse()
        {
            MoUpdateAsk ask = MoUpdateReq.Parse(Head("说明"), new object[] { Edit(7, "qty", 2) });
            Expect("mo upd parse", ask.HeadRemark == "说明" && ask.Edits.Count == 1 && ask.Edits[0].HasQty && ask.Edits[0].Qty == 2m);
            ExpectBad("mo upd add", Head(null), new object[] { Row("add", 0, "qty", 1) });
            Expect("mo upd delete", MoUpdateReq.Parse(Head(null), new object[] { Row("delete", 7, null, null) }).Edits[0].Deleted);
            ExpectBad("mo upd delete fields", Head(null), new object[] { Row("delete", 7, "qty", 1) });
            ExpectBad("mo upd dup", Head(null), new object[] { Edit(7, "qty", 1), Edit(7, "remark", "x") });
            MoEdit clear = MoUpdateReq.Parse(Head(null), new object[] { Edit(7, "remark", "") }).Edits[0];
            Expect("mo upd clear remark", clear.Remark == "" && clear.Wh == null && clear.Start == null);
            ExpectBad("mo upd unknown", Head(null), new object[] { Edit(7, "bom_id", 1) });
            ExpectBad("mo upd nothing", Head(null), new object[0]);
        }

        static MoPlan Plan(MoSnap snap, string key, object value)
        {
            return MoUpdatePlan.Build(MoUpdateReq.Parse(Head(null), new object[] { Edit(11, key, value) }), snap);
        }

        // 目标只叠请求给的字段；值没变不算改动；清空也是改动。
        static void CheckTargets()
        {
            MoSnap snap = Snap();
            MoTarget qty = Plan(snap, "qty", 2250).Lines[0];
            Expect("mo upd qty", qty.Named && qty.Touched && qty.QtyChanged && qty.Qty == 2250m && qty.Start == "2026-09-28");
            MoPlan same = Plan(snap, "qty", 1125);
            Expect("mo upd same", !same.Changed && same.Lines[0].Named && !same.Lines[0].Touched);
            Expect("mo upd start", Plan(snap, "start_date", "2026-09-29").Lines[0].Start == "2026-09-29");
            Expect("mo upd wh", Plan(snap, "wh_code", "02").Changed && !Plan(snap, "wh_code", "01").Changed);
            Expect("mo upd wh clear", Plan(snap, "wh_code", "").Lines[0].Wh == "");
            Expect("mo upd dept", Plan(snap, "dept_code", "D902").Changed);
            Expect("mo upd type", Plan(snap, "mo_type", "02").Changed);
            MoPlan head = MoUpdatePlan.Build(MoUpdateReq.Parse(Head("改"), new object[0]), snap);
            Expect("mo upd head remark", head.Lines[0].Named && head.Lines[0].Remark == "改");
        }

        // 已审核的走已审核保存；已关闭、集合、审批流控制的不改；没点到的行不过闸门。
        static void CheckGate()
        {
            MoSnap snap = Snap();
            Expect("mo upd gate open", !MoUpdatePlan.Gate(Plan(snap, "qty", 2)));
            snap.Lines[0].Status = "3";
            Expect("mo upd gate audited", MoUpdatePlan.Gate(Plan(snap, "qty", 2)));
            snap.Lines[0].Status = "4";
            Expect("mo upd gate closed", Conflict(Plan(snap, "qty", 2), "state_mismatch"));
            Expect("mo upd gate unnamed", !MoUpdatePlan.Gate(MoUpdatePlan.Build(new MoUpdateAsk(), snap)));
            snap.Lines[0].Status = "3";
            snap.Lines[0].Wf = "1";
            Expect("mo upd gate flow", Conflict(Plan(snap, "qty", 2), "workflow_enabled"));
            snap.Lines[0].Wf = "0";
            MoLineRow second = Snap().Lines[0];
            second.MoDId = 12;
            second.SortSeq = 2;
            snap.Lines.Add(second);
            MoPlan both = MoUpdatePlan.Build(MoUpdateReq.Parse(Head("改"), new object[0]), snap);
            Expect("mo upd gate mixed", Conflict(both, "state_mismatch"));
        }

        static bool Conflict(MoPlan plan, string code)
        {
            try
            {
                MoUpdatePlan.Gate(plan);
            }
            catch (BridgeException ex)
            {
                return ex.Status == 409 && ex.Code == code;
            }
            return false;
        }

        static void CheckRefuse()
        {
            MoSnap snap = Snap();
            ExpectPlanBad("mo upd inv", snap, Edit(11, "inv_code", "OTHER"));
            ExpectPlanBad("mo upd due", snap, Edit(11, "due_date", "2026-09-01"));
            ExpectPlanBad("mo upd line", snap, Edit(99, "qty", 1));
            ExpectPlanBad("mo upd digits", snap, Edit(11, "qty", 1.125));
        }

        static void CheckDiff()
        {
            MoSnap snap = Snap();
            MoPlan plan = MoUpdatePlan.Build(MoUpdateReq.Parse(Head(null), new object[] { Edit(11, "remark", "改") }), snap);
            MoSnap after = Snap();
            after.Lines[0].Remark = "改";
            Expect("mo upd diff ok", MoUpdateCheck.Diff(plan, after).Count == 0);
            after.Allocs.RemoveAt(1);
            Expect("mo upd diff lost", MoUpdateCheck.Diff(plan, after).Count == 1);
            MoSnap wiped = Snap();
            wiped.Lines[0].Remark = "改";
            wiped.Allocs.Clear();
            Expect("mo upd diff wiped", MoUpdateCheck.Diff(plan, wiped).Count == 1);
        }

        // 子件按 AllocateId 认：换了主键算丢失；改了数量的行子件数量以 U8 为准，没改的必须不变；改了日期的行不比需求日期。
        static void CheckDiffAllocs()
        {
            MoSnap after = Snap();
            after.Allocs[1].AllocateId = 999;
            Expect("mo upd diff new id", MoUpdateCheck.Diff(Plan(Snap(), "qty", 1125), after).Count == 1);
            after = Snap();
            after.Lines[0].Qty = 2250m;
            after.Allocs[0].Qty = 258.76m;
            Expect("mo upd diff scaled", MoUpdateCheck.Diff(Plan(Snap(), "qty", 2250), after).Count == 0);
            after.Lines[0].Qty = 1125m;
            Expect("mo upd diff unasked", MoUpdateCheck.Diff(Plan(Snap(), "qty", 1125), after).Count == 1);
            after = Snap();
            after.Lines[0].Due = "2026-10-05";
            after.Allocs[1].Keep["StartDemDate"] = "2026-10-05 00:00:00.000";
            Expect("mo upd diff dates", MoUpdateCheck.Diff(Plan(Snap(), "due_date", "2026-10-05"), after).Count == 0);
            after.Allocs[1].Keep["WhCode"] = "1";
            Expect("mo upd diff cols", MoUpdateCheck.Diff(Plan(Snap(), "due_date", "2026-10-05"), after).Count == 1);
        }

        // 状态、已领数量不变；行数量变了时固定用量子件的数量也不变；数值列按值比，编码按原文比。
        static void CheckDiffKept()
        {
            MoPlan plan = Plan(Snap(), "remark", "改");
            MoSnap after = Snap();
            after.Lines[0].Remark = "改";
            after.Lines[0].Status = "2";
            Expect("mo upd diff status", MoUpdateCheck.Diff(plan, after).Count == 1);
            after.Lines[0].Status = "1";
            after.Allocs[0].IssQty = 1m;
            Expect("mo upd diff issued", MoUpdateCheck.Diff(plan, after).Count == 1);
            MoSnap before = Snap();
            before.Allocs[0].FVFlag = "0";
            after = Snap();
            after.Lines[0].Qty = 2250m;
            after.Allocs[0].Qty += 1m;
            Expect("mo upd diff fixed", MoUpdateCheck.Diff(Plan(before, "qty", 2250), after).Count == 1);
            Dictionary<string, string> a = new Dictionary<string, string> { { "WhCode", "01" }, { "BaseQtyN", "1.000000" } };
            Dictionary<string, string> b = new Dictionary<string, string> { { "WhCode", "1" }, { "BaseQtyN", "1" } };
            Expect("mo upd cols typed", string.Join(",", MoUpdateCols.Changed(a, b, true).ToArray()) == "WhCode");
        }

        internal static MoSnap Snap()
        {
            MoSnap snap = new MoSnap();
            snap.Code = "MO-T1";
            snap.QtyDigits = 2;
            snap.AuxDigits = 4;
            MoLineRow line = new MoLineRow();
            line.MoDId = 11;
            line.SortSeq = 1;
            line.InvCode = "P001";
            line.Qty = 1125m;
            line.MrpQty = 1125m;
            line.MoClass = "1";
            line.AuxUnit = "02";
            line.ChangeRate = 25m;
            line.Status = "1";
            line.Cf = "0";
            line.Wf = "0";
            line.MoType = "01";
            line.Dept = "D901";
            line.Wh = "01";
            line.Remark = "";
            line.Start = "2026-09-28";
            line.Due = "2026-09-30";
            line.Row = new Dictionary<string, object>();
            snap.Lines.Add(line);
            MoAllocRow aux = Alloc(10, "C001", 129.38m, 115m, 1000m);
            aux.AuxUnit = "0202";
            aux.ChangeRate = 25m;
            aux.AuxBaseN = 4.6m;
            snap.Allocs.Add(aux);
            snap.Allocs.Add(Alloc(20, "C002", 1125m, 1m, 1m));
            return snap;
        }

        static MoAllocRow Alloc(int seq, string inv, decimal qty, decimal n, decimal d)
        {
            MoAllocRow a = new MoAllocRow();
            a.AllocateId = 100 + seq;
            a.MoDId = 11;
            a.SortSeq = seq;
            a.InvCode = inv;
            a.Qty = qty;
            a.BaseN = n;
            a.BaseD = d;
            a.Wh = "01";
            a.AuxUnit = "";
            a.Remark = "";
            a.ProductType = "1";
            return a;
        }

        static Dictionary<string, object> Head(string remark)
        {
            Dictionary<string, object> head = new Dictionary<string, object>();
            if (remark != null)
            {
                head["remark"] = remark;
            }
            return head;
        }

        static Dictionary<string, object> Edit(int lineId, string key, object value)
        {
            return Row("update", lineId, key, value);
        }

        static Dictionary<string, object> Row(string op, int lineId, string key, object value)
        {
            Dictionary<string, object> row = new Dictionary<string, object>();
            row["op"] = op;
            if (lineId > 0)
            {
                row["line_id"] = lineId;
            }
            if (key != null)
            {
                row[key] = value;
            }
            return row;
        }

        static void ExpectBad(string name, Dictionary<string, object> head, object[] lines)
        {
            try
            {
                MoUpdateReq.Parse(head, lines);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
                return;
            }
            throw new InvalidOperationException(name);
        }

        static void ExpectPlanBad(string name, MoSnap snap, Dictionary<string, object> edit)
        {
            try
            {
                MoUpdatePlan.Build(MoUpdateReq.Parse(Head(null), new object[] { edit }), snap);
            }
            catch (BridgeException ex)
            {
                Expect(name, ex.Status == 400);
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

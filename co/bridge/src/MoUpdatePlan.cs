using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 生产订单修改的目标：快照上叠调用方的改动，得到每行改后的值和每个子件的目标替代料。
    // 子件数量、需求日期和行件数不在这里算，由 U8 重算（MoOrderBe、MoOrderU8）。
    internal static class MoUpdatePlan
    {
        public static MoPlan Build(MoUpdateAsk ask, MoSnap snap)
        {
            MoPlan plan = new MoPlan();
            Dictionary<int, MoEdit> edits = Index(ask, snap);
            List<MoLineRow> named = Named(ask, snap);
            plan.HeadDefines = Over(snap.HeadDefines, ask.HeadDefines);
            plan.HeadChanges = MoCreateFields.Changed(MoCreateFields.Head, snap.HeadDefines, plan.HeadDefines);
            plan.Changed = plan.HeadChanges.Count > 0;
            for (int i = 0; i < snap.Lines.Count; i++)
            {
                MoLineRow row = snap.Lines[i];
                MoEdit edit;
                edits.TryGetValue(row.MoDId, out edit);
                MoTarget target = Target(row, edit, ask.HeadRemark, snap.QtyDigits);
                target.Named = named.Contains(row);
                plan.Lines.Add(target);
                plan.Allocs[row.MoDId] = AllocTargets(snap.AllocsOf(row.MoDId), ask.Subs);
                plan.Changed = plan.Changed || target.Touched;
                plan.SubsChanged = plan.SubsChanged || SubsChanged(plan.Allocs[row.MoDId]);
            }
            MoUpdateLines.Plan(plan, ask);
            return plan;
        }

        // 请求点到的行过闸门（MoUpdateSql.LineGate），新增行时全部行过 OrderGate；返回是否已审核；未审核和已审核在 U8 里是两套装载 / 保存，不能一起改。
        public static bool Gate(MoPlan plan)
        {
            // 新增行走未审核保存。
            int audited = plan.Added.Count > 0 ? 0 : -1;
            for (int i = 0; i < plan.Lines.Count; i++)
            {
                if (plan.Added.Count > 0)
                {
                    MoUpdateSql.OrderGate(plan.Lines[i].Row);
                }
                if (!plan.Lines[i].Named)
                {
                    continue;
                }
                MoUpdateSql.LineGate(plan.Lines[i].Row);
                int state = plan.Lines[i].Row.Status == "3" ? 1 : 0;
                if (audited >= 0 && audited != state)
                {
                    throw new BridgeException(409, "state_mismatch", MoCompPlan.Mixed);
                }
                audited = state;
            }
            return audited == 1;
        }

        // line_id 必须是本单的行。
        static Dictionary<int, MoEdit> Index(MoUpdateAsk ask, MoSnap snap)
        {
            Dictionary<int, MoEdit> map = new Dictionary<int, MoEdit>();
            for (int i = 0; i < ask.Edits.Count; i++)
            {
                MoEdit edit = ask.Edits[i];
                if (snap.LineById(edit.LineId) == null)
                {
                    throw new BridgeException(400, "bad_request", "明细行不存在：" + edit.LineId.ToString(CultureInfo.InvariantCulture));
                }
                map[edit.LineId] = edit;
            }
            return map;
        }

        static MoTarget Target(MoLineRow row, MoEdit edit, string headRemark, int digits)
        {
            MoTarget t = new MoTarget();
            t.Row = row;
            t.Qty = row.Qty;
            t.Start = row.Start;
            t.Due = row.Due;
            t.Remark = headRemark ?? row.Remark;
            t.MoType = row.MoType;
            t.Dept = row.Dept;
            t.Wh = row.Wh;
            t.Defines = Over(row.Defines, edit == null ? null : edit.Defines);
            if (edit != null)
            {
                Apply(t, edit, digits);
                t.Deleted = edit.Deleted;
            }
            if (string.CompareOrdinal(t.Due, t.Start) < 0)
            {
                throw Bad(row, "due_date 不能早于 start_date");
            }
            t.DefineChanges = MoCreateFields.Changed(MoCreateFields.LineDefines, row.Defines, t.Defines);
            t.Touched = t.Deleted || t.QtyChanged || TextsChanged(t) || t.DefineChanges.Count > 0;
            return t;
        }

        static bool TextsChanged(MoTarget t)
        {
            return t.Start != t.Row.Start || t.Due != t.Row.Due || t.Remark != t.Row.Remark || RefsChanged(t);
        }

        // inv_code 只用于核对。
        static void CheckInv(MoLineRow row, MoEdit edit)
        {
            if (edit.InvCode != null && MoAllocRow.Norm(edit.InvCode) != MoAllocRow.Norm(row.InvCode))
            {
                throw Bad(row, "不能修改存货编码（U8 不允许换行上的存货），请删除该行后新增一行");
            }
        }

        static void Apply(MoTarget t, MoEdit edit, int digits)
        {
            MoLineRow row = t.Row;
            CheckInv(row, edit);
            if (edit.HasQty)
            {
                if (decimal.Round(edit.Qty, digits) != edit.Qty)
                {
                    throw Bad(row, "qty 最多 " + digits.ToString(CultureInfo.InvariantCulture) + " 位小数（U8 存货数量小数位）");
                }
                t.Qty = edit.Qty;
                t.QtyChanged = edit.Qty != row.Qty;
            }
            t.Start = edit.Start ?? t.Start;
            t.Due = edit.Due ?? t.Due;
            t.Remark = edit.Remark ?? t.Remark;
            t.MoType = edit.MoType ?? t.MoType;
            t.Dept = edit.Dept ?? t.Dept;
            t.Wh = edit.Wh ?? t.Wh;
        }

        // 现值上叠本次给的值。
        static Dictionary<string, string> Over(Dictionary<string, string> now, Dictionary<string, string> given)
        {
            Dictionary<string, string> all = new Dictionary<string, string>(now, StringComparer.Ordinal);
            if (given != null)
            {
                foreach (KeyValuePair<string, string> kv in given)
                {
                    all[kv.Key] = kv.Value;
                }
            }
            return all;
        }

        static bool RefsChanged(MoTarget t)
        {
            return t.MoType != t.Row.MoType || t.Dept != t.Row.Dept || t.Wh != t.Row.Wh;
        }

        // 请求涉及的行（要过闸门、查权限）：行改动点到的行；表头备注落在每一行上，涉及全部行。
        // 只改表头自定义项时按订单的可改状态取行：有未审核的行取未审核的，否则取已审核的，都没有取全部（由闸门说明原因）。
        public static List<MoLineRow> Named(MoUpdateAsk ask, MoSnap snap)
        {
            if (ask.HeadRemark != null)
            {
                return snap.Lines;
            }
            if (ask.Edits.Count > 0 || !ask.HasHead)
            {
                return snap.Lines.FindAll(delegate(MoLineRow line)
                {
                    return ask.Edits.Exists(delegate(MoEdit e) { return e.LineId == line.MoDId; });
                });
            }
            List<MoLineRow> open = snap.Lines.FindAll(delegate(MoLineRow line) { return line.Status == "1" || line.Status == "2"; });
            if (open.Count == 0)
            {
                open = snap.Lines.FindAll(delegate(MoLineRow line) { return line.Status == "3"; });
            }
            return open.Count > 0 ? open : snap.Lines;
        }

        static bool SubsChanged(List<MoAllocTarget> allocs)
        {
            for (int i = 0; i < allocs.Count; i++)
            {
                if (allocs[i].SubsChanged)
                {
                    return true;
                }
            }
            return false;
        }

        static List<MoAllocTarget> AllocTargets(List<MoAllocRow> allocs, Dictionary<int, List<MoSubRow>> subs)
        {
            List<MoAllocTarget> list = new List<MoAllocTarget>();
            for (int i = 0; i < allocs.Count; i++)
            {
                MoAllocRow a = allocs[i];
                MoAllocTarget t = new MoAllocTarget();
                t.Row = a;
                List<MoSubRow> want;
                if (subs.TryGetValue(a.AllocateId, out want))
                {
                    t.Given = true;
                    t.Want = want;
                    t.SubsChanged = !MoSubs.SameSet(want, a.SubRows ?? new List<MoSubRow>());
                }
                list.Add(t);
            }
            return list;
        }

        static BridgeException Bad(MoLineRow row, string text)
        {
            return new BridgeException(400, "bad_request",
                "第 " + row.SortSeq.ToString(CultureInfo.InvariantCulture) + " 行：" + text);
        }
    }

    internal sealed class MoPlan
    {
        public List<MoTarget> Lines = new List<MoTarget>();
        // 新增的行（已排行号）。
        public List<MoLine> Added = new List<MoLine>();
        // 行 MoDId → 该行全部子件的目标（顺序同快照）。
        public Dictionary<int, List<MoAllocTarget>> Allocs = new Dictionary<int, List<MoAllocTarget>>();
        // 表头自定义项的目标值，和其中与现值不同的。
        public Dictionary<string, string> HeadDefines = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<MoField> HeadChanges = new List<MoField>();
        public bool Changed;
        // 有子件的替代料要换（调用方给的与现有的不同）。
        public bool SubsChanged;
    }

    internal sealed class MoTarget
    {
        public MoLineRow Row;
        public decimal Qty;
        public bool QtyChanged;
        public string Start;
        public string Due;
        public string Remark;
        public string MoType;
        public string Dept;
        public string Wh;
        public Dictionary<string, string> Defines;
        public List<MoField> DefineChanges;
        // 请求点到的行（要过闸门）；Touched：字段真的变了。
        public bool Named;
        public bool Touched;
        public bool Deleted;
    }

    internal sealed class MoAllocTarget
    {
        public MoAllocRow Row;
        // 调用方给了替代料（Want 是目标，可为空表示清空）；否则目标是快照的 Row.SubRows。SubsChanged：Want 与现有的不同。
        public bool Given;
        public List<MoSubRow> Want;
        public bool SubsChanged;
    }
}

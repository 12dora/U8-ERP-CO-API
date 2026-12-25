using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 子件增删改的计划（纯逻辑，--selftest 覆盖）：按调用前的快照（MoUpdateSql.Load + Digits）把每项改动对上子件、过桥的闸门
    // （U8 客户端子件卡片的规则，U8 的 BF 无界面时不一定再查），算出每个子件改后的目标值，供 MoCompDs 改数据集、MoCompCheck 回读核对。
    // 闸门：行状态同 MoUpdateSql.LineGate（关闭 409 等）；改动涉及的行必须同为未审核（Status 1 / 2）或同为已审核（3），
    // 分别走 HMOSaveWithDocNoPara / AuditdMoSave；删除已领料（IssQty ≠ 0）或有质检标记（QmFlag）的子件 409；
    // 改后数量小于已领数量 409。材料出库、领料申请的引用由 MoCompSql、BF 的 GetSTFlag / GetSTApplyFlag 另查。
    internal static class MoCompPlan
    {
        public const string Issued = "子件已领料，不能删除";
        public const string QmMarked = "子件有质检标记，不能删除";
        public const string Mixed = "改动涉及的订单行审核状态不一致，请分开修改";
        public const string Collective = "子件的供应类型为 5（U8 保存时会生成或删除集合生产订单），请在 U8 客户端修改";
        const int SeqStep = 10;

        // 定位 + 闸门（selftest 用；MoComp 在两步之间查权限）。
        public static MoCompRun Build(MoUpdateAsk ask, MoSnap snap)
        {
            MoCompRun run = Locate(ask, snap);
            Gate(run, snap);
            return run;
        }

        // 第一步：只定位行和子件（行不存在 400、子件不存在 404），不查状态、不回显库里的值，供权限检查先行。
        public static MoCompRun Locate(MoUpdateAsk ask, MoSnap snap)
        {
            MoCompRun run = new MoCompRun();
            for (int i = 0; i < ask.Edits.Count; i++)
            {
                MoEdit edit = ask.Edits[i];
                MoLineRow line = snap.LineById(edit.LineId);
                if (line == null)
                {
                    throw new BridgeException(400, "bad_request", "明细行不存在：" + Num(edit.LineId));
                }
                List<MoAllocRow> rows = snap.AllocsOf(line.MoDId);
                for (int k = 0; k < edit.Comps.Count; k++)
                {
                    MoCompOp op = Find(edit.Comps[k], line, rows);
                    op.Index = k;
                    run.Ops.Add(op);
                }
            }
            return run;
        }

        static MoCompOp Find(MoCompEdit e, MoLineRow line, List<MoAllocRow> rows)
        {
            if (e.Op == MoCompEdit.Add)
            {
                MoCompOp add = MoCompOp.From(e, line, null);
                add.InvCode = e.InvCode;
                add.Wh = Or(e.Wh, "");
                return add;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].AllocateId == e.AllocateId)
                {
                    MoCompOp op = MoCompOp.From(e, line, rows[i]);
                    op.Wh = Or(e.Wh, rows[i].Wh);
                    return op;
                }
            }
            throw new BridgeException(404, "not_found", "子件不存在：allocate_id " + Num(e.AllocateId) + "（明细行 " + Num(line.MoDId) + "）");
        }

        // 第二步：行状态、审核分支一致、每项改动的闸门与目标值。
        public static void Gate(MoCompRun run, MoSnap snap)
        {
            int audited = -1;
            Dictionary<int, int> next = new Dictionary<int, int>();
            for (int i = 0; i < run.Ops.Count; i++)
            {
                MoCompOp op = run.Ops[i];
                MoUpdateSql.LineGate(op.Line);
                int state = op.Line.Status == "3" ? 1 : 0;
                if (audited >= 0 && audited != state)
                {
                    throw new BridgeException(409, "state_mismatch", Mixed);
                }
                audited = state;
                try
                {
                    One(run, snap, op, next);
                }
                catch (BridgeException ex)
                {
                    throw FieldPath.Index(ex, MoCompReq.Key, op.Index);
                }
            }
            run.Audited = audited == 1;
        }

        static void One(MoCompRun run, MoSnap snap, MoCompOp op, Dictionary<int, int> next)
        {
            List<MoAllocRow> rows = snap.AllocsOf(op.Line.MoDId);
            if (op.IsAdd)
            {
                int max;
                if (!next.TryGetValue(op.Line.MoDId, out max))
                {
                    max = MaxSeq(rows);
                }
                Added(op, snap, max);
                next[op.Line.MoDId] = Math.Max(max, op.SortSeq);
                Clash(rows, run, op);
                return;
            }
            Existing(op, snap);
        }

        static void Existing(MoCompOp op, MoSnap snap)
        {
            MoCompEdit e = op.Edit;
            MoAllocRow a = op.Before;
            if (e.InvCode != null && MoAllocRow.Norm(e.InvCode) != MoAllocRow.Norm(a.InvCode))
            {
                throw new BridgeException(409, "state_mismatch", "子件存货与请求不符，当前为 " + a.InvCode);
            }
            SupplyGate(a);
            if (op.IsDelete)
            {
                DeleteGate(a);
                return;
            }
            Targets(op, e, snap);
            MoCompExtra.Plan(op);
            if (e.HasQty)
            {
                IssuedGate(op);
            }
        }

        internal static void IssuedGate(MoCompOp op)
        {
            if (op.Before != null && op.Qty < op.Before.IssQty)
            {
                throw new BridgeException(409, "state_mismatch", "子件数量不能小于已领数量 " + Dec(op.Before.IssQty));
            }
        }

        static void SupplyGate(MoAllocRow a)
        {
            if (a.Get("WIPType") == "5")
            {
                throw new BridgeException(409, "state_mismatch", Collective);
            }
        }

        // 删子件、连同订单行删子件共用。未审核时 U8 卡片不查已领，桥一律查（已领料的子件不删）。
        internal static void DeleteGate(MoAllocRow a)
        {
            SupplyGate(a);
            if (a.IssQty != 0m)
            {
                throw new BridgeException(409, "state_mismatch", Issued);
            }
            string qm = a.Get("QmFlag");
            if (qm == "1" || string.Equals(qm, "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new BridgeException(409, "state_mismatch", QmMarked);
            }
        }

        // 修改：没给的保留原值；改了数量且子件有辅计量（换算率 > 0）时件数按新数量重算（件数小数位）。
        static void Targets(MoCompOp op, MoCompEdit e, MoSnap snap)
        {
            MoAllocRow a = op.Before;
            op.Qty = e.HasQty ? Digits(e.Qty, snap.QtyDigits, "qty") : a.Qty;
            op.BaseN = e.HasBaseN ? Digits(e.BaseN, 6, "base_qty_n") : a.BaseN;
            op.BaseD = e.HasBaseD ? Digits(e.BaseD, 6, "base_qty_d") : a.BaseD;
            op.Scrap = e.HasScrap ? e.Scrap : a.CompScrap;
            op.Wip = e.Wip > 0 ? e.Wip : MoUpdateSql.Int(a.Get("WIPType"));
            Texts(op, e);
            if (e.HasQty && a.AuxUnit.Length > 0 && a.ChangeRate > 0m)
            {
                op.AuxQty = Math.Round(op.Qty / a.ChangeRate, snap.AuxDigits, MidpointRounding.AwayFromZero);
            }
        }

        static void Texts(MoCompOp op, MoCompEdit e)
        {
            MoAllocRow a = op.Before;
            op.Wh = e.Wh ?? a.Wh;
            op.Remark = e.Remark ?? a.Remark;
            op.StartDem = e.StartDem ?? Day(a.Get("StartDemDate"));
            op.EndDem = e.EndDem ?? Day(a.Get("EndDemDate"));
            if (op.StartDem.Length > 0 && op.EndDem.Length > 0 && string.CompareOrdinal(op.StartDem, op.EndDem) > 0)
            {
                throw BridgeException.BadField("start_dem_date", "需求开始日期不能晚于需求结束日期");
            }
        }

        // 新增：行号缺省为该行最大行号 + 10（账套里子件行号按 10、20、30… 排，同 U8 的常用步长）；用量缺省为 子件数量 / 行数量（分子、分母原样，不做除法）；需求日期取行的开工日期。
        static void Added(MoCompOp op, MoSnap snap, int maxSeq)
        {
            MoCompEdit e = op.Edit;
            MoLineRow line = op.Line;
            op.SortSeq = e.SortSeq > 0 ? e.SortSeq : maxSeq + SeqStep;
            op.Qty = Digits(e.Qty, snap.QtyDigits, "qty");
            if (!e.HasBaseN && line.Qty <= 0m)
            {
                throw new BridgeException(409, "state_mismatch", "订单行数量为 0，新增子件须给出 base_qty_n、base_qty_d");
            }
            op.BaseN = e.HasBaseN ? Digits(e.BaseN, 6, "base_qty_n") : op.Qty;
            op.BaseD = e.HasBaseD ? Digits(e.BaseD, 6, "base_qty_d") : line.Qty;
            op.Scrap = e.HasScrap ? e.Scrap : 0m;
            op.Wip = e.Wip > 0 ? e.Wip : 3;
            op.Remark = Or(e.Remark, "");
            op.StartDem = line.Start;
            op.EndDem = line.Start;
            MoCompExtra.Plan(op);
        }

        // 新增的子件与同一行已有的（或本次另一项新增的）行号、存货都相同时 409：回读按（行、行号、存货）认新子件。
        static void Clash(List<MoAllocRow> rows, MoCompRun run, MoCompOp op)
        {
            string key = op.Key;
            for (int i = 0; i < rows.Count; i++)
            {
                if (MoCompOp.KeyOf(rows[i].MoDId, rows[i].SortSeq, rows[i].InvCode) == key)
                {
                    throw new BridgeException(409, "state_mismatch", "该行已有行号、存货都相同的子件，请换一个 sort_seq");
                }
            }
            // 只比本项之前已算好行号的新增。
            for (int i = 0; i < run.Ops.Count && run.Ops[i] != op; i++)
            {
                if (run.Ops[i].IsAdd && run.Ops[i].Key == key)
                {
                    throw new BridgeException(400, "bad_request", "新增子件的行号、存货重复");
                }
            }
        }

        static string Or(string value, string fallback)
        {
            return value ?? fallback;
        }

        static int MaxSeq(List<MoAllocRow> rows)
        {
            int max = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                max = Math.Max(max, rows[i].SortSeq);
            }
            return max;
        }

        internal static decimal Digits(decimal value, int digits, string key)
        {
            if (decimal.Round(value, digits) != value)
            {
                throw BridgeException.BadField(key, key + " 最多 " + Num(digits) + " 位小数（U8 存货数量小数位）");
            }
            return value;
        }

        // style 121 的日期时间 → yyyy-MM-dd；空值或 NullMark 为空串。
        internal static string Day(string text)
        {
            string t = (text ?? "").Trim();
            return t.Length >= 10 && t != MoUpdateCols.NullMark ? t.Substring(0, 10) : "";
        }

        internal static string Num(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        internal static string Dec(decimal d)
        {
            return d.ToString("0.######", CultureInfo.InvariantCulture);
        }
    }

    // 一次子件增删改：分支（已审核）和全部改动，按请求顺序。
    internal sealed class MoCompRun
    {
        public bool Audited;
        public List<MoCompOp> Ops = new List<MoCompOp>();

        public int CountOf(string op)
        {
            int n = 0;
            for (int i = 0; i < Ops.Count; i++)
            {
                if (Ops[i].Edit.Op == op)
                {
                    n++;
                }
            }
            return n;
        }

        // 改动涉及的订单行（MoDId，去重，按出现顺序）。
        public List<int> LineIds()
        {
            List<int> ids = new List<int>();
            for (int i = 0; i < Ops.Count; i++)
            {
                if (!ids.Contains(Ops[i].Line.MoDId))
                {
                    ids.Add(Ops[i].Line.MoDId);
                }
            }
            return ids;
        }

        public MoCompOp ById(int allocateId)
        {
            for (int i = 0; i < Ops.Count; i++)
            {
                if (!Ops[i].IsAdd && Ops[i].Before.AllocateId == allocateId)
                {
                    return Ops[i];
                }
            }
            return null;
        }
    }

    // 一项改动及其目标值（删除只用 Before）。AuxQty = -1 表示件数不改。NewId：新增子件回读到的 AllocateId。
    internal sealed class MoCompOp
    {
        public MoCompEdit Edit;
        public MoLineRow Line;
        public MoAllocRow Before;
        public int SortSeq;
        public string InvCode;
        public decimal Qty;
        public decimal AuxQty = -1m;
        public decimal BaseN;
        public decimal BaseD;
        public decimal Scrap;
        public int Wip;
        public string Wh = "";
        public string Remark = "";
        public string StartDem = "";
        public string EndDem = "";
        // 物料 PartId（ComponentId）：新增时先取存货不带自由项的（MoCompSql）；自由项变了由 U8 取（MoOrderBe.Parts）。0 表示不变。
        public int PartId;
        public int NewId;
        // 改后的自由项 free1–free10，和是否与原值不同。
        public readonly string[] Frees = new string[10];
        public bool FreeChanged;
        // 辅计量要写（AuxUnit 为空表示清空）；QtySet：数量由件数算出。
        public bool AuxSet;
        public string AuxUnit = "";
        public decimal Rate;
        public decimal AuxBaseN;
        public bool QtySet;
        // 数据集里的行（MoCompDs.Apply 填）。
        public System.Data.DataRow Data;
        // 在本行 components 里的下标（错误的 field 路径）。
        public int Index;

        public bool IsAdd
        {
            get { return Edit.Op == MoCompEdit.Add; }
        }

        public bool IsDelete
        {
            get { return Edit.Op == MoCompEdit.Delete; }
        }

        public string Key
        {
            get { return KeyOf(Line.MoDId, SortSeq, InvCode); }
        }

        public static MoCompOp From(MoCompEdit e, MoLineRow line, MoAllocRow a)
        {
            MoCompOp op = new MoCompOp();
            op.Edit = e;
            op.Line = line;
            op.Before = a;
            if (a != null)
            {
                op.SortSeq = a.SortSeq;
                op.InvCode = a.InvCode;
                op.Qty = a.Qty;
            }
            return op;
        }

        public static string KeyOf(int moDId, int seq, string inv)
        {
            return MoCompPlan.Num(moDId) + "|" + MoCompPlan.Num(seq) + "|" + MoAllocRow.Norm(inv);
        }
    }
}

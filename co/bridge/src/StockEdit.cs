using System;
using System.Collections.Generic;
using System.Globalization;

namespace U8Co
{
    // 08/09/12 修改，以及无来源的采购入库单（01，按 08/09 的行口径，另补税价）、来源库存的销售出库单（32，同 08/09）。Load 之后改 editprop，再调 12 个参数的 Update。
    internal static partial class StockEdit
    {
        public static ApiResult Update(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines)
        {
            Require(kind);
            if (head == null)
            {
                head = new Dictionary<string, object>();
            }
            if (lines == null)
            {
                lines = new object[0];
            }
            bool eight = EightLike(kind);
            bool pur = StockDom.PurType(kind);
            Dictionary<string, object> before = StockCo.ReadHead(ctx.Conn, kind, id, eight || pur, eight || pur);
            if (before == null)
            {
                throw new BridgeException(404, "not_found", "单据不存在");
            }
            if (StockMsg.Col(before, kind.VerifierColumn).Length > 0)
            {
                throw new BridgeException(409, "state_mismatch", "单据已审核");
            }
            if (eight && !StockOpening.Handles(kind))
            {
                RefuseSource(before);
            }
            bool redPur = PurCheck(ctx, kind, id, before, head, lines);
            StockCo.Gate(ctx.Conn, kind, before);
            StockSnDel.RefuseEdit(ctx.Conn, kind, id);
            return Save(ctx, kind, id, head, lines, redPur);
        }

        // 无来源采购入库单：来源、期初、记账、下游，以及请求里的供应商、新增行；返回是否红字。
        static bool PurCheck(WorkContext ctx, VoucherKind kind, int id, Dictionary<string, object> before,
            Dictionary<string, object> head, object[] lines)
        {
            if (!StockDom.PurType(kind))
            {
                return false;
            }
            bool red = StockPurIn.RefuseEdit(ctx, kind, id, before);
            StockPurIn.CheckEdit(ctx, head, lines, red);
            StockPurInPos.CheckEdit(ctx.Conn, id, head, lines);
            return red;
        }

        static ApiResult Save(WorkContext ctx, VoucherKind kind, int id,
            Dictionary<string, object> head, object[] lines, bool redPur)
        {
            bool eight = EightLike(kind) || StockDom.PurType(kind);
            object co = null;
            object msg = null;
            StockLoaded loaded = new StockLoaded();
            try
            {
                co = StockCall.OpenCo(ctx);
                loaded.Head = Rows.NewDom();
                loaded.Body = Rows.NewDom();
                loaded.Pos = Rows.NewDom();
                StockCall.CallLoad(ctx, co, kind, id, loaded);
                if (loaded.Pos == null)
                {
                    loaded.Pos = Rows.NewDom();
                }
                msg = Rows.NewDom();
                EditJob job = JobOf(ctx.Conn, kind, loaded.Head, loaded.Body, head, lines);
                job.Id = id;
                job.Eight = eight;
                job.RedPur = redPur;
                job.Today = ctx.Item == null ? "" : (ctx.Item.Date ?? "").Trim();
                job.Bins = StockPosGuard.BinnedLines(ctx.Conn, kind, id);
                Apply(job);
                if (redPur)
                {
                    StockGen.CheckRedInDom(ctx.Conn, loaded.Head, loaded.Body);
                }
                int[] refs;
                object[] args = StockCall.UpdateArgs(kind,
                    StockCall.Forms(loaded.Head, loaded.Body, loaded.Pos, ctx.Conn, msg), out refs);
                StockAt at = StockCall.AtFor("Update", args, refs, null);
                if (redPur)
                {
                    at.After = delegate(object conn) { StockCo.RequireRedInTran(conn, ctx.Item, id); };
                }
                StockPosVerify.Wrap(at, kind, id, job.Wh, job.PosChanges, job.PosAdds);
                if (kind.Name == "sale_out")
                {
                    SaleOutWhRule.WrapMove(at, ctx.Item, id, job.OldWh, job.Wh, loaded.Body);
                }
                StockCall.RunAt(ctx, co, at);
                return AfterSaved(ctx, kind, id, loaded.Head);
            }
            finally
            {
                ComUtil.Final(msg);
                ComUtil.Final(loaded.Pos);
                ComUtil.Final(loaded.Body);
                ComUtil.Final(loaded.Head);
                ComUtil.Final(co);
            }
        }

        static void Apply(EditJob job)
        {
            object conn = job.Conn;
            VoucherKind kind = job.Kind;
            object domH = job.DomH;
            object domB = job.DomB;
            Dictionary<string, object> head = job.Head;
            object[] lines = job.Lines;
            bool eight = job.Eight;
            List<object> heads = DomRows.RowsOf(domH);
            List<object> rows = null;
            try
            {
                if (heads.Count == 0)
                {
                    throw new BridgeException(404, "not_found", "单据不存在");
                }
                List<string> headNames = DomRows.Schema(domH);
                job.OldWh = eight ? DomRows.Get(heads[0], "cWhCode").Trim() : "";
                StockPosGuard.RefuseWhChange(job.Bins, heads[0], head);
                StockDom.SetCell(domH, heads[0], "editprop", "M", headNames);
                StockDom.WriteAll(domH, heads[0], kind, true, head, headNames);
                rows = DomRows.RowsOf(domB);
                List<string> bodyNames = DomRows.Schema(domB);
                List<EditOp> ops = Parse(rows, lines, LineCol(kind));
                for (int i = 0; i < rows.Count; i++)
                {
                    StockDom.SetCell(domB, rows[i], "editprop", "", bodyNames);
                }
                object seed = rows.Count == 0 ? null : rows[0];
                OpRun run = OpOf(conn, kind, domB, eight, seed, NextRow(rows));
                run.Id = job.Id;
                run.Schema = bodyNames;
                run.Bins = job.Bins;
                run.RedPur = job.RedPur;
                run.Today = job.Today;
                run.Wh = eight ? DomRows.Get(heads[0], "cWhCode").Trim() : "";
                job.Wh = run.Wh;
                StampTv(run, heads);
                for (int i = 0; i < ops.Count; i++)
                {
                    ApplyOp(run, ops[i]);
                }
                job.PosChanges = run.PosChanges;
                job.PosAdds = run.PosAdds;
            }
            finally
            {
                Release(heads);
                Release(rows);
            }
        }

        static void ApplyOp(OpRun run, EditOp op)
        {
            StockPosGuard.RefuseBinnedEdit(run.Kind, run.Bins, op.Target, LineCol(run.Kind), op.Op, op.Fields);
            if (op.Op == "delete")
            {
                StockDom.SetCell(run.Dom, op.Target, "editprop", "D", run.Schema);
                return;
            }
            if (op.Op == "update")
            {
                UpdateLine(run, op);
                return;
            }
            AddLine(run, op);
        }

        static void UpdateLine(OpRun run, EditOp op)
        {
            bool swapped = Differs(op.Target, op.Fields, "cinvcode");
            CheckLineInv(run, op.Target, op.Fields, swapped);
            StockPosChange posChange = CheckLinePosition(run, op);
            CheckUpdate(op.Fields, run.Eight);
            StockDom.SetCell(run.Dom, op.Target, "editprop", "M", run.Schema);
            bool changed = AuxChanged(op.Target, op.Fields);
            bool qtyChanged = QtyChanged(op.Target, op.Fields, QtyName(run));
            ClearOnChange(run, op.Target, op.Fields, swapped, changed);
            StockDom.WriteAll(run.Dom, op.Target, run.Kind, false, op.Fields, run.Schema);
            bool redTouch = run.RedPur && (Sent(op.Fields, "iquantity") || StockDom.PurRepriced(op.Fields) || changed);
            if (redTouch)
            {
                AbsQty(run, op.Target);
            }
            Touch(run, op.Target, op.Fields, changed, qtyChanged);
            if (redTouch)
            {
                StockCo.NegateRow(run.Dom, op.Target, run.Schema);
            }
            if (posChange != null)
            {
                posChange.Inv = DomRows.Get(op.Target, "cInvCode").Trim();
                decimal q;
                if (StockUnits.Dec(DomRows.Get(op.Target, "iQuantity"), out q))
                {
                    posChange.Qty = q;
                }
            }
        }

        static void CheckLineInv(OpRun run, object row, Dictionary<string, object> fields, bool swapped)
        {
            if (swapped)
            {
                StockInvSwap.RefuseOrCheck(run.Conn, run.Kind, run.Today, fields, run.RedPur);
                return;
            }
            if (StockDom.PurType(run.Kind))
            {
                StockPurIn.CheckChangedLine(run.Conn, DomRows.Get(row, "cInvCode"), fields);
            }
        }

        static void ClearOnChange(OpRun run, object row, Dictionary<string, object> fields, bool swapped, bool changed)
        {
            if (swapped)
            {
                StockInvSwap.ClearInvCells(run.Dom, row, run.Schema, run.Eight ? "iNum" : "iTVNum");
                return;
            }
            ClearAux(run, row, fields, changed);
        }

        static void AbsQty(OpRun run, object row)
        {
            decimal qty;
            if (StockUnits.Dec(DomRows.Get(row, "iQuantity"), out qty) && qty < 0m)
            {
                StockDom.SetCell(run.Dom, row, "iQuantity", Math.Abs(qty).ToString("0.######", CultureInfo.InvariantCulture), run.Schema);
            }
        }

        // 所有库存入出库单据（01/08/09/11/32/34）修改已有行货位时统一先查仓库货位管理、货位存在且末级，
        // 再查多货位拒绝并登记给 StockPosVerify 做事务内写后回读。
        static StockPosChange CheckLinePosition(OpRun run, EditOp op)
        {
            if (!run.Eight || !StockPurIn.Sent(op.Fields, "cposition"))
            {
                return null;
            }
            if (run.Wh != null && run.Wh.Length > 0)
            {
                if (!run.WhPosChecked)
                {
                    run.WhPos = StockPurInPos.WhPos(run.Conn, run.Wh);
                    run.WhPosChecked = true;
                }
                StockPurInPos.CheckLine(run.Conn, run.Wh, run.WhPos, op.Fields, false);
            }
            StockPosChange change = StockPosGuard.CheckLinePosChange(run.Conn, run.Kind, run.Id, op.Target, LineCol(run.Kind), op.Fields);
            if (change != null)
            {
                if (run.PosChanges == null)
                {
                    run.PosChanges = new List<StockPosChange>();
                }
                run.PosChanges.Add(change);
            }
            return change;
        }

        static void AddLine(OpRun run, EditOp op)
        {
            CheckAdd(op.Fields, run.Eight);
            if (run.Seed == null)
            {
                throw new BridgeException(400, "bad_request", "没有可复制的明细行");
            }
            object row = AppendClone(run.Dom, run.Seed);
            try
            {
                BlankNew(run, row);
                run.Next = run.Next + 1;
                bool changed = AuxChanged(row, op.Fields);
                ClearAux(run, row, op.Fields, changed);
                StockDom.WriteAll(run.Dom, row, run.Kind, false, op.Fields, run.Schema);
                Touch(run, row, op.Fields, changed, false);
                if (run.RedPur)
                {
                    StockCo.NegateRow(run.Dom, row, run.Schema);
                }
                RecordPosAdd(run, row);
            }
            finally
            {
                ComUtil.ReleaseOne(row);
            }
        }

        // 实测只有克隆已装入的表体行才能新增。新行只留表头外键、行号和 editprop。
        static object AppendClone(object dom, object seed)
        {
            object parent = null;
            object copy = null;
            try
            {
                parent = ComUtil.Get(seed, "parentNode");
                if (parent == null || parent is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                copy = ComUtil.Call(seed, "cloneNode", new object[] { true });
                if (copy == null || copy is DBNull)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                ComUtil.Call(parent, "appendChild", new object[] { copy });
            }
            finally
            {
                ComUtil.Final(copy);
                ComUtil.ReleaseOne(parent);
            }
            return LastRow(dom);
        }

        static object LastRow(object dom)
        {
            List<object> rows = DomRows.RowsOf(dom);
            try
            {
                if (rows.Count == 0)
                {
                    throw new BridgeException(500, "internal", "模板没有行");
                }
                object keep = rows[rows.Count - 1];
                rows[rows.Count - 1] = null;
                return keep;
            }
            finally
            {
                Release(rows);
            }
        }

        static void BlankNew(OpRun run, object row)
        {
            KeepOnly(row, run.Eight);
            CopyTv(run, row);
            StockDom.SetCell(run.Dom, row, "bcosting", "1", run.Schema);
            StockDom.SetCell(run.Dom, row, "irowno", run.Next.ToString(CultureInfo.InvariantCulture), run.Schema);
            StockDom.SetCell(run.Dom, row, "editprop", "A", run.Schema);
        }

        static void ClearAux(OpRun run, object row, Dictionary<string, object> fields, bool changed)
        {
            if (!changed)
            {
                return;
            }
            if (Differs(row, fields, "cinvcode"))
            {
                StockDom.SetCell(run.Dom, row, "cAssUnit", null, run.Schema);
            }
            StockDom.SetCell(run.Dom, row, "iInvExchRate", null, run.Schema);
            StockDom.SetCell(run.Dom, row, run.Eight ? "iNum" : "iTVNum", null, run.Schema);
        }

        static bool AuxChanged(object row, Dictionary<string, object> fields)
        {
            return Differs(row, fields, "cinvcode") || Differs(row, fields, "cassunit");
        }

        static bool Differs(object row, Dictionary<string, object> fields, string name)
        {
            string next = Text(fields, name);
            if (next.Length == 0)
            {
                return false;
            }
            string prev = DomRows.Get(row, name);
            if (prev == null)
            {
                prev = "";
            }
            return !string.Equals(next, prev.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // 调拨新行的单据号取自表头，KeepOnly 会清掉克隆行上的 cTVCode。
        static void StampTv(OpRun run, List<object> heads)
        {
            if (run.Eight || heads == null || heads.Count == 0)
            {
                return;
            }
            run.TvCode = DomRows.Get(heads[0], "cTVCode").Trim();
        }

        static void CopyTv(OpRun run, object row)
        {
            if (run.TvCode == null || run.TvCode.Length == 0)
            {
                return;
            }
            StockDom.SetCell(run.Dom, row, "cTVCode", run.TvCode, run.Schema);
        }

        static void Touch(OpRun run, object row, Dictionary<string, object> fields, bool changed, bool qtyChanged)
        {
            if (run.Eight)
            {
                StockUnits.FixPriceSent(run.Dom, row, Sent(fields, "iprice"), Sent(fields, "iunitcost"),
                    Sent(fields, "iquantity"), run.Schema);
                ApplyQty(run, row, "iQuantity", "iNum", NeedNum(fields, "iquantity", "inum", changed));
                if (StockDom.PurType(run.Kind))
                {
                    StockDom.PurTouch(run.Conn, run.Dom, row, fields, run.Schema);
                }
                return;
            }
            ApplyQty(run, row, "iTVQuantity", "iTVNum", NeedNum(fields, "itvquantity", "itvnum", changed));
            if (qtyChanged)
            {
                Reprice(run, row);
            }
        }

        static string QtyName(OpRun run)
        {
            return run.Eight ? "iquantity" : "itvquantity";
        }

        static bool QtyChanged(object row, Dictionary<string, object> fields, string name)
        {
            if (!Sent(fields, name))
            {
                return false;
            }
            decimal next;
            if (!StockUnits.Dec(Text(fields, name), out next))
            {
                return false;
            }
            decimal prev;
            if (!StockUnits.Dec(DomRows.Get(row, name), out prev))
            {
                return true;
            }
            return next != prev;
        }

        static void ApplyQty(OpRun run, object row, string qtyName, string numName, bool force)
        {
            StockUnits.UnitJob job = new StockUnits.UnitJob();
            job.QtyName = qtyName;
            job.NumName = numName;
            job.Force = force;
            job.Schema = run.Schema;
            StockUnits.ApplyDom(run.Conn, run.Dom, row, job);
        }

        static void Reprice(OpRun run, object row)
        {
            decimal qty;
            if (!StockUnits.Dec(DomRows.Get(row, "iTVQuantity"), out qty))
            {
                return;
            }
            Amount(run, row, qty, "iTVACost", "iTVAPrice");
            Amount(run, row, qty, "iTVPCost", "iTVPPrice");
        }

        static void Amount(OpRun run, object row, decimal qty, string costName, string priceName)
        {
            decimal cost;
            if (!StockUnits.Dec(DomRows.Get(row, costName), out cost))
            {
                return;
            }
            StockDom.SetCell(run.Dom, row, priceName, StockUnits.Money(qty * cost), run.Schema);
        }

        static bool NeedNum(Dictionary<string, object> fields, string qtyName, string numName, bool changed)
        {
            if (Sent(fields, numName))
            {
                return false;
            }
            return Sent(fields, qtyName) || changed;
        }

        static EditJob JobOf(object conn, VoucherKind kind, object domH, object domB,
            Dictionary<string, object> head, object[] lines)
        {
            EditJob job = new EditJob();
            job.Conn = conn;
            job.Kind = kind;
            job.DomH = domH;
            job.DomB = domB;
            job.Head = head;
            job.Lines = lines;
            return job;
        }

        static OpRun OpOf(object conn, VoucherKind kind, object dom, bool eight, object seed, int next)
        {
            OpRun run = new OpRun();
            run.Conn = conn;
            run.Kind = kind;
            run.Dom = dom;
            run.Eight = eight;
            run.Seed = seed;
            run.Next = next;
            return run;
        }
    }
}
